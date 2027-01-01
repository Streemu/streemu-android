using System.Text.Json.Nodes;
using Streemu.Media;
using Streemu.Net;
using Streemu.Proto.Transmissao;
using Logcat = Android.Util.Log;

namespace Streemu.Proto.Player;

// Assistir a quem transmite pelo navegador (spec 045, seção 13): o membro ao vivo com versao "web". No lugar do túnel e do SRT, o WebRTC da PonteEntrada, que
// entrega o MPEG-TS direto ao mesmo demux, decodificador e som. As regras (mensagens, prazos, fim) ficam em AssistidaDoNavegador. O caminho de app para app não passa por aqui.
sealed partial class PecaDoPlayer
{
    AssistidaDoNavegador? _web;
    Decodificador? _decDoWeb;   // o decodificador a que o demux de agora está ligado (um que desistiu é trocado)
    /// <summary>
    /// A sessão de navegador acabou e nada novo começou: os quadros que ainda estavam na fila do decodificador não voltam a peça para "tocando" por cima do
    /// aviso de fim (no túnel o SRT para junto; aqui o decodificador pode ter mais de um segundo de fila num aparelho lento).
    /// </summary>
    volatile bool _fimDoWeb;

    async Task AssistirNavegadorAsync(LiveInfo live, int proto, int tentativa)
    {
        if (AssistidaDoNavegador.Recusa(Apelido, proto) is { } recusa) { _pedindo = false; Esperando(recusa, "", erro: true); return; }
        string sid = IdAleatorio(12);
        AssistidaDoNavegador web;
        try
        {
            var servidores = await Anfitriao.ServidoresParaAssistirAsync();
            if (_fechando || tentativa != _tentativa) return;
            lock (_midia) if (_dec is { Desistiu: true } velho) { _dec = null; _ = Task.Run(() => { try { velho.Dispose(); } catch { } }); }
            var demux = new TsDemux();
            var ponte = await Task.Run(() => new PonteEntrada(new ParDeEntradaSipSorcery(servidores), () => new DestinoNoDemux(this, demux)));
            if (_fechando || tentativa != _tentativa) { ponte.Dispose(); return; }
            web = new AssistidaDoNavegador(sid, Conta, Apelido, live.StreamId, ponte, EnviarAoNavegador, a => Ui(a));
        }
        catch (Exception e)
        {
            // só o tipo do erro: a mensagem da biblioteca pode trazer endereço
            Streemu.Util.Log.Info($"[{Apelido}] Não deu para preparar a conexão com o navegador ({e.GetType().Name}).");
            Esperando("Não deu para preparar a conexão.", "Toque em Tentar de novo; se repetir, feche e abra o app.", erro: true);
            return;
        }
        finally { _pedindo = false; }
        _web = web;
        _fimDoWeb = false;
        _ligacaoTel = sid; _transmissaoTel = live.StreamId; _ligacaoDesde = Environment.TickCount64; _aceitoEm = 0; _videoOkTel = false; _tentativaMidia = 0;
        Telemetria.Evento("live", new JsonObject
        {
            ["papel"] = "assiste", ["transmissao"] = live.StreamId, ["ligacao"] = sid, ["outro_apelido"] = Streemu.Util.Pseudonimos.Para(Conta, Apelido), ["jogo"] = live.Game, ["qualidade"] = live.Quality,
            ["gatilho"] = tentativa == 1 ? "inicio" : "de_novo", ["peca"] = Indice, ["pecas"] = Quantas(), ["via"] = "navegador",
        });
        web.Ligou += () =>
        {
            if (_web != web) return;
            _aceitoEm = Environment.TickCount64;
            if (!_tocando && Fase == FaseDaPeca.Esperando) { Titulo = "Abrindo o vídeo..."; Mudou?.Invoke(); }
        };
        web.Acabou += (frase, liveAcabou) =>
        {
            if (_web != web) return;
            EncerrarLigacao(avisar: false);   // a sessão já avisou quem transmite, quando cabia
            if (liveAcabou || web.Caiu) MarcarLiveTerminada();   // numa queda a volta só vale para outra live; o Tentar de novo segue entrando nesta
            Esperando(frase, liveAcabou ? Acompanhar.ServicoDeAcompanhar.TextoDaVolta(Conta) : "", erro: true);
            // a live nova pode já estar na sala quando o celular percebe a queda: aí nenhuma mudança da sala vem depois para disparar a volta
            VoltaAcompanhada();
        };
        Esperando($"Esperando {Apelido} aceitar...");
        _ = web.OfertarAsync();
        // os prazos, de segundo em segundo, enquanto esta for a sessão da peça
        _ = Task.Run(async () =>
        {
            while (!_fechando && _web == web && !web.Fechada)
            {
                await Task.Delay(1000);
                Ui(() => ConferirNavegador(web));
            }
        });
    }

    void ConferirNavegador(AssistidaDoNavegador web)
    {
        if (_web != web || _fechando) return;
        var sala = Sessao.SalaDoGrupo(GrupoId);
        string? noAr = sala?.Find(Conta)?.Live?.StreamId;
        // a mesma live pode seguir noutro grupo em comum: passa a valer a sala dele
        if (noAr != web.StreamId && Sessao.LiveDe(Conta, GrupoId) is { } outra && outra.Live.StreamId == web.StreamId) { GrupoId = outra.GrupoId; return; }
        web.Conferir(sala is { Connected: true }, sala?.IsPresent(Conta) == true, noAr);
    }

    void EnviarAoNavegador(string? cx, JsonObject msg)
    {
        if (Sessao.SalaPara(GrupoId, Conta) is { } sala) _ = sala.SendToConexao(Conta, cx, msg);
    }

    /// <summary>Um bloco de TS vindo do navegador (na thread da ponte). Falso: sem onde mostrar agora; a ponte recomeça de um quadro-chave.</summary>
    bool EntregarDoNavegador(TsDemux demux, byte[] bloco)
    {
        if (_surface == null) return false;
        lock (_midia)
        {
            if (_fechando || _dec is { Desistiu: true }) return false;
            if (_dec == null) _dec = CriarDecodificador();
            if (_decDoWeb != _dec || demux.Quadro == null)
            {
                var d = _decDoWeb = _dec;
                d.RecomecarCompleto();
                demux.Quadro = d.Entregar;
                demux.VideoPerdido = d.PerdeuPacote;
                demux.Audio = (pes, pts) => ObterSom(demux.CanaisAudio)?.Entregar(pes, pts);
            }
        }
        try { demux.Alimentar(bloco); }
        catch (Exception e) { Streemu.Util.Log.Info("ERRO: mídia: " + e); }
        return true;
    }

    /// <summary>
    /// Há tela e o decodificador espera um quadro-chave. Com a janela de quem transmite minimizada o navegador não manda nenhum, nem a pedido: a ponte reentrega
    /// o último, senão um decodificador reaberto (codec caído, tela trocada que ele recusa) ficaria preto até ele voltar.
    /// </summary>
    bool SemImagemDoNavegador() => !_fechando && _surface is { IsValid: true } && _dec is { Desistiu: false, EsperandoChave: true };

    /// <summary>O que no Windows é o ffmpeg que serve o player por SRT: no celular o TS vai direto para o demux.</summary>
    sealed class DestinoNoDemux(PecaDoPlayer peca, TsDemux demux) : IRemux
    {
        public event Action? Abriu { add { } remove { } }
        public event Action? Morreu { add { } remove { } }
        public bool Escrever(byte[] bloco) => peca.EntregarDoNavegador(demux, bloco);
        public bool SemImagem => peca.SemImagemDoNavegador();
        public void Esvaziar() { }
        public void Dispose() { }
    }

    long _webBytes, _webMostrados, _webRecebidos, _webPerdidos, _webEntregues, _webFilaCheia;
    AssistidaDoNavegador? _webMedido;

    /// <summary>Os números de uma peça de navegador (o par do laço de <see cref="Painel"/>): o aviso de qualidade, o texto do botão de info e o logcat.</summary>
    void PainelDoNavegador(AssistidaDoNavegador web, double dt)
    {
        var s = web.Estatisticas;
        var d = _dec;
        if (_webMedido != web)
        {
            (_webMedido, _webBytes, _webRecebidos, _webPerdidos) = (web, s.Bytes, s.Recebidos, s.Perdidos);
            (_webMostrados, _webEntregues, _webFilaCheia) = (d?.Mostrados ?? 0, d?.Entregues ?? 0, d?.DescartadosFilaCheia ?? 0);
            _avaliador.Reiniciar();
        }
        long bytes = s.Bytes - _webBytes, recebidos = s.Recebidos - _webRecebidos, perdidos = s.Perdidos - _webPerdidos;
        long mostrados = d?.Mostrados ?? 0, entregues = d?.Entregues ?? 0, filaCheia = d?.DescartadosFilaCheia ?? 0;
        double mbps = bytes * 8 / dt / 1e6, fps = (mostrados - _webMostrados) / dt, entreguesPorS = (entregues - _webEntregues) / dt;
        bool filaCheiaAumentou = filaCheia > _webFilaCheia;
        (_webBytes, _webRecebidos, _webPerdidos, _webMostrados, _webEntregues, _webFilaCheia) = (s.Bytes, s.Recebidos, s.Perdidos, mostrados, entregues, filaCheia);
        // o navegador manda menos quadros com a tela parada: a referência é o que chegou, para isso não virar aviso de "quem transmite"
        AvaliarQualidade(new AmostraDeQualidade(web.Ligada, true, _tocando && d != null, bytes, recebidos, perdidos, 0, 0, 0, entreguesPorS, fps,
            (int)Math.Max(1, Math.Round(entreguesPorS)), 0, filaCheiaAumentou, _termico, dt));
        double perda = recebidos + perdidos > 0 ? 100.0 * perdidos / (recebidos + perdidos) : 0;
        string texto = $"navegador  {mbps:0.0} Mbit/s  perda {perda:0.00}%" +
                       (d == null ? "" : $"\n{VideoW}x{VideoH} {fps:0} quadros/s  {d.Nome}  decodificar {d.MsNoDecodificador:0.0} ms") +
                       (_som is { } som ? $"\nsom: fila {som.NaFilaMs:0} ms (mín. {som.MinimoNaFilaMs:0}), {som.Faltas} faltas, maior intervalo {som.MaiorIntervaloMs:0} ms" : "");
        if (_capacidade.Length > 0) texto += $"\ndecodificador para {_capacidade}";
        texto += "\nQualidade: " + TextoDaQualidade(_qualidadeMostrada);
        Logcat.Info("Streemu", $"[{Apelido}] " + texto.Replace('\n', ' ') + (d == null ? "" : $" | quadros {d.Entregues}/{d.Mostrados}, {d.DescartadosAteChave} antes da chave, {d.DescartadosFilaCheia} fila cheia") +
                              $" | RTP {s.Recebidos} recebidos, {s.Perdidos} perdidos, {s.Recuperados} recuperados, PLI {s.PedidosDeChave}" +
                              (_som is { } so ? $" | som {so.Pacotes} pacotes, {so.Tocados} tocados, {so.Erros} erros" : ""));
        if (++_amostra % 5 == 1) { _termico = Aparelho.Termico(_ctx) ?? ""; _bateria = Aparelho.Bateria(_ctx); }
        Ui(() => { Numeros = texto; NumerosMudaram?.Invoke(); });
    }

#if DEBUG && STREEMU_DEV
    /// <summary>Só no sandbox: o que prova que a imagem e o som chegaram (contadores do decodificador e do som) e por que caminho.</summary>
    internal void SandboxPerderImagem() => _dec?.SandboxPerderImagem();

    internal JsonObject SandboxMidia() => new()
    {
        ["navegador"] = _web != null, ["quadros_entregues"] = _dec?.Entregues ?? 0, ["quadros_mostrados"] = _dec?.Mostrados ?? 0,
        ["som_pacotes"] = _som?.Pacotes ?? 0, ["som_tocados"] = _som?.Tocados ?? 0, ["som_erros"] = _som?.Erros ?? 0, ["som_pico"] = _som?.Pico ?? 0,
    };
#endif
}
