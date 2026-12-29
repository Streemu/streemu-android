using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>
/// As reações de uma live que assisto (spec 041): se apresenta ao host quando o túnel conecta, sabe se ele aceita, manda e recebe. O espelho do <c>ApresentarReacoes</c>/<c>ReagirNaLive</c>
/// do app Windows (MainForm.Reacoes.cs), sem tela. Seguro entre threads; os eventos vêm da thread de rede. O texto de uma pessoa nunca vai a log.
/// </summary>
public sealed class ReacoesDoEspectador
{
    const int EsperaFinalMs = 3000;
    const int SilencioDaQuedaMs = 2500;
    readonly object _trava = new();
    Tunnel? _tunel;
    BaldeDeReacoes _balde = BaldeDeReacoes.DeQuemManda();
    bool _pode, _respondeu;
    int _vez;   // cada apresentação nova cala as repetições da anterior

    /// <summary>O host passou a aceitar, ou deixou de aceitar.</summary>
    public event Action? Mudou;
    /// <summary>(id de membro, nome, texto já limpo, o campo <c>emotes</c> se veio).</summary>
    public event Action<string, string, string, IReadOnlyDictionary<string, string>?>? Chegou;

    /// <summary>O host desta live aceita reações. Numa reconexão vale o que se sabia até ele responder: o botão não pisca.</summary>
    public bool Pode { get { lock (_trava) return _pode; } }

    /// <summary>A ligação nova desta live. Pode ser chamada antes de o túnel conectar. <paramref name="outraLive"/>: não é uma reconexão, nada do que se sabia vale.</summary>
    public void Ligar(Tunnel tunel, bool outraLive)
    {
        lock (_trava)
        {
            _tunel = tunel;
            _vez++;
            if (outraLive) (_pode, _balde) = (false, BaldeDeReacoes.DeQuemManda());
        }
        var porta = new PortaDeReacoes(souOHost: false);
        tunel.Control += msg => { if (porta.Deixar(msg, Environment.TickCount64) is { } tipo) AoChegar(tunel, tipo, msg); };
        tunel.StateChanged += (estado, _) => { if (estado == TunnelState.Connected) Apresentar(tunel); };
        if (tunel.State == TunnelState.Connected) Apresentar(tunel);
    }

    /// <summary>A ligação acabou e outra pode vir. O túnel descartado continua dizendo que está conectado: sem isto, o que a pessoa mandasse na reconexão apareceria como enviado e se perderia.</summary>
    public void Soltar() { lock (_trava) { _tunel = null; _vez++; } }

    public void Desligar() { lock (_trava) { _tunel = null; _vez++; _pode = false; } }

    void Apresentar(Tunnel tunel)
    {
        int vez;
        lock (_trava)
        {
            if (_tunel != tunel) return;
            _respondeu = false;
            vez = ++_vez;
        }
        tunel.SendControl(Reacoes.MontarOla());
        _ = Repetir(tunel, vez);
    }

    async Task Repetir(Tunnel tunel, int vez)
    {
        int antes = 0;
        foreach (int ms in Reacoes.EsperasDoOlaMs)
        {
            await Task.Delay(ms - antes).ConfigureAwait(false);
            antes = ms;
            if (!Esperando(vez)) return;
            tunel.SendControl(Reacoes.MontarOla());
        }
        await Task.Delay(EsperaFinalMs).ConfigureAwait(false);
        lock (_trava)
        {
            if (_vez != vez || _respondeu || !_pode) return;
            _pode = false;   // voltou sem reações (app antigo, interface antiga)
        }
        Mudou?.Invoke();
    }

    bool Esperando(int vez) { lock (_trava) return _vez == vez && !_respondeu; }

    void AoChegar(Tunnel tunel, string tipo, JsonObject msg)
    {
        if (tipo == Reacoes.Estado && Reacoes.LerEstado(msg) is { } pode)
        {
            lock (_trava)
            {
                if (_tunel != tunel) return;
                _respondeu = true;
                if (_pode == pode) return;
                _pode = pode;
            }
            Mudou?.Invoke();
        }
        else if (tipo == Reacoes.ReacaoDe && Reacoes.LerReacaoDe(msg) is { } r)
        {
            lock (_trava) if (_tunel != tunel) return;
            Chegou?.Invoke(r.De, r.Nome, r.Texto, Reacoes.LerEmotes(msg));
        }
    }

    /// <summary>Manda para o host. Devolve o texto que foi (já limpo, para mostrar na hora: o host não devolve o meu) com os ids dos emotes de grupo dele, ou a frase da recusa.</summary>
    /// <param name="emotes">Quem resolve os códigos nesta live; nulo = só os embutidos.</param>
    public (string? Texto, string? Recusa, IReadOnlyDictionary<string, string>? Ids) Enviar(string texto, IResolvedorDeEmotes? emotes = null)
    {
        Tunnel tunel;
        emotes ??= ConjuntoDeEmotes.Reserva;
        texto = Reacoes.Limpar(texto, emotes: emotes);
        lock (_trava)
        {
            if (!_pode) return (null, "Esta live não está aceitando reações agora.", null);
            if (_tunel is not { State: TunnelState.Connected } t) return (null, "Reconectando à live. Tente de novo em instantes.", null);
            if (texto.Length == 0) return (null, "Escreva algo antes de enviar.", null);
            // queda de rede: o túnel só se dá por perdido em 8 s, e o que sai antes disso some depois de o campo ser limpo (a mesma regra do Windows)
            if (t.SemOuvirHa(SilencioDaQuedaMs)) return (null, "A conexão caiu. Tente de novo.", null);
            if (!_balde.Tirar(Environment.TickCount64)) return (null, "Espere um instante para mandar outra.", null);
            tunel = t;
        }
        var ids = Reacoes.EmotesDoTexto(texto, emotes);   // só os de grupo; os globais valem pelo nome
        tunel.SendControl(Reacoes.MontarReacao(texto, ids));
        return (texto, null, ids);
    }
}
