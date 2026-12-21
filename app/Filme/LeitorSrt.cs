using Streemu.Filme;
using Streemu.Util;

namespace Streemu.Proto.Filme;

/// <summary>O que o <see cref="LeitorSrt"/> precisa de quem o abriu para continuar a época depois de uma queda do SRT.</summary>
/// <param name="NovoCache">Um cache vazio para o trecho que vem depois da queda.</param>
/// <param name="Continuar">O trecho novo começou a chegar: passa a ser o do player. Falso = a época já não é a atual, e a leitura acaba.</param>
/// <param name="Acabou">O cache que caiu já tem o fim do filme: o anfitrião fechou de propósito, e reconectar só faria o envio reabrir para todos.</param>
/// <param name="Ritmo">Quanto esperar entre as tentativas (um só para o filme inteiro).</param>
public sealed record Retomada(Func<CacheTs> NovoCache, Func<CacheTs, bool> Continuar, Func<CacheTs, bool> Acabou, RitmoDeReconexao Ritmo);

/// <summary>
/// A thread que lê o SRT sem parar e escreve no <see cref="CacheTs"/> (spec 028, 5.1), com latência de 150 ms como o Windows (<c>EnvioStream.LatenciaMs</c>).
/// O SRT em modo live descarta o que não é lido a tempo; esta thread só lê (nada de decodificar aqui), então o player pode ficar parado. Um leitor por época do anfitrião.
/// <para>
/// <b>Queda no meio da época.</b> Antes o leitor acabava e ninguém reconectava: o filme tocava os ~30 s guardados e congelava até quem assiste pedir outra época. Agora ele reconecta. O anfitrião recomeça do
/// último quadro-chave dele, à frente do que caiu, então o que chega vai para um cache novo (juntar os dois daria um buraco ou quadros repetidos no meio do mpegts).
/// </para>
/// </summary>
public sealed class LeitorSrt : IDisposable
{
    public const int LatenciaMs = 150;

    readonly CacheTs _cache;
    readonly Func<IConexaoDeFilme> _abrir;
    readonly Retomada? _retomada;
    readonly ManualResetEventSlim _acorda = new();
    volatile bool _parar;

    public LeitorSrt(Func<IConexaoDeFilme> abrir, CacheTs cache, Retomada? retomada = null)
    {
        _abrir = abrir; _cache = cache; _retomada = retomada;
        new Thread(Laco) { IsBackground = true, Name = "srt-filme" }.Start();
    }

    void Laco()
    {
        var cache = _cache;
        bool doPlayer = true;   // o player já lê este cache (o primeiro da época; os outros só depois do primeiro byte)
        int tentativas = 0;
        while (true)
        {
            string? erro = LerConexao(cache, ref doPlayer, ref tentativas);
            if (_parar || erro == null || _retomada is not { } r) { Encerrar(cache, doPlayer, erro); return; }
            if (cache.Bytes > 0)
            {
                cache.Terminar(erro);
                if (r.Acabou(cache)) { Log.Info("[filme] o SRT do filme fechou no fim do arquivo."); return; }
                Log.Info($"[filme] o SRT do filme caiu no meio da época ({erro}); reconectando.");
                cache = r.NovoCache(); doPlayer = false;
            }
            tentativas++;
            _acorda.Wait(r.Ritmo.Caiu(Environment.TickCount64));
            if (_parar) { Encerrar(cache, doPlayer, null); return; }
        }
    }

    /// <summary>Uma conexão, do abrir à queda. Devolve por que ela acabou; nulo se foi a época que acabou (o trecho novo não interessa mais).</summary>
    string? LerConexao(CacheTs cache, ref bool doPlayer, ref int tentativas)
    {
        try
        {
            using var conexao = _abrir();
            var buf = new byte[2048];
            while (!_parar)
            {
                int n = conexao.Ler(buf);
                if (n == 0) continue;
                cache.Escrever(buf, n);
                if (!doPlayer)
                {
                    if (!_retomada!.Continuar(cache)) return null;
                    doPlayer = true;
                }
                if (tentativas > 0) { Log.Info($"[filme] o SRT do filme voltou na tentativa {tentativas}."); tentativas = 0; }
            }
            return "parado";
        }
        catch (Exception e) { return e.Message; }
    }

    void Encerrar(CacheTs cache, bool doPlayer, string? erro)
    {
        if (!doPlayer) { cache.Dispose(); return; }   // ninguém mais conhece este cache
        cache.Terminar(_parar ? null : erro);
        Log.Info($"[filme] leitor SRT terminou: {(_parar ? "parado" : erro)}; {cache.Bytes / 1024} KiB.");
    }

    /// <summary>Para de ler (a thread fecha o SRT em até 3 s). O cache fica como está, para o player terminar de tocar o que já tem.</summary>
    public void Dispose() { _parar = true; _acorda.Set(); }
}
