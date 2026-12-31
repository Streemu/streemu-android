using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>Uma live de um dos meus grupos: quem transmite (com a <see cref="Member.Live"/>) e o grupo por onde pedir.</summary>
public sealed record LiveDoGrupo(Member Pessoa, string GrupoId, string GrupoNome);

/// <summary>
/// Várias salas de grupo vistas como uma só (cópia do SalaUnida do app Windows, sem o que o <see cref="ISala"/> daqui não tem): quem está online em
/// QUALQUER grupo aparece uma vez só, e o que se manda a uma pessoa sai por uma sala conectada em que ela está. Salas entram e saem com o app aberto,
/// sem derrubar as outras (criar, entrar e sair de grupo). Onde o app precisa de um grupo preferido (o aberto), ele entra por parâmetro.
/// </summary>
public sealed class SalaUnida : ISala
{
    sealed record Entrada(string GrupoId, string Nome, ISala Sala, Action Desligar);

    /// <summary>Quanto juntar de avisos de mudança num só: três salas mudando juntas não refazem a tela três vezes.</summary>
    public static readonly TimeSpan JuntarMudancas = TimeSpan.FromMilliseconds(100);

    readonly object _gate = new();
    readonly List<Entrada> _salas = new();
    readonly string _meuId;
    readonly Action<ISala> _descartar;
    string _nick;
    LiveInfo? _live;
    System.Threading.Timer? _timer;
    bool _agendado;
    bool _descartada;

    /// <param name="descartar">Como soltar uma sala tirada daqui. O app passa algo que roda fora da thread da tela (o fechamento do WebSocket espera); nulo = na hora.</param>
    public SalaUnida(string meuId, string nick, Action<ISala>? descartar = null)
    {
        _meuId = meuId; _nick = nick;
        _descartar = descartar ?? (s => s.Dispose());
    }

    public string MyId => _meuId;
    public event Action? Changed;
    public event Action<string, string, JsonObject>? Message;
    public event Action<string, JsonObject?>? Undeliverable;
    public event Action? TelemetryNow;
    public event Action? AtividadesMudaram;
    /// <summary>Reler os emotes deste grupo: a sala avisou que mudaram, conectou pela primeira vez ou voltou de uma queda (o servidor não repete o aviso).</summary>
    public event Action<string>? EmotesDoGrupoMudaram;
    /// <summary>Só o "sessao" (a sessão da conta acabou) sobe como <see cref="Encerrada"/>: vale para todos os grupos. Removido e saiu são de UM grupo: ver <see cref="GrupoEncerrado"/>.</summary>
    public event Action<string>? Encerrada;
    /// <summary>Um grupo acabou para esta pessoa (removido, saiu): (id do grupo, motivo). A sala dele já foi tirada daqui.</summary>
    public event Action<string, string>? GrupoEncerrado;

    Entrada[] Copia() { lock (_gate) return _salas.ToArray(); }
    /// <summary>As salas com a do grupo preferido na frente; as outras na ordem em que entraram.</summary>
    Entrada[] EmOrdem(string? preferido) => Copia().OrderByDescending(e => e.GrupoId == preferido).ToArray();

    public int Quantidade { get { lock (_gate) return _salas.Count; } }
    public bool Tem(string grupoId) { lock (_gate) return _salas.Any(e => e.GrupoId == grupoId); }

    /// <summary>Põe uma sala. A nova já recebe o apelido de agora. Com o mesmo id de grupo, troca a antiga.</summary>
    public void Adicionar(string grupoId, string nome, ISala sala)
    {
        var volta = new VoltaDaSala();
        bool lida = false;
        Action aoMudar = () =>
        {
            bool ligada = sala.Connected;
            if (volta.Voltou(ligada) || (ligada && !lida)) { lida = true; EmotesDoGrupoMudaram?.Invoke(grupoId); }
            Mudou();
        };
        // a mesma conta pode estar em dois grupos: o cx só vale na sala por onde veio, então a mensagem leva o grupo para a resposta voltar pela mesma
        Action<string, string, JsonObject> aoMensagem = (de, ap, msg) => { if (msg.ContainsKey(GroupRoom.ChaveDoCx)) msg[ChaveDoGrupo] = grupoId; Message?.Invoke(de, ap, msg); };
        Action<string, JsonObject?> aoNaoEntregue = (para, msg) => AoNaoEntregue(sala, para, msg);
        Action aoTelemetria = () => TelemetryNow?.Invoke();
        Action aoAtividade = () => AtividadesMudaram?.Invoke();
        Action<string> aoEncerrar = motivo => AoEncerrar(grupoId, sala, motivo);
        Action<string, int> aoEmotes = (_, _) => EmotesDoGrupoMudaram?.Invoke(grupoId);
        var grupo = sala as GroupRoom;   // o aviso de emotes não faz parte do ISala
        sala.Changed += aoMudar; sala.Message += aoMensagem; sala.Undeliverable += aoNaoEntregue; sala.TelemetryNow += aoTelemetria; sala.Encerrada += aoEncerrar; sala.AtividadesMudaram += aoAtividade;
        if (grupo != null) grupo.EmotesMudaram += aoEmotes;
        Action desligar = () =>
        {
            sala.Changed -= aoMudar; sala.Message -= aoMensagem; sala.Undeliverable -= aoNaoEntregue; sala.TelemetryNow -= aoTelemetria; sala.Encerrada -= aoEncerrar; sala.AtividadesMudaram -= aoAtividade;
            if (grupo != null) grupo.EmotesMudaram -= aoEmotes;
        };
        var nova = new Entrada(grupoId, nome, sala, desligar);
        Entrada? antiga;
        lock (_gate)
        {
            if (_descartada) { desligar(); _descartar(sala); return; }
            antiga = _salas.FirstOrDefault(e => e.GrupoId == grupoId);
            if (antiga != null) _salas.Remove(antiga);
            _salas.Add(nova);
        }
        if (antiga != null) { antiga.Desligar(); _descartar(antiga.Sala); }
        sala.SetNick(_nick);
        if (_live != null) sala.SetLive(_live);
        Mudou();
    }

    /// <summary>Tira e desliga a sala do grupo. As outras continuam.</summary>
    public bool Remover(string grupoId)
    {
        Entrada? e;
        lock (_gate)
        {
            e = _salas.FirstOrDefault(x => x.GrupoId == grupoId);
            if (e == null) return false;
            _salas.Remove(e);
        }
        e.Desligar();
        _descartar(e.Sala);
        Mudou();
        return true;
    }

    /// <summary>Muda só o nome mostrado do grupo (o dono renomeou).</summary>
    public void Renomear(string grupoId, string nome)
    {
        lock (_gate)
        {
            int i = _salas.FindIndex(e => e.GrupoId == grupoId);
            if (i < 0 || _salas[i].Nome == nome) return;
            _salas[i] = _salas[i] with { Nome = nome };
        }
        Mudou();
    }

    void AoEncerrar(string grupoId, ISala sala, string motivo)
    {
        if (motivo == "sessao") { Encerrada?.Invoke(motivo); return; }
        // a sala que acabou só sai daqui se ainda é a daquele grupo (uma troca de sala pode ter chegado antes)
        Entrada? e;
        lock (_gate)
        {
            e = _salas.FirstOrDefault(x => x.GrupoId == grupoId && ReferenceEquals(x.Sala, sala));
            if (e != null) _salas.Remove(e);
        }
        if (e == null) return;
        e.Desligar();
        _descartar(e.Sala);
        GrupoEncerrado?.Invoke(grupoId, motivo);
        Mudou();
    }

    void AoNaoEntregue(ISala sala, string para, JsonObject? msg)
    {
        // uma sala não achou o destinatário, mas ele pode estar em outra: só vale o aviso se nenhuma outra o tem conectado
        foreach (var e in Copia())
            if (!ReferenceEquals(e.Sala, sala) && e.Sala.Connected && e.Sala.IsPresent(para)) return;
        Undeliverable?.Invoke(para, msg);
    }

    // ---- vista unida

    public bool Connected => Copia().Any(e => e.Sala.Connected);
    /// <summary>Verdadeiro também sem sala nenhuma. Falso enquanto alguma está conectando ou caída: aí a união pode não ver alguém.</summary>
    public bool TodasConectadas => Copia().All(e => e.Sala.Connected);
    /// <summary>Os grupos cuja sala está conectando ou caída: (id, nome).</summary>
    public IReadOnlyList<(string GrupoId, string Nome)> SemConexao => Copia().Where(e => !e.Sala.Connected).Select(e => (e.GrupoId, NomeDe(e))).ToList();
    /// <summary>Não dá para saber deste amigo agora: nenhuma sala conectada o conhece (online ou guardado), e há uma caída em que ele pode estar.</summary>
    public bool Incerto(string conta)
    {
        var salas = Copia();
        return salas.Any(e => !e.Sala.Connected)
            && !salas.Any(e => e.Sala.Connected && (e.Sala.IsPresent(conta) || e.Sala.Ausentes.Any(a => a.Id == conta)));
    }
    static string NomeDe(Entrada e) => e.Sala is GroupRoom { GrupoNome.Length: > 0 } g ? g.GrupoNome : e.Nome;
    /// <summary>Uma sala conectada qualquer (o que é da conta, e não de um grupo, sai por ela).</summary>
    public ISala? Conectada => Copia().FirstOrDefault(e => e.Sala.Connected)?.Sala;

    public string Status
    {
        get
        {
            var salas = Copia();
            if (salas.Length == 0) return "Você ainda não está em nenhum grupo.";
            var queFalha = salas.FirstOrDefault(e => !e.Sala.Connected);
            if (queFalha != null) return queFalha.Sala.Status;
            return salas.Length == 1 ? salas[0].Sala.Status : $"Em {salas.Length} grupos.";
        }
    }

    /// <summary>Uma linha por pessoa. Entre linhas da mesma pessoa vale a que está ao vivo; sem live, a do primeiro grupo.</summary>
    public IReadOnlyList<Member> Members
    {
        get
        {
            var porId = new Dictionary<string, Member>();
            var ordem = new List<string>();
            foreach (var e in Copia())
                foreach (var m in e.Sala.Members)
                {
                    if (!porId.TryGetValue(m.Id, out var ja)) { porId[m.Id] = m; ordem.Add(m.Id); }
                    else if (ja.Live == null && m.Live != null) porId[m.Id] = m;
                }
            // só pelo id: cada sala já junta as linhas repetidas dela, e entre grupos o mesmo apelido pode ser de duas pessoas diferentes
            return ordem.Select(i => porId[i]).ToList();
        }
    }

    public IEnumerable<Member> Friends => Members.Where(m => m.Id != MyId);

    /// <summary>Quem está guardado em algum grupo e não está online em NENHUM (online num grupo basta para não ser "ausente").</summary>
    public IReadOnlyList<Ausente> Ausentes
    {
        get
        {
            var salas = Copia();
            var online = new HashSet<string>(salas.SelectMany(e => e.Sala.Members).Select(m => m.Id));
            var vistos = new HashSet<string>();
            var r = new List<Ausente>();
            foreach (var e in salas)
                foreach (var a in e.Sala.Ausentes)
                    if (!online.Contains(a.Id) && vistos.Add(a.Id)) r.Add(a);
            return r;
        }
    }

    /// <summary>As atividades de todos os grupos juntas, da mais nova para a mais antiga (no máximo 50), cada uma marcada com o grupo de onde veio.</summary>
    public IReadOnlyList<Atividade> Atividades =>
        Copia().SelectMany(e => e.Sala.Atividades.Select(a => a with { GrupoId = e.GrupoId }))
            .OrderByDescending(a => a.Hora).ThenByDescending(a => a.Id).Take(50).ToList();

    /// <summary>"assistindo" sai só pelo(s) grupo(s) em que o alvo está ao vivo (o servidor de outro grupo recusaria); "filme" sai por todos.</summary>
    public void EnviarAtividade(string tipo, string? alvo = null)
    {
        foreach (var e in Copia())
        {
            if (tipo == "assistindo" && !e.Sala.Members.Any(m => m.Id == alvo && m.Live != null)) continue;
            e.Sala.EnviarAtividade(tipo, alvo);
        }
    }

    public bool IsPresent(string id) => Copia().Any(e => e.Sala.IsPresent(id));
    public Member? Find(string id) => Achar(id, null);
    public Member? FindByStream(string streamId) => Members.FirstOrDefault(m => m.Live?.StreamId == streamId) ?? Copia().Select(e => e.Sala.FindByStream(streamId)).FirstOrDefault(m => m != null);

    // ---- o que depende do grupo preferido (o aberto)

    /// <summary>A pessoa em qualquer grupo: a linha com live ganha; entre iguais, a do grupo preferido.</summary>
    public Member? Achar(string conta, string? preferido)
    {
        Member? primeiro = null;
        foreach (var e in EmOrdem(preferido))
            if (e.Sala.Find(conta) is { } m)
            {
                if (m.Live != null) return m;
                primeiro ??= m;
            }
        return primeiro;
    }

    /// <summary>As lives dos amigos em todos os grupos, uma linha por live (quem está em dois grupos comigo aparece pelo preferido), da mais antiga para a mais nova.</summary>
    public IReadOnlyList<LiveDoGrupo> Lives(string? preferido)
    {
        var vistas = new HashSet<string>();
        var r = new List<LiveDoGrupo>();
        foreach (var e in EmOrdem(preferido))
        {
            string nome = NomeDe(e);
            foreach (var m in e.Sala.Members)
                if (m.Id != MyId && m.Live is { } live && vistas.Add(live.StreamId)) r.Add(new(m, e.GrupoId, nome));
        }
        return r.OrderBy(l => l.Pessoa.Live!.SinceUnixMs).ToList();
    }

    /// <summary>
    /// A sala conectada em que a pessoa está agora (a do grupo preferido, se servir), para mandar a ela. Sem nenhuma, vale quem sumiu há pouco: logo
    /// depois de reconectar, a sala já está de pé e a lista de quem está nela ainda não chegou.
    /// </summary>
    public (string GrupoId, ISala Sala)? SalaDe(string conta, string? preferido)
    {
        var salas = EmOrdem(preferido).Where(e => e.Sala.Connected).ToList();
        var por = salas.FirstOrDefault(e => e.Sala.IsPresent(conta)) ?? salas.FirstOrDefault(e => e.Sala.Find(conta) != null);
        return por == null ? null : (por.GrupoId, por.Sala);
    }

    /// <summary>A sala conectada em que a live da pessoa aparece, para pedir para assistir. <paramref name="exceto"/>: a live que já acabou e ainda pode estar na lista. Como em <see cref="SalaDe"/>, quem está presente ganha de quem sumiu há pouco.</summary>
    public (string GrupoId, ISala Sala, LiveInfo Live)? SalaDaLive(string conta, string? preferido, string? exceto = null)
    {
        (string, ISala, LiveInfo)? sumiuHaPouco = null;
        foreach (var e in EmOrdem(preferido))
            if (e.Sala.Connected && e.Sala.Find(conta)?.Live is { } live && live.StreamId != exceto)
            {
                if (e.Sala.IsPresent(conta)) return (e.GrupoId, e.Sala, live);
                sumiuHaPouco ??= (e.GrupoId, e.Sala, live);
            }
        return sumiuHaPouco;
    }

    /// <summary>
    /// A foto de cada pessoa (eu incluído) numa visão só, para duas salas diferentes por um instante não ficarem trocando: quem está online ganha
    /// de quem está guardado, e o grupo preferido vem na frente. Valor nulo = sem foto.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Fotos(string? preferido)
    {
        var salas = EmOrdem(preferido);
        var r = new Dictionary<string, string?>();
        foreach (var e in salas)
            foreach (var m in e.Sala.Members) r.TryAdd(m.Id, m.Visual?.Foto);
        foreach (var e in salas)
            foreach (var a in e.Sala.Ausentes) r.TryAdd(a.Id, a.Visual?.Foto);
        return r;
    }

    // ---- o que o app manda

    public void SetNick(string nick)
    {
        _nick = nick;
        foreach (var e in Copia()) e.Sala.SetNick(nick);
    }

    /// <summary>Está no <see cref="ISala"/>; o app do celular não chama: a transmissão vai só ao grupo em que começou (o Anfitriao guarda a sala).</summary>
    public void SetLive(LiveInfo? live)
    {
        _live = live;
        foreach (var e in Copia()) e.Sala.SetLive(live);
    }

    /// <summary>Chave de uso interno: o grupo de onde veio a mensagem com <c>cx</c> (<see cref="GroupRoom.ChaveDoCx"/>). Reescrita aqui, nunca vem do amigo.</summary>
    public const string ChaveDoGrupo = "_grupo";

    public Task SendTo(string id, JsonObject msg)
    {
        if (SalaDe(id, null) is { } por) return por.Sala.SendTo(id, msg);
        // ninguém o tem conectado agora: o aviso de "não entregue" sobe uma vez só, como numa sala única
        Undeliverable?.Invoke(id, msg);
        return Task.CompletedTask;
    }

    public Task SendTelemetryNow(IEnumerable<string> ids)
    {
        var lista = ids.ToList();
        var tarefas = new List<Task>();
        foreach (var e in Copia())
        {
            var daSala = lista.Where(i => e.Sala.IsPresent(i)).ToList();
            if (daSala.Count > 0) tarefas.Add(e.Sala.SendTelemetryNow(daSala));
        }
        return Task.WhenAll(tarefas);
    }

    // ---- Changed: no máximo um disparo a cada JuntarMudancas

    void Mudou()
    {
        lock (_gate)
        {
            if (_agendado || _descartada) return;
            _agendado = true;
            _timer ??= new System.Threading.Timer(_ => Disparar());
            _timer.Change(JuntarMudancas, Timeout.InfiniteTimeSpan);
        }
    }

    void Disparar()
    {
        lock (_gate) { _agendado = false; if (_descartada) return; }
        Changed?.Invoke();
    }

    /// <summary>Fecha todas na thread de quem chama (o app chama de fora da tela).</summary>
    public void Dispose()
    {
        Entrada[] salas;
        lock (_gate) { _descartada = true; salas = _salas.ToArray(); _salas.Clear(); _timer?.Dispose(); }
        foreach (var e in salas) { e.Desligar(); e.Sala.Dispose(); }
    }
}
