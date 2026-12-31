using System.Diagnostics;
using SIPSorcery.Net;

namespace Streemu.Media;

/// <summary>
/// <see cref="IParDeEntrada"/> com a SIPSorcery (o outro arquivo que a importa, além do <see cref="ParSipSorcery"/>; licença em TERCEIROS.md). A biblioteca
/// não pede reenvio nem manda banda para o que recebe: o NACK, o PLI e o REMB saem daqui, a pedido da <see cref="PonteEntrada"/>, e o retorno de transporte
/// (<see cref="RetornoDeTransporte"/>) a cada 50 ms de pacotes chegando. Sem RTX na oferta, o
/// navegador reenvia no mesmo SSRC. SDP e candidatos trazem IP e nunca vão para log.
/// </summary>
sealed class ParDeEntradaSipSorcery : IParDeEntrada
{
    static readonly string[] Retornos = ["nack", "nack pli", "goog-remb", "transport-cc"];
    const long RetornoACadaUs = 50_000;
    const int EnviosPorSsrc = 60_000;
    /// <summary>O Chrome começa em ~300 kbps e sobe devagar: estes parâmetros dele já começam numa banda que presta. Os outros navegadores ignoram.</summary>
    const string Partida = ";x-google-start-bitrate=3000;x-google-max-bitrate=12000";
    /// <summary>Os perfis H.264 que o navegador pode escolher (nível 5.1: até 1440p/4K, o que ele capturar), cada um com o número do reenvio dele (RTX).</summary>
    // O Chrome codifica no primeiro da lista que ele conhece. Baseline (4200) vai na frente porque é o que ele codifica na placa de vídeo, como para quem
    // assiste pelo navegador; com o "constrained" (42e0) na frente ele caía no OpenH264, no processador de quem transmite (medido no Windows em 2026-12-30).
    // Sem RTX o navegador reenvia o pacote igual, e o SRTP da biblioteca (janela de 64 pacotes) recusa como repetido o que chega com mais de ~80 ms: com ida e
    // volta de 150 ms nada era recuperado. O RTX vem por outro SSRC, com numeração própria, e leva o número original nos dois primeiros bytes (RFC 4588).
    static readonly (int Numero, int Reenvio, string Perfil)[] Perfis = [(104, 105, "420033"), (102, 103, "42e033"), (106, 107, "4d0033"), (108, 109, "640c33"), (110, 113, "640033")];
    const int NumeroDoOpus = 111;

    readonly RTCPeerConnection _pc;
    readonly RetornoDeTransporte _retorno = new();
    readonly Stopwatch _relogio = Stopwatch.StartNew();
    readonly object _envio = new(); // o RTCP sai de duas threads (a da biblioteca e a da ponte), e a cifra dela não é das duas ao mesmo tempo
    long _retornoEm, _enviados;
    long _ssrcVideo = -1, _ssrcSom = -1;
    int _encerrado;

    public event Action? Ligou;
    public event Action? Encerrou;
    public event Action<CandidatoDoPar>? CandidatoLocal;
    public event Action<bool, PacoteRtp>? Recebeu;
    public event Action<bool, ulong, uint>? Relatorio;

    public ParDeEntradaSipSorcery(IReadOnlyList<ServidorIce> servidores)
    {
        _pc = new RTCPeerConnection(new RTCConfiguration
        {
            X_UseRtpFeedbackProfile = true,
            iceServers = servidores.Select(s => new RTCIceServer { urls = s.Url, username = s.Usuario, credential = s.Senha }).ToList(),
        });
        var video = Perfis.Select(p => new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, p.Numero, "H264/90000", $"level-asymmetry-allowed=1;packetization-mode=1;profile-level-id={p.Perfil}{Partida}")
            .WithUpdatedRtcpFeedbackMessages(Retornos)).ToList();
        video.AddRange(Perfis.Select(p => new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, p.Reenvio, "rtx/90000", $"apt={p.Numero}")));
        var som = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, NumeroDoOpus, "opus/48000/2", "minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1;maxaveragebitrate=128000");
        _pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, video, MediaStreamStatusEnum.RecvOnly));
        _pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat> { som }, MediaStreamStatusEnum.RecvOnly));
        _pc.onicecandidate += c => CandidatoLocal?.Invoke(new CandidatoDoPar(ComPrefixo(c.candidate), c.sdpMid, c.sdpMLineIndex));
        _pc.onconnectionstatechange += AoMudarEstado;
        _pc.OnRtpPacketReceived += AoReceber;
        _pc.OnReceiveReport += (_, _, pacote) => AoReceberRelatorio(pacote);
    }

    public bool Ligado => _pc.connectionState == RTCPeerConnectionState.connected;

    public string Ofertar()
    {
        var oferta = _pc.createOffer();
        _pc.setLocalDescription(oferta).GetAwaiter().GetResult();
        return ComNumeroDeTransporte(oferta.sdp);
    }

    /// <summary>
    /// A biblioteca não põe extensão na oferta, nem rtcp-fb no som: entra a do número de transporte, em cada faixa, para o navegador numerar os pacotes.
    /// </summary>
    static string ComNumeroDeTransporte(string sdp)
    {
        sdp = System.Text.RegularExpressions.Regex.Replace(sdp, @"a=mid:[^\r\n]*(\r?\n)",
            m => $"{m.Value}a=extmap:{RetornoDeTransporte.Extensao} {RetornoDeTransporte.Uri}{m.Groups[1].Value}");
        return System.Text.RegularExpressions.Regex.Replace(sdp, $@"a=rtpmap:{NumeroDoOpus} [^\r\n]*(\r?\n)", m => $"{m.Value}a=rtcp-fb:{NumeroDoOpus} transport-cc{m.Groups[1].Value}");
    }

    public void Responder(string sdpDaResposta)
    {
        var resultado = _pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = sdpDaResposta });
        if (resultado != SetDescriptionResultEnum.OK) throw new InvalidDataException($"Resposta do navegador recusada: {resultado}; esperado OK com H.264 e Opus.");
    }

    public void AdicionarCandidato(CandidatoDoPar c) =>
        _pc.addIceCandidate(new RTCIceCandidateInit { candidate = c.Candidato, sdpMid = c.SdpMid, sdpMLineIndex = (ushort)c.Linha });

    static string ComPrefixo(string candidato) => candidato.StartsWith("candidate:", StringComparison.Ordinal) ? candidato : "candidate:" + candidato;

    void AoReceber(System.Net.IPEndPoint de, SDPMediaTypesEnum tipo, RTPPacket pacote)
    {
        bool som = tipo == SDPMediaTypesEnum.audio;
        Entregar(pacote, som);
        Contar(pacote.Header, som); // por último: uma falha ao devolver a contagem (a ligação fechando) não leva o pacote junto
    }

    void Entregar(RTPPacket pacote, bool som)
    {
        // o telephone-event que a biblioteca põe na oferta não é som de verdade
        if (som && pacote.Header.PayloadType != NumeroDoOpus) return;
        var dados = SemEnchimento(pacote);
        var rtp = new PacoteRtp(pacote.Header.SequenceNumber, pacote.Header.Timestamp, pacote.Header.MarkerBit == 1, dados);
        if (!som && Array.Exists(Perfis, p => p.Reenvio == pacote.Header.PayloadType))
        {
            // vazio = pacote de enchimento com que o navegador sonda a banda
            if (DoReenvio(rtp) is { } original) Recebeu?.Invoke(false, original);
            return;
        }
        if (som) Interlocked.Exchange(ref _ssrcSom, pacote.Header.SyncSource);
        else Interlocked.Exchange(ref _ssrcVideo, pacote.Header.SyncSource);
        Recebeu?.Invoke(som, rtp);
    }

    /// <summary>Anota a chegada pelo número de transporte e, de tempos em tempos, devolve ao navegador.</summary>
    void Contar(RTPHeader cabecalho, bool som)
    {
        if (cabecalho.HeaderExtensionFlag != 1) return;
        var dele = cabecalho.GetHeaderExtensions()?.FirstOrDefault(e => e.Id == RetornoDeTransporte.Extensao);
        if (dele?.Data is not { Length: >= 2 } d) return;
        long agora = _relogio.Elapsed.Ticks / 10;
        lock (_envio)
        {
            _retorno.Chegou((ushort)(d[0] << 8 | d[1]), agora);
            if (agora - _retornoEm < RetornoACadaUs) return;
            _retornoEm = agora;
            long midia = Interlocked.Read(ref _ssrcVideo);
            if (midia < 0) midia = som ? cabecalho.SyncSource : Interlocked.Read(ref _ssrcSom);
            if (Ligado && _retorno.Montar(Remetente(), (uint)Math.Max(0, midia)) is { } p) _pc.SendRtcpRaw(SDPMediaTypesEnum.video, p);
        }
    }

    /// <summary>
    /// A biblioteca já tira o enchimento (RFC 3550, 5.1) de um pacote com conteúdo, mas entrega inteiro o que é só enchimento. É o caso da sonda de banda:
    /// os zeros viravam um reenvio do pacote número 0, a fila de ordem recomeçava e a imagem parava até o próximo quadro-chave. Nos outros não se tira nada:
    /// o último byte ali já é vídeo, e lê-lo como contagem cortava o quadro. As contagens do cabeçalho não separam os dois casos (N bytes de vídeo com N de
    /// enchimento dão os mesmos números), o conteúdo sim: H.264 e RTX sempre têm outro byte diferente de zero.
    /// </summary>
    internal static byte[] SemEnchimento(RTPPacket pacote)
    {
        var dados = pacote.Payload;
        bool soEnchimento = pacote.Header.PaddingFlag == 1 && dados.Length > 0 && dados[^1] == dados.Length && dados.AsSpan(0, dados.Length - 1).IndexOfAnyExcept((byte)0) < 0;
        return soEnchimento ? [] : dados;
    }

    /// <summary>O pacote original dentro de um RTX (RFC 4588): os dois primeiros bytes são a sequência dele. Nulo quando não há conteúdo.</summary>
    internal static PacoteRtp? DoReenvio(PacoteRtp rtx) =>
        rtx.Dados.Length > 2 ? rtx with { Sequencia = (ushort)(rtx.Dados[0] << 8 | rtx.Dados[1]), Dados = rtx.Dados[2..] } : null;

    void AoReceberRelatorio(RTCPCompoundPacket pacote)
    {
        if (pacote.SenderReport is not { } r) return;
        // com BUNDLE o "tipo" do relatório não é confiável: quem diz se é som ou vídeo é o SSRC visto nos pacotes
        if (r.SSRC == Interlocked.Read(ref _ssrcVideo)) Relatorio?.Invoke(false, r.NtpTimestamp, r.RtpTimestamp);
        else if (r.SSRC == Interlocked.Read(ref _ssrcSom)) Relatorio?.Invoke(true, r.NtpTimestamp, r.RtpTimestamp);
    }

    /// <summary>
    /// O SSRC que assina o próximo RTCP; chamar com <see cref="_envio"/> preso. A biblioteca guarda o índice do SRTCP em 16 bits (o certo são 31): no pacote
    /// 65.536 do mesmo SSRC ele volta a zero e o navegador recusa tudo dali em diante como repetido. Com 20 retornos por segundo, isso dá uns 50 minutos de
    /// live. O índice é por SSRC, então trocá-lo antes recomeça a conta (a mídia de que o pacote fala vai em outro campo, e é por ela que o navegador se guia).
    /// </summary>
    uint Remetente() => (_pc.VideoStream?.LocalTrack?.Ssrc ?? 0) + 1 + (uint)(_enviados++ / EnviosPorSsrc);

    public void PedirQuadroChave()
    {
        long midia = Interlocked.Read(ref _ssrcVideo);
        if (midia < 0 || !Ligado) return;
        lock (_envio) _pc.SendRtcpFeedback(SDPMediaTypesEnum.video, new RTCPFeedback(Remetente(), (uint)midia, PSFBFeedbackTypesEnum.PLI));
    }

    public void PedirReenvio(IReadOnlyList<ushort> sequencias)
    {
        long midia = Interlocked.Read(ref _ssrcVideo);
        if (midia < 0 || !Ligado) return;
        // cada NACK leva um número e um mapa dos 16 seguintes (RFC 4585)
        for (int i = 0; i < sequencias.Count;)
        {
            ushort primeiro = sequencias[i++];
            int mapa = 0;
            while (i < sequencias.Count && (ushort)(sequencias[i] - primeiro) is >= 1 and <= 16) mapa |= 1 << ((ushort)(sequencias[i++] - primeiro) - 1);
            lock (_envio) _pc.SendRtcpFeedback(SDPMediaTypesEnum.video, new RTCPFeedback(Remetente(), (uint)midia, RTCPFeedbackTypesEnum.NACK, primeiro, (ushort)mapa));
        }
    }

    public void AnunciarBanda(long bps)
    {
        long midia = Interlocked.Read(ref _ssrcVideo);
        if (midia < 0 || !Ligado) return;
        lock (_envio) _pc.SendRtcpRaw(SDPMediaTypesEnum.video, BandaDoNavegador.Remb(Remetente(), (uint)midia, bps));
    }

    void AoMudarEstado(RTCPeerConnectionState estado)
    {
        if (estado == RTCPeerConnectionState.connected) Ligou?.Invoke();
        // "disconnected" fica de fora: é passageiro (troca de Wi-Fi) e a conexão costuma voltar sozinha.
        if (estado is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed) Encerrar();
    }

    void Encerrar()
    {
        if (Interlocked.Exchange(ref _encerrado, 1) == 0) Encerrou?.Invoke();
    }

    public void Dispose()
    {
        _pc.Close("a ponte fechou");
        Encerrar();
    }
}
