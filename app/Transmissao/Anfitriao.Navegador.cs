using System.Text.Json.Nodes;
using Streemu.Media;
using Streemu.Net;
using Streemu.Util;

namespace Streemu.Proto.Transmissao;

/// <summary>
/// A ligação do <see cref="AnfitriaoWeb"/> (as regras) com a live do celular: a sala por onde veio o pedido, o TURN da conta, o par da SIPSorcery e a imagem,
/// que sai do mesmo mux dos espectadores do app. O caminho do app não passa por aqui.
/// </summary>
sealed partial class Anfitriao : ILiveParaNavegador
{
    /// <summary>O mesmo para quem transmite e para quem assiste a um navegador.</summary>
    static readonly TurnDoNavegador _turnWeb = new();
    /// <summary>A credencial é da conta: saiu ou trocou de conta, ela vai embora.</summary>
    public static void EsquecerTurnDoNavegador() => _turnWeb.Esquecer();

    AnfitriaoWeb _web = null!;   // criado no construtor
    volatile EnvioWeb[] _listaWeb = [];
    readonly LimiteDeChave _chaveDoNavegador = new();

    /// <summary>Uma mensagem <c>web_*</c> da sala (de fundo, em ordem).</summary>
    public void ReceberDoNavegador(string de, string apelido, JsonObject msg) => _web.Receber(de, apelido, msg);

    string ILiveParaNavegador.Nick => Sessao.Apelido;
    bool ILiveParaNavegador.NoAr => _rodando;
    string ILiveParaNavegador.StreamId => _streamId;
    int ILiveParaNavegador.EspectadoresDoApp { get { lock (_gate) return _espectadores.Count + _aceitando.Count; } }
    string? ILiveParaNavegador.Conta => Sessao.Conta.ContaId;

    /// <summary>A sala por onde o pedido chegou (a resposta volta por ela); sem ela, a da live.</summary>
    GroupRoom? SalaDoPedido(string? grupo) => Sessao.SalaDoGrupo(grupo) ?? _sala;

    bool? ILiveParaNavegador.Presente(string conta, string? grupo)
    {
        var sala = SalaDoPedido(grupo);
        return sala is { Connected: true } ? sala.IsPresent(conta) : null;
    }

    void ILiveParaNavegador.Enviar(string conta, string? cx, string? grupo, JsonObject msg)
    {
        if (SalaDoPedido(grupo) is { } sala) _ = sala.SendToConexao(conta, cx, msg);
    }

    Task<ServidorIce?> ILiveParaNavegador.BuscarTurnAsync() => BuscarTurnDoNavegadorAsync();

    /// <summary>STUN e, se vier a tempo, o TURN da conta: para ofertar a uma live de navegador (assistir não espera mais que isto pela rede).</summary>
    public static async Task<ServidorIce[]> ServidoresParaAssistirAsync()
    {
        var turn = await _turnWeb.EsperarAsync(Sessao.Conta.ContaId, BuscarTurnDoNavegadorAsync, TimeSpan.FromSeconds(3));
        return turn is { } t ? [.. AnfitriaoWeb.Stun, t] : AnfitriaoWeb.Stun;
    }

    /// <summary>O mesmo pedido <c>/turn</c> do túnel, já no formato de servidor ICE.</summary>
    static async Task<ServidorIce?> BuscarTurnDoNavegadorAsync()
    {
        if (RelayConfig.Load(null) is not { } cfg) return null;
        var c = await RelayConfig.FetchAsync(cfg);
        return new ServidorIce($"turn:{c.Server.Address}:{c.Server.Port}?transport=udp", c.Username, c.Password);
    }

    IParDoNavegador ILiveParaNavegador.NovoPar(IReadOnlyList<ServidorIce> servidores)
    {
        var par = new ParSipSorcery(servidores);
        // o MediaCodec faz um quadro-chave na hora (o ffmpeg do Windows não): quem perdeu quadro não espera os 2 s do próximo. O limite é um só para a live
        par.PediuQuadroChave += () => { if (_chaveDoNavegador.Pedir(Environment.TickCount64)) PedirChaveDoNavegador(); };
        return par;
    }

    IDisposable ILiveParaNavegador.Pendurar(IParDoNavegador par, Action aoQuebrar)
    {
        var envio = new EnvioWeb(par, FilaMaxima(_kbps), aoQuebrar, Soltar);
        lock (_gate) _listaWeb = [.. _listaWeb, envio];
        envio.Comecar();
        try { _captura.PedirChave(); } catch (Exception e) { Log.Info("PedirChave: " + e.GetType().Name); }
        return envio;
    }

    void PedirChaveDoNavegador()
    {
        try { _captura.PedirChave(); } catch (Exception e) { Log.Info("PedirChave: " + e.GetType().Name); }
    }

    void Soltar(EnvioWeb envio) { lock (_gate) _listaWeb = _listaWeb.Where(x => x != envio).ToArray(); }

    void ILiveParaNavegador.Mudou() => AtualizarLive();

    /// <summary>A linha ENVIO de cada espectador do navegador, como a dos do app.</summary>
    void NumerosDoNavegador(double dt)
    {
        int n = 0;
        foreach (var e in _listaWeb)
        {
            long bytes = Interlocked.Read(ref e.Bytes);
            double mbps = (bytes - e.BytesAntes) * 8 / Math.Max(dt, 0.001) / 1e6;
            e.BytesAntes = bytes;
            var c = e.Par.Contadores();
            Log.Info($"ENVIO navegador {++n} {mbps:0.0} Mbit/s, quadros {e.Ponte.QuadrosDeVideo}, pacotes de som {e.Ponte.PacotesDeAudio}, blocos descartados {e.Fila.Descartados}, " +
                     $"nacks {c.Nacks}, reenviados {c.Reenviados}, pedidos de quadro-chave {c.PedidosDeQuadroChave}");
        }
    }

    /// <summary>A fila e a thread de um espectador do navegador. Descartar solta só isto: o par é fechado por quem cuida da sessão.</summary>
    sealed class EnvioWeb(IParDoNavegador par, int limite, Action aoQuebrar, Action<EnvioWeb> aoSair) : IDisposable
    {
        public readonly IParDoNavegador Par = par;
        public readonly FilaAteChave Fila = new(limite);
        public readonly PonteSaida Ponte = new(par);
        public long Bytes, BytesAntes;

        public void Comecar() => new Thread(Laco) { IsBackground = true, Name = "envio-navegador" }.Start();

        void Laco()
        {
            while (!Fila.Fechada)
            {
                if (Fila.Proximo(250) is not { } bloco) continue;
                try
                {
                    Ponte.Write(bloco, 0, bloco.Length);
                    Interlocked.Add(ref Bytes, bloco.Length);
                }
                catch (Exception e)
                {
                    if (Fila.Fechada) return;
                    Log.Info($"Envio para o navegador parou ({e.GetType().Name}).");
                    aoQuebrar();
                    return;
                }
            }
        }

        public void Dispose() { Fila.Fechar(); aoSair(this); }
    }
}
