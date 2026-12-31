namespace Streemu.Media;

/// <summary>
/// Para onde a <see cref="PonteEntrada"/> escreve o TS (no celular, direto no demux do player; no teste, um de mentira). No Windows quem implementa é o ffmpeg
/// que serve o player por SRT (<c>RemuxSrt.cs</c>, de onde esta interface veio sozinha).
/// </summary>
interface IRemux : IDisposable
{
    /// <summary>Quem lê começou a ler. Uma vez.</summary>
    event Action? Abriu;
    /// <summary>Saiu sozinho.</summary>
    event Action? Morreu;
    /// <summary>Falso se o bloco não coube (ninguém está lendo): o bloco e os anteriores foram jogados fora.</summary>
    bool Escrever(byte[] bloco);
    void Esvaziar();
    /// <summary>
    /// Há onde mostrar, mas a imagem se perdeu e só um quadro-chave a traz de volta, com o <see cref="Escrever"/> seguindo verdadeiro: no celular, o
    /// decodificador que reabriu (codec caído, tela trocada que ele recusa ou que voltou depois de destruída).
    /// </summary>
    bool SemImagem => false;
}
