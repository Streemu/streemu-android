using System.Diagnostics;
using SIPSorcery.Net;

namespace Streemu.Media;

/// <summary>
/// <see cref="IParDoNavegador"/> com a SIPSorcery. É o único arquivo que a importa (licença: BSD-3 com restrição de uso; ver TERCEIROS.md).
/// A biblioteca guarda os pacotes enviados e os reenvia quando o navegador manda NACK. Sem <c>transport-cc</c>/REMB: nada muda o bitrate do encoder.
/// Ex.: <c>var par = new ParSipSorcery(servidoresIce); var resposta = par.Responder(oferta);</c>
/// </summary>
sealed class ParSipSorcery : IParDoNavegador
{
    static readonly string[] Retornos = ["nack", "nack pli"];
    static readonly TimeSpan EntreQuadrosChave = TimeSpan.FromSeconds(2);

    readonly RTCPeerConnection _pc;
    long _pedidos, _ultimoPedido;
    int _encerrado;

    public event Action? Ligou;
    public event Action? Encerrou;
    public event Action? PediuQuadroChave;
    public event Action<CandidatoDoPar>? CandidatoLocal;

    public ParSipSorcery(IReadOnlyList<ServidorIce> servidores)
    {
        _pc = new RTCPeerConnection(new RTCConfiguration
        {
            X_UseRtpFeedbackProfile = true,
            iceServers = servidores.Select(s => new RTCIceServer { urls = s.Url, username = s.Usuario, credential = s.Senha }).ToList(),
        });
        _pc.onicecandidate += c => CandidatoLocal?.Invoke(new CandidatoDoPar(ComPrefixo(c.candidate), c.sdpMid, c.sdpMLineIndex));
        _pc.onconnectionstatechange += AoMudarEstado;
        _pc.OnReceiveReport += (_, _, pacote) => AoReceberRelatorio(pacote);
    }

    public bool Ligado => _pc.connectionState == RTCPeerConnectionState.connected;

    public string Responder(string sdpDaOferta)
    {
        var video = PonteSaidaOferta.H264(sdpDaOferta);
        var audio = PonteSaidaOferta.Opus(sdpDaOferta);
        Faixa(SDPMediaTypesEnum.video, new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, video.Numero, "H264/90000", video.Fmtp).WithUpdatedRtcpFeedbackMessages(Retornos));
        Faixa(SDPMediaTypesEnum.audio, new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, audio.Numero, "opus/48000/2", audio.Fmtp));
        var resultado = _pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdpDaOferta });
        if (resultado != SetDescriptionResultEnum.OK) throw new InvalidDataException($"Oferta do navegador recusada: {resultado}; esperado OK com H.264 e Opus.");
        var resposta = _pc.createAnswer();
        _pc.setLocalDescription(resposta).GetAwaiter().GetResult();
        return resposta.sdp;
    }

    void Faixa(SDPMediaTypesEnum tipo, SDPAudioVideoMediaFormat formato) =>
        _pc.addTrack(new MediaStreamTrack(tipo, false, new List<SDPAudioVideoMediaFormat> { formato }, MediaStreamStatusEnum.SendOnly));

    public void AdicionarCandidato(CandidatoDoPar c) =>
        _pc.addIceCandidate(new RTCIceCandidateInit { candidate = c.Candidato, sdpMid = c.SdpMid, sdpMLineIndex = (ushort)c.Linha });

    static string ComPrefixo(string candidato) => candidato.StartsWith("candidate:", StringComparison.Ordinal) ? candidato : "candidate:" + candidato;

    public void EnviarVideo(uint rtp90k, byte[] annexB) => _pc.SendVideoAt(rtp90k, annexB);

    public void EnviarAudio(uint rtp48k, byte[] opus) => _pc.SendAudioAt(rtp48k, (uint)PonteSaida.AmostrasDoPacote(opus), opus);

    public ContadoresDoPar Contadores()
    {
        var m = _pc.VideoStream?.RetransmissionMetrics;
        return new ContadoresDoPar(m?.NacksReceived ?? 0, m?.PacketsRetransmitted ?? 0, m?.PacketsNotKept ?? 0, Interlocked.Read(ref _pedidos));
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

    void AoReceberRelatorio(RTCPCompoundPacket pacote)
    {
        if (!PedeQuadroChave(pacote)) return;
        Interlocked.Increment(ref _pedidos);
        long agora = Stopwatch.GetTimestamp(), antes = Interlocked.Read(ref _ultimoPedido);
        if (antes != 0 && Stopwatch.GetElapsedTime(antes, agora) < EntreQuadrosChave) return;
        if (Interlocked.CompareExchange(ref _ultimoPedido, agora, antes) == antes) PediuQuadroChave?.Invoke();
    }

    static bool PedeQuadroChave(RTCPCompoundPacket pacote) =>
        pacote.FeedbackMessages.Any(f => f.Header.PacketType == RTCPReportTypesEnum.PSFB && f.Header.PayloadFeedbackMessageType is PSFBFeedbackTypesEnum.PLI or PSFBFeedbackTypesEnum.FIR);

    public void Dispose()
    {
        _pc.Close("a ponte fechou");
        Encerrar();
    }
}
