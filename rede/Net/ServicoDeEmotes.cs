using System.Net;
using System.Net.Http.Headers;

namespace Streemu.Net;

/// <summary>
/// O catálogo e as imagens dos emotes (spec 061, 6.3 a 6.4): lê <c>/emotes/catalogo</c> com ETag, baixa uma imagem por vez, confere e guarda no disco pelo id e a parte (até 100 MB).
/// Nada de rede, disco ou decodificação em quem chama: <see cref="Bytes"/> só responde o que já está na memória e pede o resto em fundo (<see cref="Mudou"/> avisa quando chega).
/// Transmitindo ou assistindo (<see cref="AoVivo"/>), da rede só sai a parada pequena do que aparece. C# puro, para o Android usar o mesmo arquivo. O log só leva contagens.
/// </summary>
public sealed class ServicoDeEmotes : IDisposable
{
    public const long TetoDoDisco = 100L * 1024 * 1024, TetoDaMemoria = 24L * 1024 * 1024;
    public static readonly TimeSpan Releitura = TimeSpan.FromHours(1);
    const int TetoDoCatalogo = 512 * 1024, TetoDoDepois = 2000, TentativasDaImagem = 5;
    const string ArquivoDoCatalogo = "catalogo.json", ArquivoDoEtag = "catalogo.etag";

    readonly string? _servidor, _pasta;
    readonly HttpClient? _http;
    readonly Func<string, ParteDoEmote, byte[]?>? _embutido;
    readonly Action<string> _registro;
    readonly Func<DateTime> _agora;
    readonly Dictionary<string, string> _idsDaReserva = EmotesDaReserva.Lista.ToDictionary(e => e.Id, e => e.Nome, StringComparer.Ordinal);
    readonly CancellationTokenSource _fim = new();

    readonly object _trava = new();
    ConjuntoDeEmotes _conjunto = ConjuntoDeEmotes.Reserva;
    IReadOnlyList<GrupoDeEmotes> _grupos = [];
    string? _etag;
    DateTime _reler = DateTime.MinValue; // quando o Tique lê o catálogo de novo
    int _semResposta;
    bool _doServidorJa;
    Task? _lendo;
    readonly Dictionary<(string Id, ParteDoEmote Parte), byte[]> _memoria = [];
    readonly LinkedList<(string Id, ParteDoEmote Parte)> _ordem = new(); // o começo é o que sai primeiro
    long _naMemoria;
    readonly LinkedList<(string Id, ParteDoEmote Parte)> _pedidos = new(), _antecipados = new();
    readonly HashSet<(string, ParteDoEmote)> _naFila = [];
    // pedido na live que não está no disco: espera a live acabar, sem voltar ao disco a cada quadro
    readonly HashSet<(string Id, ParteDoEmote Parte)> _depois = [];
    readonly Dictionary<(string Id, ParteDoEmote Parte), (int Vezes, DateTime Depois, bool Pedido)> _falhas = [];
    // conferido no disco: continua "pronto" quando a memória solta, para o estado da página não piscar
    readonly HashSet<(string Id, ParteDoEmote Parte)> _noDisco = [];
    ((string Id, ParteDoEmote Parte) Chave, bool Antecipado)? _baixando;
    HashSet<string> _bloqueados = new(StringComparer.Ordinal);
    Task _trabalho = Task.CompletedTask;
    bool _trabalhando;
    volatile bool _aoVivo;

    /// <param name="servidor">O endereço do Worker; nulo = só a reserva (sem servidor, ou <c>STREEMU_EMOTES_CENTRAL=0</c>).</param>
    /// <param name="pasta">Onde guardar o catálogo e as imagens; nulo = só na memória.</param>
    /// <param name="embutido">A arte que o app traz, pelo nome da reserva; nulo = a plataforma a resolve por fora.</param>
    public ServicoDeEmotes(string? servidor, string? pasta, Func<string, ParteDoEmote, byte[]?>? embutido = null, HttpMessageHandler? handler = null, Action<string>? registro = null, Func<DateTime>? agora = null)
    {
        _servidor = servidor?.TrimEnd('/');
        _pasta = _servidor == null ? null : pasta;
        _embutido = embutido;
        _registro = registro ?? (_ => { });
        _agora = agora ?? (() => DateTime.UtcNow);
        if (_servidor == null) return;
        _http = handler == null ? new HttpClient(new SocketsHttpHandler { MaxAutomaticRedirections = 3 }) : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    /// <summary>Quanto a memória guarda das grandes e das animadas; os testes diminuem.</summary>
    internal long TetoDasGrandes { get; init; } = TetoDaMemoria;

    /// <summary>O que vale agora (globais e grupos). Troca inteiro quando o catálogo muda.</summary>
    public ConjuntoDeEmotes Conjunto { get { lock (_trava) return _conjunto; } }

    /// <summary>Em thread de fundo: o catálogo mudou ou uma imagem chegou.</summary>
    public event Action? Mudou;

    /// <summary>Transmitindo ou assistindo. Ao sair da live, o que ficou para depois é baixado.</summary>
    public bool AoVivo
    {
        get => _aoVivo;
        set
        {
            if (_aoVivo == value) return;
            _aoVivo = value;
            if (value) return;
            PedirOQueFicou();
            Antecipar();
        }
    }

    /// <summary>Ao abrir o app: o catálogo do disco (em fundo) e depois o do servidor.</summary>
    public Task IniciarAsync() => Task.Run(async () =>
    {
        if (_pasta != null)
            try
            {
                string arquivo = Path.Combine(_pasta, ArquivoDoCatalogo);
                if (File.Exists(arquivo) && new FileInfo(arquivo).Length <= TetoDoCatalogo && CatalogoDeEmotes.Ler(await File.ReadAllTextAsync(arquivo)) is { } guardado)
                {
                    string marca = Path.Combine(_pasta, ArquivoDoEtag);
                    Aplicar(guardado, lido: (File.Exists(marca) ? File.ReadAllText(marca).Trim() : null, DoDisco: true));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        await AtualizarAsync();
    });

    /// <summary>Relê o catálogo (ao abrir e ao entrar numa live). Uma leitura por vez; falha não é erro.</summary>
    public Task AtualizarAsync()
    {
        if (_http == null) return Task.CompletedTask;
        lock (_trava)
        {
            if (_lendo is { IsCompleted: false }) return _lendo;
            return _lendo = Task.Run(LerDoServidorAsync);
        }
    }

    /// <summary>Do relógio do app: relê a cada hora de uso (ou antes, se não houve resposta) e pede de novo a imagem que falhou.</summary>
    public void Tique()
    {
        PedirDeNovo();
        lock (_trava) if (_agora() < _reler) return;
        _ = AtualizarAsync();
    }

    /// <summary>Só os testes: a leitura do catálogo em curso ou a última.</summary>
    internal Task Lendo() { lock (_trava) return _lendo ?? Task.CompletedTask; }

    // a hora de uso conta da última resposta; sem resposta, tenta em 1 min e vai dobrando até 1 h
    void MarcarLeitura(bool respondeu)
    {
        lock (_trava)
        {
            var espera = respondeu ? Releitura : TimeSpan.FromMinutes(Math.Min(Releitura.TotalMinutes, 1 << Math.Min(_semResposta, 6)));
            _semResposta = respondeu ? 0 : _semResposta + 1;
            _reler = _agora() + espera;
        }
    }

    async Task LerDoServidorAsync()
    {
        bool respondeu = false;
        try
        {
            using var prazo = CancellationTokenSource.CreateLinkedTokenSource(_fim.Token);
            prazo.CancelAfter(TimeSpan.FromSeconds(15));
            using var pedido = new HttpRequestMessage(HttpMethod.Get, _servidor + "/emotes/catalogo");
            string? etag;
            lock (_trava) etag = _etag;
            if (etag != null && EntityTagHeaderValue.TryParse(etag, out var marca)) pedido.Headers.IfNoneMatch.Add(marca);
            using var r = await _http!.SendAsync(pedido, HttpCompletionOption.ResponseHeadersRead, prazo.Token);
            if (r.StatusCode == HttpStatusCode.NotModified) { respondeu = true; return; }
            if (!r.IsSuccessStatusCode) return;
            var bytes = await LerCorpoAsync(r, TetoDoCatalogo, prazo.Token);
            respondeu = true;
            if (bytes == null) return;
            string json = System.Text.Encoding.UTF8.GetString(bytes);
            if (CatalogoDeEmotes.Ler(json) is not { } catalogo) return; // versao 0 ou formato novo: fica o último bom (ou a reserva)
            string? novoEtag = r.Headers.ETag?.ToString();
            if (_pasta != null)
            {
                // a marca só existe ao lado do catálogo dela: marca nova com catálogo velho prenderia o app no velho, a 304
                Apagar(Path.Combine(_pasta, ArquivoDoEtag));
                if (Gravar(ArquivoDoCatalogo, bytes)) Gravar(ArquivoDoEtag, System.Text.Encoding.UTF8.GetBytes(novoEtag ?? ""));
            }
            _registro($"[emotes] catálogo versão {catalogo.Versao}: {catalogo.Emotes.Count} emote(s).");
            Aplicar(catalogo, lido: (novoEtag, DoDisco: false));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        finally { MarcarLeitura(respondeu); }
    }

    /// <summary>Os catálogos dos grupos (spec 061, E6). Guardar e buscar é de quem chama.</summary>
    public void DefinirGrupos(IReadOnlyList<GrupoDeEmotes> grupos) => Aplicar(null, grupos);

    // os globais e os grupos se juntam debaixo da mesma trava: quem troca um lado nunca repõe o outro velho
    void Aplicar(CatalogoDeEmotes? globais, IReadOnlyList<GrupoDeEmotes>? grupos = null, (string? Etag, bool DoDisco)? lido = null)
    {
        List<(string Id, ParteDoEmote Parte)> saem = [];
        List<string> bloqueadosAgora;
        lock (_trava)
        {
            if (lido is { } l)
            {
                // a conferência e a troca na mesma trava: o do disco nunca passa por cima do que o servidor já deu
                if (l.DoDisco && _doServidorJa) return;
                (_etag, _doServidorJa) = (l.Etag, _doServidorJa || !l.DoDisco);
            }
            _grupos = grupos ?? _grupos;
            _conjunto = new ConjuntoDeEmotes(globais ?? _conjunto.Globais, _grupos);
            _bloqueados = _conjunto.Todos.Where(e => e.Estado == EstadoDoEmote.Bloqueado).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
            bloqueadosAgora = [.. _bloqueados];
            foreach (var (k, f) in _falhas.ToList()) _falhas[k] = (0, DateTime.MinValue, f.Pedido); // catálogo novo: chance nova, sem esquecer quem pediu
            _noDisco.RemoveWhere(k => _bloqueados.Contains(k.Id));
            saem.AddRange(_memoria.Keys.Where(k => _bloqueados.Contains(k.Id)));
            foreach (var k in saem) Soltar(k);
        }
        // bloqueado sai também do disco
        if (_pasta != null)
            foreach (var id in bloqueadosAgora)
                foreach (ParteDoEmote parte in Enum.GetValues<ParteDoEmote>())
                    try { File.Delete(Arquivo(id, parte)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Mudou?.Invoke();
        if (!_aoVivo) Antecipar();
    }

    // ------------------------------------------------------------------ as imagens

    /// <summary>Os bytes prontos da parte, ou nulo (e pede em fundo). Bloqueado nunca sai, nem o embutido. Sem disco nem rede em quem chama.</summary>
    public byte[]? Bytes(string id, ParteDoEmote parte)
    {
        Emote? e;
        lock (_trava)
        {
            if (_bloqueados.Contains(id)) return null;
            e = _conjunto.PorId(id);
            if (_memoria.TryGetValue((id, parte), out var bytes))
            {
                if (parte != ParteDoEmote.P) { _ordem.Remove((id, parte)); _ordem.AddLast((id, parte)); }
                return bytes;
            }
        }
        if (_idsDaReserva.TryGetValue(id, out var nome)) return _embutido?.Invoke(nome, parte);
        if (e != null) Querer(e, parte);
        return null;
    }

    /// <summary>O app tem esta parte (na memória ou no disco)? Não pede nada. O da reserva é sempre pronto (a arte vai no app).</summary>
    public bool Pronto(Emote e, ParteDoEmote parte)
    {
        if (RegrasDeEmotes.Animada(parte) && !e.Animado) return false;
        lock (_trava) return !_bloqueados.Contains(e.Id) && (_idsDaReserva.ContainsKey(e.Id) || _memoria.ContainsKey((e.Id, parte)) || _noDisco.Contains((e.Id, parte)));
    }

    /// <summary>A imagem que eu mesmo acabei de enviar (spec 061, E6): a grade mostra na hora, sem baixar de volta.</summary>
    public void Semear(string id, ParteDoEmote parte, byte[] bytes, int quadros)
    {
        if (RegrasDeEmotes.ConferirPng(bytes, parte, quadros)) Entregar((id, parte), bytes, noDisco: false);
    }

    /// <summary>Alguém vai mostrar: vem antes do que só se adianta.</summary>
    public void Querer(Emote e, ParteDoEmote parte) => Enfileirar(e, parte, antecipado: false);

    /// <summary>Uma mensagem chegou ou saiu: pede a pequena de cada emote dela, mesmo que nada a desenhe (a conversa só mostra a imagem que o app já tem).</summary>
    public void QuererDoTexto(string texto, IReadOnlyDictionary<string, string>? ids = null)
    {
        var conjunto = Conjunto;
        foreach (var p in Reacoes.Partir(texto, conjunto, ids))
            if (p.Emote != null && conjunto.Achar(p.Emote, ids?.GetValueOrDefault(p.Emote)) is { } e) Querer(e, ParteDoEmote.P);
    }

    void PedirOQueFicou()
    {
        List<(Emote Emote, ParteDoEmote Parte)> ficaram = [];
        lock (_trava)
        {
            foreach (var (id, parte) in _depois) if (_conjunto.PorId(id) is { } e) ficaram.Add((e, parte));
            _depois.Clear();
        }
        foreach (var (e, parte) in ficaram) Querer(e, parte);
    }

    /// <summary>O menu abriu: a parada pequena do que ele mostra (na live só ela; fora dela, a animada também).</summary>
    /// <param name="mostrado">O conjunto do menu quando não é o de todos os grupos (numa live, só os em comum).</param>
    public void QuererDoMenu(ConjuntoDeEmotes? mostrado = null)
    {
        foreach (var e in (mostrado ?? Conjunto).Menu)
        {
            Querer(e, ParteDoEmote.P);
            if (!_aoVivo) Querer(e, ParteDoEmote.Pa);
        }
    }

    /// <summary>Fora da live: as pequenas de tudo, para chegarem antes de alguém precisar.</summary>
    public void Antecipar()
    {
        foreach (var e in Conjunto.Todos)
        {
            Enfileirar(e, ParteDoEmote.P, antecipado: true);
            Enfileirar(e, ParteDoEmote.Pa, antecipado: true);
        }
    }

    void Enfileirar(Emote e, ParteDoEmote parte, bool antecipado)
    {
        if (_http == null || e.Estado == EstadoDoEmote.Bloqueado || RegrasDeEmotes.Animada(parte) && !e.Animado || _idsDaReserva.ContainsKey(e.Id)) return;
        lock (_trava)
        {
            var chave = (e.Id, parte);
            if (_bloqueados.Contains(e.Id) || _memoria.ContainsKey(chave) || antecipado && _noDisco.Contains(chave) || _aoVivo && _depois.Contains(chave)
                || _baixando is { } b && b.Chave == chave && (antecipado || !b.Antecipado)) return;
            if (_falhas.TryGetValue(chave, out var f) && _agora() < f.Depois)
            {
                if (!antecipado) _falhas[chave] = f with { Pedido = true }; // o Tique sabe que alguém está esperando
                return;
            }
            if (!_naFila.Add(chave))
            {
                if (antecipado || !_antecipados.Remove(chave)) return;
                _pedidos.AddLast(chave); // o que era adiantado passou a ser preciso
                return;
            }
            (antecipado ? _antecipados : _pedidos).AddLast(chave);
            if (_trabalhando) return;
            _trabalhando = true;
            _trabalho = Task.Run(TrabalharAsync);
        }
    }

    /// <summary>Só os testes: termina quando a fila esvazia.</summary>
    internal Task Ocioso() { lock (_trava) return _trabalho; }

    async Task TrabalharAsync()
    {
        while (true)
        {
            (string Id, ParteDoEmote Parte) chave;
            bool antecipado;
            Emote? e;
            lock (_trava)
            {
                var fila = _pedidos.Count > 0 ? _pedidos : _antecipados;
                if (fila.Count == 0 || _fim.IsCancellationRequested) { _trabalhando = false; return; }
                chave = fila.First!.Value;
                antecipado = fila == _antecipados;
                fila.RemoveFirst();
                _naFila.Remove(chave);
                e = _conjunto.PorId(chave.Id);
                if (e != null) _baixando = (chave, antecipado);
            }
            if (e == null) continue;
            try
            {
                bool nova = await CarregarAsync(e, chave.Parte, antecipado);
                lock (_trava) _baixando = null;
                if (nova) Mudou?.Invoke();
            }
            catch (Exception) when (_fim.IsCancellationRequested) { } // o app está fechando: não é falha
            catch (Exception erro) { _registro($"[emotes] uma imagem não carregou ({erro.GetType().Name})."); Falhou(chave, pedido: !antecipado); }
            finally { lock (_trava) _baixando = null; }
        }
    }

    // a imagem que falhou e venceu a espera volta à fila, até o limite; na live só a pequena que alguém pediu
    void PedirDeNovo()
    {
        List<(Emote Emote, ParteDoEmote Parte, bool Pedido)> voltam = [];
        lock (_trava)
            foreach (var ((id, parte), f) in _falhas)
                if (f.Vezes < TentativasDaImagem && _agora() >= f.Depois && (!_aoVivo || f.Pedido && parte == ParteDoEmote.P) && _conjunto.PorId(id) is { } e)
                    voltam.Add((e, parte, f.Pedido));
        foreach (var (e, parte, pedido) in voltam) Enfileirar(e, parte, antecipado: !pedido);
    }

    async Task<bool> CarregarAsync(Emote e, ParteDoEmote parte, bool antecipado)
    {
        var chave = (e.Id, parte);
        string? arquivo = _pasta == null ? null : Arquivo(e.Id, parte);
        // o que só se adianta e se mexe basta estar no disco: a memória é de quem está na tela
        bool soNoDisco = antecipado && RegrasDeEmotes.Animada(parte);
        if (arquivo != null && File.Exists(arquivo))
        {
            if (new FileInfo(arquivo).Length <= RegrasDeEmotes.Teto(parte))
            {
                var guardado = await File.ReadAllBytesAsync(arquivo, _fim.Token);
                if (RegrasDeEmotes.ConferirPng(guardado, parte, e.Quadros)) { Renovar(arquivo); return Entregar(chave, soNoDisco ? null : guardado, noDisco: true); }
            }
            File.Delete(arquivo); // estragado: baixa de novo
        }
        // na live, da rede só a parada pequena do que aparece; o resto que alguém pediu fica para depois
        lock (_trava)
        {
            _noDisco.Remove(chave);
            if (_aoVivo && (antecipado || parte != ParteDoEmote.P))
            {
                if (!antecipado && _depois.Count < TetoDoDepois) _depois.Add(chave);
                return false;
            }
        }
        using var prazo = CancellationTokenSource.CreateLinkedTokenSource(_fim.Token);
        prazo.CancelAfter(TimeSpan.FromSeconds(parte == ParteDoEmote.P ? 10 : 30));
        using var r = await _http!.GetAsync($"{_servidor}/emotes/{e.Id}/{RegrasDeEmotes.NomeDaParte(parte)}", HttpCompletionOption.ResponseHeadersRead, prazo.Token);
        var bytes = r.IsSuccessStatusCode ? await LerCorpoAsync(r, RegrasDeEmotes.Teto(parte), prazo.Token) : null;
        if (bytes == null) { Falhou(chave, pedido: !antecipado); return false; }
        if (!RegrasDeEmotes.ConferirPng(bytes, parte, e.Quadros)) { _registro("[emotes] uma imagem recebida não passou na conferência."); Falhou(chave, pedido: !antecipado); return false; }
        bool gravou = arquivo != null && Gravar(Path.GetFileName(arquivo), bytes);
        bool nova = Entregar(chave, soNoDisco && gravou ? null : bytes, gravou);
        if (gravou)
        {
            lock (_trava) if (_bloqueados.Contains(e.Id)) Apagar(arquivo!); // bloqueado enquanto baixava
            Limpar();
        }
        return nova;
    }

    static async Task<byte[]?> LerCorpoAsync(HttpResponseMessage r, int teto, CancellationToken ct)
    {
        if (r.Content.Headers.ContentLength > teto) return null;
        using var corpo = await r.Content.ReadAsStreamAsync(ct);
        using var saida = new MemoryStream();
        var balde = new byte[16 * 1024];
        int n;
        while ((n = await corpo.ReadAsync(balde, ct)) > 0)
        {
            if (saida.Length + n > teto) return null;
            saida.Write(balde, 0, n);
        }
        return saida.ToArray();
    }

    // true = passou a existir para quem pergunta, e só então vale avisar: o que a memória soltou e voltou do disco não avisa, senão um pediria o outro sem fim
    bool Entregar((string Id, ParteDoEmote Parte) chave, byte[]? naMemoria, bool noDisco)
    {
        lock (_trava)
        {
            if (_bloqueados.Contains(chave.Id)) return false;
            bool nova = !_memoria.ContainsKey(chave) && !_noDisco.Contains(chave);
            if (noDisco) _noDisco.Add(chave);
            if (naMemoria != null) Guardar(chave, naMemoria);
            _falhas.Remove(chave);
            _depois.Remove(chave);
            return nova;
        }
    }

    // só as grandes e as animadas contam e saem: sem a parada pequena o menu ficaria com quadrados vazios. Chamar com a trava
    void Guardar((string Id, ParteDoEmote Parte) chave, byte[] bytes)
    {
        Soltar(chave);
        _memoria[chave] = bytes;
        if (chave.Parte == ParteDoEmote.P) return;
        _ordem.AddLast(chave);
        _naMemoria += bytes.Length;
        while (_naMemoria > TetoDasGrandes && _ordem.First is { } velho) Soltar(velho.Value);
    }

    void Soltar((string Id, ParteDoEmote Parte) chave)
    {
        if (!_memoria.Remove(chave, out var bytes) || chave.Parte == ParteDoEmote.P) return;
        _naMemoria -= bytes.Length;
        _ordem.Remove(chave);
    }

    void Falhou((string Id, ParteDoEmote Parte) chave, bool pedido)
    {
        lock (_trava)
        {
            var antes = _falhas.GetValueOrDefault(chave);
            int n = antes.Vezes + 1;
            _falhas[chave] = (n, _agora() + TimeSpan.FromSeconds(n == 1 ? 30 : n == 2 ? 120 : 600), pedido || antes.Pedido);
        }
    }

    string Arquivo(string id, ParteDoEmote parte) => Path.Combine(_pasta!, $"{id}.{RegrasDeEmotes.NomeDaParte(parte)}");

    // gravação pelo temporário: um app fechado no meio não deixa metade de um arquivo com o nome certo
    bool Gravar(string nome, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(_pasta!);
            string destino = Path.Combine(_pasta!, nome), temporario = destino + ".tmp";
            File.WriteAllBytes(temporario, bytes);
            File.Move(temporario, destino, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static void Apagar(string arquivo)
    {
        try { File.Delete(arquivo); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Renovar(string arquivo)
    {
        try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(arquivo) > TimeSpan.FromDays(1)) File.SetLastWriteTimeUtc(arquivo, DateTime.UtcNow); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // o cache em disco sai o mais antigo; o catálogo não conta
    void Limpar()
    {
        try
        {
            long soma = 0;
            foreach (var f in new DirectoryInfo(_pasta!).GetFiles().Where(f => RegrasDeEmotes.IdValido(Path.GetFileNameWithoutExtension(f.Name))).OrderByDescending(f => f.LastWriteTimeUtc))
                if ((soma += f.Length) > TetoDoDisco)
                {
                    f.Delete();
                    if (RegrasDeEmotes.Parte(f.Extension.TrimStart('.')) is { } parte) lock (_trava) _noDisco.Remove((Path.GetFileNameWithoutExtension(f.Name), parte));
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _fim.Cancel();
        _http?.Dispose();
    }
}
