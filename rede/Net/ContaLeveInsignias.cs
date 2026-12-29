using System.Net;
using System.Text.Json.Nodes;
using Streemu.Util;

namespace Streemu.Net;

/// <summary>
/// O fichário de uma conta (própria ou de um amigo) como o servidor devolve: as insígnias que ela tem, a que está em uso, o nível e os bilhetes (credenciais de 10 minutos para baixar a arte).
/// <see cref="Xp"/> só existe na conta própria e liberada para a interface nova (spec 053): o app mostra o que vem, não decide quem ganha XP.
/// </summary>
public sealed record FicharioDaConta(
    IReadOnlyList<string> Insignias, string? EmUso, int NivelConta, ProgressoDeNivel? Xp, double FracaoConta,
    IReadOnlyDictionary<string, int> Niveis, IReadOnlyDictionary<string, string> Bilhetes, bool Liberada = false, bool Esconder = false)
{
    public bool Vazio => Insignias.Count == 0 && Xp == null && NivelConta == 0;

    /// <summary>As insígnias que a conta ganhou e ainda não viu (<c>novas</c> do <c>GET /conta/insignia</c>, do mais antigo ao mais novo; só as que ela tem). Só vem da rede: não vai para o disco, para uma revelação já vista não voltar.</summary>
    public IReadOnlyList<string> Novas { get; init; } = Array.Empty<string>();
    /// <summary>O destaque escolhido (até <see cref="ContaLeve.DestaqueMaximo"/> ids, na ordem).</summary>
    public IReadOnlyList<string> Destaque { get; init; } = Array.Empty<string>();
    /// <summary>A moldura escolhida de cada insígnia (<c>molduras</c>): 0 = sem moldura; ausente = a do nível.</summary>
    public IReadOnlyDictionary<string, int> Molduras { get; init; } = new Dictionary<string, int>();
    /// <summary>Tipo, cor e nome do fichário que a conta escolheu (<c>visual</c>); nulo = padrão.</summary>
    public VisualDoFichario? Visual { get; init; }
    /// <summary>A cor do nome da própria conta (<c>cor</c> do <c>GET /conta/insignia</c>); nulo = padrão. O app só desenha as que conhece.</summary>
    public string? Cor { get; init; }
    /// <summary>O Ateliê (spec 057), só na própria conta; nulo = sem Ateliê (a entrada some). Só vem da rede: não vai para o disco, para o saldo e a liberação nunca serem de ontem.</summary>
    public AtelieDaConta? Atelie { get; init; }
    /// <summary>O acabamento (1 a 3) que um amigo veste em cada insígnia (<c>acabamentos</c> do fichário dele).</summary>
    public IReadOnlyDictionary<string, int> Acabamentos { get; init; } = new Dictionary<string, int>();
    /// <summary>Quantas vezes a própria conta ganhou cada insígnia (<c>copias</c>); só o fichário próprio.</summary>
    public IReadOnlyDictionary<string, int> Copias { get; init; } = new Dictionary<string, int>();
    /// <summary>Quando a própria conta ganhou cada insígnia (<c>desde</c>, ISO 8601); só o fichário próprio.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> Desde { get; init; } = new Dictionary<string, DateTimeOffset>();

    /// <summary>Os <c>itens</c> crus que o servidor diz que a conta tem (cor também é item), sem o filtro do catálogo nem dos bilhetes: é o que decide o que da ordem pode subir. Nulo sem o campo. Só da rede, não vai para o disco.</summary>
    public IReadOnlyList<string>? Posse { get; init; }
    /// <summary>A resposta trouxe o campo <c>ordem</c>: o servidor guarda a ordem desta conta (chave ausente = servidor antigo ou conta não liberada). Só da rede, não vai para o disco: o guardado nunca pode valer como "o servidor disse".</summary>
    public bool OrdemNaConta { get; init; }
    /// <summary>A ordem guardada na conta; com <see cref="OrdemNaConta"/>, nulo = nunca guardou e lista (mesmo vazia) = vale.</summary>
    public IReadOnlyList<string>? Ordem { get; init; }

    /// <summary>O acabamento (0 a 3) com que esta conta mostra a insígnia: o em uso no Ateliê (a própria) ou o que veio no fichário do amigo.</summary>
    public int AcabamentoDe(string id) => Atelie != null ? (Atelie.Cartas.TryGetValue(id, out var c) ? c.EmUso : 0) : Acabamentos.GetValueOrDefault(id);

    /// <summary>
    /// Lê a resposta de <c>GET /conta/insignia</c> (a própria; as insígnias são os ids que têm bilhete, ou os <c>itens</c> que o catálogo conhece) ou de <c>GET /conta/&lt;id&gt;/fichario</c> (de um amigo; vem <c>insignias</c>,
    /// <c>em_uso</c>, <c>nc</c>, <c>niveis</c>). Campo torto ou ausente vira vazio, nunca exceção. <paramref name="idsDoCatalogo"/> (opcional) ordena e filtra os <c>itens</c> da própria conta: cor do nome também é item.
    /// </summary>
    public static FicharioDaConta? DoJson(JsonObject? j, IReadOnlyCollection<string>? idsDoCatalogo = null)
    {
        if (j == null) return null;
        var bilhetes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (j["bilhetes"] is JsonObject b)
            foreach (var (id, no) in b)
                if (JsonSeguro.Texto(no) is { Length: > 0 } t) bilhetes[id] = t;
        var niveis = new Dictionary<string, int>(StringComparer.Ordinal);
        if (j["niveis"] is JsonObject n)
            foreach (var (id, no) in n)
            {
                // a própria: {item: {nivel, fracao}}; o amigo: {item: nivel}
                var v = no is JsonObject o ? JsonSeguro.Inteiro(o["nivel"]) : JsonSeguro.Inteiro(no);
                if (v is > 0 and < 100000) niveis[id] = (int)v.Value;
            }
        List<string> ids;
        if (j["insignias"] is JsonArray amigo) ids = Textos(amigo);
        else if (bilhetes.Count > 0) ids = bilhetes.Keys.ToList();
        else if (j["itens"] is JsonArray itens) ids = idsDoCatalogo != null ? Textos(itens).Where(idsDoCatalogo.Contains).ToList() : Textos(itens); // sem catálogo ainda: sem filtro, para a insígnia em uso não sumir
        else ids = new();
        if (idsDoCatalogo is { Count: > 0 })
        {
            var ordem = idsDoCatalogo.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i, StringComparer.Ordinal);
            ids = ids.OrderBy(id => ordem.TryGetValue(id, out var i) ? i : int.MaxValue).ToList();
        }
        var emUso = JsonSeguro.Texto(j["em_uso"] ?? j["insignia"]);
        var nivelConta = (int)Math.Clamp(JsonSeguro.Inteiro(j["nivel_conta"]) ?? JsonSeguro.Inteiro(j["nc"]) ?? 0, 0, 100000);
        var fracao = Math.Clamp(JsonSeguro.Numero(j["fracao_conta"]) ?? 0, 0, 0.999);
        // insignias07: a chave por conta que o servidor manda só para a conta liberada (o Windows só liga fichário, nível e Mumu com ela); ausente = falso
        bool liberada = j["insignias07"] is JsonValue lv && lv.TryGetValue<bool>(out var l) && l;
        bool esconder = j["esconder"] is JsonValue ev && ev.TryGetValue<bool>(out var e) && e;
        var novas = j["novas"] is JsonArray na ? Textos(na).Where(ids.Contains).ToList() : new List<string>();
        var destaque = j["destaque"] is JsonArray da ? Textos(da).Where(ids.Contains).Take(ContaLeve.DestaqueMaximo).ToList() : new List<string>();
        var molduras = new Dictionary<string, int>(StringComparer.Ordinal);
        if (j["molduras"] is JsonObject mo)
            foreach (var (id, no) in mo)
                if (JsonSeguro.Inteiro(no) is >= 0 and <= ContaLeve.MolduraMaxima and var m) molduras[id] = (int)m;
        var visual = j["visual"] is JsonObject vo ? VisualDe(vo) : null;
        var acabamentos = new Dictionary<string, int>(StringComparer.Ordinal);
        if (j["acabamentos"] is JsonObject ac)
            foreach (var (id, no) in ac.Take(500))
                if (JsonSeguro.Inteiro(no) is >= 1 and <= 3 and var grau) acabamentos[id] = (int)grau;
        var copias = new Dictionary<string, int>(StringComparer.Ordinal);
        if (j["copias"] is JsonObject cp)
            foreach (var (id, no) in cp.Take(500))
                if (JsonSeguro.Inteiro(no) is >= 0 and <= 99999 and var q) copias[id] = (int)q;
        var desde = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        if (j["desde"] is JsonObject de)
            foreach (var (id, no) in de.Take(500))
                if (JsonSeguro.Texto(no) is { Length: <= 40 } t && DateTimeOffset.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var quando)) desde[id] = quando;
        var posse = j["itens"] is JsonArray pa ? Textos(pa) : null;
        // os três estados do campo "ordem": ausente, null (nunca guardou) e lista; valor de outro tipo conta como ausente, para nunca apagar a ordem do aparelho
        bool temOrdem = j.TryGetPropertyValue("ordem", out var noOrdem) && (noOrdem == null || noOrdem is JsonArray);
        var guardada = temOrdem && noOrdem is JsonArray oa ? IdsDaOrdem(oa) : null;
        return new FicharioDaConta(ids, emUso != null && ids.Contains(emUso) ? emUso : null, nivelConta, ProgressoDeNivel.DoJson(j), fracao, niveis, bilhetes, liberada, esconder)
        { Novas = novas, Destaque = destaque, Molduras = molduras, Visual = visual, Cor = Curto(j["cor"], 40), Atelie = AtelieDaConta.DoJson(j["atelie"]), Acabamentos = acabamentos, Copias = copias, Desde = desde, Posse = posse, OrdemNaConta = temOrdem, Ordem = guardada };
    }

    // o valor de um enfeite que este app ainda não conhece é guardado como veio: ao salvar o fichário ele volta igual, sem apagar o que a pessoa escolheu no PC
    internal static VisualDoFichario? VisualDe(JsonObject vo) => OuNulo(new VisualDoFichario(Curto(vo["tipo"], 20), Curto(vo["cor"], 20), Curto(vo["nome"], ContaLeve.NomeDoFicharioMaximo),
        Curto(vo["bolso"], 20), Curto(vo["pingente"], 20), Curto(vo["fonte"], 20)));
    internal static VisualDoFichario? OuNulo(VisualDoFichario v) => v == new VisualDoFichario(null, null, null) ? null : v;
    static string? Curto(JsonNode? no, int max) => JsonSeguro.Texto(no) is { Length: > 0 } t && t.Length <= max && !t.Any(char.IsControl) ? t : null;

    /// <summary>
    /// O que vai para o disco (sem os bilhetes, que vencem em 10 minutos): volta pelo <see cref="DoJson"/>. Serve para a tela abrir já com o último fichário conhecido quando não há rede.
    /// </summary>
    public JsonObject ParaJson()
    {
        var j = new JsonObject
        {
            ["insignias"] = new JsonArray(Insignias.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
            ["em_uso"] = EmUso, ["nivel_conta"] = NivelConta, ["fracao_conta"] = FracaoConta, ["insignias07"] = Liberada, ["esconder"] = Esconder,
            ["niveis"] = new JsonObject(Niveis.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))),
        };
        j["destaque"] = new JsonArray(Destaque.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
        j["molduras"] = new JsonObject(Molduras.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value))));
        if (Visual != null) j["visual"] = new JsonObject { ["tipo"] = Visual.Tipo, ["cor"] = Visual.Cor, ["nome"] = Visual.Nome, ["bolso"] = Visual.Bolso, ["pingente"] = Visual.Pingente, ["fonte"] = Visual.Fonte };
        if (Cor != null) j["cor"] = Cor;
        if (Copias.Count > 0) j["copias"] = new JsonObject(Copias.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value))));
        if (Desde.Count > 0) j["desde"] = new JsonObject(Desde.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture)))));
        if (Xp != null) j["xp_conta"] = new JsonObject { ["atual"] = Xp.Atual, ["proximo"] = Xp.Proximo, ["total"] = Xp.Total };
        return j;
    }

    internal static List<string> TextosDe(JsonArray a) => Textos(a);

    internal static List<string> IdsDaOrdem(JsonArray a) => a.Select(JsonSeguro.Texto).OfType<string>().Where(ContaLeve.IdDeInsignia).Distinct().Take(OrdemDoFichario.Teto).ToList();

    static List<string> Textos(JsonArray a)
    {
        var lista = new List<string>();
        foreach (var x in a.Take(500)) if (JsonSeguro.Texto(x) is { Length: > 0 and <= 40 } t && !lista.Contains(t)) lista.Add(t);
        return lista;
    }
}

/// <summary>O tipo (capa), a cor, o nome e, do Ateliê, o bolso, o pingente e a fonte da etiqueta do fichário (campos nulos = padrão). Os ids são os do servidor; as cores reais ficam no app.</summary>
public sealed record VisualDoFichario(string? Tipo, string? Cor, string? Nome, string? Bolso = null, string? Pingente = null, string? Fonte = null)
{
    /// <summary>
    /// O que gravar quando a tela manda o visual inteiro: do <paramref name="pedido"/> só o que difere do <paramref name="mostrado"/>; o resto fica como está <paramref name="agora"/> na conta.
    /// O tipo, a cor e o nome o servidor troca sempre; os enfeites ausentes ele mantém, então só vão os que mudaram.
    /// </summary>
    public static (string? Tipo, string? Cor, string? Nome, IReadOnlyDictionary<string, string?> Enfeites) SoOQueMudou(VisualDoFichario? mostrado, VisualDoFichario pedido, VisualDoFichario? agora)
    {
        static bool Mudou(string lugar, string? antes, string? novo)
        {
            string? SemPadrao(string? v) => EnfeitesConhecidos.EhPadrao(lugar, v) ? null : v;
            return SemPadrao(antes) != SemPadrao(novo);
        }
        var enfeites = new Dictionary<string, string?>();
        if (Mudou("bolso", mostrado?.Bolso, pedido.Bolso)) enfeites["bolso"] = pedido.Bolso;
        if (Mudou("pingente", mostrado?.Pingente, pedido.Pingente)) enfeites["pingente"] = pedido.Pingente;
        if (Mudou("fonte", mostrado?.Fonte, pedido.Fonte)) enfeites["fonte"] = pedido.Fonte;
        return (Mudou("capa", mostrado?.Tipo, pedido.Tipo) ? pedido.Tipo : agora?.Tipo, mostrado?.Cor != pedido.Cor ? pedido.Cor : agora?.Cor, mostrado?.Nome != pedido.Nome ? pedido.Nome : agora?.Nome, enfeites);
    }
}

public sealed partial class ContaLeve
{
    /// <summary>Quantas insígnias cabem no destaque (o mesmo do servidor).</summary>
    public const int DestaqueMaximo = 3;
    /// <summary>A maior moldura (nível 17, o Lendário); 0 = sem moldura.</summary>
    public const int MolduraMaxima = 17;
    /// <summary>Quantas insígnias o servidor aceita marcar como vistas de uma vez.</summary>
    public const int VistasPorPedido = 50;
    public const int NomeDoFicharioMaximo = 24;

    /// <summary>
    /// O fichário da conta (<c>GET /conta/insignia</c>) ou, com <paramref name="deConta"/> (id <c>c-…</c>), o de um amigo de um grupo em comum (<c>GET /conta/&lt;id&gt;/fichario</c>).
    /// Nulo em qualquer falha (sem conta, sem rede, 404 do amigo, servidor antigo): quem chama mostra o que já tem guardado e não avisa erro. Não lança; roda fora da thread da tela.
    /// </summary>
    public async Task<FicharioDaConta?> FicharioAsync(string? deConta = null, IReadOnlyCollection<string>? idsDoCatalogo = null) => (await FicharioDetalhadoAsync(deConta, idsDoCatalogo)).Fichario;

    /// <summary>
    /// Como <see cref="FicharioAsync"/>, mas diz por que não veio: <c>Indisponivel</c> = o servidor respondeu e recusou (404, 429, 403, 400 ou id torto: o amigo não está num grupo em comum, ou há limite de consultas);
    /// falso com fichário nulo = sem rede, sessão ou erro do servidor.
    /// </summary>
    public async Task<(FicharioDaConta? Fichario, bool Indisponivel)> FicharioDetalhadoAsync(string? deConta = null, IReadOnlyCollection<string>? idsDoCatalogo = null)
    {
        try
        {
            if (deConta != null && !IdDeConta(deConta)) return (null, true);
            var caminho = deConta == null ? "/conta/insignia" : $"/conta/{deConta}/fichario";
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Get, caminho, null);
            if (texto != null) return (null, false);
            if (st != HttpStatusCode.OK) return (null, st is HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest);
            return (FicharioDaConta.DoJson(j, idsDoCatalogo), false);
        }
        catch (Exception e) { Log.Info("[insignias] ler fichário: " + e.GetType().Name); return (null, false); }
    }

    /// <summary>Escolhe (ou, com nulo, tira) a insígnia que os amigos veem (<c>POST /conta/insignia</c>). O servidor só aceita insígnia que a conta tem. Ok ou a frase para mostrar.</summary>
    public async Task<(bool Ok, string? Texto)> EscolherInsigniaAsync(string? insignia)
    {
        try
        {
            if (insignia != null && (insignia.Length is 0 or > 40 || insignia.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch == '-')))) return (false, TextoGenerico);
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, "/conta/insignia", new JsonObject { ["insignia"] = insignia, ["esconder"] = false }); // escolher é mostrar: sem isto, quem tinha "esconder" ligado na conta escolheria e a insígnia seguiria escondida (como o Windows)
            if (texto != null) return (false, texto);
            if (st == HttpStatusCode.OK && j?["erro"] == null) return (true, null);
            return (false, JsonSeguro.Texto(j?["erro"]) switch
            {
                "item_indisponivel" => "Você ainda não tem essa insígnia.",
                _ => FraseDeGrupo(JsonSeguro.Texto(j?["erro"]), JsonSeguro.Texto(j?["texto"])),
            });
        }
        catch (Exception e) { Log.Info("[insignias] escolher: " + e.GetType().Name); return (false, TextoGenerico); }
    }

    /// <summary>"Nenhuma": esconde a insígnia dos amigos sem tirar a escolha (<c>{esconder:true}</c>, como o Windows). Ok ou a frase para mostrar.</summary>
    public async Task<(bool Ok, string? Texto)> EsconderInsigniaAsync()
    {
        try
        {
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, "/conta/insignia", new JsonObject { ["esconder"] = true });
            if (texto != null) return (false, texto);
            return st == HttpStatusCode.OK && j?["erro"] == null ? (true, null) : (false, FraseDeInsignia(j));
        }
        catch (Exception e) { Log.Info("[insignias] esconder: " + e.GetType().Name); return (false, TextoGenerico); }
    }

    internal static bool IdDeInsignia(string? id) => id is { Length: > 0 and <= 40 } && id.All(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch == '-');

    /// <summary>
    /// Avisa o servidor de que a pessoa já viu a revelação destas insígnias (<c>POST /conta/insignia/vista</c>, corpo <c>{itens:[ids]}</c>, 1 a 50). Devolve o que ainda é novo (o servidor responde <c>novas</c>).
    /// Falha (sem rede, rota ausente) é <c>Ok = false</c> sem frase: as insígnias seguem novas e a próxima leitura tenta de novo. Não lança.
    /// </summary>
    public async Task<(bool Ok, IReadOnlyList<string>? Novas, bool Permanente)> MarcarVistasAsync(IReadOnlyList<string> ids)
    {
        try
        {
            if (ids.Count is 0 or > VistasPorPedido || !ids.All(IdDeInsignia)) return (false, null, true);
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, "/conta/insignia/vista", new JsonObject { ["itens"] = new JsonArray(ids.Distinct().Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()) });
            if (texto != null || st != HttpStatusCode.OK || j?["erro"] != null) return (false, null, st == HttpStatusCode.BadRequest); // 400 nunca vai dar certo; rede, 404 (servidor antigo) e 5xx tentam de novo
            return (true, j?["novas"] is JsonArray n ? Textos(n) : null, false);
        }
        catch (Exception e) { Log.Info("[insignias] vistas: " + e.GetType().Name); return (false, null, false); }
    }

    /// <summary>Grava o destaque (<c>POST /conta/destaque</c>, <c>{insignias:[ids]}</c>, até 3; lista vazia limpa). Ok traz o destaque que o servidor guardou; senão a frase.</summary>
    public async Task<(bool Ok, string? Texto, IReadOnlyList<string>? Destaque)> DefinirDestaqueAsync(IReadOnlyList<string> ids)
    {
        try
        {
            if (ids.Count > DestaqueMaximo || ids.Distinct().Count() != ids.Count || !ids.All(IdDeInsignia)) return (false, TextoGenerico, null);
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, "/conta/destaque", new JsonObject { ["insignias"] = new JsonArray(ids.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()) });
            if (texto != null) return (false, texto, null);
            if (st == HttpStatusCode.OK && j?["erro"] == null) return (true, null, j?["destaque"] is JsonArray d ? Textos(d) : ids.ToList());
            return (false, FraseDeInsignia(j), null);
        }
        catch (Exception e) { Log.Info("[insignias] destaque: " + e.GetType().Name); return (false, TextoGenerico, null); }
    }

    /// <summary>
    /// Grava a ordem das insígnias do fichário (<c>POST /conta/fichario-ordem</c>, <c>{ordem:[ids]}</c>, até 500 sem repetir, só insígnias da conta; troca a lista inteira, vazia limpa).
    /// Só vale para a <paramref name="conta"/> dita: se a do aparelho já é outra, nada sai. Ok traz a ordem que o servidor guardou. Toda falha é silenciosa (quem chama guarda e reenvia); só "id que não é da conta" é dito à parte. Não lança.
    /// </summary>
    public async Task<EnvioDaOrdem> DefinirOrdemDoFicharioAsync(string conta, IReadOnlyList<string> ids)
    {
        try
        {
            if (ids.Count > OrdemDoFichario.Teto || ids.Distinct().Count() != ids.Count || !ids.All(IdDeInsignia)) return new(false);
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, "/conta/fichario-ordem", new JsonObject { ["ordem"] = new JsonArray(ids.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()) }, conta);
            if (texto != null) return new(false);
            // só vale como aceito com a lista na resposta: um 200 de página de login do Wi-Fi não pode limpar a pendência
            if (st == HttpStatusCode.OK && j?["erro"] == null && j?["ordem"] is JsonArray a) return new(true, FicharioDaConta.IdsDaOrdem(a));
            return new(false, ItemIndisponivel: JsonSeguro.Texto(j?["erro"]) == "item_indisponivel");
        }
        catch (Exception e) { Log.Info("[insignias] ordem do fichário: " + e.GetType().Name); return new(false); }
    }

    /// <summary>Escolhe a moldura de uma insígnia (<c>POST /conta/insignia</c>, <c>{moldura, moldura_de}</c>; <paramref name="moldura"/> nulo volta a acompanhar o nível, 0 é sem moldura). O servidor recusa acima do nível alcançado.</summary>
    public async Task<(bool Ok, string? Texto)> DefinirMolduraAsync(string insignia, int? moldura)
    {
        try
        {
            if (!IdDeInsignia(insignia) || moldura is < 0 or > MolduraMaxima) return (false, TextoGenerico);
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, "/conta/insignia", new JsonObject { ["moldura"] = moldura, ["moldura_de"] = insignia });
            if (texto != null) return (false, texto);
            return st == HttpStatusCode.OK && j?["erro"] == null ? (true, null) : (false, FraseDeInsignia(j));
        }
        catch (Exception e) { Log.Info("[insignias] moldura: " + e.GetType().Name); return (false, TextoGenerico); }
    }

    /// <summary>
    /// Grava o fichário (<c>POST /conta/fichario-visual</c>). O tipo, a cor e o nome vão sempre (o relay os troca, e nulo é o padrão). Do bolso, do pingente e da fonte só vai o que está em
    /// <paramref name="enfeites"/> (nulo = volta ao padrão): para o relay, ausente é "mantém", e é assim que a escolha feita no PC depois da última leitura não se perde. Ids são os do servidor (só letras minúsculas).
    /// </summary>
    public async Task<(bool Ok, string? Texto, VisualDoFichario? Visual)> DefinirVisualDoFicharioAsync(string? tipo, string? cor, string? nome, IReadOnlyDictionary<string, string?>? enfeites = null)
    {
        try
        {
            nome = string.IsNullOrWhiteSpace(nome) ? null : nome.Trim();
            bool idRuim(string? s) => s != null && (s.Length is 0 or > 20 || !s.All(char.IsAsciiLetterLower));
            if (idRuim(tipo) || idRuim(cor) || (enfeites?.Any(e => e.Key is not ("bolso" or "pingente" or "fonte") || idRuim(e.Value)) ?? false) || (nome != null && (nome.Length > NomeDoFicharioMaximo || nome.Any(char.IsControl)))) return (false, TextoGenerico, null);
            var corpo = new JsonObject { ["tipo"] = tipo, ["cor"] = cor, ["nome"] = nome };
            if (enfeites != null) foreach (var (lugar, valor) in enfeites) corpo[lugar] = valor;
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, "/conta/fichario-visual", corpo);
            if (texto != null) return (false, texto, null);
            if (st != HttpStatusCode.OK || j?["erro"] != null) return (false, FraseDeInsignia(j), null);
            // o visual que o servidor guardou vale (ele pode ter limpado ou ajustado algo); sem o campo na resposta, vale o que foi enviado
            var guardado = j?["visual"] is JsonObject vo ? FicharioDaConta.VisualDe(vo) : FicharioDaConta.OuNulo(new VisualDoFichario(tipo, cor, nome, enfeites?.GetValueOrDefault("bolso"), enfeites?.GetValueOrDefault("pingente"), enfeites?.GetValueOrDefault("fonte")));
            return (true, null, guardado);
        }
        catch (Exception e) { Log.Info("[insignias] visual do fichário: " + e.GetType().Name); return (false, TextoGenerico, null); }
    }

    /// <summary>A frase de um erro do servidor nas rotas do fichário (as do Windows); o texto do servidor serve de reserva.</summary>
    public static string FraseDeInsignia(JsonObject? j) => JsonSeguro.Texto(j?["erro"]) switch
    {
        "item_indisponivel" => "Você ainda não tem essa insígnia.",
        "moldura_nao_alcancada" => "Essa moldura ainda não foi alcançada. Escolha uma de nível menor.",
        "fichario_enfeite_invalido" => "Esse enfeite não está liberado para você. Escolha outro.",
        "fichario_tipo_invalido" => "Esse tipo de fichário não está liberado para você.",
        "fichario_cor_invalida" => "Essa cor de fichário não existe.",
        "fichario_nome_invalido" => "O nome do fichário pode ter até 24 caracteres, sem quebra de linha.",
        "muitos_pedidos" => "Muitos pedidos seguidos. Espere um minuto e tente de novo.",
        "nao_encontrado" => "Isso ainda não está liberado na sua conta.",
        var e => FraseDeGrupo(e, JsonSeguro.Texto(j?["texto"])),
    };

    static List<string> Textos(JsonArray a) => FicharioDaConta.TextosDe(a);

    static bool IdDeConta(string id) => id.Length == 14 && id.StartsWith("c-", StringComparison.Ordinal) && id.Skip(2).All(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch));
}
