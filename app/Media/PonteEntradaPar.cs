namespace Streemu.Media;

/// <summary>
/// A conexão WebRTC com o navegador que transmite (o contrário do <see cref="IParDoNavegador"/>: aqui o app oferta e só recebe). A biblioteca fica atrás desta
/// interface. Ordem: <see cref="Ofertar"/>, <see cref="Responder"/>, candidatos um a um nos dois sentidos, <see cref="Ligou"/>, e então os pacotes.
/// Os eventos vêm das threads da biblioteca: quem assina só enfileira.
/// </summary>
interface IParDeEntrada : IDisposable
{
    bool Ligado { get; }
    event Action? Ligou;
    event Action? Encerrou;
    event Action<CandidatoDoPar>? CandidatoLocal;
    /// <summary>Um pacote RTP já decifrado: é som (Opus) ou vídeo (H.264).</summary>
    event Action<bool, PacoteRtp>? Recebeu;
    /// <summary>Sender Report do navegador: é som ou vídeo, a hora dele (NTP) e o RTP do mesmo instante.</summary>
    event Action<bool, ulong, uint>? Relatorio;
    string Ofertar();
    void Responder(string sdpDaResposta);
    void AdicionarCandidato(CandidatoDoPar candidato);
    /// <summary>PLI: pede um quadro-chave. Sem efeito antes do primeiro pacote de vídeo.</summary>
    void PedirQuadroChave();
    /// <summary>NACK: pede de novo estes pacotes de vídeo.</summary>
    void PedirReenvio(IReadOnlyList<ushort> sequencias);
    /// <summary>REMB: quanto o navegador pode mandar.</summary>
    void AnunciarBanda(long bps);
}
