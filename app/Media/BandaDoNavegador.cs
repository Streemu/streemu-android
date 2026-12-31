using System.Buffers.Binary;

namespace Streemu.Media;

/// <summary>
/// Quanto pedir ao navegador (RTCP REMB). Sem resposta de banda o Chrome fica no bitrate inicial; a SIPSorcery não gera REMB nem transport-cc ao receber (o retorno de transporte é o <see cref="RetornoDeTransporte"/>),
/// então o app manda o dele: começa no teto e só recua com perda de rede medida (o mesmo desenho do controle por perda do WebRTC: acima de 10% corta,
/// abaixo de 2% volta a subir).
/// </summary>
sealed class BandaDoNavegador
{
    public const long Teto = 10_000_000, Piso = 800_000;

    public long Bps { get; private set; } = Teto;

    /// <summary>Uma medida do último segundo.</summary>
    public long Medir(long recebidos, long faltaram)
    {
        long total = recebidos + faltaram;
        if (total >= 20)
        {
            double perda = (double)faltaram / total;
            if (perda > 0.10) Bps = (long)(Bps * (1 - perda / 2));
            else if (perda < 0.02) Bps = (long)(Bps * 1.08);
            Bps = Math.Clamp(Bps, Piso, Teto);
        }
        return Bps;
    }

    /// <summary>O pacote RTCP "REMB" (PSFB, FMT 15), com um só SSRC de mídia.</summary>
    public static byte[] Remb(uint remetente, uint midia, long bps)
    {
        var p = new byte[24];
        p[0] = 0x8F; p[1] = 206;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), (ushort)(p.Length / 4 - 1));
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4), remetente);
        "REMB"u8.CopyTo(p.AsSpan(12));
        ulong mantissa = (ulong)Math.Max(0, bps);
        int exp = 0;
        while (mantissa > 0x3FFFF) { mantissa >>= 1; exp++; }
        p[16] = 1;
        p[17] = (byte)((exp << 2) | (int)(mantissa >> 16));
        p[18] = (byte)(mantissa >> 8);
        p[19] = (byte)mantissa;
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(20), midia);
        return p;
    }
}
