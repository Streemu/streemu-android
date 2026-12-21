namespace Streemu.Filme;

/// <summary>
/// Quando quem assiste pela transmissão pede ao anfitrião para reabrir o envio (<c>filme_stream_recarregar</c>). Cada pedido pode derrubar o SRT de todos, e a Sessao insiste no ponto enquanto a tela
/// está vazia: sem isto, contra um anfitrião sem a <see cref="RegraDeEpoca"/>, um envio lento recomeçaria do zero a cada pedido e nunca alcançaria o ponto. Sem relógio: quem chama passa o tempo (ms).
/// </summary>
public sealed class PedidosDeRecarga
{
    /// <summary>O fluxo que andou há menos que isto ainda está vindo: reabrir só jogaria fora o que já chegou.</summary>
    const long SemAvancoMs = 3000;
    /// <summary>O intervalo depois de N pedidos que não abriram o filme. Os primeiros repetem logo (o anfitrião descarta o pedido feito cedo demais); quem continua sem abrir pede cada vez menos.</summary>
    static readonly int[] IntervalosMs = { 4000, 6000, 6000, 12_000, 24_000, 48_000, 60_000 };

    readonly object _g = new();
    double _pts = double.NaN;
    long _avancouEm = long.MinValue / 2, _ultimo = long.MinValue / 2;
    int _semAbrir;

    /// <summary>Até onde o fluxo já chegou (s do filme).</summary>
    public void Chegou(double ptsMax, long agoraMs)
    {
        lock (_g) if (!ptsMax.Equals(_pts)) { _pts = ptsMax; _avancouEm = agoraMs; }
    }

    /// <summary>Pede agora? <paramref name="antes"/>: o ponto ficou antes do que chegou (não vem mais); senão, ele ainda não chegou. Verdadeiro conta como pedido feito.</summary>
    public bool Pedir(bool antes, long esperouMs, long agoraMs)
    {
        lock (_g)
        {
            if (antes ? esperouMs <= 2000 : esperouMs <= 12_000 || agoraMs - _avancouEm < SemAvancoMs) return false;
            if (agoraMs - _ultimo < IntervalosMs[Math.Min(_semAbrir, IntervalosMs.Length - 1)]) return false;
            _ultimo = agoraMs; _semAbrir++;
            return true;
        }
    }

    /// <summary>O player abriu um ponto: a conta dos pedidos sem resultado recomeça.</summary>
    public void Abriu() { lock (_g) _semAbrir = 0; }
}
