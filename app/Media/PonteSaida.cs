namespace Streemu.Media;

/// <summary>
/// Um espectador do navegador visto como destino do mpegts (spec 045, B6). No Android quem escreve aqui é a fila própria dele (EnvioWeb), que começa num
/// quadro-chave e, quando trava, joga tudo fora e volta no próximo. O encoder não sabe que ele existe.
/// Ex.: <c>var ponte = new PonteSaida(par); ponte.Write(blocoDoMux, 0, blocoDoMux.Length);</c>
/// </summary>
sealed class PonteSaida : Stream
{
    const int PacotesDeFolga = 2; // o áudio pode andar até 2 pacotes fora do PTS antes de reancorar
    readonly IParDoNavegador par;
    readonly PonteSaidaTs _demux;
    uint _audioRtp;
    bool _audioIniciado;
    long _quadrosDeVideo, _pacotesDeAudio;
    volatile bool _caiu;

    public PonteSaida(IParDoNavegador par)
    {
        this.par = par;
        _demux = new PonteSaidaTs(Enviar);
        par.Encerrou += () => _caiu = true;
    }

    public long QuadrosDeVideo => Interlocked.Read(ref _quadrosDeVideo);
    public long PacotesDeAudio => Interlocked.Read(ref _pacotesDeAudio);

    /// <summary>Depois que a conexão cai, escrever falha: é o que faz a fila deste espectador parar.</summary>
    public override void Write(byte[] buffer, int offset, int count)
    {
        if (_caiu) throw new IOException("A conexão com o navegador caiu; esperado um par ligado.");
        _demux.Alimentar(buffer.AsSpan(offset, count));
    }

    void Enviar(PonteSaidaQuadro q)
    {
        if (!par.Ligado) return;
        if (q.Midia == PonteSaidaMidia.Audio) { EnviarAudio(q); return; }
        par.EnviarVideo(unchecked((uint)q.Pts90k), q.Dados);
        Interlocked.Increment(ref _quadrosDeVideo);
    }

    void EnviarAudio(PonteSaidaQuadro q)
    {
        // Reancora no PTS quando o áudio sai do relógio (pausa, captura reaberta): sem isso A/V desalinharia para sempre.
        uint doTs = unchecked((uint)(q.Pts90k * 48 / 90));
        foreach (var opus in PonteSaidaTs.PacotesOpus(q.Dados))
        {
            // o encoder do Android não manda o tamanho que o ffmpeg manda (10 ms): a duração vem do próprio pacote
            int amostras = AmostrasDoPacote(opus);
            if (!_audioIniciado || Math.Abs(unchecked((int)(doTs - _audioRtp))) > PacotesDeFolga * amostras) { _audioRtp = doTs; _audioIniciado = true; }
            par.EnviarAudio(_audioRtp, opus);
            _audioRtp += (uint)amostras;
            doTs += (uint)amostras;
            Interlocked.Increment(ref _pacotesDeAudio);
        }
    }

    /// <summary>Quantas amostras a 48 kHz o pacote Opus carrega, pelo byte TOC (RFC 6716, 3.1). Ex.: <c>AmostrasDoPacote([0xFC, 0]) == 960</c> (CELT, 20 ms).</summary>
    public static int AmostrasDoPacote(ReadOnlySpan<byte> opus)
    {
        if (opus.IsEmpty) return 960;
        int config = opus[0] >> 3;
        int quadro = config < 12 ? (config & 3) switch { 0 => 480, 1 => 960, 2 => 1920, _ => 2880 }   // SILK: 10, 20, 40, 60 ms
            : config < 16 ? (config & 1) == 0 ? 480 : 960                                              // híbrido: 10, 20 ms
            : 120 << (config & 3);                                                                     // CELT: 2,5 a 20 ms
        int quadros = (opus[0] & 3) switch { 0 => 1, 3 => opus.Length > 1 ? opus[1] & 0x3F : 1, _ => 2 };
        return Math.Clamp(quadro * quadros, 120, 5760);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) par.Dispose();
        base.Dispose(disposing);
    }

    public override void Flush() { }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException("PonteSaida só recebe o mpegts; não tem tamanho.");
    public override long Position { get => throw new NotSupportedException("PonteSaida não tem posição."); set => throw new NotSupportedException($"PonteSaida não tem posição: pediram {value}."); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("PonteSaida é só de escrita.");
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException($"PonteSaida não volta no fluxo: pediram {offset} a partir de {origin}.");
    public override void SetLength(long value) => throw new NotSupportedException($"PonteSaida não tem tamanho: pediram {value}.");
}
