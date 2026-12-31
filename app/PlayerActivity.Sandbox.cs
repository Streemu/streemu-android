#if DEBUG && STREEMU_DEV
using System.Text.Json.Nodes;
using Streemu.Net;

namespace Streemu.Proto;

/// <summary>Só no build DEV: o que o sandbox (app/Sandbox) precisa do player aberto. Tudo passa pela thread da tela.</summary>
public partial class PlayerActivity
{
    static T NaTela<T>(Func<PlayerActivity, T> f, T semPlayer)
    {
        if (_aberto is not { } p) return semPlayer;
        var r = new TaskCompletionSource<T>();
        p.RunOnUiThread(() => { try { r.SetResult(f(p)); } catch (Exception e) { r.SetException(e); } });
        return r.Task.Wait(5000) ? r.Task.Result : semPlayer;
    }

    internal static JsonArray SandboxPecas() => NaTela(p => new JsonArray(p._molduras.Select(m => (JsonNode)new JsonObject
    {
        ["dono"] = m.Peca.Apelido, ["fase"] = m.Peca.Fase.ToString(), ["titulo"] = m.Peca.Titulo, ["pode"] = m.Peca.PodeReagir, ["do_som"] = m == p._doSom,
        ["a_vista"] = new JsonArray(m.Reacoes.TextosAVista.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
        ["peca_px"] = $"{m.Width}x{m.Height}", ["video"] = $"{m.Peca.VideoW}x{m.Peca.VideoH}", ["campo_aberto"] = p.CampoAberto, ["teclado_px"] = p._teclado,
        ["aproximado"] = m.Aproximada, ["controles"] = p._controlesVisiveis,
        ["grade_aberta"] = p._campo.GradeAberta, ["emotes_a_vista"] = m.Reacoes.EmotesAVista, ["quadros_trocados"] = m.Reacoes.QuadrosTrocados,
        ["busca_aberta"] = p._campo.SandboxNaBusca, ["fileira_do_campo"] = p._campo.SandboxFileira,
        ["midia"] = m.Peca.SandboxMidia(),
    }).ToArray()), []);

    internal static bool SandboxTocando(string conta) => NaTela(p => p._molduras.Any(m => m.Peca.Conta == conta && m.Peca.EstaTocando), false);

    internal static void SandboxAbrirMais(Member m, string grupo) => NaTela(p => { p.AbrirDaSala(m, m.Live!, grupo); return true; }, false);

    internal static bool SandboxReagir(string? dono, string texto, out string? recusa)
    {
        var (achou, frase) = NaTela<(bool, string?)>(p => p._molduras.FirstOrDefault(m => dono == null ? m == p._doSom : string.Equals(m.Peca.Apelido, dono, StringComparison.OrdinalIgnoreCase)) is { } m
            ? (true, m.Peca.Reagir(texto)) : (false, null), (false, null));
        recusa = frase;
        return achou;
    }

    internal static bool SandboxCampo(bool abrir) => NaTela(p =>
    {
        if (abrir) p.AbrirCampo(); else p.FecharCampo();
        return p.CampoAberto == abrir;
    }, false);

    /// <summary>O mesmo que um toque na live: mostra ou esconde os controles.</summary>
    internal static bool SandboxControles(bool mostrar) => NaTela(p =>
    {
        if (p.CampoAberto || p.Principal()?.Peca.EstaTocando != true) return false;
        p.Controles(mostrar);
        return true;
    }, false);

    /// <summary>O mesmo que dois toques na live em foco. Falso se não há o que aproximar.</summary>
    internal static bool SandboxAproximar(bool aproximar) => NaTela(p =>
    {
        if (p.Principal() is not { Peca.EstaTocando: true } m) return false;
        if ((p._aproximada == m) != aproximar) p.AlternarAproximacao(m);
        return (p._aproximada == m) == aproximar;
    }, false);

    /// <summary>Derruba o decodificador da live de <paramref name="dono"/> (ou da que está em foco): só um quadro-chave o traz de volta.</summary>
    internal static bool SandboxPerderImagem(string? dono) => NaTela(p =>
    {
        if (p._molduras.FirstOrDefault(m => dono == null ? m == p._doSom : string.Equals(m.Peca.Apelido, dono, StringComparison.OrdinalIgnoreCase)) is not { Peca.EstaTocando: true } m) return false;
        m.Peca.SandboxPerderImagem();
        return true;
    }, false);

    internal static bool SandboxGrade(bool abrir) => NaTela(p =>
    {
        if (!abrir) { p._campo.FecharGrade(); return true; }
        p.AbrirEmotes();
        return p._campo.GradeAberta;
    }, false);

    internal static bool SandboxBusca(string texto) => NaTela(p =>
    {
        p.AbrirEmotes();
        return p._campo.SandboxBuscar(texto);
    }, false);
}
#endif
