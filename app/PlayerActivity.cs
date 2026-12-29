using Android.Content;
using System.Text.Json.Nodes;
using Android.Content.PM;
using Android.Graphics;
using Android.Net;
using Android.Views;
using Android.Widget;
using Streemu.Proto.Player;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

/// <summary>
/// O player: toca de uma a quatro lives do grupo ao mesmo tempo (spec 003), sempre com o vídeo na tela toda e o resto por cima. Cada live é uma <see cref="PecaDoPlayer"/> (pede para assistir
/// pela sala, como o app Windows, MainForm.Grupo.cs) com a sua <see cref="MolduraDaPeca"/>; aqui ficam só o ciclo de vida, a rede do celular e a tela.
/// Os controles aparecem com um toque e somem sozinhos em 3 s. Se a rede do celular muda (Wi-Fi para 4G), cada peça pede de novo com uma ligação nova.
/// A afinidade própria é para a minitela: com a do app, tocar no ícone depois de sair pelo voltar abria a tela principal DENTRO da janelinha (visto no Android 9, 2026-12-19).
/// No build Debug, a tela principal abre este player com o código do proto-envio, sem sala (o código do celular vai para o logcat como "MEU CÓDIGO").
/// </summary>
[Activity(Label = NomeApp.Nome, Exported = false, Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen", ScreenOrientation = ScreenOrientation.User,
          SupportsPictureInPicture = true, ResizeableActivity = true, TaskAffinity = ":player",
          ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public partial class PlayerActivity : Android.App.Activity, Ui.IFixoEscuro
{
    const int MaximoDePecas = 4;

    string? _codigoTeste;
    FrameLayout _raiz = null!, _area = null!;
    readonly Android.OS.Handler _ui = new(Android.OS.Looper.MainLooper!);
    readonly Java.Lang.Runnable _esconder;
    ConnectivityManager? _rede;
    Rede? _redeCallback;
    volatile bool _fechando;
    bool _playerIniciado;

    public PlayerActivity() { _esconder = new Java.Lang.Runnable(() => Controles(false)); }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Atualizacao.Iniciar(this);
        if (Atualizacao.BloqueiaSala) { Finish(); return; }
        _playerIniciado = true;
        Atualizacao.PlayerAbriu();
        FecharAberto();   // uma live na minitela: a nova toma o lugar dela (dois players seriam dois decodificadores e som dobrado)
        _aberto = this;
        Window!.AddFlags(WindowManagerFlags.KeepScreenOn);
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) Window.Attributes!.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
        Telemetria.Ativo = true;
        var i = Intent!;
#if DEBUG
        // só no Debug: força a latência do SRT desta live, sem cálculo nem escalada (adb ... --ei latencia_srt 400)
        if (i.GetIntExtra("latencia_srt", 0) is > 0 and var forcada) PecaDoPlayer.LatenciaForcadaMs = forcada;
#endif
        // modo de teste sem sala: "codigo" (um proto-envio) ou "codigos" (vários, separados por vírgula: uma peça para cada, para testar a grade e o destaque)
        var codigos = (i.GetStringExtra("codigos") ?? i.GetStringExtra("codigo") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _codigoTeste = codigos.Length > 0 ? codigos[0] : null;
        Sessao.Iniciar(this);
        Sessao.EntrarEmLive();
        Sessao.AssistindoNoGrupo(true, i.GetStringExtra("grupo") ?? Sessao.GrupoId);   // nas mensagens e no menu desta live, só os emotes em comum (spec 061, 4.1)
        MontarTela();
        Sessao.Mensagem += AoReceber;
        Sessao.NaoEntregue += AoNaoEntregar;
        Sessao.Mudou += AoMudarSala;
        OuvirRede();
        Srt.srt_startup();
        if (codigos.Length == 0) { AbrirPeca(PecaDaSala(i)); return; }
        for (int k = 0; k < Math.Min(codigos.Length, MaximoDePecas); k++)
            AbrirPeca(new PecaDoPlayer(this, RunOnUiThread, $"teste{k + 1}", $"Teste {k + 1}", "", "1080p 60 FPS", 0, codigos[k]));
    }

    PecaDoPlayer PecaDaSala(Intent i) => new(this, RunOnUiThread, i.GetStringExtra("conta") ?? "", i.GetStringExtra("apelido") ?? "", i.GetStringExtra("jogo") ?? "",
                                             i.GetStringExtra("qualidade") ?? "", i.GetLongExtra("desde", 0), null,
                                             i.GetStringExtra("grupo"));   // extra opcional: o grupo da live (sem ele, o aberto tem preferência)

    // ================================================================================================ tela

    void MontarTela()
    {
        _raiz = new FrameLayout(this);
        _raiz.SetBackgroundColor(Color.Black);
        _area = new FrameLayout(this);
        _area.LayoutChange += (_, e) =>
        {
            if (e.Right - e.Left != e.OldRight - e.OldLeft || e.Bottom - e.Top != e.OldBottom - e.OldTop) Organizar();
        };
        _raiz.AddView(_area, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        MontarControles();
        _raiz.LayoutChange += (_, e) =>
        {
            if (e.Right - e.Left != e.OldRight - e.OldLeft || e.Bottom - e.Top != e.OldBottom - e.OldTop) MarcarArrumar();
        };
        // o recorte da câmera e o teclado: os controles, as mensagens e o campo se afastam deles
        _raiz.SetOnApplyWindowInsetsListener(new Recorte(this));
        SetContentView(_raiz);
        TelaCheia();
    }

    void TelaCheia()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(35)) Window!.SetDecorFitsSystemWindows(false);   // no 15+ já é assim
            Window!.InsetsController?.Hide(WindowInsets.Type.SystemBars());
            Window.InsetsController!.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        }
        else
#pragma warning disable CA1422
            Window!.DecorView.SystemUiFlags = SystemUiFlags.ImmersiveSticky | SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation | SystemUiFlags.LayoutStable | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation;
#pragma warning restore CA1422
    }

    // ================================================================================================ a sala e a rede do celular

    // a mensagem vem do PC de outra pessoa; cada peça confere a conta e a sessão dela, então o "parar" de uma live não derruba as outras
    void AoReceber(string de, string apelido, JsonObject msg) => RunOnUiThread(() => { foreach (var m in _molduras.ToList()) m.Peca.AoReceber(de, apelido, msg); });

    void AoNaoEntregar(string para, JsonObject? msg) => RunOnUiThread(() => { foreach (var m in _molduras.ToList()) m.Peca.AoNaoEntregar(para, msg); });

    void AoMudarSala() => RunOnUiThread(() => { foreach (var m in _molduras.ToList()) m.Peca.AoMudarSala(); });

    void OuvirRede()
    {
        _rede = (ConnectivityManager?)GetSystemService(ConnectivityService);
        if (_rede == null) return;
        _redeCallback = new Rede(this);
        _rede.RegisterDefaultNetworkCallback(_redeCallback);
    }

    sealed class Rede(PlayerActivity a) : ConnectivityManager.NetworkCallback
    {
        Network? _atual;
        public override void OnAvailable(Network network)
        {
            var antes = _atual;
            _atual = network;
            if (antes == null || antes.Equals(network)) return;   // a primeira avisada é a rede de agora
            a.RunOnUiThread(() => { if (!a._fechando) foreach (var m in a._molduras.ToList()) m.Peca.AoMudarRede(); });
        }
    }

    // ================================================================================================ ciclo de vida

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) TelaCheia();
    }

    /// <summary>Saiu do app (tela inicial, outro app): para de assistir. Uma live tocando escondida gasta bateria e dados.</summary>
    protected override void OnStop()
    {
        base.OnStop();
        if (!IsChangingConfigurations) Finish();
    }

    protected override void OnDestroy()
    {
        Encerrar();
        base.OnDestroy();
    }

    // o player aberto agora (em tela cheia ou na minitela); só a thread da tela troca, outras só perguntam
    static volatile PlayerActivity? _aberto;

    /// <summary>Há live aberta para assistir, em tela cheia ou na minitela: trabalho pesado de outras telas espera.</summary>
    public static bool Aberto => _aberto != null;

    /// <summary>Fecha o player que estiver aberto, normalmente na minitela, antes de abrir outra live, um filme ou uma transmissão. Solta a mídia na hora:
    /// o <see cref="OnDestroy"/> do Android pode vir só depois de a tela nova já estar tocando.</summary>
    public static void FecharAberto()
    {
        if (_aberto is not { } p) return;
        p.Encerrar();
        p.Finish();
    }

    /// <summary>A tela principal foi fechada pelo voltar com a live ainda na minitela: a sessão da telemetria só fecha quando a live acabar.</summary>
    public static bool FecharSessaoNoFim;

    void Encerrar()
    {
        if (_aberto == this) { _aberto = null; Sessao.AssistindoNoGrupo(false, null); }
        if (!_playerIniciado || _fechando) return;
        _fechando = true;
        _editorProporcao?.Dismiss();
        _caixa?.Dismiss();
        _avisoControle?.Cancel();
        _ui.RemoveCallbacks(_esconder);
        Sessao.Mensagem -= AoReceber;
        Sessao.NaoEntregue -= AoNaoEntregar;
        Sessao.Mudou -= AoMudarSala;
        Telemetria.Ativo = false;
        try { if (_redeCallback != null) _rede?.UnregisterNetworkCallback(_redeCallback); } catch { }
        foreach (var m in _molduras) { Acompanhar.ServicoDeAcompanhar.AssistindoMudou(m.Peca.Conta, false); m.Peca.Fechar(); }
        Atualizacao.PlayerFechou();
        if (FecharSessaoNoFim) { FecharSessaoNoFim = false; Telemetria.Fechar(); }
    }
}
