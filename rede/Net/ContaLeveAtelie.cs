using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Streemu.Util;

namespace Streemu.Net;

/// <summary>Um enfeite como o servidor o descreve: <see cref="Ganho"/> é <c>livre</c>, <c>sorteio</c>, <c>nivel:N</c>, <c>acabamentos:N</c>, <c>insignia:&lt;id&gt;</c> ou <c>responsaveis</c>; <see cref="Preco"/> em retalhos (nulo = não se costura).</summary>
public sealed record ItemDoAtelie(string Id, string Raridade, string Ganho, int? Preco, bool Tem)
{
    /// <summary>Como se chega à peça que falta, em poucas palavras (nunca um cadeado mudo); nulo se a pessoa já tem. <paramref name="nomeDaInsignia"/> só devolve nome de insígnia que o app conhece.</summary>
    public string? Caminho(Func<string, string?> nomeDaInsignia)
    {
        if (Tem) return null;
        int i = Ganho.IndexOf(':');
        string tipo = i < 0 ? Ganho : Ganho[..i], alvo = i < 0 ? "" : Ganho[(i + 1)..];
        if (tipo == "nivel") return "Nível " + alvo;
        if (tipo == "acabamentos") return alvo == "1" ? "1 especial" : alvo + " especiais";
        if (tipo == "insignia") return nomeDaInsignia(alvo) is { Length: > 0 } n ? "Com a " + n : "Com uma insígnia";
        if (Preco is { } p) return AtelieDaConta.FraseDosRetalhos(p);
        return "No embrulho";
    }
}

/// <summary>A escada de uma insígnia (spec 057, 3.1): passo (cópias + reforços), o maior acabamento liberado (0 a 3), o em uso, o passo do próximo e o preço do reforço (nulos = completa).</summary>
public sealed record CartaNoAtelie(int Passo, int Liberado, int EmUso, int? Proximo, int? Reforco)
{
    public static readonly IReadOnlyList<string> Acabamentos = ["Original", "Especial", "Prisma", "Estelar"];
}

/// <summary>O Ateliê da própria conta (chave <c>atelie</c> de <c>GET /conta/insignia</c>). Só da própria pessoa: nunca vai a amigo, ao disco nem ao log. Porte de app/Streemu/Net/ContaAtelie.cs do Windows.</summary>
public sealed record AtelieDaConta(int Retalhos, IReadOnlyList<ItemDoAtelie> Catalogo, IReadOnlyList<string> Novos, IReadOnlyDictionary<string, CartaNoAtelie> Cartas, EstiloDoNome? Nome)
{
    // "responsaveis" é o que o relay manda no lugar de um caminho que não pode contar (enfeite dado à mão); sem aceitá-lo a peça que a pessoa TEM sumiria da lista
    static readonly Regex GanhoValido = new(@"\A(?:livre|sorteio|responsaveis|nivel:[0-9]{1,4}|acabamentos:[0-9]{1,3}|insignia:[a-z0-9][a-z0-9._-]{0,47})\z", RegexOptions.CultureInvariant);
    static readonly Regex IdDeInsignia = new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant);
    static readonly string[] Raridades = ["comum", "incomum", "rara", "ultrarara", "unica"];

    public static string FraseDosRetalhos(int n) => n == 1 ? "1 retalho" : $"{n} retalhos";

    /// <summary>
    /// Lê o <c>atelie</c> com tolerância: enfeite, insígnia ou valor que este app não conhece some sem derrubar a resposta. Nulo = não é o Ateliê (relay antigo, conta sem a interface nova ou sem <c>retalhos</c>).
    /// </summary>
    public static AtelieDaConta? DoJson(JsonNode? no)
    {
        if (no is not JsonObject o || Inteiro(o["retalhos"]) is not { } retalhos) return null;
        var catalogo = new List<ItemDoAtelie>();
        var vistos = new HashSet<string>(StringComparer.Ordinal);
        if (o["catalogo"] is JsonArray lista)
            foreach (var item in lista.OfType<JsonObject>())
            {
                if (catalogo.Count >= 256 || JsonSeguro.Texto(item["id"]) is not { } id || !EnfeitesConhecidos.ConheceId(id) || !vistos.Add(id)) continue;
                if (JsonSeguro.Texto(item["raridade"]) is not { } raridade || !Raridades.Contains(raridade) || JsonSeguro.Texto(item["ganho"]) is not { } ganho || !GanhoValido.IsMatch(ganho)) continue;
                int? preco = Inteiro(item["preco"]) is { } p && p is >= 0 and <= 99999 ? p : null;
                catalogo.Add(new(id, raridade, ganho, preco, item["tem"] is JsonValue t && t.TryGetValue<bool>(out var tem) && tem));
            }
        var novos = o["novos"] is JsonArray n ? n.Select(JsonSeguro.Texto).OfType<string>().Where(EnfeitesConhecidos.ConheceId).Distinct().Take(64).ToList() : new List<string>();
        var cartas = new Dictionary<string, CartaNoAtelie>(StringComparer.Ordinal);
        if (o["cartas"] is JsonObject c)
            foreach (var (id, valor) in c)
            {
                if (cartas.Count >= 256 || !IdDeInsignia.IsMatch(id) || valor is not JsonObject v) continue;
                if (Inteiro(v["passo"]) is not { } passo || Inteiro(v["liberado"]) is not { } liberado) continue;
                liberado = Math.Clamp(liberado, 0, 3);
                int emUso = Math.Clamp(Inteiro(v["em_uso"]) ?? 0, 0, liberado);
                int? Opcional(string chave) => Inteiro(v[chave]) is { } x && x >= 0 ? Math.Min(x, 99999) : null;
                cartas[id] = new(Math.Clamp(passo, 0, 99999), liberado, emUso, Opcional("proximo"), Opcional("reforco"));
            }
        return new(Math.Clamp(retalhos, 0, 9_999_999), catalogo, novos, cartas, EstiloDoNome.DoJson(o["nome"]));
    }

    static int? Inteiro(JsonNode? no) => JsonSeguro.Inteiro(no) is { } l && l is >= int.MinValue and <= int.MaxValue ? (int)l : null;

    /// <summary>Um texto que muda quando algo que a tela mostra muda (o Ateliê não vai ao disco, então não entra na comparação pelo JSON do fichário).</summary>
    public string Assinatura() => string.Join(";",
        Retalhos, string.Join(",", Catalogo.Select(i => i.Id + (i.Tem ? "+" : "-") + i.Preco)), string.Join(",", Novos),
        string.Join(",", Cartas.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)), Nome?.ToString() ?? "");
}

/// <summary>A resposta de <c>POST /conta/atelie</c>: o Ateliê como ficou, ou a frase para mostrar. <see cref="PassoMudou"/> = a carta já tinha avançado (409): nada foi cobrado.
/// <see cref="Reler"/> = a tela pode estar velha (o servidor recusou, ou não respondeu e pode já ter cobrado): quem chama relê o fichário.</summary>
public sealed record ResultadoAtelie(bool Ok, string? Texto = null, AtelieDaConta? Atelie = null, bool PassoMudou = false, bool Reler = false);

public sealed partial class ContaLeve
{
    /// <summary>Quantos enfeites o servidor aceita marcar como vistos de uma vez.</summary>
    public const int EnfeitesVistosPorPedido = 50;

    /// <summary>Costura um enfeite com retalhos; o servidor confere preço, saldo e posse.</summary>
    public Task<ResultadoAtelie> CosturarEnfeiteAsync(string item) =>
        EnfeitesConhecidos.ConheceId(item) ? NoAtelieAsync(new JsonObject { ["acao"] = "costurar", ["item"] = item }) : PedidoRuim();

    /// <summary>Gasta retalhos em +1 passo da insígnia. <paramref name="passo"/> é o que a tela mostrava: se a carta já avançou, o servidor responde <c>passo_mudou</c> e não cobra.</summary>
    public Task<ResultadoAtelie> ReforcarAsync(string insignia, int passo) =>
        IdDeInsignia(insignia) && passo >= 0 ? NoAtelieAsync(new JsonObject { ["acao"] = "reforcar", ["insignia"] = insignia, ["passo"] = passo }) : PedidoRuim();

    /// <summary>Escolhe qual acabamento liberado a insígnia usa (0 = original).</summary>
    public Task<ResultadoAtelie> EscolherAcabamentoAsync(string insignia, int valor) =>
        IdDeInsignia(insignia) && valor is >= 0 and <= 3 ? NoAtelieAsync(new JsonObject { ["acao"] = "acabamento", ["insignia"] = insignia, ["valor"] = valor }) : PedidoRuim();

    /// <summary>Grava o nome enfeitado; os três campos vão sempre (o pedido troca tudo, nulo = padrão).</summary>
    public Task<ResultadoAtelie> EnfeitarNomeAsync(EstiloDoNome? nome) =>
        NoAtelieAsync(new JsonObject { ["acao"] = "nome", ["fonte"] = nome?.Fonte, ["efeito"] = nome?.Efeito, ["placa"] = nome?.Placa });

    /// <summary>Marca enfeites novos como vistos.</summary>
    public Task<ResultadoAtelie> MarcarEnfeitesVistosAsync(IReadOnlyList<string> itens) =>
        itens.Count is > 0 and <= EnfeitesVistosPorPedido && itens.All(EnfeitesConhecidos.ConheceId)
            ? NoAtelieAsync(new JsonObject { ["acao"] = "vistos", ["itens"] = new JsonArray(itens.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()) })
            : PedidoRuim();

    static Task<ResultadoAtelie> PedidoRuim() => Task.FromResult(new ResultadoAtelie(false, TextoGenerico));

    async Task<ResultadoAtelie> NoAtelieAsync(JsonObject corpo)
    {
        try
        {
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, "/conta/atelie", corpo);
            // sem resposta (ou com o prazo estourado) o servidor pode já ter gravado: não dá para dizer que nada mudou
            if (texto != null) return TemConta ? new(false, "Sem resposta do servidor. Confira antes de tentar de novo.", Reler: true) : new(false, texto);
            var erro = JsonSeguro.Texto(j?["erro"]);
            if (st == HttpStatusCode.OK && erro == null && AtelieDaConta.DoJson(j?["atelie"]) is { } atelie) return new(true, null, atelie);
            bool mudou = erro == "passo_mudou";
            // a frase do servidor já diz o que fazer (saldo, posse, escada completa)
            if (st != HttpStatusCode.OK && JsonSeguro.Texto(j?["texto"]) is { Length: > 0 and <= 200 } t && !t.Any(char.IsControl)) return new(false, t, PassoMudou: mudou, Reler: true);
            if (mudou) return new(false, "Essa insígnia já avançou. Confira e tente de novo.", PassoMudou: true, Reler: true);
            if (st == HttpStatusCode.NotFound) return new(false, "O servidor ainda não tem o Ateliê. Tente de novo mais tarde.");
            return new(false, TextoGenerico, Reler: true);
        }
        catch (Exception e) { Log.Info("[atelie] pedido: " + e.GetType().Name); return new(false, TextoGenerico); }
    }
}
