namespace Streemu.Net;

/// <summary>Diz quando a sala de um grupo voltou de uma queda: o servidor não repete o aviso dos emotes, então a lista é relida. A primeira conexão não conta.</summary>
public sealed class VoltaDaSala
{
    readonly object _trava = new();
    bool _conectou, _caiu;

    public bool Voltou(bool conectada)
    {
        lock (_trava)
        {
            if (!conectada) { _caiu |= _conectou; return false; }
            bool voltou = _caiu;
            (_conectou, _caiu) = (true, false);
            return voltou;
        }
    }
}
