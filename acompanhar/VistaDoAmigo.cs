namespace Streemu.Acompanhar;

/// <summary>O que o "continuar assistindo" faz quando o amigo tem algo para assistir.</summary>
public enum AlvoDeEntrada
{
    Nada,
    Live,
    Filme,
}

/// <summary>
/// O que alimenta a regra de <see cref="AcompanharAmigos"/> no celular (spec 038, seção 8): a regra só conhece "tem algo ao vivo" e "estou assistindo", e o
/// celular tem dois jeitos de ter algo (uma live ou um filme que o amigo transmite). Fica fora da regra para ela seguir idêntica à do PC.
/// Ex.: <c>VistaDoAmigo.De("c-ana", temLive: false, temFilmeTransmitido: true, assistindoLive: false, assistindoFilme: false)</c> é "Ana tem algo, eu não assisto".
/// </summary>
public static class VistaDoAmigo
{
    /// <summary>C1: só o filme que o amigo transmite conta; filme que pede o arquivo não chega aqui (<paramref name="temFilmeTransmitido"/> falso).</summary>
    public static AmigoVisto De(string amigoId, bool temLive, bool temFilmeTransmitido, bool assistindoLive, bool assistindoFilme) =>
        new(amigoId, temLive || temFilmeTransmitido, assistindoLive || assistindoFilme);

    /// <summary>C3: com live e filme ao mesmo tempo, a live ganha.</summary>
    public static AlvoDeEntrada Alvo(bool temLive, bool temFilmeTransmitido) =>
        temLive ? AlvoDeEntrada.Live : temFilmeTransmitido ? AlvoDeEntrada.Filme : AlvoDeEntrada.Nada;
}
