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
}
