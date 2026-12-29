using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Streemu.Util;

namespace Streemu.Net;

/// <summary>Uma insígnia do catálogo assinado (spec 043, 3): o que o celular precisa para listar e mostrar a arte estática (a miniatura). O pacote com as camadas do motor de efeitos não é usado aqui.</summary>
public sealed record InsigniaDoCatalogo(string Id, string Nome, string Raridade, string Frase, string? Dica, bool Bilhete, bool Secreta, string? MiniaturaSha, string? PacoteSha = null, int PacoteTamanho = 0, bool Especial = false);

/// <summary>O catálogo já conferido (assinatura ECDSA P-256 do app Windows): a lista na ordem do fichário (raridade, depois data).</summary>
public sealed class CatalogoDeInsignias
{
    public const string ChavePublica = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE8JJY8eXqX5dNRij3t4eb6uP7cdHpqjjtfkL/f9CmrmrnYeF9nvJjfTWvEznhrt79BEQgCZAhOwu9VOP4BA4U6w==";
    const string Prefixo = "streemu-insignias-catalogo-v1\n";
    const int TamanhoMaximoDoEnvelope = 1024 * 1024, MaximoDeInsignias = 2000;
    static readonly Regex IdValido = new("^[a-z0-9-]{1,40}$", RegexOptions.CultureInvariant);
    static readonly Regex ShaValido = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    public long Versao { get; }
    public IReadOnlyList<InsigniaDoCatalogo> Insignias { get; }
    readonly Dictionary<string, InsigniaDoCatalogo> _porId;

    CatalogoDeInsignias(long versao, List<InsigniaDoCatalogo> lista)
    {
        Versao = versao; Insignias = lista;
        _porId = lista.ToDictionary(i => i.Id, StringComparer.Ordinal);
    }

    public InsigniaDoCatalogo? Por(string id) => _porId.TryGetValue(id, out var i) ? i : null;
    public IReadOnlyCollection<string> Ids => _porId.Keys;

    /// <summary>
    /// Confere a assinatura e só então lê a carga (igual ao <c>CatalogoAssinado</c> do app Windows). Nulo, com o motivo para o log, em qualquer defeito: formato desconhecido, assinatura que não bate, JSON torto.
    /// Entrada torta dentro de um catálogo assinado é pulada, não derruba o resto.
    /// </summary>
    public static CatalogoDeInsignias? Ler(string? envelope, string? chavePublica, out string? motivo)
    {
        motivo = null;
        if (string.IsNullOrEmpty(envelope) || envelope.Length > TamanhoMaximoDoEnvelope) { motivo = "catálogo vazio ou grande demais"; return null; }
        try
        {
            using var chave = ECDsa.Create();
            chave.ImportSubjectPublicKeyInfo(Convert.FromBase64String((chavePublica ?? ChavePublica).Trim()), out _);
            if (JsonNode.Parse(envelope) is not JsonObject env) { motivo = "o catálogo não é um objeto JSON"; return null; }
            if (JsonSeguro.Inteiro(env["formato"]) != 1) { motivo = "formato de catálogo desconhecido"; return null; }
            var carga = JsonSeguro.Texto(env["carga"]);
            var assinatura = DeBase64Url(JsonSeguro.Texto(env["assinatura"]));
            if (carga == null || assinatura is not { Length: 64 }) { motivo = "catálogo sem assinatura ou sem carga"; return null; }
            if (!chave.VerifyData(Encoding.UTF8.GetBytes(Prefixo + carga), assinatura, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) { motivo = "a assinatura do catálogo não confere"; return null; }
            // a partir daqui a carga é de quem tem a chave privada
            if (JsonNode.Parse(carga) is not JsonObject c || JsonSeguro.Inteiro(c["formato"]) != 1) { motivo = "formato de carga desconhecido"; return null; }
            var versao = JsonSeguro.Inteiro(c["versao"]);
            if (versao is null or < 1) { motivo = "catálogo sem versão"; return null; }
            if (c["insignias"] is not JsonArray lista) { motivo = "catálogo sem lista de insígnias"; return null; }
            var itens = new List<InsigniaDoCatalogo>();
            var vistos = new HashSet<string>(StringComparer.Ordinal);
            foreach (var no in lista.Take(MaximoDeInsignias))
                if (Entrada(no as JsonObject) is { } e && vistos.Add(e.Id)) itens.Add(e);
            return new CatalogoDeInsignias(versao.Value, itens);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or CryptographicException or FormatException or ArgumentException)
        { motivo = "o catálogo não pôde ser lido (" + e.GetType().Name + ")"; return null; }
    }

    static InsigniaDoCatalogo? Entrada(JsonObject? o)
    {
        if (o == null) return null;
        var id = Texto(o["id"], 40);
        var nome = Texto(o["nome"], 60);
        if (id == null || !IdValido.IsMatch(id) || nome == null) return null;
        string? mini = o["miniatura"] is JsonObject m && Texto(m["sha256"], 64) is { } s && ShaValido.IsMatch(s) ? s : null;
        bool bilhete = Texto(o["acesso"], 20) != "livre"; // ausente ou desconhecido = precisa de bilhete: o lado seguro
        bool secreta = o["secreta"] is JsonValue sc && sc.TryGetValue<bool>(out var sb) && sb;
        bool especial = o["especial"] is JsonValue es && es.TryGetValue<bool>(out var eb) && eb; // a que falta não diz nome nem raridade no fichário
        string? pacote = o["pacote"] is JsonObject pk && Texto(pk["sha256"], 64) is { } ps && ShaValido.IsMatch(ps) ? ps : null;
        int pacoteTam = pacote != null && JsonSeguro.Inteiro(((JsonObject)o["pacote"]!)["tamanho"]) is > 0 and <= PacoteDeInsignia.LimiteBytes and var pt ? (int)pt : 0;
        return new InsigniaDoCatalogo(id, nome, Texto(o["raridade"], 20)?.ToLowerInvariant() ?? "comum", Texto(o["frase"], 160) ?? "", Texto(o["dica"], 160), bilhete, secreta, mini, pacote, pacoteTam, especial);
    }

    static string? Texto(JsonNode? no, int max) =>
        no is JsonValue v && v.TryGetValue<string>(out var s) && s.Length >= 1 && s.Length <= max && !s.Any(char.IsControl) ? s : null;

    static byte[]? DeBase64Url(string? texto)
    {
        if (string.IsNullOrEmpty(texto)) return null;
        var t = texto.Replace('-', '+').Replace('_', '/');
        t = t.PadRight((t.Length + 3) / 4 * 4, '=');
        try { return Convert.FromBase64String(t); } catch (FormatException) { return null; }
    }
}

/// <summary>
/// A arte das insígnias no celular: o catálogo assinado e as miniaturas (WebP estático, ~240x336) do Worker das insígnias, com cache em disco.
/// Tudo em segundo plano e sem lançar: falha de rede devolve nulo e quem chama mostra o que já tem. O endereço é fixo (o servidor nunca manda URL) e a miniatura só vale se o SHA-256
/// dos bytes bater com o do catálogo assinado. O nome do arquivo no cache é o próprio hash (arte nova = arquivo novo), então o que está lá nunca fica velho.
/// </summary>
public sealed class ArteDeInsignias
{
    public const string BasePadrao = "https://insignias.streemu.com.br";
    public const int MiniaturaMaxima = 512 * 1024, ArquivosNoCache = 96;
    static readonly TimeSpan IntervaloDoCatalogo = TimeSpan.FromMinutes(10);

    readonly string _pasta, _base;
    readonly string? _chave;
    readonly HttpClient _http;
    readonly ConcurrentDictionary<string, Task<string?>> _baixando = new();
    readonly SemaphoreSlim _catalogoGate = new(1, 1);
    DateTime _ultimaConsulta = DateTime.MinValue;

    /// <summary>O catálogo conferido mais recente (do disco ou da rede), ou nulo se nunca houve um.</summary>
    public CatalogoDeInsignias? Catalogo { get; private set; }

    public ArteDeInsignias(string pasta, string? baseUrl = null, HttpMessageHandler? handler = null, string? chavePublica = null)
    {
        _pasta = pasta; _base = (baseUrl ?? BasePadrao).TrimEnd('/'); _chave = chavePublica;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        try { Directory.CreateDirectory(_pasta); } catch (Exception) { }
        // ler e conferir a assinatura do catálogo guardado custa (disco + ECDSA): fora de quem chamou (a thread da tela); a consulta da rede espera por isto
        _carga = Task.Run(() =>
        {
            try { var guardado = CatalogoDeInsignias.Ler(File.ReadAllText(Path.Combine(_pasta, "catalogo.json")), _chave, out _); if (Catalogo == null) Catalogo = guardado; }
            catch (Exception) { /* sem catálogo guardado: espera a rede */ }
        });
    }

    readonly Task _carga;
    /// <summary>Termina quando o catálogo guardado em disco já foi lido (ou não havia).</summary>
    public Task Carregado => _carga;

    /// <summary>Pergunta o catálogo ao servidor (com o ETag da última vez; 304 não baixa nada), no máximo uma vez a cada 10 minutos. Devolve o catálogo que vale agora (pode ser o do disco).</summary>
    public async Task<CatalogoDeInsignias?> AtualizarCatalogoAsync(bool forcar = false)
    {
        await _carga;
        await _catalogoGate.WaitAsync();
        try
        {
            if (!forcar && Catalogo != null && DateTime.UtcNow - _ultimaConsulta < IntervaloDoCatalogo) return Catalogo;
            var arquivo = Path.Combine(_pasta, "catalogo.json"); var arquivoEtag = Path.Combine(_pasta, "catalogo.etag");
            using var req = new HttpRequestMessage(HttpMethod.Get, _base + "/catalogo.json");
            try { if (Catalogo != null && File.Exists(arquivoEtag) && EntityTagHeaderValue.TryParse(File.ReadAllText(arquivoEtag).Trim(), out var e)) req.Headers.IfNoneMatch.Add(e); } catch (IOException) { }
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            _ultimaConsulta = DateTime.UtcNow;
            if (resp.StatusCode == HttpStatusCode.NotModified) return Catalogo;
            if (resp.StatusCode != HttpStatusCode.OK) return Catalogo;
            var bytes = await Ler(resp, 1024 * 1024);
            if (bytes == null) return Catalogo;
            var texto = Encoding.UTF8.GetString(bytes);
            var novo = CatalogoDeInsignias.Ler(texto, _chave, out var motivo);
            if (novo == null) { Log.Info("[insignias] catálogo recusado: " + motivo); return Catalogo; }
            if (Catalogo != null && novo.Versao < Catalogo.Versao) return Catalogo; // nunca anda para trás
            Catalogo = novo;
            try { Gravar(arquivo, bytes); if (resp.Headers.ETag != null) File.WriteAllText(arquivoEtag, resp.Headers.ETag.ToString()); } catch (IOException) { }
            return Catalogo;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return Catalogo; }
        finally { _catalogoGate.Release(); }
    }

    /// <summary>O caminho da miniatura já guardada, ou nulo (não baixa nada).</summary>
    public string? MiniaturaGuardada(InsigniaDoCatalogo i) =>
        i.MiniaturaSha is { } sha && File.Exists(CaminhoDe(sha)) ? CaminhoDe(sha) : null;

    /// <summary>
    /// O caminho da miniatura: a do cache, ou baixa (com o <paramref name="bilhete"/> da conta quando a insígnia é de bilhete) e guarda. Nulo em qualquer falha (sem rede, 403, hash que não bate).
    /// Pedidos repetidos da mesma miniatura esperam o mesmo download.
    /// </summary>
    public Task<string?> MiniaturaAsync(InsigniaDoCatalogo i, string? bilhete)
    {
        if (i.MiniaturaSha is not { } sha) return Task.FromResult<string?>(null);
        if (MiniaturaGuardada(i) is { } pronta) return Task.FromResult<string?>(pronta);
        if (i.Bilhete && string.IsNullOrEmpty(bilhete)) return Task.FromResult<string?>(null);
        // Task.Run: o download nunca termina antes do GetOrAdd guardar a tarefa; quem tira a entrada é o finally do próprio Baixar
        return _baixando.GetOrAdd(sha, _ => Task.Run(() => Baixar(sha, i.Bilhete ? bilhete : null)));
    }

    /// <summary>
    /// O pacote (<c>.pack</c>, até 4 MB) da insígnia, baixado com o <paramref name="bilhete"/> da conta quando a insígnia é de bilhete; os bytes só valem se o SHA-256 bater com o do catálogo assinado.
    /// Não guarda em disco (o app guarda só a arte pronta): quem chama usa e solta. Nulo em qualquer falha (sem rede, 403, pacote que não confere ou grande demais).
    /// </summary>
    public async Task<byte[]?> PacoteAsync(InsigniaDoCatalogo i, string? bilhete, CancellationToken cancelar = default)
    {
        if (i.PacoteSha is not { } sha || i.PacoteTamanho <= 0) return null;
        if (i.Bilhete && string.IsNullOrEmpty(bilhete)) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_base}/pacotes/{sha}.pack");
            if (i.Bilhete) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bilhete);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancelar);
            if (resp.StatusCode != HttpStatusCode.OK) { Log.Info($"[insignias] pacote {sha[..8]}: o servidor respondeu {(int)resp.StatusCode}"); return null; }
            var bytes = await Ler(resp, PacoteDeInsignia.LimiteBytes, cancelar);
            if (bytes == null || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha, StringComparison.OrdinalIgnoreCase)) return null;
            return bytes;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return null; }
    }

    string CaminhoDe(string sha) => Path.Combine(_pasta, sha + ".webp");

    async Task<string?> Baixar(string sha, string? bilhete)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_base}/miniaturas/{sha}.webp");
            if (!string.IsNullOrEmpty(bilhete)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bilhete);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            if (resp.StatusCode != HttpStatusCode.OK) { Log.Info($"[insignias] miniatura {sha[..8]}: o servidor respondeu {(int)resp.StatusCode}"); return null; }
            var bytes = await Ler(resp, MiniaturaMaxima);
            if (bytes == null || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha, StringComparison.OrdinalIgnoreCase)) return null;
            var destino = CaminhoDe(sha);
            Gravar(destino, bytes);
            Podar(destino);
            return destino;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException) { return null; }
        finally { _baixando.TryRemove(sha, out _); }
    }

    /// <summary>Grava num arquivo temporário e renomeia: o leitor nunca vê um arquivo pela metade.</summary>
    static void Gravar(string destino, byte[] bytes)
    {
        var tmp = destino + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, destino, overwrite: true);
    }

    /// <summary>Mantém no máximo <see cref="ArquivosNoCache"/> miniaturas (as mais recentes ficam); só mexe nos <c>.webp</c> desta pasta.</summary>
    void Podar(string manter)
    {
        try
        {
            var todos = new DirectoryInfo(_pasta).GetFiles("*.webp");
            if (todos.Length <= ArquivosNoCache) return;
            foreach (var f in todos.Where(f => f.FullName != manter).OrderBy(f => f.LastAccessTimeUtc > f.LastWriteTimeUtc ? f.LastAccessTimeUtc : f.LastWriteTimeUtc).Take(todos.Length - ArquivosNoCache))
                try { f.Delete(); } catch (IOException) { }
        }
        catch (IOException) { }
    }

    /// <summary>Lê o corpo com teto, mesmo que o servidor não diga o tamanho. Nulo se passar do teto.</summary>
    static async Task<byte[]?> Ler(HttpResponseMessage resp, int teto, CancellationToken cancelar = default)
    {
        if (resp.Content.Headers.ContentLength > teto) return null;
        await using var s = await resp.Content.ReadAsStreamAsync(cancelar);
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        int n;
        while ((n = await s.ReadAsync(buf, cancelar)) > 0) { ms.Write(buf, 0, n); if (ms.Length > teto) return null; }
        return ms.ToArray();
    }
}
