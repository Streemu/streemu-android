using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Streemu.Util;

namespace Streemu.Net;

/// <summary>Como terminou um envio ou uma remoção de foto.</summary>
public enum SituacaoDaFoto
{
    Feito,
    /// <summary>O servidor não guarda foto (antigo ou sem o armazenamento): o app segue como antes, sem erro.</summary>
    SemSuporte,
    /// <summary>O servidor recusou este arquivo: tentar de novo com ele não adianta sozinho.</summary>
    Recusada,
    /// <summary>Rede, limite de trocas ou falha do servidor: vale tentar de novo.</summary>
    Falhou,
}

/// <summary><see cref="Foto"/> é o id novo (envio feito); <see cref="Texto"/> é a frase para mostrar quando não deu.</summary>
public sealed record ResultadoFoto(SituacaoDaFoto Situacao, string? Foto = null, string? Texto = null)
{
    public bool Ok => Situacao is SituacaoDaFoto.Feito or SituacaoDaFoto.SemSuporte;
}

/// <summary>As rotas de foto (spec 058, 3). Nada aqui lança, e o id nunca vai para o log: ele é a permissão de abrir a foto.</summary>
public sealed partial class ContaLeve
{
    // o GIF de 5 MiB numa rede móvel fraca não cabe nos 15 s das outras chamadas
    readonly HttpClient _httpFoto = new() { Timeout = TimeSpan.FromSeconds(90) };

    /// <summary>
    /// A foto da conta pelo <c>GET /conta</c>. <c>Respondeu</c> falso = sem resposta utilizável (não dá para concluir nada);
    /// <c>Guarda</c> falso = o servidor respondeu sem o campo <c>foto</c>; <c>JaTeve</c> (<c>foto_ja_teve</c>) nulo = o servidor não disse.
    /// </summary>
    public async Task<(bool Respondeu, bool Guarda, string? Foto, bool? JaTeve)> FotoNoServidorAsync()
    {
        try
        {
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Get, "/conta", null);
            if (texto != null || st != HttpStatusCode.OK || j == null) return (false, false, null, null);
            if (!j.ContainsKey("foto")) return (true, false, null, null);
            var bruto = JsonSeguro.Texto(j["foto"]);
            var id = FotoDaConta.IdValido(bruto);
            // um valor que não é nulo nem id válido não pode virar "sem foto" (apagaria a do aparelho)
            bool? jaTeve = j["foto_ja_teve"] is JsonValue v && v.TryGetValue<bool>(out var t) ? t : null;
            return j["foto"] != null && id == null ? (false, true, null, null) : (true, true, id, jaTeve);
        }
        catch (Exception e) { Log.Info("[foto] perguntar: " + e.GetType().Name); return (false, false, null, null); }
    }

    /// <summary><c>POST /conta/foto</c>. <paramref name="guarda"/>: o servidor já disse que guarda foto (aí um 503 é falha, não falta de suporte).
    /// <paramref name="inicial"/>: o envio automático, que o servidor recusa (409 <c>foto_ja_teve</c>) se a conta já teve foto; a escolha da pessoa vai sem isso.</summary>
    public async Task<ResultadoFoto> EnviarFotoAsync(byte[] grande, byte[] mini, bool guarda, bool inicial = false)
    {
        var (st, j, texto) = await ChamarFotoAsync("/conta/foto", inicial,
            () => Formulario(grande, mini));
        if (texto != null) return new(SituacaoDaFoto.Falhou, Texto: texto);
        if (st == HttpStatusCode.OK)
            return FotoDaConta.IdValido(JsonSeguro.Texto(j?["foto"])) is { } id
                ? new(SituacaoDaFoto.Feito, id)
                : new(SituacaoDaFoto.Falhou, Texto: FotoDaConta.Frase(null));
        return Falha(st, j, guarda);
    }

    /// <summary>
    /// O corpo como o navegador manda: <c>name</c> e <c>filename</c> entre aspas e o boundary sem. O padrão do .NET (o contrário, e com <c>filename*</c>)
    /// o Worker não lê, e toda foto seria recusada (visto em 2026-12-24 no app Windows).
    /// </summary>
    static MultipartFormDataContent Formulario(byte[] grande, byte[] mini)
    {
        var limite = "streemu" + Guid.NewGuid().ToString("N");
        var corpo = new MultipartFormDataContent(limite);
        corpo.Headers.Remove("Content-Type");
        corpo.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + limite);
        foreach (var (nome, arquivo, bytes) in new[] { ("grande", "g", grande), ("mini", "m", mini) })
        {
            var parte = new ByteArrayContent(bytes);
            parte.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"{nome}\"; filename=\"{arquivo}\"");
            corpo.Add(parte);
        }
        return corpo;
    }

    public async Task<ResultadoFoto> RemoverFotoAsync(bool guarda)
    {
        var (st, j, texto) = await ChamarFotoAsync("/conta/foto/remover", false, null);
        if (texto != null) return new(SituacaoDaFoto.Falhou, Texto: texto);
        return st == HttpStatusCode.OK ? new(SituacaoDaFoto.Feito) : Falha(st, j, guarda);
    }

    static ResultadoFoto Falha(HttpStatusCode st, JsonObject? j, bool guarda)
    {
        if (st == HttpStatusCode.NotFound || st == HttpStatusCode.ServiceUnavailable && !guarda) return new(SituacaoDaFoto.SemSuporte);
        var erro = JsonSeguro.Texto(j?["erro"]);
        if (st == HttpStatusCode.Conflict && erro == "foto_ja_teve") return new(SituacaoDaFoto.Recusada); // sem frase: não é nada que a pessoa fez
        var situacao = st is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.Forbidden
            ? SituacaoDaFoto.Recusada : SituacaoDaFoto.Falhou;
        return new(situacao, Texto: FotoDaConta.Frase(erro, JsonSeguro.Texto(j?["texto"])));
    }

    /// <summary>Como o <see cref="ChamarComTokenAsync"/>, para um corpo que não é JSON: o conteúdo é montado de novo a cada tentativa.</summary>
    async Task<(HttpStatusCode Status, JsonObject? Json, string? Texto)> ChamarFotoAsync(string caminho, bool inicial, Func<HttpContent>? corpo)
    {
        try
        {
            bool tinhaConta = TemConta;
            var servidor = Servidor;
            HttpStatusCode status = 0;
            JsonObject? j = null;
            for (int tentativa = 0; tentativa < 2; tentativa++)
            {
                var token = await AcessoAsync(forcar: tentativa == 1);
                if (token == null || servidor == null)
                    return (0, null, TemConta ? TextoSemRede : tinhaConta ? FraseSessaoEncerrada : "Entre na sua conta primeiro.");
                using var req = new HttpRequestMessage(HttpMethod.Post, servidor + caminho) { Content = corpo?.Invoke() };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (inicial) req.Headers.Add("X-Streemu-Foto-Inicial", "1");
                using var resp = await _httpFoto.SendAsync(req);
                status = resp.StatusCode;
                try { j = JsonNode.Parse(await resp.Content.ReadAsStringAsync()) as JsonObject; } catch (System.Text.Json.JsonException) { j = null; }
                if (status != HttpStatusCode.Unauthorized) break;
            }
            if (JsonSeguro.Texto(j?["erro"]) == "conta_invalida") { Apagar(); return (0, null, FraseSessaoEncerrada); }
            return (status, j, null);
        }
        catch (Exception e) { Log.Info("[foto] enviar: " + e.GetType().Name); return (0, null, TextoSemRede); }
    }

    /// <summary>A rota é pública (o id é a permissão): vai sem token. Null em qualquer falha ou se passar do teto.</summary>
    public async Task<byte[]?> BaixarFotoAsync(string id, bool grande, CancellationToken ct = default)
    {
        var servidor = Servidor;
        if (servidor == null || FotoDaConta.IdValido(id) == null) return null;
        int teto = grande ? FotoDaConta.MaxGif : FotoDaConta.MaxMini;
        try
        {
            using var resp = await _httpFoto.GetAsync($"{servidor}/fotos/{id}/{(grande ? "g" : "m")}", HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode != HttpStatusCode.OK || resp.Content.Headers.ContentLength > teto) return null;
            using var entrada = await resp.Content.ReadAsStreamAsync(ct);
            using var memoria = new MemoryStream();
            var parte = new byte[16 * 1024];
            int n;
            while ((n = await entrada.ReadAsync(parte, ct)) > 0)
            {
                if (memoria.Length + n > teto) return null;
                memoria.Write(parte, 0, n);
            }
            return memoria.Length > 0 ? memoria.ToArray() : null;
        }
        catch (Exception e) { if (!ct.IsCancellationRequested) Log.Info("[foto] baixar: " + e.GetType().Name); return null; }
    }

    /// <summary>A grande é um GIF? Pergunta só o cabeçalho, para não baixar megabytes de quem tem foto parada. Null se não deu para saber.</summary>
    public async Task<bool?> FotoAnimadaAsync(string id, CancellationToken ct = default)
    {
        var servidor = Servidor;
        if (servidor == null || FotoDaConta.IdValido(id) == null) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, $"{servidor}/fotos/{id}/g");
            using var resp = await _httpFoto.SendAsync(req, ct);
            return resp.StatusCode == HttpStatusCode.OK ? resp.Content.Headers.ContentType?.MediaType == "image/gif" : null;
        }
        catch (Exception) { return null; }
    }
}
