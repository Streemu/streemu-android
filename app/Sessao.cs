using System.Text.Json.Nodes;
using Android.Content;
using Android.Graphics;
using Android.Net;
using Streemu.Net;
using Streemu.Proto.Avatares;
using Streemu.Proto.Transmissao;

namespace Streemu.Proto;

/// <summary>
/// O que vive enquanto o app está aberto, de uma tela para outra: a conta, a sala do grupo escolhido, as miniaturas das lives e os avatares.
/// As telas assinam <see cref="Mudou"/> e redesenham (o evento vem de qualquer thread). Mensagens da sala que não são de imagem vão para
/// <see cref="Mensagem"/> (o player escuta o "aceito").
/// </summary>
static partial class Sessao
{
    public static ContaLeve Conta { get; private set; } = null!;
    public static GroupRoom? Sala { get; private set; }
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
        MeuAvatar.Iniciar(c);
        MeuAvatar.Mudou += () => { if (Conta.ContaId is { } eu) RelogioDeAvatar.Parar(eu); AnunciarAvatar(); Avisar(); };
        IniciarFoto(c);   // spec 058: a foto é da conta
        RelayConfig.Token = () => Conta.AcessoAsync();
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
        Sala?.SetNick(Apelido);
        Avisar();
    }

    public static string NomeDoGrupo => Sala?.GrupoNome is { Length: > 0 } n ? n : Conta.Grupos.FirstOrDefault(g => g.Id == GrupoId)?.Nome ?? "";

    /// <summary>Abre a sala do grupo (o último usado, se ainda for da conta; senão o primeiro).</summary>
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
        if (grupoId == GrupoId && Sala != null) return;
        FecharSala();
        GrupoId = grupoId;
        SincronizarFoto();   // depois do login e ao trocar de grupo; a de outra conta sai daqui na hora
        if (grupoId == null || Conta.ContaId == null || Conta.Servidor == null) { Avisar(); return; }
        _prefs.Edit()!.PutString("grupo", grupoId)!.Apply();
        var sala = new GroupRoom(GroupRoom.RoomUrl(Conta.Servidor, grupoId), Conta.ContaId, Apelido, forcar => Conta.AcessoAsync(forcar));
        sala.Changed += AoMudarSala;
        sala.AtividadesMudaram += Avisar;
        sala.Message += AoReceber;
        sala.EmotesMudaram += (g, _) => RelerEmotesDoGrupo(g);
        sala.Undeliverable += (para, msg) => NaoEntregue?.Invoke(para, msg);
        sala.Encerrada += _ => Avisar();
        Sala = sala;
        Avisar();
    }

    /// <summary>O app voltou para a tela (ou a rede mudou): a sala confere a conexão e, se morreu, reconecta na hora em vez de esperar o recuo.</summary>
    public static void ReconectarSala() { Sala?.ReconectarAgora(); SincronizarFoto(); }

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
        if (Atualizacao.BloqueiaSala) FecharSala();
        else if (Sala == null && Conta.TemConta) AbrirSala(_prefs.GetString("grupo", null));
        Avisar();
    }

    static void FecharSala()
    {
        // a live na minitela é deste grupo e desta conta: sai antes, enquanto ainda há sala para avisar quem transmite
        // (sem sala não há o que deixar: na abertura do app isto roda de dentro do OnCreate do próprio player)
        var s = Sala;
        bool assistia = s != null && PlayerActivity.Aberto;
        if (assistia) PlayerActivity.FecharAberto();
        Sala = null;
        // o Dispose da sala espera o WebSocket fechar (até ~0,8 s): fora da thread da tela, que chama isto ao trocar de grupo e ao sair da conta.
        // Antes de fechar, o pulso de uso manda o que acumulou (como o Windows em EnviarUsoAoSair); o mesmo vale para a conta que sai.
        if (s != null)
        {
            var envio = UsoDoApp.EncerrarEEnviar(s);   // monta a mensagem já, com a conta ainda logada
            _ = Task.Run(async () =>
            {
                try { await Task.WhenAny(envio, Task.Delay(500)); if (assistia) await Task.Delay(300); } catch { }   // o "parar" do player sai por esta sala
                try { s.Dispose(); } catch (Exception e) { Streemu.Util.Log.Info("[sala] fechar: " + e.Message); }
            });
        }
        lock (_gate) { _miniaturas.Clear(); _avataresPedidos.Clear(); }
        EsquecerEnviosDeAvatar();
        EsquecerFotos();
        Filme.CinemaSala.Zerar();
    }

    public static async Task SairDaContaAsync()
    {
        FecharSala();
        GrupoId = null;
        if (_app != null) Avisos.ServicoDeAvisos.Parar(_app);
        await Conta.SairAsync();
        ConferirEmotes();   // sem conta valem só os embutidos
        Insignias.FicharioDoApp.Limpar();   // o nível e o fichário são da conta que saiu
        Avisar();
    }

    /// <summary>Quem mudou algo que a tela mostra fora da sala (a lista de grupos da conta, depois de criar, entrar ou sair) avisa por aqui.</summary>
    public static void Avisar() { SincronizarEmotesDosGrupos(); Mudou?.Invoke(); }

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

    static void AoMudarSala()
    {
        var sala = Sala;
        AoLigarASala(sala);
        // a sala difunde o nome da minha conta: se a troca foi feita em outro aparelho (o PC, por exemplo), mostro esse
        if (sala?.Find(sala.MyId) is { } eu && eu.Nick.Trim() is { Length: > 0 } nick && !nick.Equals("amigo", StringComparison.OrdinalIgnoreCase)) Conta.AdotarNomeDaSala(nick);
        if (sala is { Connected: true } && !ReferenceEquals(sala, _salaContada)) { _salaContada = sala; TelemetriaEssencial.Anotar("feature_sala"); }   // uso da sala, uma vez por sala aberta
        if (sala is { Connected: true })
        {
            AcompanharFotos(sala);
            // o avatar de cada amigo, uma vez por sala (o PC manda o dele sozinho também; pedir cobre quem já estava lá)
            foreach (var m in sala.Friends)
            {
                bool pedir;
                lock (_gate) pedir = _avataresPedidos.Add(m.Id);
                Streemu.Util.Pseudonimos.Registrar(m.Id, m.Nick);   // o amigo sobe como amigo-N na telemetria (igual ao Windows)
                if (pedir) _ = sala.SendTo(m.Id, new JsonObject { ["tipo"] = "avatar_pedir" });
            }
            foreach (var a in sala.Ausentes) Streemu.Util.Pseudonimos.Registrar(a.Id, a.Nick);   // quem está offline também pode aparecer num texto do log
            AnunciarAvatar();   // e o meu para quem ainda não o tem (a mudança de sala e a chegada de amigos passam por aqui)
            var aoVivo = sala.Friends.Where(m => m.Live != null).Select(m => m.Live!.StreamId).ToHashSet();
            lock (_gate) foreach (var k in _miniaturas.Keys.Where(k => !aoVivo.Contains(k)).ToList()) _miniaturas.Remove(k);
            if (_app != null) Avisos.AvisoDeLive.Conferir(_app, sala.Friends);
            Acompanhar.ServicoDeAcompanhar.Olhar(sala, TelaVisivel);   // spec 038: espera e entrada sozinha (só age com a tela na frente)
        }
        Avisar();
    }

    /// <summary>Pede (ou deixa de pedir) as miniaturas de quem está ao vivo. O PC manda uma a cada ~8 s por um tempo; a aba Ao vivo pede de novo a cada 20 s.</summary>
    public static void PedirMiniaturas(bool ligar)
    {
        var sala = Sala;
        if (sala is not { Connected: true }) return;
        foreach (var m in sala.Friends.Where(m => m.Live != null))
            _ = sala.SendTo(m.Id, new JsonObject { ["tipo"] = "miniatura_pedir", ["ligar"] = ligar });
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
            // Cinema: o anúncio das sessões do grupo (filme_aberto/filme_fechado). O resto do filme_* vai pelo túnel; filme_aceito/recusado seguem para a FilmeActivity
            case "filme_aberto": Filme.CinemaSala.Receber(de, apelido, msg); return;
            case "filme_fechado": Filme.CinemaSala.Receber(de, apelido, msg); break;   // a FilmeActivity também precisa saber (o anfitrião fechou)
            // Enviar arquivo (spec 030): os pedidos vão ao fluxo; com a seção escondida o app ignora, como uma versão sem o recurso
            case { } tipo when tipo.StartsWith("arquivo_", StringComparison.Ordinal): EnvioArquivos.EnvioDeArquivos.AoReceber(de, apelido, msg); return;
            // o lado de quem transmite (Anfitriao): quem quer assistir a esta live
            case "quero_assistir":
                if (Anfitriao.Ativo is { } ao) ao.AoReceber(de, apelido, msg);
                else RecusarSemLive(de, msg);
                return;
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
        if (string.IsNullOrEmpty(sid) || de == Conta.ContaId || Sala is not { } sala) return;
        _ = sala.SendTo(de, new JsonObject { ["tipo"] = "recusado", ["sessao"] = sid, ["motivo"] = "O celular já parou de transmitir." });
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
