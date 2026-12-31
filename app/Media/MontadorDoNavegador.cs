namespace Streemu.Media;

/// <summary>
/// Do RTP do navegador ao MPEG-TS: põe o vídeo e o áudio na mesma linha do tempo e escreve os dois no <see cref="MultiplexadorTs"/>. O áudio está sempre
/// no TS: sem som vindo do navegador (live de janela ou de tela, sem a caixa de áudio), entra silêncio. Declarar a faixa só quando ela aparecesse faria o
/// player esperar por ela para abrir, ou nunca tocá-la. Uma thread de cada vez.
/// </summary>
sealed class MontadorDoNavegador
{
    /// <summary>Um quadro Opus de 20 ms em silêncio (CELT, banda inteira).</summary>
    public static readonly byte[] Silencio = [0xF8, 0xFF, 0xFE];
    const long QuadroDeSom = 1800;           // 20 ms em 90 kHz
    const long AtrasoDoSilencio = 90 * 300;  // quanto o silêncio fica atrás do vídeo
    const long Folga = 90 * 25;
    const long MaiorBuraco = 90000 * 5;
    /// <summary>Sem pacote de som por este tempo, a live está sem som e o silêncio passa a encher a faixa.</summary>
    const long SomSumidoMs = 500;
    /// <summary>Quanto o vídeo precisa ter seguido sozinho para a volta do som contar como "a fonte ficou sem som", e não como a rede parada (aí os dois param juntos).</summary>
    const long VideoSozinhoMs = 200;
    /// <summary>Som chegando e sendo jogado fora por este tempo: a linha dele está errada e nenhum relatório a consertou. Maior que o maior acerto de um relatório (5 s).</summary>
    const long DescartandoDemaisMs = 6000;
    /// <summary>Desvio que vale mexer numa linha do som já alinhada: abaixo disto o salto incomodaria mais que o erro.</summary>
    const long DesvioQueRealinha = 90 * 200;

    readonly MultiplexadorTs _ts;
    readonly LinhaDoTempoRtp _video = new(90000), _som = new(48000);
    long _proximoSom = -1;
    long _ultimoVideo = -1;
    long _videoEm, _somEm = -SomSumidoMs; // _somEm: o último pacote que ENTROU no TS
    long _somChegouEm = -SomSumidoMs, _videoSozinhoDesde = -1; // _somChegouEm: o último que chegou, entrando ou não
    bool _alinhado, _comecouVideo;
    bool _naoRecuar; // um relatório já pôs o som atrás do silêncio: recuar tanto de novo o faria sumir outra vez
    int _geracao; // sobe a cada Recomecar: quem está escrevendo percebe que a linha do tempo zerou

    public MontadorDoNavegador(Action<byte[]> saida) => _ts = new MultiplexadorTs(saida);

    /// <summary>Quanto o áudio foi acertado pelos relatórios RTCP, em ms (nulo enquanto não chegaram os dois).</summary>
    public long? CorrecaoDoSomMs { get; private set; }
    public long QuadrosDeSom { get; private set; }
    public long Silencios { get; private set; }

    /// <summary>Recomeça o TS num quadro-chave (o remuxador foi reaberto).</summary>
    public void Recomecar() { _ts.Recomecar(); _comecouVideo = false; _proximoSom = -1; _geracao++; }

    public void Video(QuadroH264 q, long agoraMs)
    {
        long pts = _video.Pts(q.Tempo, agoraMs);
        if (!_comecouVideo && !q.Chave) return;
        if (pts <= _ultimoVideo) pts = _ultimoVideo + 1; // o PTS do vídeo nunca volta
        _ultimoVideo = pts;
        _videoEm = agoraMs;
        _comecouVideo = true;
        if (_videoSozinhoDesde < 0 && agoraMs - _somChegouEm >= SomSumidoMs / 2) _videoSozinhoDesde = agoraMs;
        if (_proximoSom < 0) _proximoSom = pts; // o som (ou o silêncio) começa junto com o primeiro quadro
        _ts.Video(pts, q.AnnexB, q.Chave);
    }

    /// <summary>
    /// Um quadro-chave já visto, de novo, com o PTS de agora: dá imagem a um remuxador novo enquanto o navegador não manda quadro (janela minimizada).
    /// Não passa pela linha do RTP: o próximo quadro de verdade foi capturado depois disto e chega com PTS maior.
    /// </summary>
    public void Repetir(QuadroH264 q, long agoraMs)
    {
        if (!q.Chave || _ultimoVideo < 0) return;
        long pts = Math.Max(_ultimoVideo + 1, _ultimoVideo + (agoraMs - _videoEm) * 90);
        _ultimoVideo = pts;
        _videoEm = agoraMs;
        _comecouVideo = true;
        if (_proximoSom < 0) _proximoSom = pts;
        _ts.Video(pts, q.AnnexB, chave: true); // por último: se a fila encher aqui, o Recomecar vale sobre o que foi posto acima
    }

    public void Som(uint rtp, byte[] opus, long agoraMs)
    {
        long pts = _som.Pts(rtp, agoraMs);
        // o navegador que troca de fonte (aba com som, janela sem som, aba de novo) para de mandar e volta: o RTP pode ter ficado parado nesse meio-tempo
        bool voltou = agoraMs - _somChegouEm >= SomSumidoMs && _videoSozinhoDesde >= 0 && agoraMs - _videoSozinhoDesde >= VideoSozinhoMs;
        _somChegouEm = agoraMs;
        _videoSozinhoDesde = -1;
        if (!_comecouVideo || opus.Length == 0) return;
        bool descartando = agoraMs - _somEm >= DescartandoDemaisMs;
        if (voltou || descartando)
        {
            long novo = Realinhar(pts, agoraMs);
            if (!voltou && novo > pts) _naoRecuar = true;
            pts = novo;
        }
        if (pts < _proximoSom - Folga) return; // chegou depois de o silêncio já ter ocupado o lugar (ou é de antes do primeiro quadro)
        _somEm = agoraMs; // só o que entra: com o som sendo jogado fora, o silêncio tem de continuar enchendo a faixa
        if (pts - _proximoSom > MaiorBuraco) _proximoSom = pts; // salto do relógio: não vale encher minutos de silêncio
        while (pts > _proximoSom + Folga) if (!Escrever(Silencio, silencio: true)) return;
        Escrever(opus, silencio: false);
    }

    /// <summary>Põe a linha do som onde o vídeo está agora (pela chegada), se ela estiver longe; o próximo relatório de som dá o acerto fino.</summary>
    long Realinhar(long pts, long agoraMs)
    {
        long esperado = _ultimoVideo + (agoraMs - _videoEm) * 90;
        if (Math.Abs(pts - esperado) <= DesvioQueRealinha) return pts;
        _som.Deslocar(esperado - pts);
        _som.EsquecerRelatorio(); // o guardado é de antes da pausa e puxaria o som de volta para o lugar velho
        _alinhado = false;
        return esperado;
    }

    public void Relatorio(bool som, ulong ntp, uint rtp)
    {
        (som ? _som : _video).Relatorio(ntp, rtp);
        // depois do primeiro acerto só um relatório de SOM muda a linha do som, e só se o desvio for grande
        if (_alinhado && !som) return;
        if (_video.Correcao(_som) is not { } d || _alinhado && Math.Abs(d) <= DesvioQueRealinha) return;
        // o silêncio fica AtrasoDoSilencio atrás do vídeo: som puxado para antes disso é jogado fora, e o realinhamento voltaria em ciclo
        if (_naoRecuar && d < -AtrasoDoSilencio) return;
        _alinhado = true;
        _som.Deslocar(d);
        CorrecaoDoSomMs = d / 90;
    }

    /// <summary>
    /// Chamar de tempos em tempos: enche com silêncio a faixa de uma live sem som. A conta parte do PTS do último quadro (relógio do navegador), não do
    /// relógio daqui: com o deste PC, horas de live acumulariam a diferença entre os dois e o silêncio passaria na frente do som de verdade.
    /// </summary>
    public void Tique(long agoraMs)
    {
        if (!_comecouVideo || agoraMs - _somEm < SomSumidoMs) return;
        long ate = _ultimoVideo + (agoraMs - _videoEm) * 90 - AtrasoDoSilencio;
        if (ate - _proximoSom > MaiorBuraco) _proximoSom = ate - 90000;
        while (_proximoSom < ate) if (!Escrever(Silencio, silencio: true)) return;
    }

    /// <summary>
    /// Falso quando o repasse recomeçou no meio da escrita (fila cheia): a linha do tempo zerou e quem chama tem de parar. Somar a duração por cima
    /// do -1 fazia o laço do silêncio voltar ao começo da live e não sair mais, com um núcleo a 100%.
    /// </summary>
    bool Escrever(byte[] opus, bool silencio)
    {
        int geracao = _geracao;
        _ts.Audio(_proximoSom, opus);
        if (geracao != _geracao) return false;
        _proximoSom += Duracao(opus);
        if (silencio) Silencios++; else QuadrosDeSom++;
        return true;
    }

    /// <summary>A duração de um pacote Opus, em 90 kHz (RFC 6716, byte TOC). O Chrome manda 20 ms; outros tamanhos também entram certos.</summary>
    public static long Duracao(byte[] opus)
    {
        if (opus.Length == 0) return QuadroDeSom;
        int config = opus[0] >> 3;
        long quadro = config >= 16 ? 225L << (config & 3)                 // CELT: 2,5 a 20 ms
            : config >= 12 ? ((config & 1) == 0 ? 900 : 1800)             // híbrido: 10 ou 20 ms
            : (config & 3) switch { 0 => 900, 1 => 1800, 2 => 3600, _ => 5400 }; // SILK: 10 a 60 ms
        int quantos = (opus[0] & 3) switch { 0 => 1, 3 => opus.Length > 1 ? opus[1] & 0x3F : 1, _ => 2 };
        return Math.Clamp(quadro * quantos, 225, 10800);
    }
}
