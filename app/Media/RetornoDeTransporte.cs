using System.Buffers.Binary;

namespace Streemu.Media;

/// <summary>
/// O retorno de transporte (transport-cc, draft-holmer-rmcat-transport-wide-cc-extensions-01): o navegador numera cada pacote que manda, o app diz quando cada
/// um chegou, e o controle de banda do navegador vê a fila da rede crescer antes de perder pacote. Sem isto ele só tinha a perda e o REMB, e numa subida
/// apertada passava do que ela aguenta (medido em 2026-12-30: numa de 3 Mbps, um terço dos quadros jogado fora). Pura; uma thread de cada vez.
/// </summary>
sealed class RetornoDeTransporte
{
    /// <summary>O número da extensão na oferta (o ofertante escolhe).</summary>
    public const int Extensao = 3;
    public const string Uri = "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01";
    const int Janela = 500; // quantos números para trás ainda entram num retorno

    readonly Dictionary<long, long> _chegadas = new(); // número, sem a volta dos 16 bits -> microssegundos
    long _maior, _proximo, _limpoAte;
    bool _comecou;
    byte _contagem;

    public void Chegou(ushort numero, long microssegundos)
    {
        if (!_comecou) { _comecou = true; _maior = _proximo = _limpoAte = 0x10000 + numero; }
        long n = _maior + unchecked((short)(numero - (ushort)_maior));
        if (n <= _maior - Janela) return;
        if (n > _maior) _maior = n;
        // chegou depois do retorno que o deu por perdido: o próximo conta de novo a partir dele
        if (_chegadas.TryAdd(n, microssegundos) && n < _proximo) _proximo = n;
    }

    /// <summary>O pacote RTCP com o que chegou desde o anterior (RTPFB, FMT 15), ou nulo quando não há o que contar.</summary>
    public byte[]? Montar(uint remetente, uint midia)
    {
        if (!_comecou || _proximo > _maior) return null;
        long inicio = Math.Max(_proximo, _maior - Janela + 1), primeiro = inicio;
        while (primeiro < _maior && !_chegadas.ContainsKey(primeiro)) primeiro++;
        long referencia = _chegadas.GetValueOrDefault(primeiro) / 64000, anterior = referencia * 64000;
        var estados = new List<int>();
        var deltas = new List<byte>();
        for (long n = inicio; n <= _maior; n++)
        {
            if (!_chegadas.TryGetValue(n, out long quando)) { estados.Add(0); continue; }
            long d = (long)Math.Round((quando - anterior) / 250.0);
            if (d is < short.MinValue or > short.MaxValue) break; // parada de mais de 8 s: o resto vai no retorno seguinte, com outra referência
            if (d is >= 0 and <= 255) { estados.Add(1); deltas.Add((byte)d); }
            else { estados.Add(2); deltas.Add((byte)(d >> 8)); deltas.Add((byte)d); }
            anterior += d * 250;
        }
        if (estados.Count == 0) return null;
        _proximo = inicio + estados.Count;
        for (; _limpoAte < _maior - Janela; _limpoAte++) _chegadas.Remove(_limpoAte);

        int pedacos = (estados.Count + 6) / 7;
        int tamanho = 20 + pedacos * 2 + deltas.Count, enchimento = (4 - tamanho % 4) % 4;
        var p = new byte[tamanho + enchimento];
        p[0] = (byte)(0x8F | (enchimento > 0 ? 0x20 : 0)); p[1] = 205;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), (ushort)(p.Length / 4 - 1));
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4), remetente);
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(8), midia);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(12), (ushort)inicio);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(14), (ushort)estados.Count);
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(16), (uint)(referencia & 0xFFFFFF) << 8 | _contagem++);
        for (int i = 0; i < pedacos; i++)
        {
            int pedaco = 0xC000; // vetor de estados de 2 bits, 7 por pedaço
            for (int k = 0; k < 7 && i * 7 + k < estados.Count; k++) pedaco |= estados[i * 7 + k] << (12 - 2 * k);
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(20 + i * 2), (ushort)pedaco);
        }
        deltas.CopyTo(p, 20 + pedacos * 2);
        if (enchimento > 0) p[^1] = (byte)enchimento;
        return p;
    }
}
