using System.Text;
using System.Text.RegularExpressions;
using Streemu.Net;

namespace Streemu.Emotes;

// Conversor de imagem dos emotes do grupo (spec 061, 6.1; plano 061, 3.5): a mesma conta do web/src/emotes-conversor.js do Windows, sem tela. O Android decodifica
// (BitmapFactory, GifAnimado, WebPAnimado) e entrega quadros RGBA; daqui saem só os PNG finais. O original nunca sai do aparelho.

/// <summary>Erro que a tela mostra como veio.</summary>
public sealed class ErroDeImagem(string frase) : Exception(frase);

/// <summary>Os tetos do arquivo de origem e as frases de cada recusa.</summary>
public static class LimitesDeImagem
{
    public const int Bytes = 25 * 1024 * 1024;
    public const long Pixels = 50_000_000;
    public const int DuracaoMaxima = 6000;

    public const string Formato = "Use uma imagem PNG, JPEG, GIF ou WebP.";
    public const string Grande = "Arquivo grande demais. Use um de até 25 MB.";
    public const string MuitosPixels = "Imagem grande demais. Reduza para até 7000 × 7000 pixels.";
    public const string Longa = "Esta animação é longa demais. Tente uma com até 3 segundos.";
    public const string NaoAbre = "Não foi possível abrir esta imagem. Salve de novo ou use outra.";
    public const string NaoCabe = "Esta imagem não cabe no limite. Tente uma mais simples ou mais curta.";
    public const string Vazia = "Esta imagem é toda transparente. Use uma com um desenho visível.";
    public const string SemAnimacao = "A animação deste arquivo não pôde ser lida: ele entra parado.";
}

/// <summary>O nome sugerido e a conferência enquanto a pessoa digita.</summary>
public static partial class NomeDeEmote
{
    [GeneratedRegex(@"^.*[\\/]")] private static partial Regex Pasta();
    [GeneratedRegex(@"\.[a-z0-9]{1,5}\z", RegexOptions.IgnoreCase)] private static partial Regex Extensao();
    [GeneratedRegex(@"^emote-", RegexOptions.IgnoreCase)] private static partial Regex PrefixoDaCasa();
    [GeneratedRegex(@"(-anim)?(-pequeno)?\z", RegexOptions.IgnoreCase)] private static partial Regex SufixoDaCasa();
    [GeneratedRegex(@"\p{M}")] private static partial Regex Marcas();
    [GeneratedRegex(@"[^a-z0-9_]+")] private static partial Regex Invalidos();
    [GeneratedRegex(@"_+")] private static partial Regex Sublinhados();
    [GeneratedRegex(@"^[^a-z]+")] private static partial Regex ComecoSemLetra();

    /// <summary>A partir do nome do arquivo: minúsculo, sem acento, no formato aceito. Ex.: <c>Sugerir("Festa Dançando.gif")</c> = <c>festa_dancando</c>.</summary>
    public static string Sugerir(string? arquivo)
    {
        string s = SufixoDaCasa().Replace(PrefixoDaCasa().Replace(Extensao().Replace(Pasta().Replace(arquivo ?? "", ""), ""), ""), "");
        s = Marcas().Replace(s.Normalize(NormalizationForm.FormD), "").ToLowerInvariant();
        s = ComecoSemLetra().Replace(Sublinhados().Replace(Invalidos().Replace(s, "_"), "_"), "");
        if (s.Length > 20) s = s[..20];
        s = s.TrimEnd('_');
        return RegrasDeEmotes.NomeValido(s) ? s : "emote";
    }

    /// <summary>A frase do erro, ou nulo quando o nome serve.</summary>
    public static string? Validar(string nome, IReadOnlySet<string>? usados = null)
    {
        if (nome.Length == 0) return "Dê um nome ao emote.";
        if (nome[0] is < 'a' or > 'z') return "Comece com uma letra minúscula.";
        if (nome.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_'))) return "Use só letras minúsculas sem acento, números e _.";
        if (nome.Length is < 2 or > 20) return "Use de 2 a 20 caracteres.";
        return usados?.Contains(nome) == true ? "Já existe um emote com esse nome." : null;
    }
}

public enum TipoDeImagem { Png, Jpeg, Gif, WebP }

/// <summary>Tipo, medidas e se é animado, só pelos bytes, antes de decodificar qualquer pixel.</summary>
public readonly record struct CabecalhoDeImagem(TipoDeImagem Tipo, int Largura, int Altura, bool Animada)
{
    static ReadOnlySpan<byte> Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    static int U16Le(ReadOnlySpan<byte> b, int i) => b[i] | b[i + 1] << 8;
    static int U24Le(ReadOnlySpan<byte> b, int i) => b[i] | b[i + 1] << 8 | b[i + 2] << 16;
    static int U16Be(ReadOnlySpan<byte> b, int i) => b[i] << 8 | b[i + 1];
    static long U32Be(ReadOnlySpan<byte> b, int i) => (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);
    static bool Texto(ReadOnlySpan<byte> b, int i, string t)
    {
        if (i + t.Length > b.Length) return false;
        for (int k = 0; k < t.Length; k++) if (b[i + k] != t[k]) return false;
        return true;
    }

    /// <summary>Nulo para o que não é PNG, JPEG, GIF ou WebP.</summary>
    public static CabecalhoDeImagem? Ler(ReadOnlySpan<byte> b)
    {
        if (b.Length < 16) return null;
        if (b[..8].SequenceEqual(Png)) return LerPng(b);
        if (Texto(b, 0, "GIF87a") || Texto(b, 0, "GIF89a")) return new(TipoDeImagem.Gif, U16Le(b, 6), U16Le(b, 8), GifAnimado.TemMaisDeUmQuadro(b));
        if (Texto(b, 0, "RIFF") && Texto(b, 8, "WEBP") && b.Length >= 30)
        {
            if (Texto(b, 12, "VP8X")) return new(TipoDeImagem.WebP, U24Le(b, 24) + 1, U24Le(b, 27) + 1, (b[20] & 2) != 0);
            if (Texto(b, 12, "VP8 ")) return new(TipoDeImagem.WebP, U16Le(b, 26) & 0x3FFF, U16Le(b, 28) & 0x3FFF, false);
            if (Texto(b, 12, "VP8L")) return new(TipoDeImagem.WebP, 1 + ((b[22] & 0x3F) << 8 | b[21]), 1 + ((b[24] & 0x0F) << 10 | b[23] << 2 | b[22] >> 6), false);
            return null;
        }
        return b[0] == 0xFF && b[1] == 0xD8 ? LerJpeg(b) : null;
    }

    static CabecalhoDeImagem? LerPng(ReadOnlySpan<byte> b)
    {
        if (b.Length < 45 || U32Be(b, 8) != 13 || !Texto(b, 12, "IHDR")) return null;
        long largura = U32Be(b, 16), altura = U32Be(b, 20);
        bool animada = false;
        for (long i = 8; i + 12 <= b.Length;)
        {
            long tamanho = U32Be(b, (int)i);
            if (i + 12 + tamanho > b.Length) return null;
            if (Texto(b, (int)i + 4, "acTL")) animada = true;
            bool fim = Texto(b, (int)i + 4, "IEND");
            i += 12 + tamanho;
            if (fim) return new(TipoDeImagem.Png, (int)Math.Min(largura, int.MaxValue), (int)Math.Min(altura, int.MaxValue), animada);
        }
        return null;
    }

    static CabecalhoDeImagem? LerJpeg(ReadOnlySpan<byte> b)
    {
        for (int i = 2; i + 9 < b.Length;)
        {
            if (b[i] != 0xFF) return null;
            int marca = b[i + 1];
            if (marca == 0xFF) { i++; continue; }
            // SOF0..SOF15, menos DHT (c4), JPG (c8) e DAC (cc)
            if (marca is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) return new(TipoDeImagem.Jpeg, U16Be(b, i + 7), U16Be(b, i + 5), false);
            i += marca is >= 0xD0 and <= 0xD9 ? 2 : 2 + U16Be(b, i + 2);
        }
        return null;
    }

    /// <summary>Recusa pelo cabeçalho, antes de decodificar: uma imagem de 100 megapixels não chega a alocar nada.</summary>
    public static CabecalhoDeImagem Conferir(ReadOnlySpan<byte> arquivo)
    {
        if (arquivo.Length > LimitesDeImagem.Bytes) throw new ErroDeImagem(LimitesDeImagem.Grande);
        if (Ler(arquivo) is not { Largura: > 0, Altura: > 0 } c) throw new ErroDeImagem(LimitesDeImagem.Formato);
        if ((long)c.Largura * c.Altura > LimitesDeImagem.Pixels) throw new ErroDeImagem(LimitesDeImagem.MuitosPixels);
        return c;
    }
}

/// <summary>O tempo da animação reamostrado em quadros iguais, sem mudar a velocidade.</summary>
public sealed record PlanoDeTempo(int Quadros, int Ms, IReadOnlyList<int> Indices)
{
    /// <param name="duracoes">A duração de cada quadro de origem, em ms.</param>
    public static PlanoDeTempo Planejar(IReadOnlyList<int> duracoes)
    {
        if (duracoes.Count < 2) return new(1, 0, [0]);
        var d = duracoes.Select(x => x > 10 ? x : 100).ToArray(); // 0 a 10 ms vale 100 ms, como os navegadores tocam o GIF
        long total = d.Sum(x => (long)x);
        if (total > LimitesDeImagem.DuracaoMaxima) throw new ErroDeImagem(LimitesDeImagem.Longa);
        int medio = Math.Clamp(Arredondar((double)total / d.Length), RegrasDeEmotes.MsMinimo, RegrasDeEmotes.MsMaximo);
        int quadros = Math.Clamp(Arredondar((double)total / medio), 2, RegrasDeEmotes.MaximoDeQuadros);
        int ms = Math.Clamp(Arredondar((double)total / quadros), RegrasDeEmotes.MsMinimo, RegrasDeEmotes.MsMaximo);
        var indices = new int[quadros];
        for (int k = 0, i = 0, fim = d[0]; k < quadros; k++)
        {
            double meio = (k + 0.5) * total / quadros;
            while (meio >= fim && i < d.Length - 1) fim += d[++i];
            indices[k] = i;
        }
        return new(quadros, ms, indices);
    }

    internal static int Arredondar(double x) => (int)Math.Round(x, MidpointRounding.AwayFromZero);
}

/// <summary>Quadros RGBA (alfa direto), todos da mesma medida. Um item = parado.</summary>
public sealed record FonteDeImagem(IReadOnlyList<byte[]> Quadros, int Largura, int Altura, int Ms, bool SemAnimacao = false);

public readonly record struct Caixa(int X, int Y, int Largura, int Altura);

/// <summary>As partes prontas para enviar (spec 6.1). <c>Quadros</c> é 1 e <c>Ms</c> é 0 quando parado.</summary>
public sealed record PartesDoEmote(byte[] G, byte[] P, byte[]? Ga, byte[]? Pa, int Quadros, int Ms);

/// <summary>Recorte, redimensionamento e montagem das partes.</summary>
public static class ConversorDeEmotes
{
    public const int Lado = 192, LadoPequeno = 96;
    /// <summary>Cada quadro decodificado fica guardado já reduzido: o menor lado até isto e o maior até o dobro (o resultado tem 192; a folga é para aparar a borda).</summary>
    public const int MenorLadoGuardado = 512, MaiorLadoGuardado = 1024;
    static readonly int[] EscadaDeCores = [256, 128, 64, 32, 16];

    /// <summary>A medida em que um quadro daquele tamanho é guardado (nunca amplia).</summary>
    public static (int Largura, int Altura) MedidaGuardada(int largura, int altura)
    {
        double e = Math.Min(1.0, Math.Min((double)MenorLadoGuardado / Math.Min(largura, altura), (double)MaiorLadoGuardado / Math.Max(largura, altura)));
        return (Math.Max(1, PlanoDeTempo.Arredondar(largura * e)), Math.Max(1, PlanoDeTempo.Arredondar(altura * e)));
    }

    /// <summary>A caixa do que se vê em todos os quadros juntos (uma só para a animação, para nada tremer). Nulo = tudo transparente.</summary>
    public static Caixa? CaixaVisivel(IEnumerable<byte[]> quadros, int largura, int altura, int vazio = 8)
    {
        int x0 = largura, y0 = altura, x1 = -1, y1 = -1;
        foreach (var q in quadros)
            for (int y = 0; y < altura; y++)
                for (int x = 0; x < largura; x++)
                {
                    if (q[(y * largura + x) * 4 + 3] <= vazio) continue;
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    if (y > y1) y1 = y;
                }
        return x1 < 0 ? null : new Caixa(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    /// <summary>A caixa visível com 4% de folga; sem borda para aparar (foto inteira), a imagem fica como veio.</summary>
    public static Caixa Recortar(Caixa c, int largura, int altura, double folga = 0.04)
    {
        if (c.Largura == largura && c.Altura == altura) return c;
        int m = PlanoDeTempo.Arredondar(Math.Max(c.Largura, c.Altura) * folga);
        return new Caixa(c.X - m, c.Y - m, c.Largura + 2 * m, c.Altura + 2 * m);
    }

    /// <summary>O primeiro quadro com conteúdo visível (um GIF que começa vazio não vira um parado em branco).</summary>
    public static int QuadroVisivel(IReadOnlyList<byte[]> quadros)
    {
        for (int i = 0; i < quadros.Count; i++)
        {
            var q = quadros[i];
            int vistos = 0;
            for (int a = 3; a < q.Length; a += 4) if (q[a] > 24) vistos++;
            if (vistos > q.Length / 4 / 200) return i;
        }
        return 0;
    }

    /// <summary>Quadros quadrados de lado <paramref name="lado"/>, lado a lado.</summary>
    public static byte[] JuntarTira(IReadOnlyList<byte[]> quadros, int lado)
    {
        int largura = lado * quadros.Count;
        var dados = new byte[largura * lado * 4];
        for (int n = 0; n < quadros.Count; n++)
            for (int y = 0; y < lado; y++)
                Buffer.BlockCopy(quadros[n], y * lado * 4, dados, (y * largura + n * lado) * 4, lado * 4);
        return dados;
    }

    /// <summary>Quanto cada pixel de origem pesa em cada pixel de destino, num eixo: média da área ao reduzir, linear ao ampliar.</summary>
    static (int Inicio, float[] Pesos)[] Pesos(double origem, double extensao, int destino)
    {
        var r = new (int, float[])[destino];
        double escala = extensao / destino;
        for (int d = 0; d < destino; d++)
        {
            if (escala >= 1)
            {
                double de = origem + d * escala, ate = de + escala;
                int i0 = (int)Math.Floor(de), i1 = (int)Math.Ceiling(ate);
                var p = new float[i1 - i0];
                for (int i = i0; i < i1; i++) p[i - i0] = (float)((Math.Min(ate, i + 1) - Math.Max(de, i)) / escala);
                r[d] = (i0, p);
            }
            else
            {
                double centro = origem + (d + 0.5) * escala - 0.5;
                int i0 = (int)Math.Floor(centro);
                float f = (float)(centro - i0);
                // na borda da imagem o vizinho de fora não entra: ampliar não pode clarear as beiradas
                if (centro < origem) { i0 = (int)Math.Floor(origem); f = 0; }
                else if (centro > origem + extensao - 1) { i0 = (int)Math.Ceiling(origem + extensao) - 1; f = 0; }
                r[d] = (i0, f == 0 ? [1f] : [1 - f, f]);
            }
        }
        return r;
    }

    /// <summary>
    /// Desenha o retângulo de origem (que pode passar da imagem: o que passa é transparente) num destino <paramref name="dl"/> × <paramref name="da"/>, com a cor
    /// multiplicada pelo alfa para a borda do desenho não escurecer.
    /// </summary>
    public static byte[] Redimensionar(byte[] rgba, int largura, int altura, double x, double y, double w, double h, int dl, int da)
    {
        var colunas = Pesos(x, w, dl);
        var linhas = Pesos(y, h, da);
        int primeira = linhas.Min(l => l.Inicio), ultima = linhas.Max(l => l.Inicio + l.Pesos.Length);
        var meio = new float[(ultima - primeira) * dl * 4];
        for (int sy = Math.Max(0, primeira); sy < Math.Min(altura, ultima); sy++)
        {
            int saida = (sy - primeira) * dl * 4;
            for (int d = 0; d < dl; d++, saida += 4)
            {
                var (inicio, pesos) = colunas[d];
                float r = 0, g = 0, b = 0, a = 0;
                for (int k = 0; k < pesos.Length; k++)
                {
                    int sx = inicio + k;
                    if (sx < 0 || sx >= largura) continue;
                    int i = (sy * largura + sx) * 4;
                    float alfa = rgba[i + 3] * pesos[k], m = alfa / 255f;
                    r += rgba[i] * m; g += rgba[i + 1] * m; b += rgba[i + 2] * m; a += alfa;
                }
                meio[saida] = r; meio[saida + 1] = g; meio[saida + 2] = b; meio[saida + 3] = a;
            }
        }
        var pronto = new byte[dl * da * 4];
        for (int dy = 0; dy < da; dy++)
        {
            var (inicio, pesos) = linhas[dy];
            for (int d = 0; d < dl; d++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (int k = 0; k < pesos.Length; k++)
                {
                    int i = ((inicio + k - primeira) * dl + d) * 4;
                    r += meio[i] * pesos[k]; g += meio[i + 1] * pesos[k]; b += meio[i + 2] * pesos[k]; a += meio[i + 3] * pesos[k];
                }
                if (a < 0.5f) continue;
                int o = (dy * dl + d) * 4;
                pronto[o] = Byte(r * 255 / a); pronto[o + 1] = Byte(g * 255 / a); pronto[o + 2] = Byte(b * 255 / a); pronto[o + 3] = Byte(a);
            }
        }
        return pronto;
        static byte Byte(float v) => (byte)Math.Clamp(v + 0.5f, 0, 255);
    }

    /// <summary>O quadro inteiro reduzido à medida de guardar (devolve o mesmo vetor quando já cabe).</summary>
    public static byte[] Reduzir(byte[] rgba, int largura, int altura)
    {
        var (l, a) = MedidaGuardada(largura, altura);
        return l == largura && a == altura ? rgba : Redimensionar(rgba, largura, altura, 0, 0, largura, altura, l, a);
    }

    /// <summary>O recorte desenhado no quadrado de lado <paramref name="lado"/>: inteiro com margem transparente, ou cortado no centro (<paramref name="preencher"/>).</summary>
    public static byte[] Enquadrar(byte[] rgba, int largura, int altura, Caixa c, int lado, bool preencher)
    {
        if (preencher)
        {
            int menor = Math.Min(c.Largura, c.Altura);
            return Redimensionar(rgba, largura, altura, c.X + (c.Largura - menor) / 2.0, c.Y + (c.Altura - menor) / 2.0, menor, menor, lado, lado);
        }
        double escala = (double)lado / Math.Max(c.Largura, c.Altura);
        int dl = Math.Max(1, PlanoDeTempo.Arredondar(c.Largura * escala)), da = Math.Max(1, PlanoDeTempo.Arredondar(c.Altura * escala));
        var desenho = Redimensionar(rgba, largura, altura, c.X, c.Y, c.Largura, c.Altura, dl, da);
        if (dl == lado && da == lado) return desenho;
        var saida = new byte[lado * lado * 4];
        int dx = (lado - dl) / 2, dy = (lado - da) / 2;
        for (int y = 0; y < da; y++) Buffer.BlockCopy(desenho, y * dl * 4, saida, ((y + dy) * lado + dx) * 4, dl * 4);
        return saida;
    }

    /// <summary>Das imagens decodificadas às partes prontas, sem a borda transparente.</summary>
    public static PartesDoEmote Converter(FonteDeImagem f, bool preencher = false, CancellationToken ct = default)
    {
        if (CaixaVisivel(f.Quadros, f.Largura, f.Altura) is not { } visivel) throw new ErroDeImagem(LimitesDeImagem.Vazia);
        var recorte = Recortar(visivel, f.Largura, f.Altura);
        var grandes = new List<byte[]>();
        var pequenos = new List<byte[]>();
        foreach (var q in f.Quadros)
        {
            ct.ThrowIfCancellationRequested();
            grandes.Add(Enquadrar(q, f.Largura, f.Altura, recorte, Lado, preencher));
            pequenos.Add(Enquadrar(q, f.Largura, f.Altura, recorte, LadoPequeno, preencher));
        }
        return MontarPartes(grandes, pequenos, f.Ms, ct);
    }

    static byte[] CodificarNoTeto(byte[] rgba, int largura, int altura, int teto, CancellationToken ct)
    {
        foreach (int cores in EscadaDeCores)
        {
            ct.ThrowIfCancellationRequested();
            var png = PngComPaleta.Codificar(rgba, largura, altura, cores);
            if (png.Length <= teto) return png;
        }
        throw new ErroDeImagem(LimitesDeImagem.NaoCabe);
    }

    /// <summary>Quando passa do teto: primeiro menos quadros (na mesma velocidade), depois menos cores.</summary>
    public static PartesDoEmote MontarPartes(IReadOnlyList<byte[]> grandes, IReadOnlyList<byte[]> pequenos, int ms, CancellationToken ct = default)
    {
        int n = grandes.Count;
        int parado = QuadroVisivel(pequenos);
        var g = CodificarNoTeto(grandes[parado], Lado, Lado, RegrasDeEmotes.Teto(ParteDoEmote.G), ct);
        var p = CodificarNoTeto(pequenos[parado], LadoPequeno, LadoPequeno, RegrasDeEmotes.Teto(ParteDoEmote.P), ct);
        if (n < 2) return new(g, p, null, null, 1, 0);
        int duracao = n * ms;
        int minimo = Math.Max(2, Math.Max((int)Math.Ceiling((double)duracao / RegrasDeEmotes.MsMaximo), (int)Math.Ceiling(n / 2.0)));
        var contagens = new[] { n, PlanoDeTempo.Arredondar(n * 0.75), PlanoDeTempo.Arredondar(n * 0.6), minimo }
            .Distinct().Where(q => q >= minimo && q <= n).OrderByDescending(q => q).ToList();
        var degraus = contagens.Select(q => (Quadros: q, Cores: 256)).Concat(EscadaDeCores.Skip(1).Select(c => (Quadros: contagens[^1], Cores: c)));
        foreach (var (quadros, cores) in degraus)
        {
            ct.ThrowIfCancellationRequested();
            byte[] Tira(IReadOnlyList<byte[]> lista, int lado, ParteDoEmote parte) =>
                PngComPaleta.Codificar(JuntarTira(Enumerable.Range(0, quadros).Select(k => lista[(int)((k + 0.5) * n / quadros)]).ToList(), lado), lado * quadros, lado, cores);
            var ga = Tira(grandes, Lado, ParteDoEmote.Ga);
            if (ga.Length > RegrasDeEmotes.Teto(ParteDoEmote.Ga)) continue;
            var pa = Tira(pequenos, LadoPequeno, ParteDoEmote.Pa);
            if (pa.Length > RegrasDeEmotes.Teto(ParteDoEmote.Pa)) continue;
            int cada = quadros == n ? ms : Math.Clamp(PlanoDeTempo.Arredondar((double)duracao / quadros), RegrasDeEmotes.MsMinimo, RegrasDeEmotes.MsMaximo);
            return new(g, p, ga, pa, quadros, cada);
        }
        throw new ErroDeImagem(LimitesDeImagem.NaoCabe);
    }
}
