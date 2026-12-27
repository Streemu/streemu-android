using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>
/// O visual público de uma pessoa: a insígnia em uso, a cor do nome, o nível dela e a moldura. Vem da sala no campo opcional
/// <c>vis</c> = <c>{ "ins", "nv", "mol", "cor", "nc", "est", "foto" }</c> (<c>nc</c> = nível da conta; <c>est</c> = <c>{f, e, p}</c>, o nome enfeitado da spec 057; <c>foto</c> = o id da foto da conta, spec 058) e o app só desenha; quem decide o que a pessoa mostra é o servidor.
/// Tolerante: campo ausente ou de tipo errado vira nulo (servidor novo nunca derruba a lista). Sem catálogo aqui: id válido é só o formato
/// (<c>^[a-z0-9-]{1,40}$</c>) e quem desenha ignora o que não conhece. Porte de app/Streemu/Net/VisualPublico.cs do Windows.
/// </summary>
public sealed record VisualPublico(string? Insignia, string? Cor, int? Nivel, int? Moldura, int? NivelConta = null, EstiloDoNome? Estilo = null, string? Foto = null)
{
    /// <summary>Quantos níveis cada faixa de moldura tem.</summary>
    const int NiveisPorFaixa = 4;
    static readonly string[] Faixas = ["cobre", "prata", "ouro", "ametista", "lendario"];

    /// <summary>Lê o <c>vis</c> de uma pessoa. Nulo se não existe, não é objeto ou não sobrou nada para desenhar; nunca lança.</summary>
    public static VisualPublico? Parse(JsonNode? no)
    {
        if (no is not JsonObject o) return null;
        string? ins = IdValido(Texto(o["ins"]));
        string? cor = IdValido(Texto(o["cor"]));
        int? nivel = Inteiro(o["nv"]) is { } n && n > 0 ? n : null;
        int? moldura = Inteiro(o["mol"]) is { } m && m >= 0 ? m : null; // 0 é "sem moldura" e vale
        int? nivelConta = Inteiro(o["nc"]) is { } c && c > 0 ? c : null;
        string? foto = FotoDaConta.IdValido(Texto(o["foto"])); // spec 058: o id da foto da conta
        var estilo = EstiloDoNome.DoJson(o["est"], "f", "e", "p");
        if (ins == null && cor == null && nivelConta == null && estilo == null && foto == null) return null; // nível e moldura sem insígnia não desenham nada
        return new VisualPublico(ins, cor, nivel, moldura, nivelConta, estilo, foto);
    }

    static string? Texto(JsonNode? no) => no is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    static int? Inteiro(JsonNode? no) => no is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    /// <summary>Id no formato do servidor: 1 a 40 de a-z, 0-9 e hífen.</summary>
    public static string? IdValido(string? id) => id is { Length: > 0 and <= 40 } && id.All(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch == '-') ? id : null;

    /// <summary>O nível que decide a moldura: o <c>mol</c> escolhido (0 = sem moldura), senão o <c>nv</c>, senão nenhum.</summary>
    public int NivelDaMoldura => Moldura ?? Nivel ?? 0;

    /// <summary>A faixa e o número dentro dela (1 a 4) da moldura, ou nulo sem moldura. 1-4 cobre, 5-8 prata, 9-12 ouro, 13-16 ametista, 17+ lendário (um desenho só, sempre o 1).</summary>
    public (string Faixa, int N)? FaixaDaMoldura => FaixaDoNivel(NivelDaMoldura);

    public static (string Faixa, int N)? FaixaDoNivel(int nivel)
    {
        if (nivel <= 0) return null;
        int faixa = Math.Min((nivel - 1) / NiveisPorFaixa, Faixas.Length - 1);
        string nome = Faixas[faixa];
        return (nome, nome == "lendario" ? 1 : (nivel - 1) % NiveisPorFaixa + 1);
    }
}
