using System.Buffers.Binary;

namespace Streemu.Net;

/// <summary>
/// A foto de perfil guardada na conta (spec 058 do app de PC, "foto de perfil no servidor"): o id, os tetos, o que o celular precisa saber dos
/// formatos para não mandar o que o servidor recusa e a frase de cada erro. Só contas, sem Android: quem decodifica e desenha é o app.
/// </summary>
public static class FotoDaConta
{
    public const int LadoGrande = 512, LadoMini = 128, LadoGif = 1024, QuadrosMaximos = 600;
    public const int MaxGrande = 1024 * 1024, MaxGif = 5 * 1024 * 1024, MaxMini = 48 * 1024;
    /// <summary>O que o app aceita escolher (o original nunca sai do aparelho).</summary>
    public const long MaxArquivo = 25L * 1024 * 1024, MaxPixels = 50_000_000;
    /// <summary>Teto do que é decodificado na memória (4 bytes por pixel).</summary>
    const long MaxPixelsNaMemoria = 12_000_000;

    /// <summary>32 hexadecimais minúsculos. Qualquer outra coisa é ignorada: o id vai num endereço e num nome de arquivo.</summary>
    public static string? IdValido(string? id) => id is { Length: 32 } && id.All(ch => ch is (>= '0' and <= '9') or (>= 'a' and <= 'f')) ? id : null;

    public static bool EhGif(byte[] b) => b.Length > 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8';

    /// <summary>HEIC/HEIF/AVIF: caixa <c>ftyp</c>. O decodificador do Android já devolve essas fotos viradas para o lado certo.</summary>
    public static bool EhHeif(byte[] b) => b.Length > 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p';

    /// <summary>
    /// A potência de 2 da decodificação por amostragem: o lado menor continua com pelo menos <paramref name="ladoFinal"/> px e o bitmap cabe na memória.
    /// </summary>
    public static int Amostragem(int largura, int altura, int ladoFinal)
    {
        int s = 1;
        while (Math.Min(largura, altura) / (s * 2) >= ladoFinal || (long)(largura / s) * (altura / s) > MaxPixelsNaMemoria) s *= 2;
        return s;
    }

    /// <summary>
    /// Codifica até caber no teto: baixa a qualidade (JPEG) e depois o lado. Com transparência é PNG (a qualidade não muda nada). Null se nem o menor coube.
    /// </summary>
    public static byte[]? CodificarNoTeto(int lado, int teto, bool png, Func<int, int, byte[]> codificar)
    {
        for (int l = Math.Max(1, lado); ; l = l * 3 / 4)
        {
            foreach (int q in png ? new[] { 100 } : new[] { 90, 80, 70, 55 })
                if (codificar(l, q) is { } b && b.Length <= teto) return b;
            if (l <= 48) return null;
        }
    }

    /// <summary>O que há num GIF: a tela declarada, os quadros, onde o arquivo termina e se algum quadro passa da tela.</summary>
    public sealed record InfoDoGif(int Largura, int Altura, int Quadros, int Fim, bool QuadroForaDaTela);

    /// <summary>Percorre os blocos sem decodificar a imagem. Null se não é GIF ou está cortado.</summary>
    public static InfoDoGif? LerGif(byte[] b)
    {
        if (!EhGif(b) || b.Length < 13) return null;
        int U16(int i) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(i));
        int w = U16(6), h = U16(8), p = 13, quadros = 0;
        bool fora = false;
        if ((b[10] & 0x80) != 0) p += 3 << ((b[10] & 7) + 1);
        bool SubBlocos()
        {
            while (p < b.Length)
            {
                int n = b[p++];
                if (n == 0) return true;
                p += n;
            }
            return false;
        }
        while (p < b.Length)
        {
            switch (b[p++])
            {
                case 0x3B:
                    return new InfoDoGif(w, h, quadros, p, fora);
                case 0x21:
                    p++;
                    if (!SubBlocos()) return null;
                    break;
                case 0x2C:
                    if (p + 9 > b.Length) return null;
                    if (U16(p) + U16(p + 4) > w || U16(p + 2) + U16(p + 6) > h) fora = true;
                    int marcas = b[p + 8];
                    p += 9;
                    if ((marcas & 0x80) != 0) p += 3 << ((marcas & 7) + 1);
                    p++; // tamanho mínimo do código LZW
                    if (!SubBlocos()) return null;
                    quadros++;
                    break;
                default:
                    return null;
            }
        }
        return null;
    }

    /// <summary>
    /// O GIF animado que vai como está (já sem o que sobra depois do fim, que o servidor recusa). Null se não é animado ou não cabe nos tetos.
    /// </summary>
    public static byte[]? GifQueCabe(byte[] b) =>
        LerGif(b) is { Quadros: >= 2 and <= QuadrosMaximos, QuadroForaDaTela: false, Largura: > 0 and <= LadoGif, Altura: > 0 and <= LadoGif } g && g.Fim <= MaxGif
            ? (g.Fim == b.Length ? b : b[..g.Fim])
            : null;

    /// <summary>A frase de cada erro do servidor (spec 058, 3). O texto do servidor serve de reserva.</summary>
    public static string Frase(string? erro, string? textoServidor = null) => erro switch
    {
        "requisicao_invalida" => "O servidor não entendeu o envio. Atualize o app e tente de novo.",
        "foto_formato" => "Esse tipo de imagem não é aceito. Escolha um JPEG, PNG ou GIF.",
        "foto_dimensoes" => "O tamanho dessa imagem não é aceito. Escolha outra.",
        "foto_invalida" => "Essa imagem parece estar com defeito. Escolha outra.",
        "foto_quadros" => "Esse GIF tem quadros demais (máximo 600). Escolha um mais curto.",
        "foto_grande_demais" => "A foto ficou grande demais. Escolha outra imagem.",
        "token_recusado" or "conta_invalida" => ContaLeve.FraseSessaoEncerrada,
        "foto_bloqueada" => "A moderação impediu fotos novas nesta conta. Tente de novo mais para a frente.",
        "muitas_fotos_hora" => "Muitas trocas de foto nesta hora. Espere um pouco e tente de novo.",
        "muitas_fotos_dia" => "Você chegou ao limite de trocas de foto de hoje. Tente de novo amanhã.",
        "foto_indisponivel" => "O servidor não conseguiu guardar a foto. Tente de novo em instantes.",
        _ => string.IsNullOrWhiteSpace(textoServidor) ? "Não deu para enviar a foto. Tente de novo em instantes." : textoServidor,
    };
}
