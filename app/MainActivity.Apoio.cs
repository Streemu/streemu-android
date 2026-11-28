using Android.Content;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Transmissao;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

/// <summary>
/// O convite único para a tela Apoiar, em cartão no topo do Início (regras e decisões puras em <see cref="ConviteApoio"/>). Aparece na volta de uma live
/// longa, sem live acontecendo no grupo; se o app fechar antes de a pessoa ver, volta na próxima visita calma ao Início.
/// </summary>
public partial class MainActivity
{
    long _entrouNoPlayerEm;     // SystemClock.ElapsedRealtime de quando abriu o player; 0 = não está no player
    bool _conviteArmado;        // a ocasião calma já aconteceu: o cartão fica no topo do Início até a pessoa dispensar
    bool _conviteAnimado;       // a entrada animada só acontece na primeira vez que o cartão aparece
    bool _entrouNaContaAgora;   // a conta foi aberta nesta execução (a abertura logo após o login não recebe convite guardado)
    long _conviteVisivelDesde;  // quando o cartão passou a ficar inteiro na tela; 0 = não está

    bool HaLiveNoGrupo => Sessao.Sala?.Friends.Any(f => f.Live != null) == true;
    bool Transmitindo => ServicoTransmissao.AoVivo || ServicoTransmissao.Preparando;
    bool EmInicioSemSubtela => _aba == Aba.Inicio && _subtela == Subtela.Nenhuma;

    /// <summary>Abrindo o player por "Assistir": guarda a hora, para a volta saber quanto durou a live.</summary>
    void AnotarEntradaNoPlayer() => _entrouNoPlayerEm = Android.OS.SystemClock.ElapsedRealtime();

    /// <summary>Voltando do player: conta a live (≥ 60 s) e, se for a hora certa, arma o cartão do convite no Início.</summary>
    void ConferirConvite()
    {
        if (_entrouNoPlayerEm == 0) return;
        long ficou = Android.OS.SystemClock.ElapsedRealtime() - _entrouNoPlayerEm;
        _entrouNoPlayerEm = 0;
        if (ConviteApoio.ContaComoLive(ficou)) ConviteApoio.RegistrarLive(this);
        if (_mostrandoInicio && ConviteApoio.DeveArmar(ConviteApoio.LivesAssistidas(this), ConviteApoio.Visto(this), ficou, HaLiveNoGrupo, Transmitindo))
        {
            _conviteArmado = true;
            ConviteApoio.Armar(this);   // guardado: se o app fechar antes de ser visto, o convite volta na próxima visita calma
            if (EmInicioSemSubtela) MostrarAba();
        }
    }

    /// <summary>O convite guardado volta quando o Início está calmo: grupo conectado e com a lista já chegada, sem live, sem transmitir, fora da abertura após o login.</summary>
    void RearmarConviteGuardado()
    {
        if (_conviteArmado || !ConviteApoio.Armado(this)) return;
        bool carregado = Sessao.Sala is { Connected: true, Members.Count: > 0 };
        if (ConviteApoio.DeveRearmar(true, ConviteApoio.Visto(this), carregado, HaLiveNoGrupo, Transmitindo, _entrouNaContaAgora)) _conviteArmado = true;
    }

    /// <summary>
    /// Põe o cartão no topo do Início (rola junto com a lista). Chamado a cada desenho da aba: fora do Início sem subtela o cartão não aparece
    /// (e, se já foi visto, sai de vez).
    /// </summary>
    void InserirConvite(ScrollView tela)
    {
        if (!EmInicioSemSubtela) { EncerrarConviteSeVisto(); return; }
        RearmarConviteGuardado();
        if (!_conviteArmado || Atualizacao.BloqueiaSala || tela.GetChildAt(0) is not LinearLayout lista) return;

        FrameLayout? moldura = null;
        void Conhecer() { DispensarConvite(moldura!); StartActivity(new Intent(this, typeof(ApoiarActivity))); }
        var cartao = Telas.CartaoDoConvite(this, Conhecer, () => DispensarConvite(moldura!));

        // a moldura recorta o cartão enquanto a altura cresce na entrada
        moldura = new FrameLayout(this);
        moldura.AddView(cartao, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta));
        var lp = Tema.Lp(Tema.Cheio, Tema.Ajusta);
        lp.TopMargin = Tema.Dp(this, 12);
        lista.AddView(moldura, 0, lp);

        if (!_conviteAnimado && Tema.AnimacoesLigadas(this))
        {
            _conviteAnimado = true;
            var quadro = moldura;
            cartao.Measure(View.MeasureSpec.MakeMeasureSpec(Telas.LarguraDaListaDoInicio(this), MeasureSpecMode.Exactly), View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
            int alvo = cartao.MeasuredHeight;
            cartao.Alpha = 0f;
            lp.Height = 0;
            quadro.LayoutParameters = lp;
            cartao.Animate()!.Alpha(1f).SetDuration(350).Start();
            var anim = Android.Animation.ValueAnimator.OfInt(0, alvo)!;
            anim.SetDuration(350);
            anim.Update += (_, e) => { lp.Height = (int)e.Animation!.AnimatedValue!; quadro.LayoutParameters = lp; };
            anim.AnimationEnd += (_, _) => { lp.Height = Tema.Ajusta; quadro.LayoutParameters = lp; };
            anim.Start();
        }
        else _conviteAnimado = true;

        // "visto" só depois de ≥ 3 s inteiro na tela (parado, no Início, com o app à frente)
        _conviteVisivelDesde = 0;
        var vigiada = moldura;
        void Vigiar()
        {
            if (!vigiada.IsAttachedToWindow) return;
            _conviteVisivelDesde = ConviteApoio.Vigia(_conviteVisivelDesde, Android.OS.SystemClock.ElapsedRealtime(), CartaoInteiroNaTela(vigiada, cartao), out bool visto);
            if (visto) ConviteApoio.MarcarVisto(this);
            vigiada.PostDelayed(Vigiar, 500);
        }
        vigiada.PostDelayed(Vigiar, 500);
    }

    bool CartaoInteiroNaTela(View moldura, View cartao)
    {
        if (!_visivel || !EmInicioSemSubtela || !HasWindowFocus || cartao.Height == 0 || moldura.Height < cartao.Height) return false;
        var r = new Android.Graphics.Rect();
        return cartao.GetGlobalVisibleRect(r) && r.Height() >= cartao.Height - 2;
    }

    void DispensarConvite(View moldura)
    {
        ConviteApoio.MarcarVisto(this);
        _conviteArmado = false;
        _conviteVisivelDesde = 0;
        void Remover() => (moldura.Parent as ViewGroup)?.RemoveView(moldura);
        if (!Tema.AnimacoesLigadas(this)) { Remover(); return; }
        moldura.Enabled = false;
        var anim = Android.Animation.ValueAnimator.OfInt(moldura.Height, 0)!;
        anim.SetDuration(250);
        anim.Update += (_, e) => { if (moldura.LayoutParameters is { } p) { p.Height = (int)e.Animation!.AnimatedValue!; moldura.LayoutParameters = p; } };
        anim.AnimationEnd += (_, _) => Remover();
        moldura.Animate()!.Alpha(0f).SetDuration(200).Start();
        anim.Start();
    }

    /// <summary>Já visto e a pessoa saiu do Início (ou do app): o cartão não volta mais. Ainda não visto, continua armado.</summary>
    void EncerrarConviteSeVisto()
    {
        if (_conviteArmado && ConviteApoio.Visto(this)) _conviteArmado = false;
        _conviteVisivelDesde = 0;
    }

    /// <summary>"Apoiar o Streemu" da aba Mais: quem abre por conta própria nunca recebe o convite.</summary>
    void AbrirApoiar()
    {
        ConviteApoio.MarcarVisto(this);
        StartActivity(new Intent(this, typeof(ApoiarActivity)));
    }
}
