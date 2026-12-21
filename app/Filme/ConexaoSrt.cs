namespace Streemu.Proto.Filme;

/// <summary>Uma conexão com o fluxo do anfitrião, como o <see cref="LeitorSrt"/> a usa (o teste põe uma falsa no lugar do libsrt).</summary>
public interface IConexaoDeFilme : IDisposable
{
    /// <summary>Lê um datagrama. 0 = nada chegou a tempo, mas a conexão está de pé. Lança quando ela caiu.</summary>
    int Ler(byte[] buf);
}

/// <summary>O caller SRT em 127.0.0.1 na porta do LocalRelay da ligação, com a mesma latência do Windows.</summary>
sealed class ConexaoSrt : IConexaoDeFilme
{
    static int _iniciou;
    readonly int _u;

    public ConexaoSrt(int porta, string senha)
    {
        if (Interlocked.Exchange(ref _iniciou, 1) == 0) Srt.srt_startup();
        _u = Srt.Conectar(porta, senha, LeitorSrt.LatenciaMs);
    }

    public int Ler(byte[] buf)
    {
        int n = Srt.srt_recvmsg(_u, buf, buf.Length);
        if (n != Srt.Erro) return n;
        string e = Srt.UltimoErro;
        // a libsrt escreve "transmission timed out" (não "timeout"), como no PlayerActivity
        bool soDemorou = e.Contains("timeout", StringComparison.OrdinalIgnoreCase) || e.Contains("timed out", StringComparison.OrdinalIgnoreCase) || e.Contains("again", StringComparison.OrdinalIgnoreCase);
        if (soDemorou && Srt.srt_getsockstate(_u) == Srt.SrtsConnected) return 0;
        throw new IOException(e);
    }

    public void Dispose() => Srt.srt_close(_u);
}
