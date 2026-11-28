using Android.App;
using Android.Content;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

/// <summary>
/// A tela "Apoiar" (plano 035 do app de PC): o app só leva ao site, sem valor, Pix nem cartão. É uma Activity à parte, como o player, e não uma quarta aba do Início:
/// o Voltar do sistema devolve à aba Mais sem código de navegação na MainActivity (que é SingleTask e refaz as abas a cada mudança da sessão), e a tela ganha o próprio
/// layout em pé e deitado e o próprio ciclo de vida, que as animações precisam (a Mumu só respira enquanto a tela está visível).
/// </summary>
[Activity(Label = "Apoiar", Exported = false, Theme = "@android:style/Theme.DeviceDefault.NoActionBar")]
public class ApoiarActivity : Android.App.Activity
{
    const string ChaveFalha = "falha";

    ApoiarTela _tela = null!;
    bool _animar, _semNavegador;
    int _geracao;   // cada ida e volta de tela cancela a respiração anterior

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Tema.Aplicar(this);               // o tema escolhido (claro/escuro) vale aqui também, mesmo se o processo abrir direto nesta tela
        SetTheme(Tema.EstiloDaTela);
        base.OnCreate(savedInstanceState);
        Janela.BordaABorda(this);
        _animar = Tema.AnimacoesLigadas(this);
        bool paisagem = Resources!.Configuration!.Orientation == Android.Content.Res.Orientation.Landscape;
        _tela = ApoiarTela.Montar(this, paisagem);
        SetContentView(_tela.Raiz);
        Janela.IconesDasBarras(this, Tema.Atual.Claro);   // só depois do SetContentView (antes dele a janela não tem InsetsController)

        _tela.Voltar.Click += (_, _) => Finish();
        _tela.Botao.Click += (_, _) => Apoiar();
        _tela.Copiar.Click += (_, _) => CopiarLink();

        // depois de girar a tela o aviso continua lá; a entrada suave só na primeira abertura (girar não pede de novo)
        if (savedInstanceState?.GetBoolean(ChaveFalha) == true) MostrarAviso();
        if (_animar && savedInstanceState == null) Entrar();
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutBoolean(ChaveFalha, _semNavegador);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (!_animar) return;
        int g = ++_geracao;
        // espera a entrada terminar para a respiração não brigar com ela
        _tela.Arte.PostDelayed(() => Respirar(true, g), 650);
    }

    protected override void OnPause()
    {
        // fora de vista (outro app, tela apagada): sem animação rodando à toa
        _geracao++;
        _tela.Arte.Animate()!.Cancel();
        _tela.Arte.ScaleX = _tela.Arte.ScaleY = 1f;
        base.OnPause();
    }

    /// <summary>Entrada: a arte e o balão aparecem subindo de leve, um depois do outro; o botão chega por último, só com o fade.</summary>
    void Entrar()
    {
        float sobe = Tema.Dp(this, 18);
        var saida = new DecelerateInterpolator(1.6f);
        void Preparar(View v, long atraso, float desloca)
        {
            v.Alpha = 0f;
            v.TranslationY = desloca;
            v.Animate()!.Alpha(1f)!.TranslationY(0f)!.SetStartDelay(atraso)!.SetDuration(420)!.SetInterpolator(saida)!.Start();
        }
        Preparar(_tela.ArteCaixa, 0, sobe);
        Preparar(_tela.Balao, 140, sobe);
        Preparar(_tela.Rodape, 280, sobe / 2);
    }

    /// <summary>A Mumu "respira": escala de 1,00 a 1,02 e volta, num ciclo de uns 3 s, a partir do chão (o pé da imagem fica parado).</summary>
    void Respirar(bool inspirar, int geracao)
    {
        if (geracao != _geracao) return;
        var arte = _tela.Arte;
        arte.PivotX = arte.Width / 2f;
        arte.PivotY = arte.Height;
        float alvo = inspirar ? 1.02f : 1f;
        arte.Animate()!.ScaleX(alvo)!.ScaleY(alvo)!.SetDuration(1500)!.SetStartDelay(0)!.SetInterpolator(new AccelerateDecelerateInterpolator())
            .WithEndAction(new Java.Lang.Runnable(() => Respirar(!inspirar, geracao)))!.Start();
    }

    void Apoiar()
    {
        // retorno tátil leve e um pulso no coração
        _tela.Botao.PerformHapticFeedback(FeedbackConstants.VirtualKey);
        if (_animar)
        {
            var c = _tela.Coracao;
            c.Animate()!.Cancel();
            c.Animate()!.ScaleX(1.35f)!.ScaleY(1.35f)!.SetDuration(120)!.SetInterpolator(new DecelerateInterpolator())
                .WithEndAction(new Java.Lang.Runnable(() =>
                    c.Animate()!.ScaleX(1f)!.ScaleY(1f)!.SetDuration(220)!.SetInterpolator(new OvershootInterpolator(2.5f))!.Start()))!.Start();
        }
        try
        {
            StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(ApoiarTela.UrlApoio)));
        }
        catch (ActivityNotFoundException)
        {
            MostrarAviso();
        }
    }

    void MostrarAviso()
    {
        _semNavegador = true;
        _tela.Aviso.Visibility = ViewStates.Visible;
    }

    void CopiarLink()
    {
        if (GetSystemService(ClipboardService) is ClipboardManager gerente)
        {
            gerente.PrimaryClip = ClipData.NewPlainText("Streemu", ApoiarTela.UrlApoio);
            // do Android 13 em diante o sistema já mostra o aviso de cópia
            if (!OperatingSystem.IsAndroidVersionAtLeast(33))
                Toast.MakeText(this, "Link copiado", ToastLength.Short)!.Show();
        }
    }
}
