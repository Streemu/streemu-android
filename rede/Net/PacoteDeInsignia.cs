using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Streemu.Util;

namespace Streemu.Net;

/// <summary>
/// O pacote de uma insígnia (<c>.pack</c>, spec 043, seção 4; mesmo formato de <c>insignias-pacotes/pacote.js</c>): marca <c>SMP1</c>, tamanho do índice (uint32 little-endian), índice JSON e os arquivos um atrás do outro.
/// Só lê (o celular nunca monta pacote) e nunca confia: qualquer defeito dá nulo, sem exceção. Os arquivos ficam nos bytes recebidos (nada é copiado); <see cref="Posicao"/> diz onde cada um está.
/// <see cref="CamadasDaArteEstatica"/> escolhe, no manifesto, as camadas que empilhadas dão a carta parada, sem o motor de efeitos do PC (ver o comentário dela).
/// </summary>
public sealed class PacoteDeInsignia
{
    /// <summary>Tamanho máximo de um pacote (o mesmo do montador e do app Windows).</summary>
    public const int LimiteBytes = 4 * 1024 * 1024;
    const int MaximoDeArquivos = 64, MaximoDeCamadas = 12;
    static readonly Regex NomeValido = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    readonly Dictionary<string, (int Pos, int Tam)> _arquivos;

    /// <summary>Os bytes do pacote inteiro (as posições de <see cref="Posicao"/> são nele).</summary>
    public byte[] Bytes { get; }

    PacoteDeInsignia(byte[] bytes, Dictionary<string, (int, int)> arquivos) { Bytes = bytes; _arquivos = arquivos; }

    /// <summary>Lê o índice. Nulo se a marca é outra, o índice sai dos limites, um nome é torto ou repetido, ou um arquivo passa do fim.</summary>
    public static PacoteDeInsignia? Ler(byte[]? bytes)
    {
        try
        {
            if (bytes == null || bytes.Length < 8 || bytes.Length > LimiteBytes || Encoding.ASCII.GetString(bytes, 0, 4) != "SMP1") return null;
            long n = BitConverter.ToUInt32(bytes, 4); // little-endian no Android e no Windows
            if (!BitConverter.IsLittleEndian) n = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness((uint)n);
            if (n == 0 || 8 + n > bytes.Length) return null;
            if (JsonNode.Parse(Encoding.UTF8.GetString(bytes, 8, (int)n)) is not JsonObject raiz || raiz["arquivos"] is not JsonArray lista || lista.Count is 0 or > MaximoDeArquivos) return null;
            long baseDados = 8 + n, area = bytes.Length - baseDados;
            var saida = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            foreach (var no in lista)
            {
                if (no is not JsonObject a || JsonSeguro.Texto(a["nome"]) is not { } nome || !NomeValido.IsMatch(nome) || saida.ContainsKey(nome)) return null;
                if (JsonSeguro.Inteiro(a["pos"]) is not { } pos || JsonSeguro.Inteiro(a["tam"]) is not { } tam || pos < 0 || tam < 0 || pos > area || tam > area - pos) return null;
                saida[nome] = ((int)(baseDados + pos), (int)tam);
            }
            return new PacoteDeInsignia(bytes, saida);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Onde o arquivo está nos <see cref="Bytes"/> (posição e tamanho), ou nulo se o pacote não o tem.</summary>
    public (int Pos, int Tam)? Posicao(string nome) => _arquivos.TryGetValue(nome, out var p) ? p : null;

    /// <summary>O texto do <c>manifest.json</c> como objeto, ou nulo.</summary>
    public JsonObject? Manifesto()
    {
        try { return Posicao("manifest.json") is { } p && p.Tam is > 0 and <= 64 * 1024 ? JsonNode.Parse(Encoding.UTF8.GetString(Bytes, p.Pos, p.Tam)) as JsonObject : null; }
        catch (Exception) { return null; }
    }

    /// <summary>O tamanho de projeto da arte (<c>tamanho</c> do manifesto, em px, como 1000x1400), ou nulo.</summary>
    public static (int Largura, int Altura)? Tamanho(JsonObject? manifesto)
    {
        if (manifesto?["tamanho"] is JsonArray { Count: 2 } t && JsonSeguro.Inteiro(t[0]) is { } w && JsonSeguro.Inteiro(t[1]) is { } h && w is > 0 and <= 4096 && h is > 0 and <= 4096) return ((int)w, (int)h);
        return null;
    }

    /// <summary>
    /// Os arquivos das camadas que, desenhadas de trás para frente (<c>z</c> crescente) na janela inteira, dão a carta parada. Sem o motor de efeitos do PC não há como desenhar o que se mexe,
    /// então entram todas as camadas de arte na posição de repouso (inclusive as que o motor anima ou acende, como o anel e os fios da Maga) e ficam de fora só as de partículas (nome começando por
    /// <c>particulas</c>), que são poeira que só faz sentido em movimento. Conferido contra a miniatura oficial da Mumu Maga: sem as partículas as duas coincidem. Sem nenhuma camada (ou com manifesto torto)
    /// devolve lista vazia e o app fica com a miniatura.
    /// </summary>
    public IReadOnlyList<string> CamadasDaArteEstatica()
    {
        var m = Manifesto();
        if (m?["camadas"] is not JsonArray camadas) return Array.Empty<string>();
        var lista = new List<(string Arquivo, double Z, int Ordem)>();
        int ordem = 0;
        foreach (var no in camadas.Take(MaximoDeCamadas * 2))
        {
            ordem++;
            if (no is not JsonObject c) continue;
            var arquivo = JsonSeguro.Texto(c["arquivo"]);
            var nome = JsonSeguro.Texto(c["nome"]) ?? "";
            if (arquivo == null || !NomeValido.IsMatch(arquivo) || Posicao(arquivo) == null) continue;
            if (nome.StartsWith("particulas", StringComparison.Ordinal)) continue;
            lista.Add((arquivo, JsonSeguro.Numero(c["z"]) ?? 0, ordem));
        }
        return lista.OrderBy(x => x.Z).ThenBy(x => x.Ordem).Take(MaximoDeCamadas).Select(x => x.Arquivo).ToList();
    }

    /// <summary>
    /// Como a carta parada com moldura se desenha (a miniatura do fichário): onde fica a janela da arte (fração da carta) e as cores do tecido ou do aro. O motor Costura (<c>"motor":"costura"</c>) põe a arte
    /// numa janela em 5,2% / 3,9% / 89,6% da carta, sobre o tecido da paleta da raridade; o motor antigo recorta a arte na <c>janela</c> do manifesto, sobre um fundo escuro com o aro na cor da raridade.
    /// Os números e a ordem das cores são os de <c>motor/motor-costura.js</c> (PALETAS e RECEITAS) e <c>motor/motor-insignia.js</c> (INFO): se o motor mudar, mude aqui.
    /// </summary>
    public sealed record MolduraDoPacote(bool Costura, double X, double Y, double Largura, double Altura, string Cor, string Cor2, string Linha);

    static readonly Dictionary<string, (string A, string B, string Linha)> Paletas = new(StringComparer.Ordinal)
    {
        ["aveia"] = ("#c3bbb4", "#9d948d", "#fffaf0"), ["mostarda"] = ("#d3a144", "#9c6f22", "#fff3d2"), ["petroleo"] = ("#2f6f7a", "#1d4a55", "#ffe2a6"),
        ["indigo"] = ("#4a5cab", "#26316a", "#ffe2a6"), ["ametista"] = ("#51398c", "#2a1c52", "#ffd9a0"), ["noite"] = ("#26387a", "#101a42", "#ffd36e"),
        ["terracota"] = ("#a8553a", "#6b2f22", "#ffe3bd"), ["musgo"] = ("#5c7a4e", "#35492f", "#f6edc9"),
    };
    static readonly Dictionary<string, string> PaletaDaRaridade = new(StringComparer.Ordinal) { ["comum"] = "aveia", ["incomum"] = "petroleo", ["rara"] = "indigo", ["ultrarara"] = "ametista", ["unica"] = "noite" };
    static readonly Dictionary<string, string> CorDaRaridade = new(StringComparer.Ordinal) { ["comum"] = "#c9c2d8", ["incomum"] = "#8fd3ff", ["rara"] = "#ffd36e", ["ultrarara"] = "#7dffd6", ["unica"] = "#ff7ad9" };
    static readonly Regex CorHex = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);

    /// <summary>Os números do motor que <see cref="Moldura"/> copia, expostos só para o teste compará-los com <c>motor/*.js</c>.</summary>
    public static IReadOnlyDictionary<string, (string A, string B, string Linha)> PaletasDoMotor => Paletas;
    public static IReadOnlyDictionary<string, string> PaletaPorRaridade => PaletaDaRaridade;
    public static IReadOnlyDictionary<string, string> CorPorRaridade => CorDaRaridade;
    /// <summary>As raridades cuja receita do Costura tem o momento "luz-apaga" (as camadas <c>aceso</c> só aparecem com a luz apagada).</summary>
    public static readonly IReadOnlySet<string> RaridadesComLuzApaga = new HashSet<string>(StringComparer.Ordinal) { "ultrarara" };

    static string Raridade(JsonObject m)
    {
        var r = (JsonSeguro.Texto(m["raridade"]) ?? "comum").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in r) if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        var chave = sb.ToString();
        return PaletaDaRaridade.ContainsKey(chave) ? chave : "comum";
    }

    /// <summary>A moldura da carta parada, ou nulo se não há manifesto. Nunca lança: campo torto cai no padrão.</summary>
    public MolduraDoPacote? Moldura()
    {
        var m = Manifesto();
        if (m == null) return null;
        var rar = Raridade(m);
        if (JsonSeguro.Texto(m["motor"]) == "costura")
        {
            string a, b, linha;
            if (m["paleta"] is JsonObject po)
            {
                var basePaleta = Paletas["indigo"];
                a = Cor(po["a"], basePaleta.A); b = Cor(po["b"], basePaleta.B); linha = Cor(po["linha"], basePaleta.Linha);
            }
            else
            {
                var nome = JsonSeguro.Texto(m["paleta"]);
                var p = Paletas.TryGetValue(nome ?? "", out var achada) ? achada : Paletas[nome == null ? PaletaDaRaridade[rar] : "indigo"];
                (a, b, linha) = p;
            }
            return new MolduraDoPacote(true, 0.052, 0.039, 0.896, 0.896, a, b, linha);
        }
        double x = 0.05, y = 0.035, w = 0.9, h = 0.645;
        if (m["janela"] is JsonArray { Count: 4 } j && JsonSeguro.Numero(j[0]) is { } jx && JsonSeguro.Numero(j[1]) is { } jy && JsonSeguro.Numero(j[2]) is { } jw && JsonSeguro.Numero(j[3]) is { } jh
            && jx >= 0 && jy >= 0 && jw > 0.1 && jh > 0.1 && jx + jw <= 1.001 && jy + jh <= 1.001) { x = jx; y = jy; w = jw; h = jh; }
        var cor = Cor(m["cor"], CorDaRaridade[rar]);
        return new MolduraDoPacote(false, x, y, w, h, cor, "#120d1f", cor);
    }

    static string Cor(JsonNode? no, string padrao) => JsonSeguro.Texto(no) is { } t && CorHex.IsMatch(t) ? t : padrao;

    /// <summary>
    /// As camadas da carta parada, de trás para a frente, com o que fica <b>fora da janela</b> (<c>salta</c> do Costura, <c>acimaDaMoldura</c> do motor antigo: a Mumu que sai da moldura; vão depois, sem o recorte da janela).
    /// No Costura vale a ordem de <c>camadasCostura</c> (sem as do estado B nem as que moram dentro de outra); senão a mesma escolha de <see cref="CamadasDaArteEstatica"/>.
    /// </summary>
    public IReadOnlyList<(string Arquivo, bool Fora)> CamadasDaMoldura()
    {
        var m = Manifesto();
        if (m == null) return Array.Empty<(string, bool)>();
        var costura = JsonSeguro.Texto(m["motor"]) == "costura" && m["camadasCostura"] is JsonArray;
        if (costura)
        {
            // momento "luz-apaga" (do manifesto, ou da receita da raridade): as camadas "aceso" só existem com a luz apagada; em repouso o motor não as desenha (motor-costura.js, "resto")
            var momento = m["momento"] is JsonObject mo ? JsonSeguro.Texto(mo["tipo"]) : null;
            bool luz = (momento ?? (RaridadesComLuzApaga.Contains(Raridade(m)) ? "luz-apaga" : null)) == "luz-apaga";
            var dentro = new List<(string, bool)>(); var fora = new List<(string, bool)>();
            foreach (var no in ((JsonArray)m["camadasCostura"]!).Take(MaximoDeCamadas * 2))
            {
                if (no is not JsonObject c || JsonSeguro.Texto(c["arquivo"]) is not { } arq || !NomeValido.IsMatch(arq) || Posicao(arq) == null) continue;
                if ((JsonSeguro.Texto(c["nome"]) ?? "").StartsWith("particulas", StringComparison.Ordinal) || JsonSeguro.Texto(c["estado"]) == "b" || JsonSeguro.Texto(c["em"]) != null) continue;
                bool salta = c["salta"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
                if (luz && !salta && c["aceso"]?.GetValueKind() == System.Text.Json.JsonValueKind.True) continue;
                (salta ? fora : dentro).Add((arq, salta));
            }
            return dentro.Concat(fora).Take(MaximoDeCamadas).ToList();
        }
        var acima = new HashSet<string>(StringComparer.Ordinal);
        if (m["camadas"] is JsonArray todas)
            foreach (var no in todas)
                if (no is JsonObject c && JsonSeguro.Texto(c["arquivo"]) is { } arq && (c["acimaDaMoldura"]?.GetValueKind() == System.Text.Json.JsonValueKind.True || c["salta"]?.GetValueKind() == System.Text.Json.JsonValueKind.True)) acima.Add(arq);
        var ordem = CamadasDaArteEstatica();
        return ordem.Where(a => !acima.Contains(a)).Select(a => (a, false)).Concat(ordem.Where(acima.Contains).Select(a => (a, true))).ToList();
    }
}
