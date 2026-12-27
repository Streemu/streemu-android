#if DEBUG && STREEMU_DEV
using System.Text.Json.Nodes;
using Android.Content;

namespace Streemu.Proto.Filme;

/// <summary>
/// Só no build DEV (sandbox, app/Sandbox): os controles do filme por adb. Faz exatamente o que os botões da tela fazem (a mesma Sessao), sem tocar na tela.
/// </summary>
public partial class FilmeActivity
{
    /// <summary>A tela de filme aberta agora (a mais nova que não está fechando), ou nula.</summary>
    internal static FilmeActivity? SandboxAtual()
    {
        lock (Vivas) return Vivas.LastOrDefault(a => !a._fechando);
    }

    /// <summary>A tela de anfitrião aberta, se houver.</summary>
    internal static bool SandboxAbrirComoAnfitriao(Context c, Android.Net.Uri arquivo, string identidade, string titulo, string ext)
    {
        if (AnfitriaoAberto) return false;
        c.StartActivity(new Intent(c, typeof(FilmeActivity)).SetData(arquivo).AddFlags(ActivityFlags.NewTask | ActivityFlags.GrantReadUriPermission)
            .PutExtra("sou_anfitriao", true).PutExtra("filme", identidade).PutExtra("titulo", titulo).PutExtra("ext", ext));
        return true;
    }

    /// <summary>NaN e infinito não existem em JSON: viram nulo.</summary>
    static JsonNode? N(double v, int casas) => double.IsFinite(v) ? JsonValue.Create(Math.Round(v, casas)) : null;

    /// <summary>O que o filme está fazendo agora, em JSON (a ação "estado" do sandbox).</summary>
    internal JsonObject SandboxEstado()
    {
        var o = new JsonObject
        {
            ["aberto"] = true,
            ["papel"] = _anf ? "anfitriao" : _stream ? "espectador_transmissao" : "espectador_arquivo",
            ["filme"] = _filme, ["titulo"] = _titulo, ["anfitriao"] = _anfitriaoNome,
            ["fechando"] = _fechando,
            ["sinal"] = _anf ? null : _sinal.Fase.ToString(),   // Normal, SemSinal ou Caiu
        };
        if (_sessao is { } s)
        {
            o["sessao"] = true;
            o["tocando"] = s.Tocando; o["aguardando"] = s.Aguardando;
            o["pos"] = N(s.Posicao, 2);
            o["duracao"] = N(_duracao, 2);
            o["todos_controlam"] = s.TodosControlam; o["pode_controlar"] = s.PodeControlar;
            o["erro_ms"] = N(s.UltimoErroMs, 1);
            var amigos = new JsonObject();
            foreach (var kv in s.Amigos) amigos[s.NomeDe(kv.Key)] = kv.Value;
            o["espectadores"] = s.Amigos.Count; o["amigos"] = amigos;
        }
        else
        {
            o["sessao"] = false;
            o["fase"] = _estado.Text;   // "Conectando...", "Esperando ... aceitar..." ou o motivo da falha
        }
        return o;
    }

    /// <summary>Tocar, pausar, pular (segundos, relativo) ou sair; roda na thread da tela como o toque rodaria. Devolve o motivo se não deu.</summary>
    internal string? SandboxComando(string cmd, double segundos)
    {
        if (_sessao is not { } s) return "o filme ainda não abriu a sessão (veja 'fase' na ação estado)";
        switch (cmd)
        {
            case "cinema_tocar": RunOnUiThread(() => s.Tocar()); return null;
            case "cinema_pausar": RunOnUiThread(() => s.Pausar()); return null;
            case "cinema_pular": RunOnUiThread(() => s.Ir(Math.Max(0, s.Posicao + segundos))); return null;
            case "cinema_sair": RunOnUiThread(Finish); return null;
        }
        return "comando desconhecido: " + cmd;
    }

    /// <summary>"cinema_sair" sem sessão aberta ainda (tela na espera ou com erro) também fecha a tela.</summary>
    internal void SandboxFechar() => RunOnUiThread(Finish);
}
#endif
