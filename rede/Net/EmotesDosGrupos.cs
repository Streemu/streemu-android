namespace Streemu.Net;

/// <summary>Como terminou um pedido de lista. <see cref="Status"/> 0 = sem rede ou sem sessão.</summary>
public sealed record RespostaDosEmotes(int Status, string? Json = null, string? Etag = null);

/// <summary>
/// Carregando: nada ainda (também quando nunca deu para ler: sem saber se o servidor tem o recurso, nada aparece). SemRecurso: o servidor não tem emote neste grupo (404), e nada aparece.
/// Falha: o grupo já deu a lista nesta conta, ela deixou de valer e não deu para ler outra.
/// </summary>
public enum SituacaoDosEmotes { Carregando, Pronta, SemRecurso, Falha }

public sealed record EmotesDeUmGrupo(string Grupo, string Nome, SituacaoDosEmotes Situacao, ListaDoGrupo? Lista);

/// <summary>
/// As listas de emotes dos meus grupos (spec 061, E6): lê, guarda na memória e avisa. Uma leitura por grupo de cada vez, e um aviso que chega no meio dela pede outra depois.
/// Tudo em thread de fundo; C# puro, para o Android usar o mesmo arquivo.
/// </summary>
public sealed class EmotesDosGrupos
{
    public static readonly TimeSpan Releitura = TimeSpan.FromHours(1);

    sealed class Grupo
    {
        public required string Id;
        public string Nome = "";
        public SituacaoDosEmotes Situacao = SituacaoDosEmotes.Carregando;
        public ListaDoGrupo? Lista; // o que o servidor disse, com o que ele já aceitou de mim
        public readonly List<Mudanca> Pendentes = []; // o que já aparece na tela e o servidor ainda não respondeu
        public ListaDoGrupo? Vista => Lista == null ? null : Pendentes.Aggregate(Lista, (l, m) => m.Como(l));
        public bool JaRespondeu; // deu uma lista (200) nesta conta: só então uma falha aparece
        public string? Etag;
        public Task? Lendo;
        public bool Outra;
        public DateTime Reler; // quando o Tique lê de novo
        public int SemResposta;
    }

    sealed class Mudanca(Func<ListaDoGrupo, ListaDoGrupo> como) { public readonly Func<ListaDoGrupo, ListaDoGrupo> Como = como; }

    readonly Func<string, string?, Task<RespostaDosEmotes>> _ler;
    readonly Action<string> _registro;
    readonly Func<DateTime> _agora;
    readonly object _trava = new(), _avisar = new();
    readonly List<Grupo> _grupos = [];

    /// <param name="ler">(grupo, etag) → a resposta de <c>GET /grupos/&lt;id&gt;/emotes</c>.</param>
    public EmotesDosGrupos(Func<string, string?, Task<RespostaDosEmotes>> ler, Action<string>? registro = null, Func<DateTime>? agora = null)
    {
        _ler = ler;
        _registro = registro ?? (_ => { });
        _agora = agora ?? (() => DateTime.UtcNow);
    }

    /// <summary>Em thread de fundo, um de cada vez: quem publica a lista para as telas não vê uma antiga passar por cima de uma nova.</summary>
    public event Action? Mudou;

    public IReadOnlyList<EmotesDeUmGrupo> Estado { get { lock (_trava) return [.. _grupos.Select(g => new EmotesDeUmGrupo(g.Id, g.Nome, g.Situacao, g.Vista))]; } }

    public EmotesDeUmGrupo? Achar(string id) => Estado.FirstOrDefault(g => g.Grupo == id);

    /// <summary>Só os grupos com o recurso e a lista lida, na ordem dos meus grupos: o que o menu e as mensagens usam.</summary>
    public IReadOnlyList<GrupoDeEmotes> ParaOServico()
    {
        lock (_trava) return [.. _grupos.Where(g => g.Lista != null).Select(g => new GrupoDeEmotes(g.Id, g.Nome, g.Vista!.Catalogo))];
    }

    /// <summary>Os meus grupos de agora: os que saíram somem, os novos são lidos.</summary>
    public Task DefinirAsync(IReadOnlyList<(string Id, string Nome)> meus)
    {
        var novos = new List<string>();
        bool mudou;
        lock (_trava)
        {
            mudou = _grupos.RemoveAll(g => meus.All(m => m.Id != g.Id)) > 0;
            foreach (var (id, nome) in meus)
            {
                if (_grupos.FirstOrDefault(g => g.Id == id) is { } ja)
                {
                    if (ja.Nome != nome) (ja.Nome, mudou) = (nome, true);
                    continue;
                }
                _grupos.Add(new Grupo { Id = id, Nome = nome });
                novos.Add(id);
                mudou = true;
            }
        }
        if (mudou) Avisar();
        return Task.WhenAll(novos.Select(LerAsync));
    }

    public Task LerTodosAsync()
    {
        string[] ids;
        lock (_trava) ids = [.. _grupos.Select(g => g.Id)];
        return Task.WhenAll(ids.Select(LerAsync));
    }

    /// <summary>Do relógio do app: cada grupo a cada hora de uso, mesmo sem aviso da sala; o que ficou sem resposta, antes.</summary>
    public void Tique()
    {
        string[] ids;
        lock (_trava) ids = [.. _grupos.Where(g => g.Lendo is not { IsCompleted: false } && _agora() >= g.Reler).Select(g => g.Id)];
        foreach (var id in ids) _ = LerAsync(id);
    }

    // a hora de uso conta da última resposta; sem resposta, tenta em 1 min e vai dobrando até 1 h (falha não é leitura feita)
    void MarcarLeitura(Grupo g, bool respondeu)
    {
        var espera = respondeu ? Releitura : TimeSpan.FromMinutes(Math.Min(Releitura.TotalMinutes, 1 << Math.Min(g.SemResposta, 6)));
        g.SemResposta = respondeu ? 0 : g.SemResposta + 1;
        g.Reler = _agora() + espera;
    }

    public Task LerAsync(string id)
    {
        lock (_trava)
        {
            if (_grupos.FirstOrDefault(g => g.Id == id) is not { } g) return Task.CompletedTask;
            if (g.Lendo is { IsCompleted: false }) { g.Outra = true; return g.Lendo; }
            return g.Lendo = Task.Run(() => Trabalhar(g));
        }
    }

    async Task Trabalhar(Grupo g)
    {
        while (true)
        {
            string? etag;
            lock (_trava) (g.Outra, etag) = (false, g.Etag);
            RespostaDosEmotes r;
            try { r = await _ler(g.Id, etag); }
            catch (Exception e) { _registro($"[emotes] a lista de um grupo não veio ({e.GetType().Name})."); r = new(0); }
            bool mudou;
            lock (_trava)
            {
                if (!_grupos.Contains(g)) return; // saí do grupo no meio
                mudou = Aplicar(g, r, out bool respondeu);
                MarcarLeitura(g, respondeu);
            }
            if (mudou) Avisar();
            lock (_trava)
            {
                if (g.Outra) continue;
                g.Lendo = null;
                return;
            }
        }
    }

    /// <param name="respondeu">O servidor disse algo que vale (lista, "nada mudou", sem recurso ou fora do grupo).</param>
    bool Aplicar(Grupo g, RespostaDosEmotes r, out bool respondeu)
    {
        respondeu = r.Status is 304 or 403 or 404;
        switch (r.Status)
        {
            case 304: return false;
            case 200 when ListaDoGrupo.Ler(r.Json, g.Id) is { } lista:
                (g.Lista, g.Etag, g.Situacao, g.JaRespondeu, respondeu) = (lista, r.Etag, SituacaoDosEmotes.Pronta, true, true);
                _registro($"[emotes] grupo: {lista.Emotes.Count} emote(s), versão {lista.Versao}.");
                return true;
            case 404:
                bool tinha = g.Situacao != SituacaoDosEmotes.SemRecurso;
                (g.Lista, g.Etag, g.Situacao) = (null, null, SituacaoDosEmotes.SemRecurso);
                return tinha;
            case 403: // não sou mais do grupo: a lista não vale
                bool havia = g.Lista != null;
                (g.Lista, g.Etag, g.Situacao) = (null, null, g.JaRespondeu ? SituacaoDosEmotes.Falha : SituacaoDosEmotes.Carregando);
                return havia;
            default:
                if (g.Lista != null || g.Situacao == SituacaoDosEmotes.SemRecurso) return false; // fica o último bom
                if (!g.JaRespondeu) return false; // app aberto sem rede, ou o servidor com problema: nada aparece (o recurso pode nem existir)
                bool novo = g.Situacao != SituacaoDosEmotes.Falha;
                g.Situacao = SituacaoDosEmotes.Falha;
                return novo;
        }
    }

    /// <summary>
    /// A tela responde ao clique: a mudança aparece já, por cima do que o servidor disse (também do que chegar enquanto ele não responde). O retorno diz como terminou: aceita, passa a fazer
    /// parte da lista; recusada ou sem resposta, sai, e a lista volta a ser a do servidor, mesmo sem rede para reler.
    /// </summary>
    /// <param name="como">Tem de poder ser aplicada de novo sobre uma lista que já a traga.</param>
    public Action<bool> Trocar(string id, Func<ListaDoGrupo, ListaDoGrupo> como)
    {
        Grupo? g;
        var mudanca = new Mudanca(como);
        lock (_trava)
        {
            if ((g = _grupos.FirstOrDefault(g => g.Id == id)) is not { Lista: not null }) return _ => { };
            g.Pendentes.Add(mudanca);
            g.Etag = null;
        }
        Avisar();
        return aceita =>
        {
            lock (_trava)
            {
                if (!g.Pendentes.Remove(mudanca)) return;
                if (aceita && g.Lista != null) g.Lista = como(g.Lista);
                g.Etag = null; // a leitura em curso pode ter trazido a marca de antes: a próxima vem inteira
            }
            Avisar();
        };
    }

    public void Limpar()
    {
        bool tinha;
        lock (_trava) { tinha = _grupos.Count > 0; _grupos.Clear(); }
        if (tinha) Avisar();
    }

    void Avisar() { lock (_avisar) Mudou?.Invoke(); }
}

/// <summary>
/// A vez de gravar as listas no serviço: uma troca de conta toma a vez, e o que a conta de antes ainda ia gravar é largado. A conferência e a gravação ficam na mesma trava, senão a lista
/// velha passaria pela conferência e seria gravada depois da limpeza.
/// </summary>
public sealed class VezDeGravar
{
    readonly object _trava = new();
    int _vez;

    /// <summary>Toma a vez sem esperar quem está gravando (vem da thread da tela).</summary>
    public int Nova() => Interlocked.Increment(ref _vez);

    /// <summary>Grava se <paramref name="vez"/> ainda é a de agora; falso = largado.</summary>
    public bool Gravar(int vez, Action gravar)
    {
        lock (_trava)
        {
            if (vez != Volatile.Read(ref _vez)) return false;
            gravar();
            return true;
        }
    }
}
