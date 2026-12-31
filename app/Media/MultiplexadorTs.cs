namespace Streemu.Media;

/// <summary>
/// MPEG-TS mínimo com um vídeo H.264 e um áudio Opus, no formato que o ffmpeg escreve e lê (e que o <see cref="PonteSaidaTs"/> também lê).
/// Feito aqui, e não pelo ffmpeg a partir de H.264 cru, porque o quadro do navegador vem em taxa variável e o relógio tem de ser o do RTP
/// (com H.264 cru o ffmpeg inventa o PTS; na prova T6 o áudio e o vídeo se afastaram segundos). Cada chamada entrega um bloco de pacotes de 188 bytes.
/// </summary>
sealed class MultiplexadorTs(Action<byte[]> saida)
{
    const int Pacote = 188, PidPmt = 0x1000, PidVideo = 0x100, PidAudio = 0x101;
    const long RepetirTabelas = 90000 / 2;

    readonly Dictionary<int, int> _contadores = new();
    long? _tabelasEm;

    /// <summary>Esquece as tabelas já mandadas: quem lê recomeçou do zero.</summary>
    public void Recomecar() => _tabelasEm = null;

    public void Video(long pts, byte[] annexB, bool chave)
    {
        var bloco = new MemoryStream(annexB.Length + annexB.Length / 40 + 600);
        Tabelas(bloco, pts, forcar: chave);
        // o PCR fica um pouco atrás do PTS: é o relógio de quem demultiplexa
        Pes(bloco, PidVideo, 0xE0, pts, annexB, pcr: Math.Max(0, pts - 9000), chave);
        saida(bloco.ToArray());
    }

    public void Audio(long pts, ReadOnlySpan<byte> opus)
    {
        var bloco = new MemoryStream(512);
        Tabelas(bloco, pts, forcar: false);
        // cabeçalho de controle do Opus em TS: 0x7F 0xE0 e o tamanho em bytes 0xFF mais o resto
        int cheios = opus.Length / 255;
        var carga = new byte[2 + cheios + 1 + opus.Length];
        carga[0] = 0x7F; carga[1] = 0xE0;
        carga.AsSpan(2, cheios).Fill(0xFF);
        carga[2 + cheios] = (byte)(opus.Length % 255);
        opus.CopyTo(carga.AsSpan(3 + cheios));
        Pes(bloco, PidAudio, 0xBD, pts, carga, pcr: null, chave: false);
        saida(bloco.ToArray());
    }

    void Tabelas(MemoryStream bloco, long pts, bool forcar)
    {
        if (!forcar && _tabelasEm is { } antes && pts - antes < RepetirTabelas && pts >= antes) return;
        _tabelasEm = pts;
        Secao(bloco, 0, [0x00, 0xB0, 13, 0x00, 0x01, 0xC1, 0x00, 0x00, 0x00, 0x01, 0xE0 | (PidPmt >> 8), PidPmt & 0xFF]);
        byte[] pmt =
        [
            0x02, 0xB0, 0, 0x00, 0x01, 0xC1, 0x00, 0x00,
            0xE0 | (PidVideo >> 8), PidVideo & 0xFF, 0xF0, 0x00,               // PCR no vídeo, sem descritores do programa
            0x1B, 0xE0 | (PidVideo >> 8), PidVideo & 0xFF, 0xF0, 0x00,         // H.264
            0x06, 0xE0 | (PidAudio >> 8), PidAudio & 0xFF, 0xF0, 10,           // dados privados: Opus
            0x05, 4, (byte)'O', (byte)'p', (byte)'u', (byte)'s', 0x7F, 2, 0x80, 2, // registro "Opus" e estéreo
        ];
        pmt[2] = (byte)(pmt.Length - 3 + 4);
        Secao(bloco, PidPmt, pmt);
    }

    void Secao(MemoryStream bloco, int pid, byte[] secao)
    {
        var p = new byte[Pacote];
        p.AsSpan().Fill(0xFF);
        Cabecalho(p, pid, inicio: true, adaptacao: false);
        p[4] = 0; // pointer_field
        secao.CopyTo(p, 5);
        uint crc = Crc32(secao);
        for (int i = 0; i < 4; i++) p[5 + secao.Length + i] = (byte)(crc >> (24 - 8 * i));
        bloco.Write(p);
    }

    void Cabecalho(byte[] p, int pid, bool inicio, bool adaptacao)
    {
        int contador = _contadores.TryGetValue(pid, out var c) ? (c + 1) & 0x0F : 0;
        _contadores[pid] = contador;
        p[0] = 0x47;
        p[1] = (byte)((inicio ? 0x40 : 0) | (pid >> 8));
        p[2] = (byte)pid;
        p[3] = (byte)((adaptacao ? 0x30 : 0x10) | contador);
    }

    void Pes(MemoryStream bloco, int pid, byte id, long pts, byte[] carga, long? pcr, bool chave)
    {
        var pes = new byte[14 + carga.Length];
        pes[2] = 1; pes[3] = id;
        int tamanho = 8 + carga.Length; // vídeo grande vai com 0 (sem tamanho); os demais dizem o tamanho e saem sem esperar o próximo quadro
        if (tamanho <= 0xFFFF) { pes[4] = (byte)(tamanho >> 8); pes[5] = (byte)tamanho; }
        pes[6] = 0x84; pes[7] = 0x80; pes[8] = 5;
        ulong t = (ulong)pts & 0x1_FFFF_FFFF;
        pes[9] = (byte)(0x21 | ((t >> 29) & 0x0E));
        pes[10] = (byte)(t >> 22);
        pes[11] = (byte)(((t >> 14) & 0xFE) | 1);
        pes[12] = (byte)(t >> 7);
        pes[13] = (byte)(((t << 1) & 0xFE) | 1);
        carga.CopyTo(pes, 14);

        for (int lido = 0; lido < pes.Length;)
        {
            var p = new byte[Pacote];
            bool primeiro = lido == 0, comPcr = primeiro && pcr != null;
            int falta = pes.Length - lido;
            int campo = comPcr ? 8 : 0; // bytes do campo de adaptação (contando o de tamanho)
            int cabe = Pacote - 4 - campo;
            if (falta < cabe) { campo += cabe - falta; cabe = falta; } // o último pacote completa com enchimento na adaptação
            Cabecalho(p, pid, primeiro, adaptacao: campo > 0);
            if (campo > 0)
            {
                p[4] = (byte)(campo - 1);
                if (campo > 1)
                {
                    p[5] = (byte)((comPcr ? 0x10 : 0) | (comPcr && chave ? 0x40 : 0));
                    int i = 6;
                    if (comPcr)
                    {
                        ulong b = (ulong)pcr!.Value & 0x1_FFFF_FFFF;
                        p[6] = (byte)(b >> 25); p[7] = (byte)(b >> 17); p[8] = (byte)(b >> 9); p[9] = (byte)(b >> 1);
                        p[10] = (byte)(((b & 1) << 7) | 0x7E); p[11] = 0;
                        i = 12;
                    }
                    p.AsSpan(i, 4 + campo - i).Fill(0xFF);
                }
            }
            pes.AsSpan(lido, cabe).CopyTo(p.AsSpan(4 + campo));
            lido += cabe;
            bloco.Write(p);
        }
    }

    static uint Crc32(ReadOnlySpan<byte> dados)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in dados)
        {
            crc ^= (uint)b << 24;
            for (int i = 0; i < 8; i++) crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
        }
        return crc;
    }
}
