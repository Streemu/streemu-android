namespace Streemu.Filme;

/// <summary>
/// Quanto quem assiste espera antes de abrir o SRT de novo depois que ele caiu sozinho. A primeira queda reconecta quase na hora; quem cai em seguida espera mais, porque cada conexão no meio de uma
/// época pode fazer o anfitrião reabrir o envio para todos. Vale para o filme inteiro, não por época: uma ligação que cai a cada segundo não recomeça do zero a cada época nova.
/// Sem relógio: quem chama passa o tempo (ms).
/// </summary>
public sealed class RitmoDeReconexao
{
    const long JanelaMs = 60_000;
    static readonly int[] EsperasMs = { 250, 1000, 2000, 4000, 8000 };
    readonly Queue<long> _quedas = new();

    /// <summary>Uma queda (ou uma tentativa que não conectou) agora; devolve quanto esperar até tentar de novo.</summary>
    public int Caiu(long agoraMs)
    {
        lock (_quedas)
        {
            while (_quedas.Count > 0 && agoraMs - _quedas.Peek() > JanelaMs) _quedas.Dequeue();
            _quedas.Enqueue(agoraMs);
            return EsperasMs[Math.Min(_quedas.Count, EsperasMs.Length) - 1];
        }
    }
}
