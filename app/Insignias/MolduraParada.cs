using Android.Graphics;
using Streemu.Net;
using LogApp = Streemu.Util.Log;
using Path = Android.Graphics.Path;

namespace Streemu.Proto.Insignias;

/// <summary>
/// A insígnia parada COM moldura, para as miniaturas do fichário e para a carta grande sem o motor: o tecido ou o aro, a janela com a arte dentro e, por cima, o que sai da moldura. Uma imagem só, composta uma vez
/// (<see cref="FicharioDoApp"/> a guarda no disco e na memória), sem foil, brilho nem nada que se mexa: o que o motor do PC faz com a carta parada, menos o que é movimento. As medidas vêm de
/// <see cref="PacoteDeInsignia.Moldura"/>; sem moldura no pacote, sem camada que sirva ou com falha, devolve nulo e a tela fica com o que tinha.
/// </summary>
static class MolduraParada
{
    /// <summary>
    /// Compõe a carta numa imagem de <paramref name="largura"/> px (proporção do manifesto, em geral 5:7). Chamar fora da thread da tela. Nulo com <paramref name="semMoldura"/> verdadeiro: o pacote não traz moldura
    /// (vale lembrar); nulo com ele falso: falhou agora (memória, camada ilegível), então tente de novo mais tarde.
    /// </summary>
    public static Bitmap? Compor(PacoteDeInsignia pacote, int largura, out bool semMoldura)
    {
        var moldura = pacote.Moldura();
        var camadas = pacote.CamadasDaMoldura();
        semMoldura = moldura == null || camadas.Count == 0;
        if (semMoldura || largura < 16) return null;
        var (w, h) = PacoteDeInsignia.Tamanho(pacote.Manifesto()) ?? (1000, 1400);
        int altura = (int)Math.Round(largura * (double)h / w);
        float W = largura, H = altura;
        var saida = Bitmap.CreateBitmap(largura, altura, Bitmap.Config.Argb8888!)!;
        try
        {
            using var tela = new Canvas(saida);
            using var cartaPath = new Path();
            using var janelaPath = new Path();
            float raio = 0.055f * W;
            using var cartaRect = new RectF(0, 0, W, H);
            cartaPath.AddRoundRect(cartaRect, raio, raio, Path.Direction.Cw!);
            var jan = new RectF((float)moldura.X * W, (float)moldura.Y * H, (float)(moldura.X + moldura.Largura) * W, (float)(moldura.Y + moldura.Altura) * H);
            janelaPath.AddRoundRect(jan, 0.034f * W, 0.034f * W, Path.Direction.Cw!);
            // onde as camadas se esticam: no Costura só a janela; no motor antigo a carta inteira, recortada pela janela
            var alvoDaArte = moldura.Costura ? jan : cartaRect;

            using (var fundo = new Paint(PaintFlags.AntiAlias))
            {
                Color a = Color.ParseColor(moldura.Cor), b = Color.ParseColor(moldura.Cor2); // Color, não int: o int cairia no construtor de long, que só existe do Android 10 em diante
                if (moldura.Costura) fundo.SetShader(new LinearGradient(0, 0, W * 0.6f, H, a, b, Shader.TileMode.Clamp!)); // o tecido do Costura vai do claro ao escuro da paleta (o brilho do meio é do motor)
                else fundo.SetShader(new LinearGradient(0, 0, W * 0.35f, H, Misturar(a, Color.ParseColor("#1a1428"), 0.55f), b, Shader.TileMode.Clamp!));
                tela.DrawPath(cartaPath, fundo);
            }

            int desenhadas = 0;
            tela.Save();
            tela.ClipPath(janelaPath);
            foreach (var (nome, fora) in camadas) if (!fora && Camada(tela, pacote, nome, alvoDaArte)) desenhadas++;
            tela.Restore();

            using (var contorno = new Paint(PaintFlags.AntiAlias) { StrokeWidth = Math.Max(1f, 0.006f * W) })
            {
                contorno.SetStyle(Paint.Style.Stroke);
                contorno.Color = moldura.Costura ? Color.Argb(166, 10, 5, 28) : Color.Argb(36, 255, 255, 255);
                tela.DrawPath(janelaPath, contorno);
                if (moldura.Costura)
                {
                    // o pesponto: uma linha tracejada rente à borda, na cor da linha da paleta
                    contorno.Color = Color.ParseColor(moldura.Linha);
                    contorno.StrokeWidth = Math.Max(1f, 0.007f * W);
                    contorno.StrokeCap = Paint.Cap.Round;
                    contorno.SetPathEffect(new DashPathEffect(new[] { 0.026f * W, 0.014f * W }, 0));
                    float d = 0.02f * W;
                    using var costura = new Path();
                    costura.AddRoundRect(new RectF(d, d, W - d, H - d), raio * 0.8f, raio * 0.8f, Path.Direction.Cw!);
                    tela.DrawPath(costura, contorno);
                }
                else
                {
                    contorno.SetPathEffect(null);
                    contorno.Color = Color.ParseColor(moldura.Cor);
                    contorno.StrokeWidth = Math.Max(1.5f, 0.012f * W);
                    using var aro = new Path();
                    float d = contorno.StrokeWidth / 2;
                    aro.AddRoundRect(new RectF(d, d, W - d, H - d), raio, raio, Path.Direction.Cw!);
                    tela.DrawPath(aro, contorno);
                }
            }

            // o que sai da moldura (a Mumu por cima do tecido): sem o recorte da janela, só o da carta
            tela.Save();
            tela.ClipPath(cartaPath);
            foreach (var (nome, fora) in camadas) if (fora && Camada(tela, pacote, nome, alvoDaArte)) desenhadas++;
            tela.Restore();

            if (desenhadas > 0) return saida;
        }
        catch (Exception e) when (e is Java.Lang.OutOfMemoryError or Java.Lang.RuntimeException or InvalidOperationException) { LogApp.Info("[insignias] moldura: " + e.GetType().Name); }
        saida.Recycle();
        return null;
    }

    static bool Camada(Canvas tela, PacoteDeInsignia pacote, string nome, RectF alvo)
    {
        if (pacote.Posicao(nome) is not { } p) return false;
        var medida = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeByteArray(pacote.Bytes, p.Pos, p.Tam, medida);
        if (medida.OutWidth <= 0 || medida.OutWidth > 4096 || medida.OutHeight <= 0 || medida.OutHeight > 4096) return false;
        int amostra = 1;
        while (medida.OutWidth / (amostra * 2) >= alvo.Width()) amostra *= 2; // uma camada por vez e no tamanho em que aparece
        using var camada = BitmapFactory.DecodeByteArray(pacote.Bytes, p.Pos, p.Tam, new BitmapFactory.Options { InSampleSize = amostra });
        if (camada == null) return false;
        using var pincel = new Paint(PaintFlags.FilterBitmap);
        // object-fit: cover do motor: a camada cobre o alvo sem entortar, cortando o que passa
        float escala = Math.Max(alvo.Width() / camada.Width, alvo.Height() / camada.Height);
        float lw = camada.Width * escala, lh = camada.Height * escala;
        var destino = new RectF(alvo.CenterX() - lw / 2, alvo.CenterY() - lh / 2, alvo.CenterX() + lw / 2, alvo.CenterY() + lh / 2);
        tela.DrawBitmap(camada, null, destino, pincel);
        camada.Recycle();
        return true;
    }

    static Color Misturar(Color a, Color b, float parteDeA) =>
        Color.Rgb((int)(Color.GetRedComponent(a) * parteDeA + Color.GetRedComponent(b) * (1 - parteDeA)), (int)(Color.GetGreenComponent(a) * parteDeA + Color.GetGreenComponent(b) * (1 - parteDeA)), (int)(Color.GetBlueComponent(a) * parteDeA + Color.GetBlueComponent(b) * (1 - parteDeA)));
}
