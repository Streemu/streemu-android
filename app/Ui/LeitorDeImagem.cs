using Android.Content;
using Android.Graphics;
using Android.Provider;
using Streemu.Emotes;

namespace Streemu.Proto.Ui;

/// <summary>
/// A imagem escolhida no seletor, aberta em quadros RGBA para o conversor (spec 061, 6.1). Tudo fora da thread da tela. O cabeçalho é conferido antes de qualquer
/// decodificação (uma imagem enorme é recusada sem alocar nada) e o que se decodifica é reduzido na leitura.
/// </summary>
static class LeitorDeImagem
{
    /// <summary>Teto de pixels decodificados de uma imagem parada.</summary>
    const long PixelsNaMemoria = 2_500_000;

    public static (byte[] Dados, string Nome) Ler(Context c, Android.Net.Uri uri)
    {
        string nome = "";
        try
        {
            using var cursor = c.ContentResolver!.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (cursor != null && cursor.MoveToFirst()) nome = cursor.GetString(0) ?? "";
        }
        catch (Exception e) when (e is Java.Lang.Exception) { }   // sem o nome, o sugerido é o genérico
        if (nome.Length == 0 && uri.Scheme == "file") nome = uri.LastPathSegment ?? "";
        using var entrada = c.ContentResolver!.OpenInputStream(uri) ?? throw new ErroDeImagem(LimitesDeImagem.NaoAbre);
        var tudo = new MemoryStream();
        var pedaco = new byte[64 * 1024];
        for (int n; (n = entrada.Read(pedaco, 0, pedaco.Length)) > 0;)
        {
            if (tudo.Length + n > LimitesDeImagem.Bytes) throw new ErroDeImagem(LimitesDeImagem.Grande);
            tudo.Write(pedaco, 0, n);
        }
        return (tudo.ToArray(), nome);
    }

    public static FonteDeImagem Abrir(byte[] dados, CancellationToken ct)
    {
        var cabecalho = CabecalhoDeImagem.Conferir(dados);
        try
        {
            if (cabecalho is { Tipo: TipoDeImagem.Gif, Animada: true }) return GifAnimado.Abrir(dados, ct);
            if (cabecalho is { Tipo: TipoDeImagem.WebP, Animada: true } && WebPAnimado.Ler(dados) is { } animado)
                return animado.Abrir(dados, (quadro, divisor) => Decodificar(quadro, divisor), ct);
            return Parada(dados, cabecalho);
        }
        catch (Exception e) when (e is not (ErroDeImagem or System.OperationCanceledException))
        {
            Streemu.Util.Log.Info($"[emotes] a imagem escolhida não abriu ({e.GetType().Name}).");
            throw new ErroDeImagem(LimitesDeImagem.NaoAbre);
        }
        catch (Java.Lang.OutOfMemoryError) { throw new ErroDeImagem(LimitesDeImagem.NaoAbre); }
    }

    static FonteDeImagem Parada(byte[] dados, CabecalhoDeImagem c)
    {
        int amostra = 1;
        // a redução do próprio decodificador é por potência de 2: para antes de ficar menor do que se guarda, salvo se a imagem ainda não cabe na memória
        while (Math.Min(c.Largura, c.Altura) / (amostra * 2) >= ConversorDeEmotes.MenorLadoGuardado
               || (long)(c.Largura / amostra) * (c.Altura / amostra) > PixelsNaMemoria) amostra *= 2;
        var (rgba, largura, altura) = Decodificar(dados, amostra, c.Tipo == TipoDeImagem.Jpeg ? Orientacao(dados) : null);
        var (l, a) = ConversorDeEmotes.MedidaGuardada(largura, altura);
        // um PNG animado abre só o primeiro quadro: a tela avisa que entra parado
        return new FonteDeImagem([ConversorDeEmotes.Reduzir(rgba, largura, altura)], l, a, 0, SemAnimacao: c.Animada);
    }

    static (byte[] Rgba, int Largura, int Altura) Decodificar(byte[] dados, int amostra, Matrix? virar = null)
    {
        using var opcoes = new BitmapFactory.Options { InSampleSize = amostra, InPreferredConfig = Bitmap.Config.Argb8888, InScaled = false };
        var imagem = BitmapFactory.DecodeByteArray(dados, 0, dados.Length, opcoes) ?? throw new ErroDeImagem(LimitesDeImagem.NaoAbre);
        try
        {
            if (virar != null)
            {
                var virada = Bitmap.CreateBitmap(imagem, 0, 0, imagem.Width, imagem.Height, virar, true);
                if (!ReferenceEquals(virada, imagem)) { imagem.Recycle(); imagem = virada; }
            }
            int l = imagem.Width, a = imagem.Height;
            var cores = new int[l * a];
            imagem.GetPixels(cores, 0, l, 0, 0, l, a);   // ARGB com o alfa direto, como o conversor espera
            var rgba = new byte[cores.Length * 4];
            for (int i = 0; i < cores.Length; i++)
            {
                int c = cores[i];
                (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = ((byte)(c >> 16), (byte)(c >> 8), (byte)c, (byte)(c >>> 24));
            }
            return (rgba, l, a);
        }
        finally { imagem.Recycle(); }
    }

    // foto da câmera vem deitada com a marca de como virar: o navegador respeita, o BitmapFactory não
    static Matrix? Orientacao(byte[] dados)
    {
        try
        {
            using var fluxo = new MemoryStream(dados);
            using var exif = new Android.Media.ExifInterface(fluxo);
            int o = exif.GetAttributeInt(Android.Media.ExifInterface.TagOrientation, 1);
            if (o is < 2 or > 8) return null;
            var m = new Matrix();
            if (o is 2 or 5 or 7) m.PostScale(-1, 1);
            if (o is 3 or 4) m.PostRotate(180);
            if (o is 6 or 7) m.PostRotate(90);
            if (o is 5 or 8) m.PostRotate(270);
            if (o == 4) m.PostScale(-1, 1);
            return m;
        }
        catch (Exception) { return null; }
    }
}
