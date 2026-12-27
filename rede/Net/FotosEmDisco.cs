using Streemu.Util;

namespace Streemu.Net;

/// <summary>
/// As fotos baixadas, em disco pelo id (um id nunca muda de conteúdo: a troca gera outro). Com teto de arquivos e de bytes (sai o usado há mais
/// tempo), poucos downloads juntos, um só por foto e uma espera depois de uma falha, porque a tela pede a mesma foto a cada redesenho.
/// </summary>
public sealed class FotosEmDisco
{
    readonly string _pasta;
    readonly Func<string, bool, CancellationToken, Task<byte[]?>> _baixar;
    readonly int _maxArquivos;
    readonly long _maxBytes;
    readonly SemaphoreSlim _juntos;
    readonly object _gate = new();
    readonly Dictionary<string, Task<byte[]?>> _emCurso = new();
    readonly Dictionary<string, DateTime> _falhou = new();
    CancellationTokenSource _cancelar = new();

    public FotosEmDisco(string pasta, Func<string, bool, CancellationToken, Task<byte[]?>> baixar, int maxArquivos = 200, long maxBytes = 30L * 1024 * 1024, int juntos = 3)
    {
        _pasta = pasta; _baixar = baixar; _maxArquivos = maxArquivos; _maxBytes = maxBytes;
        _juntos = new SemaphoreSlim(juntos, juntos);
    }

    /// <summary>Do disco ou da rede. Null se o id não vale, se falhou há pouco ou se foi cancelado.</summary>
    public Task<byte[]?> ObterAsync(string id, bool grande)
    {
        if (FotoDaConta.IdValido(id) == null) return Task.FromResult<byte[]?>(null);
        string nome = id + (grande ? "-g" : "-m");
        lock (_gate)
        {
            if (_emCurso.TryGetValue(nome, out var ja)) return ja;
            if (_falhou.TryGetValue(nome, out var quando) && DateTime.UtcNow - quando < TimeSpan.FromMinutes(1)) return Task.FromResult<byte[]?>(null);
            var ct = _cancelar.Token;
            var t = Task.Run(() => BuscarAsync(id, grande, nome, ct));
            _emCurso[nome] = t;
            return t;
        }
    }

    /// <summary>A tela saiu: o que ainda não baixou fica para quando pedirem de novo.</summary>
    public void Cancelar()
    {
        lock (_gate) { _cancelar.Cancel(); _cancelar = new CancellationTokenSource(); _emCurso.Clear(); }
    }

    async Task<byte[]?> BuscarAsync(string id, bool grande, string nome, CancellationToken ct)
    {
        var caminho = Path.Combine(_pasta, nome);
        try
        {
            if (File.Exists(caminho))
            {
                File.SetLastWriteTimeUtc(caminho, DateTime.UtcNow);
                return await File.ReadAllBytesAsync(caminho, ct);
            }
            await _juntos.WaitAsync(ct);
            byte[]? bytes;
            try { bytes = await _baixar(id, grande, ct); }
            finally { _juntos.Release(); }
            if (ct.IsCancellationRequested) return null;
            if (bytes == null) { lock (_gate) _falhou[nome] = DateTime.UtcNow; return null; }
            Guardar(caminho, bytes);
            return bytes;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception e) { Log.Info("[foto] cache: " + e.GetType().Name); return null; }
        finally { lock (_gate) if (!ct.IsCancellationRequested) _emCurso.Remove(nome); }
    }

    void Guardar(string caminho, byte[] bytes)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_pasta);
                File.WriteAllBytes(caminho + ".tmp", bytes);
                File.Move(caminho + ".tmp", caminho, overwrite: true);
                long total = 0;
                int n = 0;
                foreach (var f in new DirectoryInfo(_pasta).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc))
                {
                    total += f.Length;
                    if (++n > _maxArquivos || total > _maxBytes) f.Delete();
                }
            }
            catch (Exception e) { Log.Info("[foto] guardar no cache: " + e.GetType().Name); }
        }
    }
}
