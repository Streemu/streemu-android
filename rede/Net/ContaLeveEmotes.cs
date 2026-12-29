using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Streemu.Util;

namespace Streemu.Net;

// Os pedidos dos emotes do grupo (spec 061, 6.5 e 9), no celular. O registro, a interface e o mapeamento das respostas são os do ContaEmotes.cs do Windows.

/// <summary>Como terminou uma ação nos emotes do grupo. <see cref="Texto"/> é em português, diz a próxima ação e nunca leva token nem nome de emote.</summary>
public sealed record ResultadoEmote(bool Ok, string? Erro = null, string? Texto = null, JsonObject? Corpo = null);

/// <summary>As ações nos emotes de um grupo, para quem desenha a tela (e os testes) não depender da conta.</summary>
public interface IContaDosEmotes
{
    Task<ResultadoEmote> EnviarEmoteAsync(string grupoId, string nome, int ms, byte[] g, byte[] p, byte[]? ga, byte[]? pa);
    Task<ResultadoEmote> RenomearEmoteAsync(string grupoId, string id, string nome);
    Task<ResultadoEmote> RemoverEmoteAsync(string grupoId, string id);
    Task<ResultadoEmote> PermissaoDosEmotesAsync(string grupoId, bool todos);
    Task<ResultadoEmote> PermitirAdicionarAsync(string grupoId, string conta, bool pode);
    Task<ResultadoEmote> LiberarEmoteAsync(string grupoId, string id);
    Task<ResultadoEmote> MarcarEmotesVistosAsync(string grupoId, int versao);
    Task<IReadOnlyList<EmoteRemovido>?> EmotesRemovidosAsync(string grupoId);
    Task<byte[]?> ImagemRemovidaAsync(string grupoId, string id);
}

public sealed partial class ContaLeve : IContaDosEmotes
{
    /// <summary>
    /// O handler dos pedidos dos emotes. O app põe o do Android com prazo de socket (o padrão dele espera 24 h, e o cancelamento não interrompe a leitura do corpo).
    /// Nulo = o do .NET.
    /// </summary>
    public Func<HttpMessageHandler>? CriarHandlerDeEmotes { get; set; }

    /// <summary>O prazo de um pedido inteiro, inclusive a subida do corpo (o socket do Android não tem prazo de escrita). Os testes encurtam.</summary>
    internal TimeSpan PrazoDosEmotes { get; set; } = TimeSpan.FromSeconds(60);

    HttpClient? _httpEmotes;
    HttpClient HttpDosEmotes => _httpEmotes ??= new HttpClient(CriarHandlerDeEmotes?.Invoke() ?? new SocketsHttpHandler()) { Timeout = Timeout.InfiniteTimeSpan };

    static string RotaDosEmotes(string grupoId, string resto = "") => "/grupos/" + Uri.EscapeDataString(grupoId) + "/emotes" + resto;

    public async Task<RespostaDosEmotes> LerEmotesAsync(string grupoId, string? etag)
    {
        var (status, bytes, marca) = await ChamarEmotesAsync(HttpMethod.Get, RotaDosEmotes(grupoId), null, etag);
        return new(status, bytes == null ? null : Encoding.UTF8.GetString(bytes), marca);
    }

    public Task<ResultadoEmote> EnviarEmoteAsync(string grupoId, string nome, int ms, byte[] g, byte[] p, byte[]? ga, byte[]? pa) =>
        AcaoNosEmotesAsync(RotaDosEmotes(grupoId), () => RegrasDoGrupoDeEmotes.Formulario(nome, ms, g, p, ga, pa));

    public Task<ResultadoEmote> RenomearEmoteAsync(string grupoId, string id, string nome) => PostNosEmotesAsync(grupoId, "/renomear", new() { ["id"] = id, ["nome"] = nome });
    public Task<ResultadoEmote> RemoverEmoteAsync(string grupoId, string id) => PostNosEmotesAsync(grupoId, "/remover", new() { ["id"] = id });
    /// <summary>"Só eu adiciono emotes" é <c>todos = false</c>.</summary>
    public Task<ResultadoEmote> PermissaoDosEmotesAsync(string grupoId, bool todos) => PostNosEmotesAsync(grupoId, "/permissao", new() { ["todos"] = todos });
    public Task<ResultadoEmote> PermitirAdicionarAsync(string grupoId, string conta, bool pode) => PostNosEmotesAsync(grupoId, "/permissao", new() { ["conta"] = conta, ["pode"] = pode });
    public Task<ResultadoEmote> LiberarEmoteAsync(string grupoId, string id) => PostNosEmotesAsync(grupoId, "/liberar", new() { ["id"] = id });
    public Task<ResultadoEmote> MarcarEmotesVistosAsync(string grupoId, int versao) => PostNosEmotesAsync(grupoId, "/visto", new() { ["versao"] = versao });

    public async Task<IReadOnlyList<EmoteRemovido>?> EmotesRemovidosAsync(string grupoId)
    {
        var (status, bytes, _) = await ChamarEmotesAsync(HttpMethod.Get, RotaDosEmotes(grupoId, "/removidos"), null, null);
        return status == 200 && bytes != null ? EmoteRemovido.LerLista(Encoding.UTF8.GetString(bytes)) : null;
    }

    /// <summary>A imagem pequena de um removido: só o dono a lê, com a conta dele.</summary>
    public async Task<byte[]?> ImagemRemovidaAsync(string grupoId, string id)
    {
        var (status, bytes, _) = await ChamarEmotesAsync(HttpMethod.Get, RotaDosEmotes(grupoId, "/removidos/" + Uri.EscapeDataString(id)), null, null);
        return status == 200 && bytes != null && RegrasDeEmotes.ConferirPng(bytes, ParteDoEmote.P, 0) ? bytes : null;
    }

    /// <summary>
    /// Os nomes de quem está no grupo (conta para apelido), do <c>GET /grupos/&lt;id&gt;</c>: o celular só tem a sala do grupo aberto, e o dono precisa saber quem
    /// enviou em qualquer um. Nulo = não veio; quem mostra omite o nome.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>?> NomesDoGrupoAsync(string grupoId)
    {
        var (status, bytes, _) = await ChamarEmotesAsync(HttpMethod.Get, "/grupos/" + Uri.EscapeDataString(grupoId), null, null);
        if (status != 200 || bytes == null) return null;
        try
        {
            if ((JsonNode.Parse(Encoding.UTF8.GetString(bytes)) as JsonObject)?["membros"] is not JsonArray membros) return null;
            var nomes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var m in membros.OfType<JsonObject>())
                if (JsonSeguro.Texto(m["id"]) is { Length: > 0 } id && JsonSeguro.Texto(m["apelido"]) is { Length: > 0 } apelido) nomes[id] = Reacoes.LimparNome(apelido);
            return nomes;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>Denuncia um emote do grupo (spec 061, 9): só o id vai, a imagem já está no servidor. Ok = o servidor recebeu.</summary>
    public async Task<ResultadoEmote> DenunciarEmoteAsync(string grupoId, string id, string categoria, string? texto)
    {
        if (Denuncia.MontarCorpoDeEmote(grupoId, id, categoria, texto) is not { } corpo) return new(false, "requisicao_invalida", "Escolha o motivo.");
        var r = await AcaoNosEmotesAsync("/denuncia", () => new StringContent(corpo.ToJsonString(), Encoding.UTF8, "application/json"));
        // "frase de emote" não serve aqui: fora do ar ou recusado, a denúncia só precisa ser tentada de novo
        return r.Ok || r.Erro is null or "nao_membro" or "token_recusado" or "conta_invalida" ? r : r with { Texto = r.Corpo?["texto"]?.ToString() ?? "Não deu para enviar a denúncia. Tente de novo em instantes." };
    }

    Task<ResultadoEmote> PostNosEmotesAsync(string grupoId, string acao, JsonObject corpo)
    {
        string texto = corpo.ToJsonString();
        return AcaoNosEmotesAsync(RotaDosEmotes(grupoId, acao), () => new StringContent(texto, Encoding.UTF8, "application/json"));
    }

    async Task<ResultadoEmote> AcaoNosEmotesAsync(string caminho, Func<HttpContent> corpo)
    {
        var (status, bytes, _) = await ChamarEmotesAsync(HttpMethod.Post, caminho, corpo, null);
        JsonObject? json = null;
        try { json = bytes == null ? null : JsonNode.Parse(Encoding.UTF8.GetString(bytes)) as JsonObject; } catch (System.Text.Json.JsonException) { }
        if (status == 200) return new(true, Corpo: json);
        string? erro = JsonSeguro.Texto(json?["erro"]) ?? (status == 0 ? null : status == 404 ? "nao_encontrado" : "erro");
        return new(false, erro, RegrasDoGrupoDeEmotes.Frase(erro, JsonSeguro.Texto(json?["texto"])), json);
    }

    /// <summary>Status 0 = sem sessão ou sem rede. O corpo é refeito a cada tentativa. Nada vai ao log além do tipo da falha.</summary>
    async Task<(int Status, byte[]? Corpo, string? Etag)> ChamarEmotesAsync(HttpMethod metodo, string caminho, Func<HttpContent>? corpo, string? etag)
    {
        var conta = ContaId; // o pedido é desta conta: se entrarem com outra no meio, não repete com o token dela
        for (int tentativa = 0; ; tentativa++)
        {
            try
            {
                var token = await AcessoAsync(forcar: tentativa == 1);
                if (token == null || ContaId != conta || Servidor == null) return (0, null, null);
                using var prazo = new CancellationTokenSource(PrazoDosEmotes);
                using var req = new HttpRequestMessage(metodo, Servidor + caminho) { Content = corpo?.Invoke() };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (etag != null && EntityTagHeaderValue.TryParse(etag, out var marca)) req.Headers.IfNoneMatch.Add(marca);
                using var resp = await HttpDosEmotes.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, prazo.Token).WaitAsync(PrazoDosEmotes);
                if (resp.StatusCode == HttpStatusCode.Unauthorized && tentativa == 0) continue;
                if (resp.Content.Headers.ContentLength > 512 * 1024) return (0, null, null);
                return ((int)resp.StatusCode, await resp.Content.ReadAsByteArrayAsync(prazo.Token).WaitAsync(PrazoDosEmotes), resp.Headers.ETag?.ToString());
            }
            // WebException: é o que o handler do Android solta (leitura que passa do prazo, conexão abortada); sem isto ela sobe até o clique e derruba o app
            catch (Exception e) when (e is HttpRequestException or WebException or OperationCanceledException or IOException or TimeoutException)
            {
                Log.Info($"[emotes] um pedido do grupo ficou sem resposta ({e.GetType().Name}).");
                return (0, null, null);
            }
        }
    }
}
