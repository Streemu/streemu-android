using System.Buffers.Binary;

namespace Streemu.Emotes;

/// <summary>Um quadro de um WebP animado: onde vai na tela, quanto dura e os bytes de um WebP parado só com ele (o que o decodificador do aparelho abre).</summary>
public sealed record QuadroWebP(int X, int Y, int Largura, int Altura, int Ms, bool Misturar, bool Limpar, int Inicio, int Tamanho);

/// <summary>
/// Os quadros de um WebP animado. O Android só toca a animação, não entrega os quadros; como cada quadro é um WebP comum embrulhado, dá para separar,
/// decodificar um a um e compor aqui.
/// </summary>
public sealed class WebPAnimado
{
    public int Largura { get; private init; }
    public int Altura { get; private init; }
    public required IReadOnlyList<QuadroWebP> Quadros { get; init; }

    static int U24(ReadOnlySpan<byte> b, int i) => b[i] | b[i + 1] << 8 | b[i + 2] << 16;

    /// <summary>Nulo quando não é um WebP animado inteiro.</summary>
    public static WebPAnimado? Ler(ReadOnlySpan<byte> b)
    {
        if (b.Length < 30 || !b[..4].SequenceEqual("RIFF"u8) || !b.Slice(8, 8).SequenceEqual("WEBPVP8X"u8) || (b[20] & 2) == 0) return null;
        var quadros = new List<QuadroWebP>();
        for (long i = 12; i + 8 <= b.Length;)
        {
            long tamanho = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice((int)i + 4, 4));
            if (i + 8 + tamanho > b.Length) break;
            if (b.Slice((int)i, 4).SequenceEqual("ANMF"u8) && tamanho >= 16)
            {
                int d = (int)i + 8;
                quadros.Add(new QuadroWebP(U24(b, d) * 2, U24(b, d + 3) * 2, U24(b, d + 6) + 1, U24(b, d + 9) + 1, U24(b, d + 12),
                    Misturar: (b[d + 15] & 2) == 0, Limpar: (b[d + 15] & 1) != 0, Inicio: d + 16, Tamanho: (int)tamanho - 16));
            }
            i += 8 + tamanho + (tamanho & 1);
        }
        return quadros.Count == 0 ? null : new WebPAnimado { Largura = U24(b, 24) + 1, Altura = U24(b, 27) + 1, Quadros = quadros };
    }

    /// <summary>O quadro como um WebP parado, para o decodificador do aparelho.</summary>
    public static byte[] Parado(ReadOnlySpan<byte> arquivo, QuadroWebP q)
    {
        var dados = arquivo.Slice(q.Inicio, q.Tamanho);
        bool comAlfa = dados.Length >= 4 && dados[..4].SequenceEqual("ALPH"u8);
        var saida = new byte[12 + (comAlfa ? 18 : 0) + dados.Length];
        "RIFF"u8.CopyTo(saida);
        BinaryPrimitives.WriteUInt32LittleEndian(saida.AsSpan(4), (uint)saida.Length - 8);
        "WEBP"u8.CopyTo(saida.AsSpan(8));
        int o = 12;
        if (comAlfa)
        {
            // com o canal alfa num bloco separado, o formato exige o cabeçalho estendido avisando
            "VP8X"u8.CopyTo(saida.AsSpan(o));
            saida[o + 4] = 10;
            saida[o + 8] = 0x10;
            for (int k = 0; k < 3; k++) { saida[o + 12 + k] = (byte)((q.Largura - 1) >> (8 * k)); saida[o + 15 + k] = (byte)((q.Altura - 1) >> (8 * k)); }
            o += 18;
        }
        dados.CopyTo(saida.AsSpan(o));
        return saida;
    }

    /// <summary>
    /// Compõe os quadros escolhidos. <paramref name="decodificar"/> abre um WebP parado reduzido pelo divisor (potência de 2) e devolve o RGBA e a medida.
    /// </summary>
    public FonteDeImagem Abrir(byte[] arquivo, Func<byte[], int, (byte[] Rgba, int Largura, int Altura)> decodificar, CancellationToken ct = default)
    {
        if ((long)Largura * Altura > LimitesDeImagem.Pixels) throw new ErroDeImagem(LimitesDeImagem.MuitosPixels);
        var duracoes = new List<int>();
        long soma = 0;
        foreach (var q in Quadros)
        {
            duracoes.Add(q.Ms);
            soma += q.Ms > 10 ? q.Ms : 100;
            if (duracoes.Count > 1 && soma > LimitesDeImagem.DuracaoMaxima) break;
        }
        var plano = PlanoDeTempo.Planejar(duracoes);
        int divisor = 1;
        while (Math.Max(Largura, Altura) / divisor > ConversorDeEmotes.MaiorLadoGuardado) divisor *= 2;
        int cl = (Largura + divisor - 1) / divisor, ca = (Altura + divisor - 1) / divisor;
        var tela = new byte[cl * ca * 4];
        var prontos = new Dictionary<int, byte[]>();
        for (int k = 0; k <= plano.Indices[^1]; k++)
        {
            ct.ThrowIfCancellationRequested();
            var q = Quadros[k];
            if ((long)q.Largura * q.Altura > LimitesDeImagem.Pixels) throw new ErroDeImagem(LimitesDeImagem.MuitosPixels);
            var (rgba, l, a) = decodificar(Parado(arquivo, q), divisor);
            Compor(tela, cl, ca, rgba, l, a, q.X / divisor, q.Y / divisor, q.Misturar);
            if (plano.Indices.Contains(k))
            {
                var r = ConversorDeEmotes.Reduzir(tela, cl, ca);
                prontos[k] = ReferenceEquals(r, tela) ? (byte[])tela.Clone() : r;
            }
            if (q.Limpar)
                for (int y = q.Y / divisor; y < Math.Min(ca, q.Y / divisor + a); y++)
                {
                    int x = q.X / divisor, largura = Math.Min(l, cl - x);
                    if (largura > 0) Array.Clear(tela, (y * cl + x) * 4, largura * 4);
                }
        }
        var (ml, ma) = ConversorDeEmotes.MedidaGuardada(cl, ca);
        return new FonteDeImagem(plano.Indices.Select(i => prontos[i]).ToList(), ml, ma, plano.Ms);
    }

    /// <summary>Põe o quadro na tela: misturando pelo alfa, ou substituindo o que havia.</summary>
    static void Compor(byte[] tela, int cl, int ca, byte[] rgba, int l, int a, int x0, int y0, bool misturar)
    {
        for (int y = 0; y < a && y0 + y < ca; y++)
            for (int x = 0; x < l && x0 + x < cl; x++)
            {
                int de = (y * l + x) * 4, para = ((y0 + y) * cl + x0 + x) * 4;
                int alfa = rgba[de + 3];
                if (!misturar || alfa == 255 || tela[para + 3] == 0) { Buffer.BlockCopy(rgba, de, tela, para, 4); continue; }
                if (alfa == 0) continue;
                int resto = tela[para + 3] * (255 - alfa) / 255, total = alfa + resto;
                for (int c = 0; c < 3; c++) tela[para + c] = (byte)((rgba[de + c] * alfa + tela[para + c] * resto) / total);
                tela[para + 3] = (byte)total;
            }
    }
}
