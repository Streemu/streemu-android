using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.OS;
using Streemu.Ui.ReacoesNaTela;
using Streemu.Util;

namespace Streemu.Proto.Transmissao;

/// <summary>
/// As mensagens da live para quem transmite e está em outro app (spec 041): uma notificação silenciosa, com as últimas mensagens e o "Responder" ali mesmo. Silenciosa de propósito: uma
/// notificação que salta cobriria o jogo e entraria na imagem da live. Uma só, atualizada no máximo a cada segundo (o Android descarta o excesso). Some com a live.
/// Tudo na thread da tela, pelo <see cref="_tela"/>.
/// </summary>
sealed class AvisoDeReacoes : IDisposable
{
    public const string AcaoResponder = "br.com.streemu.proto.RESPONDER_REACAO";
    const string Canal = "reacoes", CampoDaResposta = "texto";
    const int Id = 4203, UltimasNaNotificacao = 6;
    const long IntervaloMs = 1000;

    readonly Service _servico;
    readonly Anfitriao _anfitriao;
    readonly Handler _tela = new(Looper.MainLooper!);
    readonly Java.Lang.Runnable _mostrar;
    long _ultima = -IntervaloMs;
    bool _fechado;

    /// <summary>A folha da conversa está aberta no app. Só na thread da tela.</summary>
    public static bool ConversaAberta { get; set; }
    /// <summary>A pessoa está vendo a conversa: a notificação repetiria a tela. Com a folha aberta e o jogo na frente, a notificação é o único jeito de ler sem voltar ao app (no Android 15+ o sistema pode esconder o texto dela).</summary>
    static bool ConversaAVista => ConversaAberta && Sessao.TelaVisivel;

    public AvisoDeReacoes(Service servico, Anfitriao anfitriao)
    {
        (_servico, _anfitriao) = (servico, anfitriao);
        _mostrar = new Java.Lang.Runnable(Mostrar);
        var canal = new NotificationChannel(Canal, "Mensagens da live", NotificationImportance.Low) { Description = "O que quem assiste escreve enquanto você transmite." };
        canal.SetShowBadge(false);
        Gerente.CreateNotificationChannel(canal);
        anfitriao.ReacaoRecebida += Marcar;
    }

    NotificationManager Gerente => (NotificationManager)_servico.GetSystemService(Context.NotificationService)!;

    void Marcar() => _tela.Post(() =>
    {
        if (_fechado || ConversaAVista) return;
        _tela.RemoveCallbacks(_mostrar);
        _tela.PostDelayed(_mostrar, Math.Max(0, IntervaloMs - (SystemClock.ElapsedRealtime() - _ultima)));
    });

    /// <summary>A resposta escrita na notificação. Mostrar de novo é o que tira o giro de "enviando" do Android.</summary>
    public void Responder(Intent intent)
    {
        string texto = RemoteInput.GetResultsFromIntent(intent)?.GetCharSequence(CampoDaResposta)?.ToString() ?? "";
        if (_anfitriao.Responder(texto) is { } recusa) Android.Widget.Toast.MakeText(_servico, recusa, Android.Widget.ToastLength.Short)?.Show();
        Mostrar();
    }

    void Mostrar()
    {
        if (_fechado) return;
        _ultima = SystemClock.ElapsedRealtime();
        var linhas = _anfitriao.Conversa.TakeLast(UltimasNaNotificacao).ToList();
        if (linhas.Count == 0 || ConversaAVista) { Gerente.Cancel(Id); return; }
        try { Gerente.Notify(Id, Montar(linhas)); }
        catch (Exception e) { Log.Info("Reações: notificação: " + e.Message); }
    }

    Notification Montar(List<ConversaDeReacoes.Linha> linhas)
    {
        var abrir = PendingIntent.GetActivity(_servico, 2, new Intent(_servico, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        // o Android escreve a resposta dentro deste intent, então no 12+ ele tem de ser mutável; é explícito para o nosso serviço
        var tipo = PendingIntentFlags.UpdateCurrent | (OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0);
        var responder = PendingIntent.GetService(_servico, 3, new Intent(_servico, typeof(ServicoTransmissao)).SetAction(AcaoResponder), tipo);
        var icone = Icon.CreateWithResource(_servico, Resource.Drawable.ic_mensagem)!;
        var acao = new Notification.Action.Builder(icone, "Responder", responder)
            .AddRemoteInput(new RemoteInput.Builder(CampoDaResposta).SetLabel("Mensagem para a live")!.Build())!
            .SetAllowGeneratedReplies(false)!   // sem sugestões: o texto não vai para outro serviço do sistema
            .Build()!;
        return new Notification.Builder(_servico, Canal)
            .SetSmallIcon(icone)!
            .SetStyle(Estilo(linhas))!
            .SetOnlyAlertOnce(true)!
            .SetVisibility(NotificationVisibility.Private)!
            .SetContentIntent(abrir)!
            .AddAction(acao)!
            .Build()!;
    }

    static Notification.MessagingStyle Estilo(List<ConversaDeReacoes.Linha> linhas)
    {
        static string Texto(ConversaDeReacoes.Linha l) => l.Vezes > 1 ? $"{l.Mensagem.Texto} ×{l.Vezes}" : l.Mensagem.Texto;
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
        {
            var eu = new Person.Builder().SetName("Você")!.Build();
            var estilo = new Notification.MessagingStyle(eu);
            foreach (var l in linhas) estilo.AddMessage(Texto(l), l.QuandoUnixMs, l.Mensagem.Eu ? null : new Person.Builder().SetName(l.Mensagem.Nome)!.SetKey(l.Mensagem.De)!.Build());
            return estilo;
        }
#pragma warning disable CA1422
        var antigo = new Notification.MessagingStyle("Você");
        foreach (var l in linhas) antigo.AddMessage(Texto(l), l.QuandoUnixMs, l.Mensagem.Eu ? null : l.Mensagem.Nome);
        return antigo;
#pragma warning restore CA1422
    }

    /// <summary>A conversa abriu no app: a notificação sai.</summary>
    public static void Esconder(Context c) => ((NotificationManager)c.GetSystemService(Context.NotificationService)!).Cancel(Id);

    public void Dispose()
    {
        _anfitriao.ReacaoRecebida -= Marcar;
        _tela.Post(() => { _fechado = true; _tela.RemoveCallbacks(_mostrar); Gerente.Cancel(Id); });
    }
}
