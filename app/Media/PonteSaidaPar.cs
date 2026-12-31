namespace Streemu.Media;

/// <summary>STUN ou TURN para a conexão com o navegador; o TURN vem com usuário e senha curtos do relay (<c>/turn</c>).</summary>
sealed record ServidorIce(string Url, string? Usuario = null, string? Senha = null);

/// <summary>Um candidato ICE, com o que o navegador precisa para encaixá-lo (<c>sdpMid</c> e a linha <c>m=</c>).</summary>
sealed record CandidatoDoPar(string Candidato, string? SdpMid, int Linha);

/// <summary>Só números: SDP e candidatos trazem IP e nunca vão para log (regras 4 e 9).</summary>
sealed record ContadoresDoPar(long Nacks, long Reenviados, long NaoGuardados, long PedidosDeQuadroChave);

/// <summary>
/// A conexão WebRTC com um espectador do navegador. A biblioteca fica atrás desta interface (trocar por outra é trocar um arquivo).
/// Ordem: <see cref="Responder"/> à oferta, candidatos um a um nos dois sentidos, <see cref="Ligou"/>, e então os envios.
/// </summary>
interface IParDoNavegador : IDisposable
{
    bool Ligado { get; }
    event Action? Ligou;
    event Action? Encerrou;
    /// <summary>O navegador perdeu quadro e pede um quadro-chave; já vem limitado (1 a cada 2 s). O encoder é um só: quem liga decide.</summary>
    event Action? PediuQuadroChave;
    event Action<CandidatoDoPar>? CandidatoLocal;
    /// <summary>Devolve o SDP da resposta; recusa oferta sem H.264 e Opus.</summary>
    string Responder(string sdpDaOferta);
    void AdicionarCandidato(CandidatoDoPar candidato);
    void EnviarVideo(uint rtp90k, byte[] annexB);
    void EnviarAudio(uint rtp48k, byte[] opus);
    ContadoresDoPar Contadores();
}
