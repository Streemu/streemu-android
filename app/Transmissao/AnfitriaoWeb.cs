using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Streemu.Media;
using Streemu.Net;
using Streemu.Util;

namespace Streemu.Proto.Transmissao;

/// <summary>O que o atendimento ao navegador precisa da live e da sala. O <see cref="Anfitriao"/> implementa; os testes dão um de mentira.</summary>
interface ILiveParaNavegador
{
    string Nick { get; }
    bool NoAr { get; }
    string StreamId { get; }
    /// <summary>Espectadores do app, contando os pedidos ainda sendo preparados: o teto é um só para app e navegador.</summary>
    int EspectadoresDoApp { get; }
    string? Conta { get; }
    /// <summary>A conta está na sala daquele grupo? Nulo = a minha sala está caída e não dá para saber.</summary>
    bool? Presente(string conta, string? grupo);
    void Enviar(string conta, string? cx, string? grupo, JsonObject msg);
    Task<ServidorIce?> BuscarTurnAsync();
    IParDoNavegador NovoPar(IReadOnlyList<ServidorIce> servidores);
    /// <summary>Liga a imagem da live ao par, com fila e thread próprias (para o envio de um não travar a captura nem os outros). Descartar só solta a fila, nunca o par.</summary>
    IDisposable Pendurar(IParDoNavegador par, Action aoQuebrar);
    void Mudou();
}

/// <summary>
/// As lives que este celular fez neste processo (o <c>minhas</c> de <c>web/src/transmitir-web.ts</c>). Um <c>web_oferta</c> vai sem <c>cx</c>: sem nenhuma conexão
/// da conta ao vivo (live privada no PC, por exemplo) o relay entrega a todas, e a página trata <c>web_recusado</c> como fim. Responder a uma live que não é daqui
/// derrubaria a tentativa que outro aparelho atende; o celular fica calado.
/// </summary>
sealed class LivesDoCelular
{
    public static readonly LivesDoCelular DoProcesso = new();
    readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    public void Anotar(string id) { lock (_ids) _ids.Add(id); }
    /// <summary>Só pedido de uma live daqui tem resposta. Com código de convite é live privada, que o celular não faz.</summary>
    public bool EhDaqui(JsonObject msg)
    {
        if (msg["codigo_convite"] != null || JsonSeguro.Texto(msg["sala"]) is not { } sala) return false;
        lock (_ids) return _ids.Contains(sala);
    }
}

/// <summary>
/// Quantos candidatos de cada tipo este celular juntou numa sessão, para o log: sem "STUN" no número, o nome do servidor não resolveu ou o UDP não saiu, e só
/// a mesma rede conecta. Nunca guarda o candidato (tem IP).
/// </summary>
sealed class ContagemDeCandidatos
{
    // um por endereço, porta e tipo: o mesmo candidato pode ir no SDP e também avisado um a um
    readonly HashSet<(string, string, string)> _vistos = new();
    public void Somar(string candidato)
    {
        var p = candidato.Split(' ');
        if (p.Length < 8 || p[6] != "typ") return;
        lock (_vistos) _vistos.Add((p[4], p[5], p[7].Trim()));
    }
    /// <summary>Os candidatos que já vão no SDP (a biblioteca põe ali os que juntou antes de ele ficar pronto).</summary>
    public void SomarDoSdp(string sdp)
    {
        foreach (var linha in sdp.Split('\n'))
            if (linha.StartsWith("a=candidate:", StringComparison.Ordinal)) Somar(linha[2..].TrimEnd('\r'));
    }
    public override string ToString()
    {
        lock (_vistos) return $"local {_vistos.Count(v => v.Item3 == "host")}, STUN {_vistos.Count(v => v.Item3 == "srflx")}, TURN {_vistos.Count(v => v.Item3 == "relay")}";
    }
    /// <summary>Quanto esperar pelas respostas do STUN e do TURN antes de anotar a contagem.</summary>
    public static readonly TimeSpan Espera = TimeSpan.FromSeconds(5);
}

/// <summary>O TURN da conta, guardado entre as transmissões (o <c>/turn</c> dura 12 h no relay) e jogado fora quando a conta muda. Usuário e senha nunca vão para o log.</summary>
sealed class TurnDoNavegador
{
    static readonly TimeSpan Validade = TimeSpan.FromHours(6);
    readonly object _gate = new();
    string? _conta;
    ServidorIce? _turn;
    DateTime _em;
    bool _buscando;
    Task _pedido = Task.CompletedTask;

    /// <summary>Para quem vai ofertar (assistir): o guardado ou, pedindo agora, o que chegar dentro de <paramref name="espera"/>. Nulo segue só com STUN.</summary>
    public async Task<ServidorIce?> EsperarAsync(string? conta, Func<Task<ServidorIce?>> buscar, TimeSpan espera)
    {
        if (Pegar(conta, buscar) is { } ja) return ja;
        Task pedido;
        lock (_gate) pedido = _pedido;
        await Task.WhenAny(pedido, Task.Delay(espera)).ConfigureAwait(false);
        lock (_gate) return conta != null && conta == _conta ? _turn : null;
    }

    /// <summary>O TURN já guardado desta conta, ou nulo; sem ele, um pedido começa em segundo plano para o próximo espectador (a negociação não pode esperar a rede).</summary>
    public ServidorIce? Pegar(string? conta, Func<Task<ServidorIce?>> buscar)
    {
        lock (_gate)
        {
            if (conta != _conta) { _conta = conta; _turn = null; _buscando = false; }
            if (conta == null) return null;
            if (_turn != null && DateTime.UtcNow - _em < Validade) return _turn;
            if (!_buscando) { _buscando = true; _pedido = BuscarAsync(conta, buscar); }
            return null;
        }
    }

    public void Esquecer() { lock (_gate) { _conta = null; _turn = null; _buscando = false; } }

    async Task BuscarAsync(string conta, Func<Task<ServidorIce?>> buscar)
    {
        ServidorIce? turn = null;
        try { turn = await Task.Run(buscar).ConfigureAwait(false); }
        catch (Exception e) { Log.Info($"O TURN do navegador não veio ({e.GetType().Name}); fica só o STUN até o próximo pedido."); }
        lock (_gate)
        {
            if (_conta != conta) return; // trocou de conta durante o pedido: esta credencial é da outra
            _buscando = false;
            if (turn != null) { _turn = turn; _em = DateTime.UtcNow; }
        }
    }
}

/// <summary>
/// Quem transmite do celular atende quem assiste pelo navegador (spec 045): o espelho das regras do app Windows (<c>MainForm.Navegador.cs</c>). O pedido chega como
/// <c>web_oferta</c> e passa pelas recusas do <c>quero_assistir</c>; a imagem sai pela <see cref="PonteSaida"/>. Nunca imprime SDP, candidato nem a mensagem de um erro
/// da biblioteca (podem trazer IP): só o tipo.
///
/// Threads: a sala chama os métodos de mensagem (de fundo, em ordem); os eventos do par são repassados numa fila própria, para um candidato nunca sair antes da
/// resposta. Tudo que mexe nas sessões passa pelo <c>_gate</c>.
/// </summary>
sealed class AnfitriaoWeb
{
    public const int VersaoDoProtocolo = 1;
    public const string AbertaEmOutroNavegador = "Você abriu esta live em outro navegador.";
    public static readonly TimeSpan PrazoParaLigar = TimeSpan.FromSeconds(30);
    /// <summary>Quanto a conta pode sumir da sala antes de o vídeo já ligado ser fechado: a sala do navegador cai e volta (troca de rede, relay reiniciando).</summary>
    public static readonly TimeSpan FolgaSemSala = TimeSpan.FromSeconds(20);
    static readonly Regex SessaoValida = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    public static readonly ServidorIce[] Stun = [new("stun:stun.l.google.com:19302"), new("stun:stun.cloudflare.com:3478")];

    readonly ILiveParaNavegador _live;
    readonly LivesDoCelular _minhas;
    readonly TurnDoNavegador _turn;
    readonly int _maximo;
    readonly Func<DateTime> _agora;
    readonly TimeSpan _folgaDaRecusa;
    readonly object _gate = new();
    readonly Dictionary<string, SessaoWeb> _web = new();
    readonly object _fila = new();
    Task _depois = Task.CompletedTask;
    volatile int _quantos, _ligados;
    bool _fechado;

    sealed class SessaoWeb(string sid, string conta, string cx, string? grupo, IParDoNavegador par, DateTime aberta)
    {
        public readonly string Sid = sid, Conta = conta, Cx = cx;
        public readonly string? Grupo = grupo;
        public readonly IParDoNavegador Par = par;
        public readonly DateTime Aberta = aberta;
        public bool JaLigou, Contou;
        public readonly ContagemDeCandidatos Candidatos = new();
        public DateTime? AusenteDesde;
        public IDisposable? Envio;
    }

    public AnfitriaoWeb(ILiveParaNavegador live, TurnDoNavegador turn, int maximo, LivesDoCelular minhas, Func<DateTime>? agora = null, TimeSpan? folgaDaRecusa = null)
    {
        _live = live; _turn = turn; _maximo = maximo; _minhas = minhas;
        _agora = agora ?? (() => DateTime.UtcNow);
        // o par da sessão substituída só fecha depois: fechando já, a queda chegaria ao navegador antes da recusa e ele reconectaria, derrubando o novo
        _folgaDaRecusa = folgaDaRecusa ?? TimeSpan.FromSeconds(2);
    }

    /// <summary>Sessões abertas (ligando ou ligadas): ocupam vaga do teto.</summary>
    public int Quantos => _quantos;
    /// <summary>As que já têm vídeo: é o que a sala anuncia como assistindo.</summary>
    public int Ligados => _ligados;
    public List<string> ContasLigadas() { lock (_gate) return _web.Values.Where(s => s.JaLigou).Select(s => s.Conta).Distinct().ToList(); }

    /// <summary>Termina quando os eventos do par já repassados terminaram (para os testes).</summary>
    public Task Ocioso { get { lock (_fila) return _depois; } }

    void Depois(Action acao)
    {
        lock (_fila)
            _depois = _depois.ContinueWith(_ =>
            {
                try { lock (_gate) acao(); }
                catch (Exception e) { Log.Info($"Navegador: falha ao tratar um evento ({e.GetType().Name})."); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    static string? Texto(JsonObject msg, string chave) => JsonSeguro.Texto(msg[chave]);

    /// <summary>Começa a buscar o TURN, para o primeiro espectador já achá-lo.</summary>
    public void PrepararTurn() => _turn.Pegar(_live.Conta, _live.BuscarTurnAsync);

    public void Receber(string de, string apelido, JsonObject msg)
    {
        switch (Texto(msg, "tipo"))
        {
            case "web_oferta": Oferta(de, apelido, msg); break;
            case "web_candidato": Candidato(de, msg); break;
            case "web_parar": Parar(de, msg); break;
        }
    }

    public void Oferta(string de, string apelido, JsonObject msg)
    {
        string? sid = Texto(msg, "sessao"), cx = Texto(msg, GroupRoom.ChaveDoCx), sdp = Texto(msg, "sdp"), grupo = Texto(msg, SalaUnida.ChaveDoGrupo);
        if (sid == null || !SessaoValida.IsMatch(sid) || cx == null || sdp == null)
        {
            Log.Info($"{apelido} mandou um pedido do navegador incompleto; ignorei.");
            return;
        }
        if (!_minhas.EhDaqui(msg))
        {
            Log.Info($"{apelido} pediu pelo navegador uma live que não é deste celular; fico calado.");
            return;
        }
        lock (_gate)
        {
            if (Recusa(de, msg) is { } motivo) { Recusar(de, sid, cx, grupo, motivo); return; }
            Abrir(de, apelido, sid, cx, grupo, sdp);
        }
    }

    /// <summary>O motivo de recusar (o texto vai para a página), ou nulo se pode assistir. Mesma ordem do app Windows; o celular não faz live privada.</summary>
    string? Recusa(string de, JsonObject msg)
    {
        string nick = _live.Nick;
        if (!(msg["versao"] is JsonValue v && v.TryGetValue(out int versao) && versao == VersaoDoProtocolo)) return "Este Streemu não fala com a versão do seu navegador. Atualize o app.";
        if (_fechado || !_live.NoAr) return $"{nick} já parou de transmitir.";
        if (Texto(msg, "sala") != _live.StreamId) return $"Essa transmissão do {nick} acabou, mas tem outra no ar: clique em Assistir de novo.";
        int deOutros = _web.Values.Count(x => x.Conta != de); // a sessão que vai ser substituída não conta
        if (_live.EspectadoresDoApp + deOutros >= _maximo) return $"{nick} já tem o máximo de {_maximo} pessoas assistindo. Tente quando alguém sair.";
        return null;
    }

    void Abrir(string de, string apelido, string sid, string cx, string? grupo, string sdp)
    {
        // uma sessão do navegador por conta; a nova vale. Mesma conexão: é a própria página reconectando. Outra: a velha é avisada com recusa, que não faz a página insistir
        if (_web.TryGetValue(sid, out var doOutro) && doOutro.Conta != de) { Log.Info($"{apelido} mandou um pedido do navegador com a sessão de outra pessoa; ignorei."); return; }
        foreach (var velha in _web.Values.Where(x => x.Conta == de).ToList())
        {
            bool outroNavegador = velha.Cx != cx;
            if (outroNavegador) Avisar(velha, "web_recusado", AbertaEmOutroNavegador);
            Encerrar(velha.Sid, avisar: false, fecharDepois: outroNavegador ? _folgaDaRecusa : null);
        }
        IParDoNavegador? par = null;
        try
        {
            var turn = _turn.Pegar(_live.Conta, _live.BuscarTurnAsync);
            par = _live.NovoPar(turn == null ? Stun : [.. Stun, turn]);
            var s = new SessaoWeb(sid, de, cx, grupo, par, _agora());
            LigarEventos(s);
            string resposta = par.Responder(sdp);
            s.Candidatos.SomarDoSdp(resposta);
            _web[sid] = s;
            _quantos = _web.Count;
            Mandar(s, s.Cx, "web_resposta", new JsonObject { ["versao"] = VersaoDoProtocolo, ["sdp"] = resposta });
            Log.Info($"{apelido} pediu para assistir pelo navegador; negociando (agora são {_web.Count} pelo navegador).");
        }
        catch (Exception e)
        {
            par?.Dispose();
            // só o tipo do erro: a mensagem da biblioteca pode trazer trecho do SDP (IP) e não vai para log nem para a página
            Log.Info($"{apelido} pediu para assistir pelo navegador, mas não deu para preparar a conexão ({e.GetType().Name}).");
            Recusar(de, sid, cx, grupo, $"{_live.Nick} não conseguiu preparar a conexão com o navegador. Tente de novo; se continuar, use o app.");
        }
    }

    void LigarEventos(SessaoWeb s)
    {
        s.Par.CandidatoLocal += c => Depois(() =>
        {
            s.Candidatos.Somar(c.Candidato);
            if (Atual(s)) Mandar(s, s.Cx, "web_candidato", new JsonObject { ["candidato"] = c.Candidato, ["sdpMid"] = c.SdpMid, ["linha"] = c.Linha });
        });
        s.Par.Ligou += () => Depois(() => Anexar(s));
        s.Par.Encerrou += () => Depois(() => { if (Atual(s)) Encerrar(s.Sid, avisar: true); });
    }

    bool Atual(SessaoWeb s) => _web.TryGetValue(s.Sid, out var atual) && atual == s;

    void Contar(SessaoWeb s)
    {
        if (s.Contou) return;
        s.Contou = true;
        Log.Info($"Navegador (você transmite): candidatos deste celular: {s.Candidatos}.");
    }

    /// <summary>A conexão fechou o DTLS: pendura a imagem (entra no próximo quadro-chave).</summary>
    void Anexar(SessaoWeb s)
    {
        if (!Atual(s) || s.JaLigou) return;
        if (!_live.NoAr) { Encerrar(s.Sid, avisar: true); return; }
        s.JaLigou = true;
        try { s.Envio = _live.Pendurar(s.Par, () => Depois(() => { if (Atual(s)) Encerrar(s.Sid, avisar: true); })); }
        catch (Exception e) { Log.Info($"Não deu para ligar a imagem ao navegador ({e.GetType().Name})."); Encerrar(s.Sid, avisar: true); return; }
        _ligados = _web.Values.Count(x => x.JaLigou);
        Log.Info($"Espectador do navegador conectado ({_web.Count} pelo navegador).");
        _live.Mudou();
    }

    public void Candidato(string de, JsonObject msg)
    {
        lock (_gate)
        {
            if (SessaoDe(de, msg) is not { } s || Texto(msg, "candidato") is not { Length: > 0 } candidato) return;
            int linha = msg["linha"] is JsonValue l && l.TryGetValue(out int n) ? n : 0;
            try { s.Par.AdicionarCandidato(new CandidatoDoPar(candidato, Texto(msg, "sdpMid"), linha)); }
            catch (Exception e) { Log.Info($"Um candidato do navegador foi recusado ({e.GetType().Name})."); }
        }
    }

    public void Parar(string de, JsonObject msg)
    {
        lock (_gate)
        {
            // com o vídeo ligado, a sala do navegador pode ter reconectado (cx novo): o pedido de parar da mesma conta e sessão vale
            if (Texto(msg, "sessao") is { } sid && _web.TryGetValue(sid, out var s) && s.Conta == de && (s.JaLigou || SessaoDe(de, msg) != null))
                Encerrar(sid, avisar: false);
        }
    }

    /// <summary>A sessão a que a mensagem se refere, só se veio do dono dela (a sala carimba quem mandou, mas o <c>sessao</c> é do remetente).</summary>
    SessaoWeb? SessaoDe(string de, JsonObject msg)
    {
        if (Texto(msg, "sessao") is not { } sid || !_web.TryGetValue(sid, out var s) || s.Conta != de) return null;
        string? cx = Texto(msg, GroupRoom.ChaveDoCx);
        return cx == null || cx == s.Cx ? s : null;
    }

    public bool TemSessao(string sid) { lock (_gate) return _web.ContainsKey(sid); }

    void Mandar(SessaoWeb s, string? cx, string tipo, JsonObject corpo)
    {
        corpo["tipo"] = tipo;
        corpo["sessao"] = s.Sid;
        _live.Enviar(s.Conta, cx, s.Grupo, corpo);
    }

    /// <summary>
    /// Diz ao navegador que a sessão acabou. Com o vídeo no ar, a sala dele pode ter caído e voltado com outro <c>cx</c>, e o aviso ao antigo se perde: vai também sem
    /// <c>cx</c>, e só a dona da sessão reage. <paramref name="liveAcabou"/>: a live terminou de vez, e a página não tenta reconectar.
    /// </summary>
    void Avisar(SessaoWeb s, string tipo, string? motivo = null, bool liveAcabou = false)
    {
        JsonObject Corpo()
        {
            var o = new JsonObject();
            if (motivo != null) o["motivo"] = motivo;
            if (liveAcabou) o["live_acabou"] = true;
            return o;
        }
        Mandar(s, s.Cx, tipo, Corpo());
        if (s.JaLigou) Mandar(s, null, tipo, Corpo());
    }

    void Recusar(string de, string sid, string cx, string? grupo, string motivo) =>
        _live.Enviar(de, cx, grupo, new JsonObject { ["tipo"] = "web_recusado", ["sessao"] = sid, ["motivo"] = motivo });

    /// <summary>Fecha a sessão e solta a vaga: a imagem sai e o par fecha. <paramref name="avisar"/>: manda <c>web_parar</c> ao navegador.</summary>
    void Encerrar(string sid, bool avisar, TimeSpan? fecharDepois = null, bool liveAcabou = false, bool mudou = true)
    {
        if (!_web.Remove(sid, out var s)) return;
        Contar(s);
        _quantos = _web.Count;
        _ligados = _web.Values.Count(x => x.JaLigou);
        if (avisar) Avisar(s, "web_parar", liveAcabou: liveAcabou);
        try { s.Envio?.Dispose(); } catch (Exception e) { Log.Info($"A imagem do navegador não soltou direito ({e.GetType().Name})."); }
        if (fecharDepois is { } folga && folga > TimeSpan.Zero) _ = Task.Delay(folga).ContinueWith(_ => s.Par.Dispose());
        else s.Par.Dispose();
        Log.Info($"Espectador do navegador saiu ({_web.Count} pelo navegador).");
        if (mudou) _live.Mudou();
    }

    /// <summary>A live acabou de vez: avisa cada um com <c>live_acabou</c> e não aceita mais pedido.</summary>
    public void EncerrarTudo()
    {
        lock (_gate)
        {
            _fechado = true;
            if (_web.Count == 0) return;
            Log.Info($"Fechando os {_web.Count} espectadores do navegador: a live parou.");
            // sem o Mudou(): quem está parando a live é quem a tira da sala, depois de avisar também os do app
            foreach (var sid in _web.Keys.ToList()) Encerrar(sid, avisar: true, liveAcabou: true, mudou: false);
        }
    }

    /// <summary>A sala não entregou uma mensagem <c>web_*</c>: o navegador daquela sessão saiu, então a vaga volta. Com o vídeo no ar não fecha nada (<see cref="Conferir"/> vê quem saiu de vez).</summary>
    public void NaoEntregue(JsonObject? msg)
    {
        lock (_gate)
            if (msg != null && Texto(msg, "sessao") is { } sid && _web.TryGetValue(sid, out var s) && !s.JaLigou) Encerrar(sid, avisar: false);
    }

    /// <summary>De segundo em segundo: quem saiu da sala perde a vaga, e quem não ligou em 30 s desiste (o ICE falho às vezes não avisa).</summary>
    public void Conferir()
    {
        lock (_gate)
        {
            var agora = _agora();
            foreach (var s in _web.Values.ToList())
            {
                switch (_live.Presente(s.Conta, s.Grupo))
                {
                    case true: s.AusenteDesde = null; break;
                    // nulo = a minha sala caiu (troca de rede no celular): não dá para saber dele, então não conta como ausente
                    case false when !s.JaLigou || agora - (s.AusenteDesde ??= agora) > FolgaSemSala: Encerrar(s.Sid, avisar: false); continue;
                }
                if (agora - s.Aberta >= ContagemDeCandidatos.Espera) Contar(s);
                if (!s.JaLigou && agora - s.Aberta > PrazoParaLigar) Encerrar(s.Sid, avisar: true);
            }
        }
    }
}
