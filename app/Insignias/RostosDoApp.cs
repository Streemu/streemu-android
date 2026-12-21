using System.Collections.Concurrent;
using Android.Content;
using Android.Graphics;
using Streemu.Net;
using Streemu.Proto.Ui;
using Streemu.Util;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto.Insignias;

/// <summary>
/// O rosto de uma insígnia (o PNG pequeno de dentro do pacote, <c>insignia</c> do manifesto, padrão <c>insignia-128.png</c>) para o Início e o Grupos, onde a insígnia aparece ao lado do nome.
/// Um pedido por id de cada vez; o PNG fica em <c>CacheDir/insignias-rostos/&lt;sha do pacote 16&gt;.png</c> e uma cópia em memória, então redesenhar a tela (a cada mudança da sala) não baixa nada de novo.
/// Falha espera 5 minutos. Tudo fora da thread da tela; sem rede durante transmissão ou live (<see cref="FicharioDoApp.EmLive"/>, só o que já está em disco).
/// Enquanto a arte não chega, quem desenha não mostra nada e reserva o espaço: <see cref="RostoDaInsignia"/> é avisada quando ela chega.
/// </summary>
static class RostosDoApp
{
    const int MaximoEmMemoria = 64, MaximoEmDisco = 96, TentativasDoCatalogo = 6;
    static readonly TimeSpan EsperaDaFalha = TimeSpan.FromMinutes(5), EsperaDoCatalogo = TimeSpan.FromSeconds(5);

    static readonly ConcurrentDictionary<string, Bitmap> _memoria = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, DateTime> _falhou = new(StringComparer.Ordinal);
    static readonly object _trava = new();
    static readonly HashSet<string> _buscando = new(StringComparer.Ordinal);
    static readonly Dictionary<string, (string? Conta, List<WeakReference<RostoDaInsignia>> Vistas)> _esperando = new(StringComparer.Ordinal);
    static bool _esperandoCatalogo;
    static readonly SemaphoreSlim _umPorVez = new(1, 1);

    /// <summary>A chave do rosto: os 16 primeiros caracteres do SHA do pacote (muda se a arte mudar). Nulo se o catálogo não chegou ou não conhece a insígnia.</summary>
    static string? Chave(string id) => FicharioDoApp.Da(id)?.PacoteSha is { Length: >= 16 } sha && sha.All(Uri.IsHexDigit) ? sha[..16].ToLowerInvariant() : null;

    /// <summary>O rosto que já está em memória (na hora, sem disco nem rede), ou nulo.</summary>
    public static Bitmap? Obter(string id) => Chave(id) is { } k && _memoria.TryGetValue(k, out var b) ? b : null;

    /// <summary>
    /// Pede o rosto de <paramref name="id"/> para a <paramref name="vista"/> (thread da tela; barato). Se já está em memória, a vista o recebe na hora.
    /// Senão fica na fila e recebe quando chegar. <paramref name="conta"/> é o amigo dono da insígnia (para o bilhete), ou nulo se é a própria.
    /// </summary>
    public static void Pedir(Context c, string id, string? conta, RostoDaInsignia vista)
    {
        if (VisualPublico.IdValido(id) == null) return;
        if (Obter(id) != null) { vista.Atualizar(); return; }
        lock (_trava)
        {
            if (!_esperando.TryGetValue(id, out var e)) _esperando[id] = e = (conta, new());
            e.Vistas.RemoveAll(w => !w.TryGetTarget(out _));
            if (!e.Vistas.Any(w => w.TryGetTarget(out var v) && ReferenceEquals(v, vista))) e.Vistas.Add(new WeakReference<RostoDaInsignia>(vista));
            if (e.Conta == null && conta != null) _esperando[id] = (conta, e.Vistas);
        }
        Buscar(c.ApplicationContext!, id);
    }

    static void Buscar(Context app, string id)
    {
        if (_falhou.TryGetValue(id, out var quando) && DateTime.UtcNow - quando < EsperaDaFalha) return;
        if (Chave(id) is not { } chave)
        {
            if (FicharioDoApp.Catalogo != null) _falhou[id] = DateTime.UtcNow; // o catálogo já chegou e não conhece esta insígnia (app velho): espera 5 min
            else AguardarCatalogo(app); // o catálogo ainda não chegou: tenta de novo quando chegar
            return;
        }
        string? conta;
        lock (_trava)
        {
            if (!_buscando.Add(id)) return; // uma busca por id por vez
            conta = _esperando.TryGetValue(id, out var e) ? e.Conta : null;
        }
        _ = Task.Run(async () =>
        {
            bool ok = false;
            try { ok = await CarregarAsync(app, id, chave, conta); }
            catch (Exception e) { LogApp.Info("[insignias] rosto: " + e.GetType().Name); }
            finally
            {
                lock (_trava) _buscando.Remove(id);
                if (!ok) { if (!FicharioDoApp.EmLive) _falhou[id] = DateTime.UtcNow; } // por causa da live não é falha: tenta de novo quando ela acabar
                else _falhou.TryRemove(id, out _);
            }
            if (ok) Avisar(id);
        });
    }

    static async Task<bool> CarregarAsync(Context app, string id, string chave, string? conta)
    {
        var pasta = System.IO.Path.Combine(app.CacheDir!.AbsolutePath, "insignias-rostos");
        var arquivo = System.IO.Path.Combine(pasta, chave + ".png");
        if (File.Exists(arquivo))
        {
            var guardado = BitmapFactory.DecodeFile(arquivo);
            if (guardado != null) { Guardar(chave, guardado); try { File.SetLastWriteTimeUtc(arquivo, DateTime.UtcNow); } catch (Exception) { } return true; }
            try { File.Delete(arquivo); } catch (IOException) { }
        }
        PacoteDeInsignia? pacote;
        await _umPorVez.WaitAsync(); // os rostos esperam aqui, não na fila dos pacotes: a insígnia que a pessoa tocou passa na frente deles
        try { pacote = await FicharioDoApp.PacoteAsync(id, conta); } // disco primeiro; sem rede com live ou transmissão
        finally { _umPorVez.Release(); }
        if (pacote == null) return false;
        string nome = JsonSeguro.Texto(pacote.Manifesto()?["insignia"]) is { Length: > 0 } n ? n : "insignia-128.png";
        if (pacote.Posicao(nome) is not { } p || p.Tam <= 0) return false;
        var bmp = BitmapFactory.DecodeByteArray(pacote.Bytes, p.Pos, p.Tam);
        if (bmp == null) return false;
        Guardar(chave, bmp);
        try
        {
            Directory.CreateDirectory(pasta);
            var tmp = arquivo + ".tmp";
            await File.WriteAllBytesAsync(tmp, pacote.Bytes.AsMemory(p.Pos, p.Tam).ToArray());
            File.Move(tmp, arquivo, overwrite: true);
            var todos = new DirectoryInfo(pasta).GetFiles("*.png");
            foreach (var velho in todos.Where(x => x.FullName != arquivo).OrderBy(x => x.LastWriteTimeUtc).Take(Math.Max(0, todos.Length - MaximoEmDisco))) { try { velho.Delete(); } catch (IOException) { } }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogApp.Info("[insignias] gravar rosto: " + e.GetType().Name); } // sem disco, o rosto ainda vale em memória
        return true;
    }

    static void Guardar(string chave, Bitmap bmp)
    {
        if (_memoria.Count >= MaximoEmMemoria) _memoria.Clear(); // poucas insígnias distintas na tela; o teto só evita crescer sem fim
        _memoria[chave] = bmp;
    }

    /// <summary>Avisa as vistas que esperavam este id (na thread da tela de cada uma).</summary>
    static void Avisar(string id)
    {
        List<WeakReference<RostoDaInsignia>> vistas;
        lock (_trava) { if (!_esperando.Remove(id, out var e)) return; vistas = e.Vistas; }
        foreach (var w in vistas)
            if (w.TryGetTarget(out var v)) v.Post(() => v.Atualizar());
    }

    /// <summary>O catálogo ainda não chegou: espera um pouco (poucas vezes) e repete os pedidos que ficaram na fila. Uma espera só por vez.</summary>
    static void AguardarCatalogo(Context app)
    {
        lock (_trava) { if (_esperandoCatalogo) return; _esperandoCatalogo = true; }
        _ = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < TentativasDoCatalogo; i++)
                {
                    await Task.Delay(EsperaDoCatalogo);
                    if (FicharioDoApp.Catalogo == null) continue;
                    string[] ids; lock (_trava) ids = _esperando.Keys.ToArray();
                    foreach (var id in ids) Buscar(app, id);
                    return;
                }
            }
            finally { lock (_trava) _esperandoCatalogo = false; }
        });
    }
}
