using System.Text.Json.Nodes;
using Android.Content;
using Android.Graphics;
using Android.Net;
using Android.OS;
using Streemu.Net;
using Streemu.Proto.Avatares;
using Streemu.Proto.Transmissao;

namespace Streemu.Proto;

/// <summary>
/// O que vive enquanto o app está aberto, de uma tela para outra: a conta, as salas de todos os grupos dela, as miniaturas das lives e os avatares.
/// O grupo aberto (<see cref="Sala"/>) é o de transmitir, convidar e abrir sessão no Cinema; as lives vêm de todos (<see cref="Lives"/>). As telas
/// assinam <see cref="Mudou"/> e redesenham (o evento vem de qualquer thread). Mensagens das salas que não são de imagem vão para
/// <see cref="Mensagem"/> (o player escuta o "aceito").
/// </summary>
static partial class Sessao
{
    public static ContaLeve Conta { get; private set; } = null!;
    /// <summary>A sala do grupo aberto. A que o servidor encerrou continua aqui, para a tela mostrar o <c>Status</c> dela.</summary>
    public static GroupRoom? Sala
    {
        get
        {
            if (GrupoId is not { } g) return null;
            lock (_travaSalas) return _salas.GetValueOrDefault(g);
        }
    }
    public static string? GrupoId { get; private set; }
    static ISharedPreferences _prefs = null!;
    public static bool Iniciada { get; private set; }
    public static bool AguardandoAtualizacao { get; private set; }

    /// <summary>A conta, a sala, a lista de amigos, uma miniatura ou um avatar mudou.</summary>
    public static event Action? Mudou;
    /// <summary>Mensagem de um amigo que não é de imagem: (conta, apelido, mensagem).</summary>
    public static event Action<string, string, JsonObject>? Mensagem;
    public static event Action<string, JsonObject?>? NaoEntregue;

    public static void Iniciar(Context c, bool aguardarAtualizacao = false)
    {
        if (Iniciada) return;
        Atualizacao.Iniciar(c);
        EnvioArquivos.EnvioDeArquivos.Iniciar(c);
        Iniciada = true;
        _app = c.ApplicationContext;
#if DEBUG && STREEMU_DEV
        Sandbox.SandboxDev.Retomar(c);   // build DEV: se o sandbox estava ligado, o servidor dele vale desde o primeiro pedido
#endif
        AguardandoAtualizacao = aguardarAtualizacao;
        OuvirTrocaDeRede(c);
        _prefs = c.GetSharedPreferences("streemu", FileCreationMode.Private)!;
        Acompanhar.ServicoDeAcompanhar.Iniciar(c);   // spec 038: os amigos marcados em "Continuar assistindo"
        Streemu.Util.Log.Line += l => Android.Util.Log.Info("Streemu", l);
        Conta = new ContaLeve(System.IO.Path.Combine(c.FilesDir!.AbsolutePath, "conta.json"), "celular (protótipo)", Cofre.Cifrar, Cofre.Abrir, ApelidoAntigo);
        string pcDaConta = Telemetria.IdDoAparelho(c, _prefs);
        Conta.IdPc = () => pcDaConta;   // spec 029, 8.2: sem isto toda conta criada aqui dispara o alerta "sem_pc"
        Conta.NomeMudou += AoMudarNome;
        Insignias.FicharioDoApp.Garantir(c);   // só lê o catálogo e o último fichário do disco; a rede só roda quando a aba Mais abre
        OutrasVersoesDoApp.Iniciar(_app!);
        MeuAvatar.Iniciar(c);
        MeuAvatar.Mudou += () => { if (Conta.ContaId is { } eu) RelogioDeAvatar.Parar(eu); AnunciarAvatar(); Avisar(); };
        IniciarFoto(c);   // spec 058: a foto é da conta
        RelayConfig.Token = () => Conta.AcessoAsync();
        GroupRoom.AnunciaNavegador = () => true;   // o celular atende quem assiste pelo navegador (spec 045): o "ola" leva proto
        Telemetria.Iniciar(c, forcar => Conta.AcessoAsync(forcar), () => Conta.TemConta ? Conta.Servidor : null, () => Apelido);
        UsoDoApp.Iniciar();
        Atualizacao.RegistrarResultadoPendente();
        // os dados do aparelho uma vez por abertura (logcat e log.txt da telemetria); o perfil completo vai no perfil-<hash>.json
        Streemu.Util.Log.Info("APARELHO " + Aparelho.Resumo(c));
        if (Conta.TemConta) AbrirSala(_prefs.GetString("grupo", null));
        ConferirEmotes();
    }

    /// <summary>
    /// O nome que os amigos veem: o nome da conta (spec 027), igual em todos os aparelhos. Quem ainda não tem nome usa o apelido que salvou antes
    /// e, em último caso, "amigo", só para nunca mandar vazio. Troca-se com <see cref="ContaLeve.MudarNomeAsync"/>.
    /// </summary>
    public static string Apelido => Conta.Nome ?? ApelidoAntigo() ?? "amigo";

    /// <summary>O apelido que a pessoa salvou antes da spec 027 (preferência <c>apelido</c>, que agora só serve para a migração). "Celular" era o padrão e não conta.</summary>
    static string? ApelidoAntigo() =>
        _prefs.GetString("apelido", null)?.Trim() is { Length: > 0 } a && !a.Equals("Celular", StringComparison.OrdinalIgnoreCase) ? a : null;

    /// <summary>Sugestão para o diálogo "Escolha seu nome": o apelido antigo, se houver; senão vazio.</summary>
    public static string SugestaoDeNome => ApelidoAntigo() ?? "";

    /// <summary>
    /// A conta (já confirmada pelo servidor) ficou sem nome e a pessoa ainda não viu o diálogo "Escolha seu nome". Ele aparece uma vez só:
    /// quem chama mostra e chama <see cref="NomeOferecido"/>.
    /// </summary>
    public static bool PrecisaEscolherNome => Iniciada && Conta.TemConta && Conta.NomeConhecido && Conta.Nome == null && !_prefs.GetBoolean("nome_oferecido", false);

    public static void NomeOferecido() => _prefs.Edit()!.PutBoolean("nome_oferecido", true)!.Apply();

    static void AoMudarNome()
    {
        _todas?.SetNick(Apelido);
        Avisar();
    }

    public static string NomeDoGrupo => Sala?.GrupoNome is { Length: > 0 } n ? n : Conta.Grupos.FirstOrDefault(g => g.Id == GrupoId)?.Nome ?? "";

    // ------------------------------------------------------------------ as salas: uma por grupo da conta, todas ligadas ao mesmo tempo

    static readonly object _travaSalas = new();
    static readonly object _travaDeEntrada = new();   // as mensagens chegam de várias salas: uma de cada vez, como quando havia uma sala só
    static volatile SalaUnida? _todas;                // nula = nada ligado (sem conta, atualização obrigatória)
    /// <summary>grupo → sala. A que o servidor encerrou fica aqui (fora da união) enquanto o grupo está na conta, para não ser reaberta em laço.</summary>
    static readonly Dictionary<string, GroupRoom> _salas = new(StringComparer.Ordinal);
    static IReadOnlyList<GrupoDaConta>? _gruposDasSalas;
    static string? _servidorDasSalas;
    static volatile bool _sessaoEncerrada;            // o servidor encerrou a sessão da conta: nenhuma destas salas volta sozinha

    /// <summary>As salas ligadas, vistas como uma só.</summary>
    public static SalaUnida? Todas => _todas;
    /// <summary>As lives dos amigos em todos os grupos, uma linha por live, da mais antiga para a mais nova.</summary>
    public static IReadOnlyList<LiveDoGrupo> Lives => _todas?.Lives(GrupoId) ?? [];
    /// <summary>A pessoa em qualquer grupo; com live tem preferência.</summary>
    public static Member? Achar(string conta) => _todas?.Achar(conta, GrupoId);
    public static bool AlgumaSalaConectada => _todas?.Connected == true;
    public static bool SalasConectadas => _todas is { } t && t.Connected && t.TodasConectadas;
    /// <summary>Os outros grupos (fora o aberto) cuja sala não está de pé: pode haver live neles que não dá para ver.</summary>
    public static IReadOnlyList<string> OutrosSemConexao => _todas?.SemConexao.Where(g => g.GrupoId != GrupoId).Select(g => g.Nome).ToList() ?? [];
    /// <summary>A live deste grupo ainda pode aparecer? A sala dele está voltando; sem grupo conhecido, alguma está.</summary>
    public static bool FaltaVer(string? grupoId) => SalaDoGrupo(grupoId) is { } sala ? !sala.Connected : !SalasConectadas;

    /// <summary>A sala deste grupo, se ainda vale (null = saí do grupo ou o servidor a encerrou).</summary>
    public static GroupRoom? SalaDoGrupo(string? grupoId)
    {
        if (grupoId == null) return null;
        lock (_travaSalas) return _todas?.Tem(grupoId) == true ? _salas.GetValueOrDefault(grupoId) : null;
    }

    /// <summary>A sala aberta não volta sozinha: o servidor me tirou do grupo ou encerrou a sessão. O motivo está no <c>Status</c> dela.</summary>
    public static bool SalaAcabou => Sala is { } s && (_sessaoEncerrada || !SalaViva(s));

    /// <summary>A sala em que anunciei continua sendo a daquele grupo?</summary>
    public static bool SalaViva(GroupRoom? sala)
    {
        if (sala == null) return false;
        lock (_travaSalas) return _todas is { } t && _salas.Any(s => ReferenceEquals(s.Value, sala) && t.Tem(s.Key));
    }

    /// <summary>A sala conectada em que a pessoa está (a aberta, se servir).</summary>
    public static GroupRoom? SalaCom(string conta) => _todas?.SalaDe(conta, GrupoId)?.Sala as GroupRoom;

    /// <summary>Para falar de algo que começou num grupo: a sala dele enquanto a pessoa está lá, senão outra em que ela esteja.</summary>
    public static GroupRoom? SalaPara(string? grupoId, string conta)
    {
        var daquele = SalaDoGrupo(grupoId);
        return daquele is { Connected: true } && daquele.IsPresent(conta) ? daquele : SalaCom(conta) ?? daquele;
    }

    /// <summary>A live desta pessoa e a sala por onde pedir (a do grupo preferido, se servir).</summary>
    public static (string GrupoId, GroupRoom Sala, LiveInfo Live)? LiveDe(string conta, string? preferido, string? exceto = null) =>
        _todas?.SalaDaLive(conta, preferido ?? GrupoId, exceto) is { } l ? (l.GrupoId, (GroupRoom)l.Sala, l.Live) : null;

    /// <summary>Manda à pessoa por uma sala em que ela está.</summary>
    public static Task Enviar(string conta, JsonObject msg) => (SalaCom(conta) ?? Sala)?.SendTo(conta, msg) ?? Task.CompletedTask;

    /// <summary>A sala por onde vai o que é da conta (o pulso de uso): a aberta, senão qualquer conectada.</summary>
    public static GroupRoom? SalaDoUso => Sala is { Connected: true } s ? s : _todas?.Conectada as GroupRoom;

    /// <summary>
    /// Escolhe o grupo aberto (o último usado, se ainda for da conta; senão o primeiro) e liga as salas, se ainda não estão. Trocar de grupo não
    /// derruba conexão, live na tela nem transmissão.
    /// </summary>
    public static void AbrirSala(string? grupoId)
    {
        var gs = Conta.Grupos;
        // sala travada pela atualização: guarda a escolha (o grupo em que a pessoa acabou de entrar, por exemplo) para quando ela abrir
        if (Atualizacao.BloqueiaSala || AguardandoAtualizacao)
        {
            if (grupoId != null && gs.Any(g => g.Id == grupoId)) _prefs.Edit()!.PutString("grupo", grupoId)!.Apply();
            return;
        }
        if (grupoId == null || gs.All(g => g.Id != grupoId)) grupoId = gs.FirstOrDefault()?.Id;
        if (!Conta.TemConta || Conta.ContaId == null || Conta.Servidor == null)
        {
            FecharSalas();
            GrupoId = grupoId;
            SincronizarFoto();
            Avisar();
            return;
        }
        // outra conta ou outro servidor: nada da de antes vale
        if (_todas is { } antes && (antes.MyId != Conta.ContaId || _servidorDasSalas != Conta.Servidor)) FecharSalas();
        // a sessão tinha acabado e a pessoa entrou de novo ou escolheu um grupo (mesmo o de antes): tenta tudo de novo (nunca sozinho)
        else if (_sessaoEncerrada) FecharSalas();
        bool trocou;
        lock (_travaSalas)
        {
            if (_todas == null) CriarUniao(Conta.ContaId, Conta.Servidor);
            // a sala que o servidor encerrou: escolher o grupo de novo, ou voltar a ele por convite, tenta outra (nunca sozinho)
            if (grupoId != null && _salas.ContainsKey(grupoId) && !_todas!.Tem(grupoId)) { _salas.Remove(grupoId); _gruposDasSalas = null; }
            trocou = grupoId != GrupoId || _gruposDasSalas == null;
            GrupoId = grupoId;
            if (grupoId != null) _prefs.Edit()!.PutString("grupo", grupoId)!.Apply();
        }
        SincronizarSalas();
        if (!trocou) return;
        SincronizarFoto();   // depois do login e ao trocar de grupo
        // as lives que já estavam no ar no grupo recém-aberto não são novidade
        if (Sala is { } aberta) Avisos.AvisoDeLive.Conhecer(aberta.Friends);
        Avisar();
    }

    static void CriarUniao(string contaId, string servidor)
    {
        var todas = new SalaUnida(contaId, Apelido, s => _ = Task.Run(() => Descartar(s)));
        // vem de um timer da união: uma falha ali derrubaria o app (dentro de uma sala ela só ia para o log)
        todas.Changed += () => { try { AoMudarSalas(todas); } catch (Exception e) { Streemu.Util.Log.Info("[sala] ao mudar: " + e); } };
        todas.Message += (de, apelido, msg) => { lock (_travaDeEntrada) AoReceber(de, apelido, msg); };
        todas.Undeliverable += (para, msg) => NaoEntregue?.Invoke(para, msg);
        todas.AtividadesMudaram += Avisar;
        todas.EmotesDoGrupoMudaram += RelerEmotesDoGrupo;
        todas.Encerrada += _ => AoEncerrarSessao(todas);
        todas.GrupoEncerrado += (grupo, motivo) => _ = Task.Run(() => AoGrupoEncerradoAsync(todas, grupo, motivo));
        _sessaoEncerrada = false;
        _servidorDasSalas = servidor;
        _gruposDasSalas = null;
        _todas = todas;
    }

    /// <summary>A sessão da conta acabou no servidor: confere a conta, e se ela não vale mais a tela de entrada aparece. Cada sala avisa; vale a primeira.</summary>
    static void AoEncerrarSessao(SalaUnida todas)
    {
        lock (_travaSalas)
        {
            if (!ReferenceEquals(todas, _todas) || _sessaoEncerrada) return;
            _sessaoEncerrada = true;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                Avisar();
                await ConferirContaAsync(todas);
                Avisar();
            }
            catch (Exception e) { Streemu.Util.Log.Info("[sala] sessão encerrada: " + e.GetType().Name); }
        });
    }

    /// <summary>Renova a conta e insiste enquanto o servidor não responde (sem rede). Falso = a conta não vale mais, ou estas salas já foram trocadas.</summary>
    static async Task<bool> ConferirContaAsync(SalaUnida todas)
    {
        for (int espera = 3; ReferenceEquals(todas, _todas) && Conta.TemConta; espera = Math.Min(60, espera * 2))
        {
            if (await Conta.AcessoAsync(true) != null) return true;
            if (Conta.TemConta) await Task.Delay(TimeSpan.FromSeconds(espera));
        }
        return false;
    }

    /// <summary>
    /// O servidor me tirou deste grupo (ou saí por outro aparelho): relê os grupos da conta, para ele sumir da lista e outro abrir no lugar.
    /// Relê até três vezes: a sala fecha antes de a lista da conta mudar. Enquanto isso, ou sem rede, a tela mostra o motivo (<see cref="SalaAcabou"/>).
    /// </summary>
    static async Task AoGrupoEncerradoAsync(SalaUnida todas, string grupo, string motivo)
    {
        try
        {
            if (!ReferenceEquals(todas, _todas)) return;
            if (motivo == "removido" && TelaVisivel && _app is { } app)
            {
                string nome = Conta.Grupos.FirstOrDefault(g => g.Id == grupo)?.Nome ?? "";
                new Handler(Looper.MainLooper!).Post(() => Android.Widget.Toast.MakeText(app, nome.Length > 0 ? $"Você foi removido do grupo {nome}." : "Você foi removido de um grupo.", Android.Widget.ToastLength.Long)?.Show());
            }
            Avisar();
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) await Task.Delay(TimeSpan.FromSeconds(3));
                // já não vale: saiu da conta, ou voltou ao grupo por um convite
                if (!ReferenceEquals(todas, _todas) || todas.Tem(grupo) || Conta.Grupos.All(g => g.Id != grupo)) break;
                if (!await ConferirContaAsync(todas)) break;
                Avisar();   // se o grupo já saiu da lista, outro abre agora
            }
            Avisar();
        }
        catch (Exception e) { Streemu.Util.Log.Info("[sala] grupo encerrado: " + e.GetType().Name); }
    }

    static void Descartar(IDisposable s)
    {
        try { s.Dispose(); } catch (Exception e) { Streemu.Util.Log.Info("[sala] fechar: " + e.Message); }
    }

    /// <summary>
    /// Liga as salas dos grupos novos e solta as dos grupos de que saí. Roda a cada <see cref="Avisar"/>: barato quando a lista da conta não mudou,
    /// e não faz nada com as salas fechadas.
    /// </summary>
    static void SincronizarSalas()
    {
        lock (_travaSalas)
        {
            if (_todas is not { } todas || Conta.ContaId != todas.MyId || _servidorDasSalas is not { } servidor) return;
            var gs = Conta.Grupos;
            if (ReferenceEquals(gs, _gruposDasSalas)) return;
            _gruposDasSalas = gs;
            foreach (var id in _salas.Keys.Where(id => gs.All(g => g.Id != id)).ToList()) { todas.Remover(id); _salas.Remove(id); }
            if (GrupoId == null || gs.All(g => g.Id != GrupoId))
            {
                GrupoId = gs.FirstOrDefault()?.Id;
                if (GrupoId != null) _prefs.Edit()!.PutString("grupo", GrupoId)!.Apply();
                // o grupo que abre sozinho já estava ligado: o que está no ar nele não é novidade
                if (GrupoId != null && _salas.TryGetValue(GrupoId, out var jaLigada)) Avisos.AvisoDeLive.Conhecer(jaLigada.Friends);
            }
            foreach (var g in gs)
            {
                if (_salas.ContainsKey(g.Id)) { todas.Renomear(g.Id, g.Nome); continue; }
                var sala = new GroupRoom(GroupRoom.RoomUrl(servidor, g.Id), todas.MyId, Apelido, forcar => Conta.AcessoAsync(forcar));
                sala.Changed += () => AoMudarUmaSala(sala);
                _salas[g.Id] = sala;
                todas.Adicionar(g.Id, g.Nome, sala);
            }
        }
    }

    /// <summary>O app voltou para a tela (ou a rede mudou): cada sala confere a conexão e, se morreu, reconecta na hora em vez de esperar o recuo.</summary>
    public static void ReconectarSala()
    {
        SincronizarSalas();
        GroupRoom[] salas;
        lock (_travaSalas) salas = _salas.Values.ToArray();
        foreach (var s in salas) s.ReconectarAgora();
        SincronizarFoto();
    }

    static ConnectivityManager.NetworkCallback? _redeCallback;

    /// <summary>Quando o Android escolhe outra rede (Wi-Fi ↔ 4G, ou a rede volta), o socket da sala fica morto sem aviso: reconecta já.</summary>
    static void OuvirTrocaDeRede(Context c)
    {
        try
        {
            if (c.GetSystemService(Context.ConnectivityService) is not ConnectivityManager cm) return;
            _redeCallback = new TrocaDeRede();
            cm.RegisterDefaultNetworkCallback(_redeCallback);
        }
        catch (Exception e) { Streemu.Util.Log.Info("[sala] não consegui ouvir a troca de rede: " + e.Message); }
    }

    sealed class TrocaDeRede : ConnectivityManager.NetworkCallback
    {
        Network? _atual;
        public override void OnAvailable(Network network)
        {
            var antes = _atual;
            _atual = network;
            if (antes == null || antes.Equals(network)) return;   // a primeira avisada é a rede de agora
            ReconectarSala();
        }
    }

    static Context? _app;

    /// <summary>O app está na frente (MainActivity entre OnResume e OnPause)? Os avisos de live ficam calados: a pessoa já está vendo a lista.</summary>
    public static volatile bool TelaVisivel;

    public static void AplicarBloqueioDeAtualizacao()
    {
        if (!Iniciada) return;
        AguardandoAtualizacao = false;
        if (Atualizacao.BloqueiaSala) FecharSalas();
        else if (_todas == null && Conta.TemConta) AbrirSala(_prefs.GetString("grupo", null));
        Avisar();
    }

    /// <summary>Desliga todas as salas: sair da conta, atualização obrigatória ou troca de conta/servidor.</summary>
    static void FecharSalas()
    {
        // a live na minitela é desta conta: sai antes, enquanto ainda há sala para avisar quem transmite
        // (sem sala não há o que deixar: na abertura do app isto roda de dentro do OnCreate do próprio player)
        bool assistia = _todas != null && PlayerActivity.Aberto;
        if (assistia) PlayerActivity.FecharAberto();
        // antes de fechar, o pulso de uso manda o que acumulou (como o Windows em EnviarUsoAoSair); o mesmo vale para a conta que sai.
        // A mensagem é montada já, com a conta ainda logada
        var envio = _todas != null ? UsoDoApp.EncerrarEEnviar(SalaDoUso) : Task.CompletedTask;
        SalaUnida? todas;
        lock (_travaSalas)
        {
            todas = _todas;
            _todas = null;
            _salas.Clear();
            _gruposDasSalas = null;
        }
        // o Dispose de cada sala espera o WebSocket fechar (até ~0,8 s): fora da thread da tela
        if (todas != null)
            _ = Task.Run(async () =>
            {
                try { await Task.WhenAny(envio, Task.Delay(500)); if (assistia) await Task.Delay(300); } catch { }   // o "parar" do player sai por estas salas
                Descartar(todas);
            });
        lock (_gate) { _miniaturas.Clear(); _avataresPedidos.Clear(); }
        Anfitriao.EsquecerTurnDoNavegador();
        EsquecerEnviosDeAvatar();
        EsquecerFotos();
        Filme.CinemaSala.Zerar();
    }

    public static async Task SairDaContaAsync()
    {
        SoltarAConta();
        await Conta.SairAsync();
        EsquecerDadosDaConta();
    }

    /// <summary>
    /// A conta foi apagada com as salas ligadas: qualquer renovação pode descobrir que a sessão acabou (a da sala que volta de uma queda, por exemplo).
    /// Solta tudo como em "Sair da conta". Na thread da tela, porque fecha o player.
    /// </summary>
    static void SoltarSeAContaAcabou()
    {
        if (_todas is not { } todas || Conta.TemConta) return;
        new Handler(Looper.MainLooper!).Post(() =>
        {
            try { if (ReferenceEquals(todas, _todas) && !Conta.TemConta) { SoltarAConta(); EsquecerDadosDaConta(); } }
            catch (Exception e) { Streemu.Util.Log.Info("[sala] conta encerrada, limpeza: " + e.GetType().Name); }
        });
    }

    /// <summary>O que está no ar é da conta: sem as salas, o player fecha e a transmissão para sozinha (ver <see cref="SalaViva"/>).</summary>
    static void SoltarAConta()
    {
        FecharSalas();
        GrupoId = null;
        if (_app != null) Avisos.ServicoDeAvisos.Parar(_app);
    }

    static void EsquecerDadosDaConta()
    {
        ConferirEmotes();   // sem conta valem só os embutidos
        Insignias.FicharioDoApp.Limpar();   // o nível e o fichário são da conta que saiu
        OutrasVersoesDoApp.Esquecer();      // o cartão das outras versões também
        Avisar();
    }

    /// <summary>Quem mudou algo que a tela mostra fora da sala (a lista de grupos da conta, depois de criar, entrar ou sair) avisa por aqui.</summary>
    public static void Avisar() { SoltarSeAContaAcabou(); SincronizarSalas(); SincronizarEmotesDosGrupos(); Mudou?.Invoke(); }

    // ------------------------------------------------------------------ papel e tamanho dos grupos (aba Grupos)

    static IReadOnlyDictionary<string, DetalheDoGrupo> _detalhes = new Dictionary<string, DetalheDoGrupo>();
    static int _pedindoDetalhes;

    /// <summary>O papel e o tamanho do grupo, se o servidor já respondeu. Ex.: <c>Sessao.Detalhe(g.Id)?.Dono</c></summary>
    public static DetalheDoGrupo? Detalhe(string grupoId) => _detalhes.GetValueOrDefault(grupoId);

    /// <summary>
    /// Pede ao servidor o papel e o tamanho de cada grupo da conta (o <c>GET /conta</c> pergunta a cada sala, então só ao entrar na aba Grupos).
    /// Um pedido por vez; se falhar, fica o que havia. Ex.: <c>Sessao.PedirDetalhesDosGrupos();</c>
    /// </summary>
    public static void PedirDetalhesDosGrupos()
    {
        if (Interlocked.Exchange(ref _pedindoDetalhes, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await Conta.DetalhesDosGruposAsync() is not { } d) return;
                _detalhes = d;
                Avisar();
            }
            finally { Volatile.Write(ref _pedindoDetalhes, 0); }
        });
    }

    // ------------------------------------------------------------------ imagens: miniaturas das lives e avatares

    static readonly object _gate = new();
    static readonly Dictionary<string, Bitmap> _miniaturas = new();   // sala da live -> miniatura
    static readonly Dictionary<string, Bitmap> _avatares = new();     // conta -> avatar (o primeiro quadro, se for GIF)
    static readonly Dictionary<string, Animacao> _animacoes = new();  // conta -> todos os quadros, só de quem tem GIF
    static readonly HashSet<string> _avataresPedidos = new();
    static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static Bitmap? Miniatura(string streamId) { lock (_gate) return _miniaturas.GetValueOrDefault(streamId); }
    /// <summary>
    /// A imagem do avatar de uma conta: a do servidor (spec 058; <paramref name="grande"/> onde ela aparece grande), senão a minha deste aparelho
    /// ou a que o amigo mandou. Null mostra a inicial colorida.
    /// </summary>
    public static Bitmap? Avatar(string conta, bool grande = false)
    {
        if (FotoDe(conta) is { } foto && BitmapDaFoto(foto, grande) is { } doServidor) return doServidor;
        if (conta == Conta.ContaId && MeuAvatar.Atual is { } meu) return meu.Primeiro;
        lock (_gate) return _avatares.GetValueOrDefault(conta);
    }

    /// <summary>Os quadros do avatar de GIF de uma conta (o meu ou o de um amigo), ou null se o avatar é parado ou não existe.</summary>
    public static Animacao? AvatarAnimado(string conta)
    {
        if (FotoDe(conta) is { } foto) return AnimacaoDaFoto(foto);
        if (conta == Conta.ContaId) return MeuAvatar.Atual?.Animacao;
        lock (_gate) return _animacoes.GetValueOrDefault(conta);
    }

    static GroupRoom? _salaContada;

    /// <summary>De uma sala só. O nome vem apenas da aberta: duas salas com nomes diferentes por um instante fariam a conta ir e voltar.</summary>
    static void AoMudarUmaSala(GroupRoom sala)
    {
        if (!ReferenceEquals(sala, Sala)) return;
        // a sala difunde o nome da minha conta: se a troca foi feita em outro aparelho (o PC, por exemplo), mostro esse
        if (sala.Find(sala.MyId) is { } eu && eu.Nick.Trim() is { Length: > 0 } nick && !nick.Equals("amigo", StringComparison.OrdinalIgnoreCase)) Conta.AdotarNomeDaSala(nick);
    }

    /// <summary>Alguma sala mudou (os avisos já vêm juntados pela união).</summary>
    static void AoMudarSalas(SalaUnida todas)
    {
        if (!ReferenceEquals(todas, _todas)) return;   // sala que já está sendo fechada
        var aberta = Sala;
        if (aberta is { Connected: true } && !ReferenceEquals(aberta, _salaContada)) { _salaContada = aberta; TelemetriaEssencial.Anotar("feature_sala"); }   // uso da sala, uma vez por sala aberta
        if (todas.Connected)
        {
            AcompanharFotos(todas);
            // o avatar de cada amigo, uma vez por pessoa (o PC manda o dele sozinho também; pedir cobre quem já estava lá)
            foreach (var m in todas.Friends)
            {
                Streemu.Util.Pseudonimos.Registrar(m.Id, m.Nick);   // o amigo sobe como amigo-N na telemetria (igual ao Windows)
                if (SalaCom(m.Id) is not { } sala) continue;
                bool pedir;
                lock (_gate) pedir = _avataresPedidos.Add(m.Id);
                if (pedir) _ = sala.SendTo(m.Id, new JsonObject { ["tipo"] = "avatar_pedir" });
            }
            foreach (var a in todas.Ausentes) Streemu.Util.Pseudonimos.Registrar(a.Id, a.Nick);   // quem está offline também pode aparecer num texto do log
            AnunciarAvatar();   // e o meu para quem ainda não o tem (a mudança de sala e a chegada de amigos passam por aqui)
            var aoVivo = todas.Lives(GrupoId).Select(l => l.Pessoa.Live!.StreamId).ToHashSet();
            lock (_gate) foreach (var k in _miniaturas.Keys.Where(k => !aoVivo.Contains(k)).ToList()) _miniaturas.Remove(k);
            Acompanhar.ServicoDeAcompanhar.Olhar(todas, TelaVisivel);   // spec 038: espera e entrada sozinha (só age com a tela na frente)
        }
        // os avisos de live são só do grupo aberto
        if (_app != null && aberta is { Connected: true }) Avisos.AvisoDeLive.Conferir(_app, aberta.Friends);
        Avisar();
    }

    /// <summary>Pede (ou deixa de pedir) as miniaturas de quem está ao vivo, em qualquer grupo. O PC manda uma a cada ~8 s por um tempo; a aba Ao vivo pede de novo a cada 20 s.</summary>
    public static void PedirMiniaturas(bool ligar)
    {
        foreach (var l in Lives.DistinctBy(l => l.Pessoa.Id))
            if (LiveDe(l.Pessoa.Id, l.GrupoId) is { } onde)
                _ = onde.Sala.SendTo(l.Pessoa.Id, new JsonObject { ["tipo"] = "miniatura_pedir", ["ligar"] = ligar });
    }

    static void AoReceber(string de, string apelido, JsonObject msg)
    {
        switch (msg["tipo"]?.GetValue<string>())
        {
            case "miniatura": Miniatura(msg); return;
            case "avatar": _ = AvatarAsync(de, msg); return;
            // a v1 de transmitir não manda miniatura (o cartão do live fica sem imagem): o PC que pede não recebe resposta. O avatar é respondido acima (spec 005)
            case "avatar_pedir": AoPedirAvatar(de); return;
            case "miniatura_pedir": return;
            // Cinema: o anúncio das sessões (a lista mostra as do grupo aberto) (filme_aberto/filme_fechado). O resto do filme_* vai pelo túnel; filme_aceito/recusado seguem para a FilmeActivity
            case "filme_aberto": Filme.CinemaSala.Receber(de, apelido, msg); return;
            case "filme_fechado": Filme.CinemaSala.Receber(de, apelido, msg); break;   // a FilmeActivity também precisa saber (o anfitrião fechou)
            // Enviar arquivo (spec 030): os pedidos vão ao fluxo; com a seção escondida o app ignora, como uma versão sem o recurso
            case { } tipo when tipo.StartsWith("arquivo_", StringComparison.Ordinal): EnvioArquivos.EnvioDeArquivos.AoReceber(de, apelido, msg); return;
            // o lado de quem transmite (Anfitriao): quem quer assistir a esta live
            case "quero_assistir":
                if (Anfitriao.Ativo is { } ao) ao.AoReceber(de, apelido, msg);
                else RecusarSemLive(de, msg);
                return;
            // quem usa o navegador (spec 045): o pedido para assistir à live do celular
            case "web_oferta":
                if (Anfitriao.Ativo is { } anfitriao) anfitriao.ReceberDoNavegador(de, apelido, msg);
                else RecusarWebSemLive(de, msg);
                return;
            // o resto da negociação serve aos dois lados (quem assiste à minha live e a live de navegador que eu assisto): cada um só atende a própria sessão.
            // O anfitrião lê agora, nesta thread, antes de o player receber
            case { } tipo when tipo.StartsWith("web_", StringComparison.Ordinal):
                Anfitriao.Ativo?.ReceberDoNavegador(de, apelido, msg);
                break;
            // "parar" e "reabrir_player" servem aos dois lados. Se a sessão é de um espectador da minha live, é do Anfitriao; senão segue para o player
            // (que também confere a sessão: um "parar" de um espectador meu nunca fecha o meu próprio player por engano)
            case "parar" or "reabrir_player" when Anfitriao.Ativo is { } host && host.TemSessao(Streemu.Util.JsonSeguro.Texto(msg["sessao"]) ?? ""):
                host.AoReceber(de, apelido, msg);
                return;
        }
        Mensagem?.Invoke(de, apelido, msg);
    }

    /// <summary>Pediram para assistir uma live minha que já acabou (a lista do amigo estava velha): responde "recusado", como o app Windows. Da minha própria conta, ignora (a sala entrega por conta).</summary>
    static void RecusarSemLive(string de, JsonObject msg)
    {
        var sid = Streemu.Util.JsonSeguro.Texto(msg["sessao"]);
        if (string.IsNullOrEmpty(sid) || de == Conta.ContaId) return;
        _ = Enviar(de, new JsonObject { ["tipo"] = "recusado", ["sessao"] = sid, ["motivo"] = "O celular já parou de transmitir." });
    }

    /// <summary>Um navegador pediu a live que este celular já encerrou: responde à conexão que pediu, pela mesma sala. Live que não foi daqui: silêncio.</summary>
    static void RecusarWebSemLive(string de, JsonObject msg)
    {
        var sid = Streemu.Util.JsonSeguro.Texto(msg["sessao"]);
        var cx = Streemu.Util.JsonSeguro.Texto(msg[GroupRoom.ChaveDoCx]);
        if (string.IsNullOrEmpty(sid) || sid.Length > 64 || cx == null || !LivesDoCelular.DoProcesso.EhDaqui(msg)) return;
        if (SalaDoGrupo(Streemu.Util.JsonSeguro.Texto(msg[SalaUnida.ChaveDoGrupo])) is { } sala)
            _ = sala.SendToConexao(de, cx, new JsonObject { ["tipo"] = "web_recusado", ["sessao"] = sid, ["motivo"] = $"{Apelido} já parou de transmitir." });
    }

    /// <summary>Tudo que vem de um amigo é tratado como não confiável: tamanho e dimensões conferidos antes de decodificar (limites do app no PC, spec 006).</summary>
    static void Miniatura(JsonObject msg)
    {
        try
        {
            if (msg["sala"]?.GetValue<string>() is not { Length: > 0 and <= 40 } sala || msg["dados"]?.GetValue<string>() is not { Length: > 0 and < 20_000 } b64) return;
            var jpeg = Convert.FromBase64String(b64);
            if (jpeg.Length > 12 * 1024) return;
            var bmp = Decodificar(jpeg, 192, 108);
            if (bmp == null) return;
            lock (_gate) _miniaturas[sala] = bmp;
            Avisar();
        }
        catch (FormatException) { }
    }

    static async Task AvatarAsync(string conta, JsonObject msg)
    {
        try
        {
            Bitmap? bmp = null;
            switch (msg["fonte"]?.GetValue<string>())
            {
                case "imagem" when msg["dados"]?.GetValue<string>() is { Length: > 0 and < 400_000 } b64:
                    bmp = ImagemDeAmigo(conta, Convert.FromBase64String(b64), msg["formato"]?.GetValue<string>());
                    break;
                case "discord" when UrlDoDiscord(msg["id"]?.GetValue<string>(), msg["codigo"]?.GetValue<string>()) is { } url:
                    var bytes = await _http.GetByteArrayAsync(url);
                    if (bytes.Length < 2_000_000) bmp = Decodificar(bytes, 1024, 1024);
                    if (bmp != null) lock (_gate) _animacoes.Remove(conta);
                    break;
                case "nenhum":
                    lock (_gate) { _avatares.Remove(conta); _animacoes.Remove(conta); }
                    Avisar();
                    return;
            }
            if (bmp == null) return;
            lock (_gate) _avatares[conta] = bmp;
            Avisar();
        }
        catch (Exception e) when (e is FormatException or HttpRequestException or TaskCanceledException) { }
    }

    /// <summary>Só o endereço que o app escolhe: id numérico e código hex (a mesma regra do DiscordAvatarUrl do app Windows).</summary>
    static string? UrlDoDiscord(string? id, string? codigo)
    {
        if (id is not { Length: >= 15 and <= 22 } || !id.All(char.IsAsciiDigit)) return null;
        if (codigo == null) return null;
        var hex = codigo.StartsWith("a_", StringComparison.Ordinal) ? codigo[2..] : codigo;
        if (hex.Length != 32 || !hex.All(char.IsAsciiHexDigitLower)) return null;
        return $"https://cdn.discordapp.com/avatars/{id}/{codigo}.png?size=128";   // PNG mesmo para os animados: o primeiro quadro
    }

    static Bitmap? Decodificar(byte[] dados, int maxW, int maxH)
    {
        var o = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeByteArray(dados, 0, dados.Length, o);
        if (o.OutWidth <= 0 || o.OutHeight <= 0 || o.OutWidth > maxW || o.OutHeight > maxH) return null;
        return BitmapFactory.DecodeByteArray(dados, 0, dados.Length);
    }
}
