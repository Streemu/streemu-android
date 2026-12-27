namespace Streemu.Filme;

public enum FaseDoSinal { Normal, SemSinal, Caiu }

/// <summary>
/// O sinal do anfitrião visto por quem assiste (a regra do Windows, SinalDoFilme.cs). O túnel se dá por perdido depois de 8 s sem pacotes; aqui isso vira só um aviso, porque a queda curta de rede
/// volta na mesma ligação e o filme segue com o que já chegou. <see cref="LimiteMs"/> seguidos sem voltar = <see cref="FaseDoSinal.Caiu"/>, definitivo. Antes, a tela ficava parada para sempre
/// quando o app do anfitrião morria: o aviso dele (filme_parar, aos 75 s) só chega se ele estiver vivo.
/// Sem relógio: quem chama passa o tempo. Diferente do Windows, cada passo conta no máximo <see cref="PassoMaxMs"/>: o Android congela o app em segundo plano, e esse tempo não prova que o anfitrião caiu.
/// Pelo mesmo motivo, com a tela escondida (<c>contar: false</c>) a conta volta a zero: quem abre o app de novo tem os 30 s inteiros para a ligação voltar.
/// </summary>
public sealed class SinalDoAnfitriao
{
    public const long LimiteMs = 30_000, PassoMaxMs = 2000;

    long _ultimoMs = -1, _semSinalMs;

    public FaseDoSinal Fase { get; private set; } = FaseDoSinal.Normal;
    /// <summary>Quanto durou, contado, o período sem sinal (o de agora ou o último que acabou).</summary>
    public long SemSinalMs => _semSinalMs;

    /// <summary>Chamar mais de uma vez por segundo, só depois de a ligação ter conectado. Verdadeiro se a fase mudou.</summary>
    public bool Passo(bool conectado, long agoraMs, bool contar = true)
    {
        long dt = _ultimoMs < 0 ? 0 : Math.Clamp(agoraMs - _ultimoMs, 0, PassoMaxMs);
        _ultimoMs = agoraMs;
        if (Fase == FaseDoSinal.Caiu) return false;
        if (conectado)
        {
            if (Fase == FaseDoSinal.Normal) return false;
            Fase = FaseDoSinal.Normal;
            return true;
        }
        if (Fase == FaseDoSinal.Normal) { _semSinalMs = 0; Fase = FaseDoSinal.SemSinal; return true; }
        _semSinalMs = contar ? _semSinalMs + dt : 0;
        if (_semSinalMs < LimiteMs) return false;
        Fase = FaseDoSinal.Caiu;
        return true;
    }
}
