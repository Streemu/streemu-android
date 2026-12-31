using System.Text.Json.Nodes;
using Streemu.Media;
using Streemu.Net;
using Streemu.Util;

namespace Streemu.Proto.Player;

/// <summary>
/// Uma live de navegador que o celular assiste (spec 045, seção 13): o espelho do app Windows (<c>MainForm.NavegadorAssistir.cs</c>). O celular oferta
/// (<c>web_oferta</c>), a <see cref="PonteEntrada"/> recebe por WebRTC e entrega o TS a quem toca; aqui ficam as mensagens, os prazos e o fim. Não usa o túnel:
/// o caminho de app para app fica como estava. Tudo é chamado de uma thread só (a da tela): os eventos da ponte entram por <c>naFila</c>. Nunca imprime SDP,
/// candidato nem a mensagem de um erro da biblioteca (podem trazer IP).
/// </summary>
sealed class AssistidaDoNavegador : IDisposable
{
    public const string VersaoDoMembroWeb = "web";
    public const int VersaoDoProtocolo = 1;
    static readonly TimeSpan PrazoSemResposta = TimeSpan.FromSeconds(15), PrazoSemLigar = TimeSpan.FromSeconds(20), PrazoSemImagem = TimeSpan.FromSeconds(20),
        FolgaDaLiveSumida = TimeSpan.FromSeconds(5);
    /// <summary>
    /// Com o vídeo ligado e a conta presente sem live nenhuma, pode ser só a conexão web da sala piscando enquanto o app da mesma conta está aberto.
    /// O navegador espera o mesmo tempo pelo espectador que some.
    /// </summary>
    static readonly TimeSpan FolgaDaSalaWebPiscando = TimeSpan.FromSeconds(20);
    const int MaiorMotivo = 200, MaiorFilaDeCandidatos = 100;
    /// <summary>
    /// Ao encerrar, a página manda o <c>web_parar</c> e fecha a conexão logo em seguida: o fechamento (direto, por UDP) costuma chegar antes da mensagem (pela
    /// sala). Sem esta folga a pessoa lia "a conexão caiu" quando quem transmitia só encerrou.
    /// </summary>
    static readonly TimeSpan EsperaDoPararDepoisDaQueda = TimeSpan.FromSeconds(2);

    readonly PonteEntrada _ponte;
    readonly Action<string?, JsonObject> _enviar;
    readonly Action<Action> _naFila;
    readonly Func<DateTime> _agora;
    readonly DateTime _criada;
    readonly List<CandidatoDoPar> _meusNaFila = new();
    readonly Proto.Transmissao.ContagemDeCandidatos _candidatos = new();
    bool _contou;
    readonly List<(string? Cx, CandidatoDoPar C)> _deleNaFila = new();
    DateTime? _ofertaEm, _respostaEm, _ligadaEm, _semLiveDesde, _caiuEm;
    string? _cx;
    bool _imagemChegou, _fechada;

    public string Sid { get; }
    public string Conta { get; }
    public string Nick { get; }
    public string StreamId { get; }
    public bool Ligada => _ligadaEm != null;
    public bool Fechada => _fechada;
    /// <summary>O primeiro quadro-chave saiu para quem toca: daqui em diante, imagem parada não derruba.</summary>
    public bool ImagemChegou => _imagemChegou;
    public EstatisticasDaEntrada Estatisticas => _ponte.Estatisticas;

    /// <summary>O WebRTC conectou com o navegador.</summary>
    public event Action? Ligou;
    /// <summary>A sessão acabou por fora (não pelo <see cref="Fechar"/>): a frase para a pessoa e se quem transmite foi quem encerrou.</summary>
    public event Action<string, bool>? Acabou;
    /// <summary>
    /// O <see cref="Acabou"/> veio de uma ligação que caiu (ou que quem transmite fechou sem acabar a live). Não é o fim da live, mas quem acompanha a pessoa
    /// tem de voltar quando ela abrir <b>outra</b>: o player guarda o fim do mesmo jeito.
    /// </summary>
    public bool Caiu { get; private set; }

    /// <param name="enviar">Manda à conta que transmite; o primeiro argumento é a conexão (<c>cx</c>), nulo antes da resposta dela.</param>
    public AssistidaDoNavegador(string sid, string conta, string nick, string streamId, PonteEntrada ponte, Action<string?, JsonObject> enviar, Action<Action> naFila,
        Func<DateTime>? agora = null)
    {
        (Sid, Conta, Nick, StreamId, _ponte, _enviar, _naFila) = (sid, conta, nick, streamId, ponte, enviar, naFila);
        _agora = agora ?? (() => DateTime.UtcNow);
        _criada = _agora();
        ponte.CandidatoLocal += c => _naFila(() =>
        {
            if (_fechada) return;
            _candidatos.Somar(c.Candidato);
            if (_ofertaEm == null) _meusNaFila.Add(c);
            else EnviarCandidato(c);
        });
        ponte.Ligou += () => _naFila(() =>
        {
            if (_fechada || _ligadaEm != null) return;
            _ligadaEm = _agora();
            Log.Info($"Navegador de {Nick} conectado em {(int)(_ligadaEm.Value - _criada).TotalMilliseconds} ms (você assiste).");
            Ligou?.Invoke();
        });
        ponte.Pronta += () => _naFila(() => _imagemChegou = true);
        ponte.Encerrou += frase => _naFila(() =>
        {
            if (frase != null) Encerrar(frase, avisar: true);   // falha daqui: não há o que esperar
            else _caiuEm ??= _agora();
        });
    }

    /// <summary>Por que não dá para assistir a esta live pelo navegador, ou nulo.</summary>
    public static string? Recusa(string nick, int proto) =>
        proto > VersaoDoProtocolo ? $"Atualize o Streemu para assistir a {nick}: a live dele é de uma versão mais nova." : null;

    /// <summary>Cria a oferta (leva um instante: o certificado da conexão) e manda o <c>web_oferta</c>. Falha vira <see cref="Acabou"/>.</summary>
    public async Task OfertarAsync()
    {
        try
        {
            string oferta = await Task.Run(_ponte.Ofertar).ConfigureAwait(false);
            _naFila(() =>
            {
                if (_fechada) return;
                _ofertaEm = _agora();
                _candidatos.SomarDoSdp(oferta);
                Enviar(new JsonObject { ["tipo"] = "web_oferta", ["versao"] = VersaoDoProtocolo, ["sala"] = StreamId, ["sdp"] = oferta });
                foreach (var c in _meusNaFila) EnviarCandidato(c);
                _meusNaFila.Clear();
            });
        }
        catch (Exception e)
        {
            Log.Info($"Não deu para preparar a conexão com o navegador de {Nick} ({e.GetType().Name}).");
            _naFila(() => Encerrar($"Não deu para preparar a conexão com {Nick}. Toque em Tentar de novo.", avisar: false));
        }
    }

    void EnviarCandidato(CandidatoDoPar c) =>
        Enviar(new JsonObject { ["tipo"] = "web_candidato", ["candidato"] = c.Candidato, ["sdpMid"] = c.SdpMid, ["linha"] = c.Linha });

    /// <summary>Antes da resposta vai sem <c>cx</c> (o relay entrega à conexão que está ao vivo); depois, à conexão que respondeu.</summary>
    void Enviar(JsonObject corpo, bool semCx = false)
    {
        corpo["sessao"] = Sid;
        _enviar(semCx ? null : _cx, corpo);
    }

    /// <summary>Uma mensagem <c>web_*</c> da sala. Falso: não é desta sessão.</summary>
    public bool Receber(string de, JsonObject msg)
    {
        if (_fechada || JsonSeguro.Texto(msg["sessao"]) != Sid || JsonSeguro.Texto(msg["tipo"]) is not { } tipo) return false;
        string? cx = JsonSeguro.Texto(msg[GroupRoom.ChaveDoCx]);
        var destino = DespachoDoNavegador.Decidir(tipo, de, cx, new SessaoAssistida(Conta, _respostaEm != null, _cx, _ligadaEm != null));
        if (destino == DestinoWeb.NaoEMinha) return false;
        if (destino == DestinoWeb.Ignorar) return true;
        int linha = msg["linha"] is JsonValue l && l.TryGetValue(out int n) ? n : 0;
        var candidato = JsonSeguro.Texto(msg["candidato"]) is { Length: > 0 } c ? new CandidatoDoPar(c, JsonSeguro.Texto(msg["sdpMid"]), linha) : null;
        if (destino == DestinoWeb.Guardar) { if (candidato != null && _deleNaFila.Count < MaiorFilaDeCandidatos) _deleNaFila.Add((cx, candidato)); return true; }
        switch (tipo)
        {
            case "web_resposta":
                if (JsonSeguro.Texto(msg["sdp"]) is not { } sdp) return true;
                _respostaEm = _agora();
                _cx = cx;
                try { _ponte.Responder(sdp); }
                catch (Exception e)
                {
                    Log.Info($"A resposta do navegador de {Nick} não serviu ({e.GetType().Name}).");
                    Encerrar($"O navegador de {Nick} não combinou o vídeo com o celular. Peça para ele atualizar o navegador ou usar o Chrome.", avisar: true);
                    return true;
                }
                foreach (var (dele, guardado) in _deleNaFila) if (dele == cx) Adicionar(guardado);
                _deleNaFila.Clear();
                break;
            case "web_candidato":
                if (candidato != null) Adicionar(candidato);
                break;
            case "web_recusado":
                string motivo = JsonSeguro.Texto(msg["motivo"]) is { Length: > 0 } texto ? texto[..Math.Min(texto.Length, MaiorMotivo)] : $"{Nick} não pode mostrar a live agora. Tente de novo em instantes.";
                Encerrar(motivo, avisar: false);
                break;
            case "web_parar":
                // só "live_acabou": true é o fim da live; sem ele acabou esta ligação (prazo, falha do par) e a pessoa pode tentar de novo (PROTOCOLO-SALA)
                if (msg["live_acabou"] is JsonValue f && f.TryGetValue(out bool deVez) && deVez) Encerrar($"{Nick} parou de transmitir.", avisar: false, liveAcabou: true);
                else Encerrar($"A conexão com {Nick} foi encerrada. Toque em Tentar de novo.", avisar: false, caiu: true);
                break;
        }
        return true;
    }

    void Contar()
    {
        if (_contou) return;
        _contou = true;
        Log.Info($"Navegador (você assiste): candidatos deste celular: {_candidatos}.");
    }

    void Adicionar(CandidatoDoPar c)
    {
        try { _ponte.AdicionarCandidato(c); }
        catch (Exception e) { Log.Info($"Um candidato do navegador foi recusado ({e.GetType().Name})."); }
    }

    /// <summary>A sala não entregou uma <c>web_*</c> desta sessão: com o vídeo ligado não fecha nada.</summary>
    public void NaoEntregue()
    {
        if (_ligadaEm == null) Encerrar($"{Nick} saiu da página. Quando a live voltar, toque em Tentar de novo.", avisar: false);
    }

    /// <summary>De segundo em segundo: os prazos, quem saiu da sala e a live que acabou sem aviso.</summary>
    /// <param name="salaConectada">A minha sala está de pé: sem ela não dá para saber quem saiu.</param>
    /// <param name="presente">A conta está na sala.</param>
    /// <param name="liveNoAr">O id da live que a sala mostra para a conta, ou nulo.</param>
    public void Conferir(bool salaConectada, bool presente, string? liveNoAr)
    {
        if (_fechada) return;
        var agora = _agora();
        if (agora - _criada >= Proto.Transmissao.ContagemDeCandidatos.Espera) Contar();
        string? fim = null;
        bool acabou = false, queda = false;
        if (_caiuEm is { } caiu)
        {
            // nada mais a ver além do fim: o web_parar que ainda vem a caminho diz o motivo melhor do que "caiu"
            if (agora - caiu < EsperaDoPararDepoisDaQueda) return;
            // sem o web_parar, só outra live no lugar prova o fim; live nenhuma pode ser a sala da página piscando junto com a queda
            if (salaConectada && presente && liveNoAr != null && liveNoAr != StreamId) (fim, acabou) = ($"{Nick} parou de transmitir.", true);
            else (fim, queda) = ($"A conexão com {Nick} caiu. Toque em Tentar de novo.", true);
        }
        else if (_ligadaEm == null && _respostaEm == null && _ofertaEm is { } ofertada && agora - ofertada > PrazoSemResposta)
            fim = $"{Nick} não respondeu. Peça para ele conferir se a página continua aberta transmitindo e toque em Tentar de novo.";
        else if (_ligadaEm == null && _respostaEm is { } respondida && agora - respondida > PrazoSemLigar)
            fim = $"Não consegui conectar com o navegador de {Nick}. A rede de um dos dois pode estar bloqueando: tente de novo ou peça para ele transmitir pelo app.";
        // só antes da primeira imagem: depois dela, imagem parada com a conexão de pé (janela minimizada) não derruba
        else if (_ligadaEm is { } ligada && !_imagemChegou && agora - ligada > PrazoSemImagem)
            fim = _ponte.Ligada && _ponte.Estatisticas.Recebidos == 0
                ? $"Sem imagem de {Nick}: a janela mostrada pode estar minimizada. Peça para restaurar a janela e toque em Tentar de novo."
                : $"Conectei com {Nick}, mas a imagem não chegou. Peça para ele parar e começar a live de novo.";
        else if (salaConectada)
        {
            // o vídeo ligado segue quando a pessoa some da sala (a conexão com a sala cai e volta); a live que acabou ou mudou, não
            if (_ligadaEm == null && !presente && agora - _criada > FolgaDaLiveSumida) fim = $"{Nick} saiu da página. Quando a live voltar, toque em Tentar de novo.";
            else if (presente && liveNoAr != StreamId)
            {
                // live trocada por outra é certeza; live nenhuma com o vídeo ligado pode ser a sala piscando
                var folga = _ligadaEm != null && liveNoAr == null ? FolgaDaSalaWebPiscando : FolgaDaLiveSumida;
                if (agora - (_semLiveDesde ??= agora) > folga) (fim, acabou) = ($"{Nick} parou de transmitir.", true);
            }
            else _semLiveDesde = null;
        }
        if (fim != null) Encerrar(fim, avisar: true, liveAcabou: acabou, caiu: queda);
    }

    void Encerrar(string? frase, bool avisar, bool liveAcabou = false, bool caiu = false)
    {
        if (_fechada) return;
        _fechada = true;
        Caiu = caiu;
        Contar();
        if (avisar && _ofertaEm != null)
        {
            Enviar(new JsonObject { ["tipo"] = "web_parar" });
            // a sala do navegador pode ter caído e voltado com outro cx: com o vídeo ligado, vai também sem ele
            if (_ligadaEm != null && _cx != null) Enviar(new JsonObject { ["tipo"] = "web_parar" }, semCx: true);
        }
        _ponte.Dispose();
        Log.Info($"Live do navegador de {Nick} encerrada.");
        if (frase != null) Acabou?.Invoke(frase, liveAcabou);
    }

    /// <summary>A pessoa fechou (ou vai pedir de novo): avisa quem transmite e não chama <see cref="Acabou"/>.</summary>
    public void Fechar(bool avisar = true) => Encerrar(null, avisar);

    public void Dispose() => Fechar();
}
