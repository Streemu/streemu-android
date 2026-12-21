using System.Text.Json.Nodes;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Transmissao;
using Streemu.Util;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto.Insignias;

/// <summary>
/// O nível, a insígnia em uso e o fichário no celular (spec 042 e 043; o app só mostra o que o servidor devolve). O que vive aqui: o último fichário da conta (também em disco, para abrir sem rede),
/// o fichário do amigo que a pessoa abriu, o catálogo e a arte (cache em disco, <see cref="ArteDeInsignias"/>) e as miniaturas já decodificadas.
/// Regras de desempenho: a rede roda em Task fora da thread da tela, com no máximo uma consulta por vez e uma por minuto; o bitmap é decodificado no tamanho em que aparece (inSampleSize);
/// nada de rede enquanto o aparelho transmite (só o que já está em disco); falha de rede nunca vira aviso: a tela mostra o que tem.
/// </summary>
static class FicharioDoApp
{
    static readonly TimeSpan IntervaloDaConta = TimeSpan.FromSeconds(60), VidaDoBilhete = TimeSpan.FromMinutes(8);
    static int _memoriaDeBitmaps = 6 * 1024 * 1024;

    static Context? _app;
    static ArteDeInsignias? _arte;
    static string _arquivoMeu = "";
    static int _ocupado;
    static DateTime _ultimaDaConta = DateTime.MinValue, _bilheteDe = DateTime.MinValue, _falhouEm = DateTime.MinValue;
    static readonly SemaphoreSlim _decodificando = new(2, 2);

    static FicharioDaConta? _meu;
    static string? _donoDoMeu;
    static readonly object _travaMeu = new(); // a thread da tela e as Tasks (consulta, vistas, escolhas) trocam o _meu: toda troca que parte do valor antigo passa por aqui

    /// <summary>O fichário da própria conta: o último que o servidor mandou, ou o que ficou no disco. Nulo se nunca houve, ou se era de outra conta que entrou neste celular antes.</summary>
    public static FicharioDaConta? Meu { get { var m = _meu; var dono = _donoDoMeu; return m != null && dono != null && dono == Sessao.Conta.ContaId ? m : null; } }

    /// <summary>Troca o fichário da própria conta a partir do valor que está lá agora (sem perder a troca de outra thread).</summary>
    static void Alterar(Func<FicharioDaConta, FicharioDaConta> troca) { lock (_travaMeu) { if (Meu is { } m) _meu = troca(m); } }
    /// <summary>O fichário do amigo aberto agora (<see cref="AmigoId"/>). Nulo enquanto carrega ou se falhou.</summary>
    public static FicharioDaConta? Amigo { get; private set; }
    public static string? AmigoId { get; private set; }
    /// <summary>A consulta do amigo terminou sem resultado (sem rede, ou ele não está num grupo em comum).</summary>
    public static bool AmigoFalhou { get; private set; }
    /// <summary>A consulta falhou porque o servidor recusou (amigo fora de um grupo em comum, limite de consultas), não por falta de internet.</summary>
    public static bool AmigoIndisponivel { get; private set; }
    /// <summary>A conta foi liberada para as insígnias da 0.7.0 (campo <c>insignias07</c> do servidor, o mesmo que liga fichário, nível e Mumu no Windows). Sem isto, nada disso aparece.</summary>
    public static bool Liberado => Meu is { Liberada: true };
    public static bool Carregando => _ocupado == 1;

    public static CatalogoDeInsignias? Catalogo => _arte?.Catalogo;

    /// <summary>Transmitindo ou assistindo (a minitela deixa abrir o fichário com a live tocando): o pacote de até 4 MB e a montagem das camadas ficam para depois.</summary>
    static bool EmLive => ServicoTransmissao.AoVivo || PlayerActivity.Aberto;

    /// <summary>Idempotente: prepara o cache e lê o último fichário do disco. Chamar antes de usar o resto.</summary>
    public static void Garantir(Context c)
    {
        if (_arte != null) return;
        _app = c.ApplicationContext;
        try { if (_app!.GetSystemService(Context.ActivityService) is ActivityManager am) _memoriaDeBitmaps = Math.Clamp(am.MemoryClass * 1024 * 1024 / 8, 6 * 1024 * 1024, 24 * 1024 * 1024); } catch (Exception) { }
        _arte = new ArteDeInsignias(System.IO.Path.Combine(_app!.CacheDir!.AbsolutePath, "insignias"));
        _arquivoMeu = System.IO.Path.Combine(_app.FilesDir!.AbsolutePath, "fichario.json");
        // o disco fora da thread da tela (quem chama é o início do app); quando termina, a tela se redesenha com o que achou
        _ = Task.Run(() =>
        {
            try
            {
                CarregarVistas();
                if (File.Exists(_arquivoMeu) && JsonNode.Parse(File.ReadAllText(_arquivoMeu)) is JsonObject j)
                {
                    bool achou = false;
                    lock (_travaMeu) if (_meu == null) { _meu = FicharioDaConta.DoJson(j); _donoDoMeu = JsonSeguro.Texto(j["dono"]); achou = true; }
                    if (achou) Sessao.Avisar();
                }
            }
            catch (Exception) { /* arquivo velho ou torto: espera o servidor */ }
        });
    }

    /// <summary>Esquece o que é da conta (sair da conta): o fichário não pode aparecer para a próxima pessoa que entrar neste celular.</summary>
    public static void Limpar()
    {
        lock (_travaMeu) { _meu = null; _donoDoMeu = null; }
        Amigo = null; AmigoId = null; AmigoFalhou = false; AmigoIndisponivel = false; _ultimaDaConta = DateTime.MinValue; _falhouEm = DateTime.MinValue; _vistas.Clear(); RevelarAoChegar = false;
        GuardarVistas();
        try { if (_arquivoMeu.Length > 0) File.Delete(_arquivoMeu); } catch (Exception) { }
    }

    /// <summary>
    /// Pergunta ao servidor o fichário da conta, em segundo plano. Sem <paramref name="forcar"/>, no máximo uma vez por minuto. Só redesenha se algo mudou (ou com <paramref name="redesenhar"/>).
    /// Não faz nada sem conta, sem o app preparado ou com o aparelho transmitindo.
    /// </summary>
    public static void AtualizarMeu(bool forcar = false, bool redesenhar = false)
    {
        if (_arte == null || !Sessao.Conta.TemConta || ServicoTransmissao.AoVivo) return;
        if (!forcar && DateTime.UtcNow - _ultimaDaConta < IntervaloDaConta) return;
        if (DateTime.UtcNow - _falhouEm < IntervaloDaConta) return; // depois de uma falha nem a consulta forçada repete antes de 60 s (sem rede, redesenhar não pode virar laço de tentativas)
        if (Interlocked.Exchange(ref _ocupado, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            bool mudou = false; List<string>? novas = null;
            try
            {
                var contaDoPedido = Sessao.Conta.ContaId; // a conta pode trocar durante o pedido: a resposta de uma não vale para outra
                var catalogo = await _arte.AtualizarCatalogoAsync();
                var novo = await Sessao.Conta.FicharioAsync(null, catalogo?.Ids);
                _ultimaDaConta = DateTime.UtcNow;
                if (novo == null) _falhouEm = DateTime.UtcNow;
                else if (contaDoPedido == null || contaDoPedido != Sessao.Conta.ContaId) { /* trocou de conta no meio: descarta */ }
                else
                {
                    var antes = Meu?.ParaJson().ToJsonString() + "|" + string.Join(",", Meu?.Novas ?? Array.Empty<string>());
                    _falhouEm = DateTime.MinValue;
                    _bilheteDe = DateTime.UtcNow;
                    // a vista que o servidor ainda não soube (rede caiu no meio) não volta a ser nova
                    if (!_vistas.IsEmpty) novo = novo with { Novas = novo.Novas.Where(n => !_vistas.ContainsKey(n)).ToList() };
                    lock (_travaMeu) { _meu = novo; _donoDoMeu = contaDoPedido; }
                    var depois = novo.ParaJson().ToJsonString() + "|" + string.Join(",", novo.Novas);
                    // só avisa se algo novo chegou (ou se a tela pediu para redesenhar com bilhetes novos e a consulta deu certo)
                    if (antes != depois) { mudou = true; Guardar(); }
                    else if (redesenhar) mudou = true;
                    if (!_vistas.IsEmpty) _ = EnviarVistasAsync();
                    novas = RevelarAoChegar ? NovasParaRevelar(novo) : null;
                    if (novas != null) RevelarAoChegar = false;
                }
            }
            catch (Exception e) { _falhouEm = DateTime.UtcNow; LogApp.Info("[insignias] atualizar: " + e.GetType().Name); }
            finally
            {
                Interlocked.Exchange(ref _ocupado, 0);
                if (mudou) Sessao.Avisar();
                if (novas is { Count: > 0 }) AoTerNovas?.Invoke(novas);
            }
        });
    }

    // ------------------------------------------------------------------ revelação das insígnias novas e escolhas do fichário

    /// <summary>A tela abriu o fichário e quer a revelação assim que a leitura que está em curso (ou a próxima) trouxer insígnias novas. Zera ao entregar.</summary>
    public static bool RevelarAoChegar { get; set; }
    /// <summary>Quem mostra a revelação (a tela principal); chamado fora da thread da tela, com as insígnias novas que o catálogo conhece, da mais antiga à mais nova.</summary>
    public static Action<IReadOnlyList<string>>? AoTerNovas { get; set; }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _vistas = new(StringComparer.Ordinal); // as vistas que o servidor ainda não soube
    static int _enviandoVistas;
    const string PreferenciasDeVistas = "insignias_vistas";

    /// <summary>As vistas pendentes ficam nas preferências (por conta): fechar o app antes de o servidor saber não faz a carta voltar a ser nova.</summary>
    static void GuardarVistas()
    {
        try
        {
            if (_app == null) return;
            var e = _app.GetSharedPreferences(PreferenciasDeVistas, FileCreationMode.Private)!.Edit()!;
            var conta = Sessao.Conta.ContaId;
            if (_vistas.IsEmpty || conta == null) e.Remove("pendentes"); else e.PutString("pendentes", conta + "|" + string.Join(",", _vistas.Keys));
            e.Apply();
        }
        catch (Exception) { }
    }

    static void CarregarVistas()
    {
        try
        {
            var texto = _app?.GetSharedPreferences(PreferenciasDeVistas, FileCreationMode.Private)?.GetString("pendentes", null);
            var partes = texto?.Split('|', 2);
            if (partes is not { Length: 2 } || partes[0] != Sessao.Conta.ContaId) return; // de outra conta (ou sem conta ainda): não vale aqui
            foreach (var id in partes[1].Split(',', StringSplitOptions.RemoveEmptyEntries)) if (id.Length <= 64) _vistas[id] = 0;
        }
        catch (Exception) { }
    }

    /// <summary>Só as novas que esta conta tem e o catálogo já conhece (sem arte não há o que revelar), e nunca durante a transmissão.</summary>
    static List<string>? NovasParaRevelar(FicharioDaConta f) =>
        ServicoTransmissao.AoVivo || !f.Liberada ? null : f.Novas.Where(id => Da(id) != null && !_vistas.ContainsKey(id)).ToList();

    /// <summary>A pessoa viu a carta: some da lista de novas já, e o servidor é avisado em segundo plano (uma por vez, como o Windows). Falha de rede deixa pendente: a próxima leitura tenta de novo e a carta não volta a ser nova.</summary>
    public static void MarcarVista(string id)
    {
        if (Meu is { } m && m.Novas.Contains(id)) { Alterar(x => x with { Novas = x.Novas.Where(n => n != id).ToList() }); _vistas[id] = 0; GuardarVistas(); }
        EnviarVistasAsync().ContinueWith(_ => { }, TaskScheduler.Default);
    }

    static async Task EnviarVistasAsync()
    {
        if (Interlocked.Exchange(ref _enviandoVistas, 1) == 1) return;
        try
        {
            while (_vistas.Keys.FirstOrDefault() is { } id)
            {
                var dono = Sessao.Conta.ContaId;
                var (ok, novas, permanente) = await Sessao.Conta.MarcarVistasAsync(new[] { id });
                if (dono != Sessao.Conta.ContaId) return;
                if (permanente) { _vistas.TryRemove(id, out _); GuardarVistas(); continue; } // o servidor recusou (400): repetir não adianta, e a vista pendente não pode travar a fila
                if (!ok) return; // sem rede ou sem a rota: segue pendente (nunca vira aviso)
                _vistas.TryRemove(id, out _);
                GuardarVistas();
                if (novas != null) Alterar(m => m with { Novas = novas.Where(n => m.Insignias.Contains(n) && !_vistas.ContainsKey(n)).ToList() });
            }
        }
        catch (Exception e) { LogApp.Info("[insignias] vistas: " + e.GetType().Name); }
        finally { Interlocked.Exchange(ref _enviandoVistas, 0); }
    }

    /// <summary>Grava o destaque no servidor. Devolve a frase de erro, ou nulo se deu certo (o fichário já mostra o novo destaque).</summary>
    public static async Task<string?> DefinirDestaqueAsync(IReadOnlyList<string> ids)
    {
        var (ok, texto, guardado) = await Sessao.Conta.DefinirDestaqueAsync(ids);
        if (!ok) return texto ?? "Não deu certo. Tente de novo.";
        Alterar(m => m with { Destaque = guardado ?? ids }); Guardar();
        Sessao.Avisar();
        return null;
    }

    /// <summary>Escolhe a moldura de uma insígnia (nulo = acompanha o nível). Devolve a frase de erro, ou nulo se deu certo.</summary>
    public static async Task<string?> DefinirMolduraAsync(string id, int? moldura)
    {
        var (ok, texto) = await Sessao.Conta.DefinirMolduraAsync(id, moldura);
        if (!ok) return texto ?? "Não deu certo. Tente de novo.";
        Alterar(m =>
        {
            var molduras = new Dictionary<string, int>(m.Molduras);
            if (moldura is { } v) molduras[id] = v; else molduras.Remove(id);
            return m with { Molduras = molduras };
        });
        Guardar();
        return null;
    }

    /// <summary>Grava o tipo, a cor e o nome do fichário. Devolve a frase de erro, ou nulo se deu certo.</summary>
    public static async Task<string?> DefinirVisualAsync(string? tipo, string? cor, string? nome)
    {
        var (ok, texto, visual) = await Sessao.Conta.DefinirVisualDoFicharioAsync(tipo, cor, nome);
        if (!ok) return texto ?? "Não deu certo. Tente de novo.";
        Alterar(m => m with { Visual = visual }); Guardar(); // o que o servidor guardou (ele pode ter ajustado), não o que foi enviado
        Sessao.Avisar();
        return null;
    }

    static void Guardar()
    {
        try
        {
            if (_meu?.ParaJson() is { } j) { j["dono"] = _donoDoMeu; File.WriteAllText(_arquivoMeu, j.ToJsonString()); }
        }
        catch (IOException) { }
    }

    /// <summary>Abre o fichário de um amigo (de um grupo em comum). Redesenha ao terminar, com resultado ou com <see cref="AmigoFalhou"/>.</summary>
    public static void AbrirAmigo(string conta)
    {
        if (_arte == null) return;
        if (AmigoId == conta && Amigo != null) return; // já aberto: o que a sala mostrou vale; sair e voltar pede de novo
        AmigoId = conta; Amigo = null; AmigoFalhou = false; AmigoIndisponivel = false;
        _ = Task.Run(async () =>
        {
            FicharioDaConta? f = null; bool indisponivel = false;
            try
            {
                if (!ServicoTransmissao.AoVivo)
                {
                    var catalogo = await _arte.AtualizarCatalogoAsync();
                    (f, indisponivel) = await Sessao.Conta.FicharioDetalhadoAsync(conta, catalogo?.Ids);
                }
            }
            catch (Exception e) { LogApp.Info("[insignias] amigo: " + e.GetType().Name); }
            if (AmigoId != conta) return; // a pessoa já abriu outro
            Amigo = f; AmigoFalhou = f == null; AmigoIndisponivel = f == null && indisponivel;
            Sessao.Avisar();
        });
    }

    public static void FecharAmigo() { AmigoId = null; Amigo = null; AmigoFalhou = false; AmigoIndisponivel = false; }

    /// <summary>Marca já a insígnia que a pessoa acabou de escolher (o servidor confirmou), sem esperar a próxima consulta.</summary>
    public static void DefinirEmUso(string? id)
    {
        Alterar(m => m with { EmUso = id }); Guardar();
        Sessao.Avisar();
        AtualizarMeu(forcar: true);
    }

    // ------------------------------------------------------------------ miniaturas

    static readonly object _trava = new();
    static readonly Dictionary<string, Bitmap> _bitmaps = new();
    static readonly List<string> _ordem = new();
    static int _bytes;

    static Bitmap? Lembrado(string chave)
    {
        lock (_trava)
        {
            if (!_bitmaps.TryGetValue(chave, out var b)) return null;
            _ordem.Remove(chave); _ordem.Add(chave);
            return b;
        }
    }

    static void Lembrar(string chave, Bitmap b)
    {
        lock (_trava)
        {
            if (_bitmaps.ContainsKey(chave)) return;
            _bitmaps[chave] = b; _ordem.Add(chave); _bytes += b.ByteCount;
            while (_bytes > _memoriaDeBitmaps && _ordem.Count > 1)
            {
                var velha = _ordem[0]; _ordem.RemoveAt(0);
                if (_bitmaps.Remove(velha, out var tirado)) _bytes -= tirado.ByteCount;
            }
        }
    }

    /// <summary>A insígnia no catálogo (nome, raridade, frase), ou nulo se o catálogo ainda não chegou ou não a conhece.</summary>
    public static InsigniaDoCatalogo? Da(string id) => _arte?.Catalogo?.Por(id);

    /// <summary>
    /// Põe a miniatura da insígnia no <paramref name="vista"/>: na hora, se já está decodificada; senão decodifica (do disco) ou baixa em segundo plano e põe quando chega.
    /// Decodifica em até <paramref name="larguraPx"/> de largura (inSampleSize). <paramref name="aoAparecer"/> roda na thread da tela quando a imagem entrou no <paramref name="vista"/>. Sem arte ainda, deixa o fundo do <paramref name="vista"/> (o cartão) à mostra.
    /// </summary>
    public static void Mostrar(ImageView vista, string id, FicharioDaConta dono, int larguraPx, Action? aoAparecer = null)
    {
        vista.SetImageDrawable(null);
        if (_arte == null || Da(id) is not { MiniaturaSha: { } sha } insignia) return;
        var chave = sha; // só o sha: um tamanho diferente aproveita o bitmap já decodificado (o ImageView ajusta), em vez de decodificar de novo
        vista.Tag = new Java.Lang.String(chave);
        if (Lembrado(chave) is { } pronto) { vista.SetImageBitmap(pronto); aoAparecer?.Invoke(); return; }
        var bilhete = dono.Bilhetes.GetValueOrDefault(id);
        bool semRede = ServicoTransmissao.AoVivo;
        _ = Task.Run(async () =>
        {
            await _decodificando.WaitAsync();
            try
            {
                var caminho = _arte.MiniaturaGuardada(insignia);
                if (caminho == null && !semRede) caminho = await _arte.MiniaturaAsync(insignia, bilhete);
                if (caminho == null)
                {
                    // sem arquivo e sem bilhete que sirva (o app abriu do disco, ou o bilhete venceu): pede um bilhete novo, uma vez por consulta
                    if (!semRede && DateTime.UtcNow - _bilheteDe > VidaDoBilhete && ReferenceEquals(dono, Meu)) AtualizarMeu(forcar: true, redesenhar: true);
                    return;
                }
                var bmp = Decodificar(caminho, larguraPx);
                if (bmp == null) { try { File.Delete(caminho); } catch (IOException) { } return; }
                Lembrar(chave, bmp);
                vista.Post(() => { if (vista.Tag?.ToString() == chave) { vista.SetImageBitmap(bmp); aoAparecer?.Invoke(); } });
            }
            catch (Exception e) { LogApp.Info("[insignias] miniatura: " + e.GetType().Name); }
            finally { _decodificando.Release(); }
        });
    }

    // ------------------------------------------------------------------ a arte em alta (carta grande)

    static readonly SemaphoreSlim _compondo = new(1, 1);
    const int GrandesNoCache = 12;

    /// <summary>
    /// Troca a miniatura da carta grande pela arte parada em alta, montada do pacote da insígnia (<see cref="PacoteDeInsignia"/>: as camadas de arte empilhadas, sem o motor de efeitos do PC), no tamanho em que aparece
    /// (480 ou 720 px de largura, cada camada decodificada com inSampleSize). O resultado vai para o disco (poucas cartas, as mais recentes) e a próxima abertura é instantânea. Só baixa o pacote (até 4 MB) fora de transmissão
    /// e uma carta por vez; qualquer falha deixa a miniatura. Devolve na hora, sem esperar.
    /// </summary>
    public static void MostrarGrande(ImageView vista, string id, FicharioDaConta dono, int larguraPx, bool baixar = true)
    {
        if (_arte == null || _app == null || Da(id) is not { PacoteSha: { } sha } insignia) return;
        // a carta grande fechou: o que ainda não começou não começa, e o download em curso é cancelado (rede e CPU de um aparelho de 2 GB não são para uma carta que ninguém vê)
        var fechou = new CancellationTokenSource();
        vista.ViewDetachedFromWindow += (_, _) => { try { fechou.Cancel(); } catch (ObjectDisposedException) { } };
        int alvo = larguraPx <= 480 ? 480 : 720;
        var arquivo = System.IO.Path.Combine(_app.CacheDir!.AbsolutePath, "insignias-grandes", sha[..16] + "-" + alvo + ".webp");
        var etiqueta = vista.Tag?.ToString();
        var bilhete = dono.Bilhetes.GetValueOrDefault(id);
        _ = Task.Run(async () =>
        {
            await _compondo.WaitAsync();
            try
            {
                if (fechou.IsCancellationRequested) return;
                Bitmap? bmp = File.Exists(arquivo) ? Decodificar(arquivo, alvo) : null;
                if (bmp == null)
                {
                    if (!baixar || EmLive) return; // nada de rede nem de CPU durante a live (nem na revelação): só o que já estava pronto
                    var bytes = await _arte.PacoteAsync(insignia, bilhete, fechou.Token);
                    if (bytes == null || fechou.IsCancellationRequested || EmLive) return; // a live pode ter começado durante o download
                    bmp = Compor(bytes, alvo);
                    if (bmp == null) return;
                    Guardar(arquivo, bmp);
                }
                var pronto = bmp;
                vista.Post(() =>
                {
                    if (!vista.IsAttachedToWindow || vista.Tag?.ToString() != etiqueta) return; // a caixa fechou ou o ImageView é de outra carta
                    vista.Tag = new Java.Lang.String("g:" + sha); // a decodificação da miniatura que ainda estiver a caminho não pode vir por cima
                    vista.SetImageBitmap(pronto);
                });
            }
            catch (Exception e) { LogApp.Info("[insignias] arte grande: " + e.GetType().Name); }
            finally { _compondo.Release(); fechou.Dispose(); }
        });
    }

    /// <summary>Empilha as camadas de arte do pacote numa imagem de <paramref name="largura"/> px (a proporção do manifesto, em geral 5:7). Nulo se o pacote não serve.</summary>
    static Bitmap? Compor(byte[] bytes, int largura)
    {
        var pacote = PacoteDeInsignia.Ler(bytes);
        var camadas = pacote?.CamadasDaArteEstatica();
        if (pacote == null || camadas == null || camadas.Count == 0) return null;
        var (w, h) = PacoteDeInsignia.Tamanho(pacote.Manifesto()) ?? (1000, 1400);
        int altura = (int)Math.Round(largura * (double)h / w);
        var saida = Bitmap.CreateBitmap(largura, altura, Bitmap.Config.Argb8888!)!;
        try
        {
            using var tela = new Canvas(saida);
            using var pincel = new Paint(PaintFlags.FilterBitmap);
            var destino = new Rect(0, 0, largura, altura);
            int desenhadas = 0;
            foreach (var nome in camadas)
            {
                if (pacote.Posicao(nome) is not { } p) continue;
                var medida = new BitmapFactory.Options { InJustDecodeBounds = true };
                BitmapFactory.DecodeByteArray(pacote.Bytes, p.Pos, p.Tam, medida);
                if (medida.OutWidth <= 0 || medida.OutWidth > 4096 || medida.OutHeight > 4096) continue;
                int amostra = 1;
                while (medida.OutWidth / (amostra * 2) >= largura) amostra *= 2; // uma camada de cada vez, no tamanho em que aparece: 2 GB de RAM não comporta 9 camadas de 1000x1400
                var camada = BitmapFactory.DecodeByteArray(pacote.Bytes, p.Pos, p.Tam, new BitmapFactory.Options { InSampleSize = amostra });
                if (camada == null) continue;
                try { tela.DrawBitmap(camada, null, destino, pincel); }
                finally { camada.Recycle(); camada.Dispose(); } // devolve a memória já, sem esperar o GC (a próxima camada já vem)
                desenhadas++;
            }
            if (desenhadas > 0) return saida;
        }
        catch (Exception e) when (e is Java.Lang.OutOfMemoryError or Java.Lang.RuntimeException or InvalidOperationException) { LogApp.Info("[insignias] compor: " + e.GetType().Name); }
        saida.Recycle();
        return null;
    }

#pragma warning disable CA1422
    static Bitmap.CompressFormat WebpAntigo() => Bitmap.CompressFormat.Webp!;   // o WebP com alfa dos Androids 9 a 10 (o WebpLossy só existe do 11 em diante)
#pragma warning restore CA1422

    static void Guardar(string arquivo, Bitmap bmp)
    {
        try
        {
            var pasta = System.IO.Path.GetDirectoryName(arquivo)!;
            Directory.CreateDirectory(pasta);
            var tmp = arquivo + ".tmp";
            using (var f = File.Create(tmp)) bmp.Compress(OperatingSystem.IsAndroidVersionAtLeast(30) ? Bitmap.CompressFormat.WebpLossy! : WebpAntigo(), 90, f);
            File.Move(tmp, arquivo, overwrite: true);
            var todos = new DirectoryInfo(pasta).GetFiles("*.webp");
            foreach (var velho in todos.Where(x => x.FullName != arquivo).OrderBy(x => x.LastWriteTimeUtc).Take(Math.Max(0, todos.Length - GrandesNoCache))) { try { velho.Delete(); } catch (IOException) { } }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Lê o arquivo no menor tamanho que ainda cobre <paramref name="larguraPx"/>: a miniatura de 240 px só é reduzida quando a tela pede menos de 120 px.</summary>
    static Bitmap? Decodificar(string caminho, int larguraPx)
    {
        var medida = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeFile(caminho, medida);
        if (medida.OutWidth <= 0) return null;
        int amostra = 1;
        while (medida.OutWidth / (amostra * 2) >= larguraPx) amostra *= 2;
        return BitmapFactory.DecodeFile(caminho, new BitmapFactory.Options { InSampleSize = amostra }); // ARGB_8888 de propósito: RGB_565 perde a transparência (cantos da miniatura ficariam pretos) e não deu para conferir no aparelho
    }
}
