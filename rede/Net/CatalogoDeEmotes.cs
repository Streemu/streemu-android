using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Streemu.Net;

// O catálogo de emotes (spec 061, 5 e 6): modelo, leitura tolerante, quem resolve um código e a conferência da imagem. C# puro, sem janela nem disco, para o Android usar o mesmo arquivo.
// Nome de emote de grupo nunca vai a log nem telemetria: só contagens.

/// <summary>Ativo: no menu e nas mensagens. Retirado: só nas mensagens. Bloqueado: o código, sempre.</summary>
public enum EstadoDoEmote { Ativo, Retirado, Bloqueado }

/// <summary>Os quatro PNG de um emote (spec 061, 6.1): parado grande e pequeno, tira animada grande e pequena.</summary>
public enum ParteDoEmote { G, P, Ga, Pa }

/// <param name="Grupo">O id do grupo de onde veio; nulo = global.</param>
public sealed record Emote(string Nome, string Id, EstadoDoEmote Estado = EstadoDoEmote.Ativo, int Quadros = 0, int Ms = 0, string? Grupo = null)
{
    public bool Animado => Quadros > 1;
    public bool DeGrupo => Grupo != null;
}

/// <summary>As regras que valem para todo catálogo, mensagem e imagem.</summary>
public static partial class RegrasDeEmotes
{
    public const int MaximoPorMensagem = 10, MaximoNoCatalogo = 500, MaximoDeQuadros = 30, MsMinimo = 33, MsMaximo = 200;

    /// <summary>Começa com letra para um horário (<c>10:30:45</c>) não virar emote.</summary>
    [GeneratedRegex(@"\A[a-z][a-z0-9_]{1,19}\z")] private static partial Regex Nome();
    [GeneratedRegex(@"\A[0-9a-f]{32}\z")] private static partial Regex Id();

    public static bool NomeValido(string? nome) => nome != null && Nome().IsMatch(nome);
    public static bool IdValido(string? id) => id != null && Id().IsMatch(id);

    /// <summary>O nome da parte no endereço e no cache (<c>g</c>, <c>p</c>, <c>ga</c>, <c>pa</c>).</summary>
    public static string NomeDaParte(ParteDoEmote parte) => parte switch { ParteDoEmote.G => "g", ParteDoEmote.P => "p", ParteDoEmote.Ga => "ga", _ => "pa" };
    public static ParteDoEmote? Parte(string? nome) => nome switch { "g" => ParteDoEmote.G, "p" => ParteDoEmote.P, "ga" => ParteDoEmote.Ga, "pa" => ParteDoEmote.Pa, _ => null };
    public static bool Animada(ParteDoEmote parte) => parte is ParteDoEmote.Ga or ParteDoEmote.Pa;
    public static int Lado(ParteDoEmote parte) => parte is ParteDoEmote.G or ParteDoEmote.Ga ? 192 : 96;
    public static int Teto(ParteDoEmote parte) => parte switch { ParteDoEmote.G => 96 * 1024, ParteDoEmote.P => 32 * 1024, ParteDoEmote.Ga => 512 * 1024, _ => 160 * 1024 };

    /// <summary>
    /// A conferência antes de desenhar (spec 061, 6.4, item 4): tamanho do arquivo, estrutura de PNG inteira (nada truncado nem sobrando depois do fim), sem APNG e a medida igual a quadros × lado.
    /// Os pixels não são decodificados aqui. Nunca lança.
    /// </summary>
    public static bool ConferirPng(ReadOnlySpan<byte> b, ParteDoEmote parte, int quadros)
    {
        if (b.Length > Teto(parte) || b.Length < 8 || !b[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return false;
        if (Animada(parte) && quadros is < 2 or > MaximoDeQuadros) return false;
        long lado = Lado(parte), largura = Animada(parte) ? lado * quadros : lado, i = 8, dados = 0;
        while (i + 12 <= b.Length)
        {
            var cabeca = b.Slice((int)i, 8);
            long tamanho = BinaryPrimitives.ReadUInt32BigEndian(cabeca), fim = i + 12 + tamanho;
            if (fim > b.Length) return false;
            var tipo = cabeca[4..];
            if (i == 8)
            {
                if (!tipo.SequenceEqual("IHDR"u8) || tamanho != 13) return false;
                var ihdr = b.Slice(16, 8);
                if (BinaryPrimitives.ReadUInt32BigEndian(ihdr) != largura || BinaryPrimitives.ReadUInt32BigEndian(ihdr[4..]) != lado) return false;
            }
            else if (tipo.SequenceEqual("IHDR"u8) || tipo.SequenceEqual("acTL"u8)) return false;
            if (tipo.SequenceEqual("IDAT"u8)) dados += tamanho;
            if (tipo.SequenceEqual("IEND"u8)) return tamanho == 0 && fim == b.Length && dados > 0;
            i = fim;
        }
        return false;
    }
}

/// <summary>Uma lista de emotes com a versão do servidor. A ordem é a do menu.</summary>
public sealed record CatalogoDeEmotes(int Versao, IReadOnlyList<Emote> Emotes)
{
    /// <summary>A que veio dentro do app.</summary>
    public static CatalogoDeEmotes Reserva { get; } = new(EmotesDaReserva.Versao, EmotesDaReserva.Lista);

    /// <summary>
    /// Lê o JSON de <c>GET /emotes/catalogo</c> ou <c>GET /grupos/&lt;id&gt;/emotes</c>. Nulo = não serve (torto, <c>formato</c> desconhecido ou, nos globais, <c>versao</c> 0): quem chama fica com o último bom.
    /// Item torto é pulado e o resto vale. Com catálogo bom, ele é a lista inteira.
    /// </summary>
    /// <param name="grupo">O id do grupo; nulo = os globais.</param>
    public static CatalogoDeEmotes? Ler(string? json, string? grupo = null)
    {
        if (json == null) return null;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject raiz || Inteiro(raiz, "formato") != 1) return null;
            if (Inteiro(raiz, "versao") is not { } versao || versao < (grupo == null ? 1 : 0) || raiz["emotes"] is not JsonArray itens) return null;
            var emotes = new List<Emote>();
            var vistos = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in itens)
            {
                if (emotes.Count >= RegrasDeEmotes.MaximoNoCatalogo) break;
                try { if (item is JsonObject o && LerItem(o, grupo) is { } e && vistos.Add(e.Nome)) emotes.Add(e); }
                catch (ArgumentException) { } // chave repetida num item: cai só ele
            }
            return new CatalogoDeEmotes(versao, emotes);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return null; } // chave repetida estoura só na leitura
    }

    static Emote? LerItem(JsonObject o, string? grupo)
    {
        string? nome = Texto(o, "nome"), id = Texto(o, "id");
        if (!RegrasDeEmotes.NomeValido(nome) || !RegrasDeEmotes.IdValido(id)) return null;
        int quadros = 0, ms = 0;
        if (o["quadros"] != null || o["ms"] != null)
        {
            if (Inteiro(o, "quadros") is not { } q || Inteiro(o, "ms") is not { } t || q is < 2 or > RegrasDeEmotes.MaximoDeQuadros || t is < RegrasDeEmotes.MsMinimo or > RegrasDeEmotes.MsMaximo) return null;
            (quadros, ms) = (q, t);
        }
        var estado = Texto(o, "estado") switch { "ativo" => EstadoDoEmote.Ativo, "bloqueado" => EstadoDoEmote.Bloqueado, _ => EstadoDoEmote.Retirado };
        return new Emote(nome!, id!, estado, quadros, ms, grupo);
    }

    static string? Texto(JsonObject o, string chave) => o[chave] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static int? Inteiro(JsonObject o, string chave) => o[chave] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out int n) ? n : null;
}

/// <summary>Os emotes de um grupo, com o nome que o menu mostra.</summary>
public sealed record GrupoDeEmotes(string Id, string Nome, CatalogoDeEmotes Catalogo);

/// <summary>Quem sabe dizer o que um código <c>:nome:</c> é. <paramref name="id"/> é o que veio na mensagem (spec 061, 6.6), se veio.</summary>
public interface IResolvedorDeEmotes
{
    Emote? Achar(string nome, string? id = null);
}

/// <summary>
/// O que vale numa live: os globais e os catálogos dos grupos em comum. Global primeiro; dois grupos com o mesmo nome e imagens diferentes = nenhum, salvo se a mensagem disser o id.
/// Imutável: catálogo novo é um conjunto novo, então quem está desenhando não vê a lista mudar no meio.
/// </summary>
public sealed class ConjuntoDeEmotes : IResolvedorDeEmotes
{
    /// <summary>Só a lista embutida, sem grupo nenhum.</summary>
    public static ConjuntoDeEmotes Reserva { get; } = new(CatalogoDeEmotes.Reserva);

    readonly Dictionary<string, Emote> _globais = new(StringComparer.Ordinal), _porId = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<Emote>> _doGrupo = new(StringComparer.Ordinal);

    public ConjuntoDeEmotes(CatalogoDeEmotes globais, IReadOnlyList<GrupoDeEmotes>? grupos = null)
    {
        Globais = globais;
        Grupos = grupos ?? [];
        foreach (var e in globais.Emotes) { _globais.TryAdd(e.Nome, e); _porId.TryAdd(e.Id, e); }
        foreach (var grupo in Grupos)
            foreach (var e in grupo.Catalogo.Emotes)
            {
                if (!_doGrupo.TryGetValue(e.Nome, out var mesmoNome)) _doGrupo[e.Nome] = mesmoNome = [];
                mesmoNome.Add(e);
                _porId.TryAdd(e.Id, e);
            }
        MenuDosGlobais = [.. globais.Emotes.Where(e => e.Estado == EstadoDoEmote.Ativo)];
        MenuDosGrupos = [.. Grupos
            .Select(g => (Grupo: g, Emotes: (IReadOnlyList<Emote>)[.. g.Catalogo.Emotes.Where(e => e.Estado == EstadoDoEmote.Ativo && Achar(e.Nome)?.Id == e.Id && !_globais.ContainsKey(e.Nome))]))
            .Where(g => g.Emotes.Count > 0)];
    }

    public CatalogoDeEmotes Globais { get; }
    public IReadOnlyList<GrupoDeEmotes> Grupos { get; }
    public IReadOnlyList<Emote> MenuDosGlobais { get; }
    /// <summary>Uma seção por grupo com o que escolher; grupo sem nada no menu não aparece.</summary>
    public IReadOnlyList<(GrupoDeEmotes Grupo, IReadOnlyList<Emote> Emotes)> MenuDosGrupos { get; }
    /// <summary>Tudo o que o menu oferece, na ordem, um por nome.</summary>
    public IEnumerable<Emote> Menu => MenuDosGlobais.Concat(MenuDosGrupos.SelectMany(g => g.Emotes)).DistinctBy(e => e.Nome);
    /// <summary>Todos os conhecidos, também os retirados e bloqueados.</summary>
    public IEnumerable<Emote> Todos => Globais.Emotes.Concat(Grupos.SelectMany(g => g.Catalogo.Emotes));
    public Emote? PorId(string id) => _porId.GetValueOrDefault(id);

    public Emote? Achar(string nome, string? id = null)
    {
        // o global manda, até bloqueado: aí o código aparece e o de um grupo não toma o lugar
        if (_globais.TryGetValue(nome, out var global)) return global.Estado == EstadoDoEmote.Bloqueado ? null : global;
        if (!_doGrupo.TryGetValue(nome, out var candidatos)) return null;
        if (id != null) return candidatos.FirstOrDefault(e => e.Id == id) is { Estado: not EstadoDoEmote.Bloqueado } certo ? certo : null;
        Emote? unico = null;
        foreach (var e in candidatos)
        {
            if (e.Estado == EstadoDoEmote.Bloqueado) continue;
            if (unico != null && unico.Id != e.Id) return null; // melhor nenhuma imagem que a errada
            unico = e;
        }
        return unico;
    }
}
