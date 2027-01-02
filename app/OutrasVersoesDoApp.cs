using Android.Content;
using Streemu.Net;
using Streemu.Proto.Filme;
using Streemu.Proto.Player;
using Streemu.Proto.Transmissao;

namespace Streemu.Proto;

/// <summary>Liga a regra do cartão "outras versões" (<see cref="OutrasVersoes"/>, spec 063) ao app: a conta, as preferências e o que quer dizer estar ocupado.</summary>
static class OutrasVersoesDoApp
{
    static OutrasVersoes? _regra;

    public static void Iniciar(Context app) => _regra ??= new OutrasVersoes(
        new Preferencias(app.GetSharedPreferences("streemu", FileCreationMode.Private)!),
        conta => Sessao.Conta.OutrasVersoesAsync(conta),
        (conta, acao) => Sessao.Conta.ResponderOutrasVersoesAsync(conta, acao),
        Sessao.Avisar,
        Agora);

#if DEBUG && STREEMU_DEV
    /// <summary>Atalho do sandbox: adianta o relógio do cartão, para provar a regra dos 30 min sem esperar.</summary>
    public static TimeSpan Adiantado;
    static DateTimeOffset Agora() => DateTimeOffset.UtcNow + Adiantado;
#else
    static DateTimeOffset Agora() => DateTimeOffset.UtcNow;
#endif

    /// <summary>A conta logada neste aparelho (nula = nenhuma).</summary>
    public static string? Conta => Sessao.Iniciada && Sessao.Conta.TemConta ? Sessao.Conta.ContaId : null;

    /// <summary>Transmitindo, assistindo (inclusive na minitela) ou num filme: o cartão espera.</summary>
    static bool Ocupado => ServicoTransmissao.AoVivo || ServicoTransmissao.Preparando || PlayerActivity.Aberto || PecaDoPlayer.TemPecas() || FilmeActivity.TemTela();

    public static void NovaAbertura() => _regra?.NovaAbertura();
    public static void SaiuDaFrente() => _regra?.SaiuDaFrente();
    public static void VoltouParaFrente() => _regra?.VoltouParaFrente();
    public static void Esquecer() => _regra?.Esquecer();
    /// <summary>Consulta em segundo plano, se ainda falta nesta abertura; não atrasa a tela.</summary>
    public static void Conferir() => _ = _regra?.Conferir(Conta);
    /// <summary>Há o que mostrar para a conta, sem olhar se a pessoa está ocupada (o cartão é montado e fica escondido enquanto isso).</summary>
    public static IReadOnlyList<string>? Disponivel => _regra?.ParaMostrar(Conta, ocupado: false);
    public static bool VisivelAgora => _regra?.ParaMostrar(Conta, Ocupado) != null;
    public static void Mostrou(string conta) => _ = _regra?.Mostrou(conta);
    public static void Responder(string conta, string acao) => _ = _regra?.Responder(conta, acao);

#if DEBUG && STREEMU_DEV
    /// <summary>Para a ação <c>estado</c> do sandbox (spec 056).</summary>
    public static System.Text.Json.Nodes.JsonObject EstadoParaSandbox() => new()
    {
        ["faltam"] = Disponivel is { } f ? new System.Text.Json.Nodes.JsonArray([.. f.Select(v => (System.Text.Json.Nodes.JsonNode)v)]) : null,
        ["visivel"] = VisivelAgora,
        ["pendente"] = Conta is { } c ? _regra?.Pendente(c) : null,
    };
#endif

    sealed class Preferencias(ISharedPreferences prefs) : IGuardaDasOutrasVersoes
    {
        public string? Ler(string chave) => prefs.GetString(chave, null);
        public void Gravar(string chave, string? valor) => (valor == null ? prefs.Edit()!.Remove(chave) : prefs.Edit()!.PutString(chave, valor))!.Apply();
    }
}
