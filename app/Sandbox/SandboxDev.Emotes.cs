#if DEBUG && STREEMU_DEV
using Android.Content;
using System.Text.Json.Nodes;
using Streemu.Emotes;
using Streemu.Proto.Ui;

namespace Streemu.Proto.Sandbox;

// Os emotes do grupo sem ninguém tocar na tela (spec 061, E7). As respostas vão para o logcat: levam contagens e ids, nunca o nome dos emotes.
static partial class SandboxDev
{
    static JsonObject EmotesDosGrupos()
    {
        var r = Ok();
        var grupos = new JsonArray();
        foreach (var g in Sessao.EmotesDeTodosOsGrupos)
            grupos.Add(new JsonObject
            {
                ["grupo"] = g.Grupo, ["situacao"] = g.Situacao.ToString(), ["versao"] = g.Lista?.Versao,
                ["ativos"] = g.Lista == null ? null : g.Lista.Ativos, ["animados"] = g.Lista?.Emotes.Count(e => e.Emote.Animado),
                ["limite"] = g.Lista?.Limite, ["dono"] = g.Lista?.Dono, ["pode_adicionar"] = g.Lista?.PodeAdicionar, ["todos"] = g.Lista?.Todos,
                ["impedidos"] = g.Lista?.Impedidos.Count, ["novos"] = g.Lista?.Novos,
            });
        r["grupos"] = grupos;
        r["no_menu"] = new JsonArray([.. Sessao.Emotes.Grupos.Select(g => (JsonNode)new JsonObject { ["grupo"] = g.Id, ["emotes"] = g.Catalogo.Emotes.Count })]);
        return r;
    }

    /// <summary>Lê, converte e envia um arquivo pelo mesmo caminho da tela.</summary>
    static async Task<JsonObject> EmoteEnviarAsync(Context c, string grupo, string? arquivo, string nome, bool preencher)
    {
        if (string.IsNullOrEmpty(arquivo)) return Falha("sem_arquivo", "Faltou --es arquivo <caminho dentro do aparelho> (subcomando 'arquivo' do script).");
        PartesDoEmote partes;
        try
        {
            partes = await Task.Run(() =>
            {
                var (dados, _) = LeitorDeImagem.Ler(c, Android.Net.Uri.FromFile(new Java.IO.File(arquivo))!);
                return ConversorDeEmotes.Converter(LeitorDeImagem.Abrir(dados, default), preencher, default);
            });
        }
        catch (ErroDeImagem e) { return Falha("imagem", e.Message); }
        var envio = await Sessao.EnviarEmoteAsync(grupo, nome, partes);
        var r = envio.Ok ? Ok() : Falha(envio.Erro ?? "recusado", envio.Texto ?? "");
        r["id_emote"] = envio.Corpo?["id"]?.DeepClone();
        r["quadros"] = partes.Quadros;
        r["ms_por_quadro"] = partes.Ms;
        r["bytes"] = new JsonArray(partes.G.Length, partes.P.Length, partes.Ga?.Length ?? 0, partes.Pa?.Length ?? 0);
        return r;
    }

    static async Task<JsonObject> EmoteMudarAsync(string grupo, string nome, string? novo)
    {
        if (Sessao.EmotesDoGrupo(grupo)?.Lista?.Emotes.FirstOrDefault(e => e.Nome == nome) is not { } e) return Falha("sem_emote", "Não há emote com esse nome nesse grupo.");
        var res = novo == null ? await Sessao.RemoverEmoteAsync(grupo, e.Id) : await Sessao.RenomearEmoteAsync(grupo, e.Id, novo);
        return res.Ok ? Ok() : Falha(res.Erro ?? "recusado", res.Texto ?? "");
    }

    static JsonObject EmotesAbrir(Context c, string grupo, bool adicionar, string? arquivo)
    {
        if (Sessao.Conta.Grupos.FirstOrDefault(g => g.Id == grupo) is not { } g) return Falha("sem_grupo", "Esta conta não está nesse grupo.");
        var i = new Intent(c, typeof(EmotesDoGrupoActivity)).PutExtra("grupo", g.Id).PutExtra("nome", g.Nome).PutExtra("adicionar", adicionar || arquivo != null)
            .AddFlags(ActivityFlags.NewTask);
        if (arquivo != null) i.PutExtra(EmotesDoGrupoActivity.ExtraDoSandbox, arquivo);
        try { c.StartActivity(i); }
        catch (Exception e) { return Falha("nao_abriu", "O Android não deixou abrir a tela: " + e.Message); }
        return Ok();
    }
}
#endif
