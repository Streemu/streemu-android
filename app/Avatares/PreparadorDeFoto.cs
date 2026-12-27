using Android.Graphics;
using Streemu.Net;

namespace Streemu.Proto.Avatares;

/// <summary>
/// A foto escolhida, pronta para a conta: <see cref="Grande"/> e <see cref="Mini"/> vão ao servidor (spec 058) e <see cref="Miniatura"/> é a de
/// sempre, para os amigos que recebem pela sala (apps antigos).
/// </summary>
sealed record FotoPronta(byte[] Grande, byte[] Mini, AvatarPronto Miniatura, string? Aviso);

/// <summary>Da imagem escolhida aos arquivos da conta. Pesado: chamar fora da thread da tela.</summary>
static class PreparadorDeFoto
{
    /// <exception cref="AvatarInvalidoException">Não abriu, é grande demais ou não é imagem.</exception>
    public static FotoPronta Preparar(byte[] bytes)
    {
        var miniatura = PreparadorDeAvatar.PrepararBytes(bytes);
        string? aviso = miniatura.Aviso;
        byte[]? grande = null;
        using var origem = PreparadorDeAvatar.Abrir(bytes, FotoDaConta.LadoGrande);   // num GIF, o primeiro quadro
        if (FotoDaConta.EhGif(bytes) && FotoDaConta.LerGif(bytes) is not { Quadros: 1 })
        {
            grande = FotoDaConta.GifQueCabe(bytes);
            aviso = grande != null ? null
                : "O GIF é grande demais para ficar animado na sua conta (máximo 5 MB, 1024 px e 600 quadros). Enviei o primeiro quadro; para animar, escolha um menor.";
        }
        bool transparente = TemTransparencia(origem);
        grande ??= Codificar(origem, FotoDaConta.LadoGrande, FotoDaConta.MaxGrande, transparente);
        var mini = Codificar(origem, FotoDaConta.LadoMini, FotoDaConta.MaxMini, transparente);
        return new FotoPronta(grande, mini, miniatura, aviso);
    }

    static byte[] Codificar(Bitmap origem, int lado, int teto, bool png)
    {
        using var quadrado = PreparadorDeAvatar.Quadrado(origem, Math.Min(lado, Math.Min(origem.Width, origem.Height)));
        return FotoDaConta.CodificarNoTeto(quadrado.Width, teto, png, (l, qualidade) =>
        {
            var reduzido = l == quadrado.Width ? quadrado : Bitmap.CreateScaledBitmap(quadrado, l, l, true)!;
            using var saida = new MemoryStream();
            reduzido.Compress(png ? Bitmap.CompressFormat.Png! : Bitmap.CompressFormat.Jpeg!, qualidade, saida);
            if (!ReferenceEquals(reduzido, quadrado)) reduzido.Dispose();
            return saida.ToArray();
        }) ?? throw new AvatarInvalidoException("Não consegui reduzir essa imagem o bastante. Escolha outra.");
    }

    static bool TemTransparencia(Bitmap b)
    {
        if (!b.HasAlpha) return false;
        var linha = new int[b.Width];
        for (int y = 0; y < b.Height; y++)
        {
            b.GetPixels(linha, 0, b.Width, 0, y, b.Width, 1);
            foreach (int p in linha) if ((p >>> 24) != 255) return true;
        }
        return false;
    }
}
