namespace Streemu.Ui;

/// <summary>
/// Quando tentar de novo o que falhou (a imagem que não abriu, quase sempre falta de memória passageira): espera cada vez mais e desiste depois de um teto,
/// porque um arquivo estragado tentado para sempre só gastaria bateria.
/// </summary>
public struct TentarDeNovo
{
    static readonly int[] EsperasMs = [3_000, 30_000, 300_000];
    int _vezes;
    long _desde;

    /// <summary>Falhou em <paramref name="agora"/> (ms). Devolve em quantos ms vale tentar de novo; nulo = não mais.</summary>
    public int? Falhou(long agora)
    {
        (_vezes, _desde) = (_vezes + 1, agora);
        return _vezes <= EsperasMs.Length ? EsperasMs[_vezes - 1] : null;
    }

    /// <summary>Não há o que fazer agora: esperando a próxima vez, ou desistiu.</summary>
    public readonly bool Aguardando(long agora) => _vezes > EsperasMs.Length || _vezes > 0 && agora - _desde < EsperasMs[_vezes - 1];
}
