using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>
/// Os enfeites do Ateliê que este app conhece (spec 057, seção 4): os valores de cada lugar e o nome que a pessoa lê, os mesmos de <c>relay/enfeites.js</c> e <c>web/src/enfeites-catalogo.ts</c>.
/// Porte do que há em <c>app/Streemu/Net/VisualPublico.cs</c> do Windows. Valor fora daqui some: nunca derruba a resposta.
/// A lista serve só para ler e nomear: o que a tela mostra é o que o servidor mandou no catálogo da própria conta.
/// </summary>
public static class EnfeitesConhecidos
{
    public static readonly IReadOnlyList<string> Lugares = ["capa", "bolso", "pingente", "fonte", "efeito", "placa"];

    // na ordem da tela; o primeiro de cada lugar é o padrão
    static readonly (string Lugar, (string Valor, string Nome)[] Pecas)[] Catalogo =
    [
        ("capa", [("couro", "Couro"), ("tecido", "Tecido"), ("fosco", "Fosco"), ("jeans", "Jeans remendado"), ("cortica", "Mural de cortiça"), ("matelasse", "Matelassê"), ("biblioteca", "Biblioteca"),
            ("vitral", "Vitral"), ("bosque", "Bosque"), ("fliperama", "Fliperama"), ("grimorio", "Grimório"), ("aurora", "Aurora"), ("relicario", "Relicário"), ("horizonte", "Horizonte")]),
        ("bolso", [("liso", "Liso"), ("leitoso", "Leitoso"), ("bolinhas", "Bolinhas"), ("listras", "Listras"), ("costurado", "Costurado"), ("glitter", "Glitter"), ("folhas", "Folhas"),
            ("perola", "Pérola"), ("vitral", "Vitral"), ("constelacao", "Constelação"), ("neon", "Neon"), ("prisma", "Prisma"), ("horizonte", "Horizonte")]),
        ("pingente", [("metal", "Metal"), ("patinha", "Patinha"), ("pipoca", "Pipoca"), ("estrela", "Estrela"), ("coracao", "Coração"), ("cogumelo", "Cogumelo"), ("lanterna", "Lanterna"),
            ("guizo", "Guizo"), ("vitral", "Vitral"), ("controle", "Controle"), ("lua", "Lua"), ("cristal", "Cristal")]),
        ("fonte", [("padrao", "Padrão"), ("livro", "Livro"), ("caderno", "Caderno"), ("carta", "Carta"), ("gibi", "Gibi"), ("terminal", "Terminal"), ("cartaz", "Cartaz"), ("conto", "Conto"), ("rabisco", "Rabisco")]),
        ("efeito", [("nenhum", "Nenhum"), ("contorno", "Contorno"), ("pop", "Pop"), ("costura", "Costura"), ("ouro", "Ouro"), ("neon", "Neon"), ("aurora", "Aurora"), ("aovivo", "Ao vivo"),
            ("estelar", "Estelar"), ("encanto", "Encanto"), ("horizonte", "Horizonte")]),
        ("placa", [("nenhuma", "Nenhuma"), ("xadrez", "Xadrez"), ("bolinhas", "Bolinhas"), ("cozinha", "Cozinha"), ("noite", "Noite"), ("bosque", "Bosque"), ("fogueira", "Fogueira"), ("vitral", "Vitral"),
            ("fliperama", "Fliperama"), ("aurora", "Aurora")]),
    ];

    /// <summary>Os valores do lugar (vazio se o lugar não existe), na ordem da tela.</summary>
    public static IReadOnlyList<string> Do(string lugar) => Pecas(lugar).Select(p => p.Valor).ToArray();

    static (string Valor, string Nome)[] Pecas(string? lugar)
    {
        foreach (var (l, pecas) in Catalogo) if (l == lugar) return pecas;
        return [];
    }

    public static bool Conhece(string lugar, string? valor) => valor != null && Pecas(lugar).Any(p => p.Valor == valor);

    /// <summary>O valor de quem não escolheu; nulo se o lugar não existe.</summary>
    public static string? Padrao(string lugar) => Pecas(lugar) is { Length: > 0 } p ? p[0].Valor : null;

    public static bool EhPadrao(string lugar, string? valor) => valor != null && Padrao(lugar) == valor;

    /// <summary>O lugar e o valor de um id (<c>lugar-valor</c>) conhecido; nulo se não conhece.</summary>
    public static (string Lugar, string Valor)? Partes(string? id)
    {
        if (id == null) return null;
        int i = id.IndexOf('-');
        if (i <= 0) return null;
        string lugar = id[..i], valor = id[(i + 1)..];
        return Conhece(lugar, valor) ? (lugar, valor) : null;
    }

    public static bool ConheceId(string? id) => Partes(id) != null;

    /// <summary>O nome que a pessoa lê; vazio se o app não conhece o id.</summary>
    public static string Nome(string? id) => Partes(id) is { } p ? Pecas(p.Lugar).First(x => x.Valor == p.Valor).Nome : "";

    public static string Titulo(string lugar) => lugar switch { "capa" => "Capa", "bolso" => "Bolso", "pingente" => "Pingente", "fonte" => "Fonte", "efeito" => "Efeito", "placa" => "Placa", _ => "" };
}

/// <summary>O nome enfeitado (spec 057, seção 6): fonte, efeito e placa; nulo = padrão. Nada escolhido = o objeto nem existe.</summary>
public sealed record EstiloDoNome(string? Fonte = null, string? Efeito = null, string? Placa = null)
{
    /// <summary>Lê de um objeto com as chaves dadas (<c>f,e,p</c> no <c>vis</c>; <c>fonte,efeito,placa</c> no Ateliê). Valor desconhecido ou padrão some; nada sobrou = nulo.</summary>
    public static EstiloDoNome? DoJson(JsonNode? no, string fonte = "fonte", string efeito = "efeito", string placa = "placa")
    {
        if (no is not JsonObject o) return null;
        static string? Ler(JsonNode? n, string lugar) =>
            n is JsonValue v && v.TryGetValue<string>(out var s) && EnfeitesConhecidos.Conhece(lugar, s) && !EnfeitesConhecidos.EhPadrao(lugar, s) ? s : null;
        var estilo = new EstiloDoNome(Ler(o[fonte], "fonte"), Ler(o[efeito], "efeito"), Ler(o[placa], "placa"));
        return estilo == new EstiloDoNome() ? null : estilo;
    }

    /// <summary>O valor de um dos três lugares do nome (o padrão quando não há escolha).</summary>
    public static string Valor(EstiloDoNome? e, string lugar) =>
        (lugar == "fonte" ? e?.Fonte : lugar == "efeito" ? e?.Efeito : e?.Placa) ?? EnfeitesConhecidos.Padrao(lugar) ?? "";

    /// <summary>O estilo com um lugar trocado; o padrão apaga a escolha. Nada sobrou = nulo.</summary>
    public static EstiloDoNome? Com(EstiloDoNome? e, string lugar, string valor)
    {
        e ??= new EstiloDoNome();
        string? v = EnfeitesConhecidos.EhPadrao(lugar, valor) ? null : valor;
        var novo = lugar switch { "fonte" => e with { Fonte = v }, "efeito" => e with { Efeito = v }, "placa" => e with { Placa = v }, _ => e };
        return novo == new EstiloDoNome() ? null : novo;
    }
}
