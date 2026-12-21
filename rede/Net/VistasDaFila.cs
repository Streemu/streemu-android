namespace Streemu.Net;

/// <summary>
/// As telas que esperam o mesmo trabalho (a mesma insígnia aparece em "Em destaque" e na grade, ou a tela é recriada ao girar): um cancelamento só para todas. O trabalho só é cancelado quando <b>todas</b> saíram
/// e ninguém entrou durante a <c>graca</c> (a rotação tira a vista velha antes de pôr a nova: sem a graça o download em curso morreria e recomeçaria).
/// </summary>
public sealed class VistasDaFila
{
    readonly object _trava = new();
    readonly HashSet<int> _dentro = new();
    int _proximo;

    /// <summary>Cancelado quando todas as vistas saíram e a graça passou. Quem faz o trabalho usa o <c>Token</c>.</summary>
    public CancellationTokenSource Cancelar { get; } = new();

    /// <summary>Nenhuma vista na tela agora.</summary>
    public bool Vazia { get { lock (_trava) return _dentro.Count == 0; } }

    /// <summary>Uma vista entrou na espera; devolve o número dela para <see cref="Sair"/>. Falso em <paramref name="aceita"/> se o trabalho já foi cancelado (quem chamou começa outro).</summary>
    public int Entrar(out bool aceita)
    {
        lock (_trava)
        {
            aceita = !Cancelar.IsCancellationRequested;
            int id = ++_proximo;
            if (aceita) _dentro.Add(id);
            return id;
        }
    }

    /// <summary>A vista saiu da tela. Se foi a última, cancela depois da <paramref name="graca"/> a não ser que outra entre antes.</summary>
    public void Sair(int id, TimeSpan graca)
    {
        bool vazia;
        lock (_trava) { _dentro.Remove(id); vazia = _dentro.Count == 0; }
        if (!vazia) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(graca);
            lock (_trava)
            {
                if (_dentro.Count != 0) return;
                try { Cancelar.Cancel(); } catch (ObjectDisposedException) { }
            }
        });
    }
}
