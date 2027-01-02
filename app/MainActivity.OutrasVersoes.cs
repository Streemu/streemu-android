using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

/// <summary>
/// O cartão "outras versões" na tela (spec 063, 4; a regra é <see cref="OutrasVersoes"/>): monta o cartão do Início, só conta o "mostrou" com ele de fato
/// visível e leva o "Ver como" até "Em outros aparelhos", na aba Mais.
/// </summary>
public partial class MainActivity
{
    View? _cartaoDasOutrasVersoes;
    string? _contaDoCartao;
    bool _vigiandoOutrasVersoes, _irParaOutrosAparelhos;
    long _outrasVersoesVisivelDesde;   // 0 = não está na tela
    View? _botaoFixo;                  // o "Transmitir" por cima do Início (nulo = não há)

    /// <summary>O cartão para o Início; nulo quando não há o que mostrar.</summary>
    View? CartaoDasOutrasVersoes()
    {
        if (OutrasVersoesDoApp.Disponivel is not { } faltam || OutrasVersoesDoApp.Conta is not { } conta) return null;
        View cartao = null!;
        void Responder(string acao)
        {
            cartao.Visibility = ViewStates.Gone;   // some na hora, com ou sem rede
            OutrasVersoesDoApp.Responder(conta, acao);
        }
        cartao = Telas.CartaoDasOutrasVersoes(this, faltam,
            ver: () => { Responder(OutrasVersoes.AcaoVer); IrParaOutrosAparelhos(); },
            fechar: () => Responder(OutrasVersoes.AcaoFechou));
        cartao.Visibility = OutrasVersoesPodeAparecer ? ViewStates.Visible : ViewStates.Gone;
        (_cartaoDasOutrasVersoes, _contaDoCartao) = (cartao, conta);
        if (!_vigiandoOutrasVersoes)
        {
            _vigiandoOutrasVersoes = true;
            _raiz.PostDelayed(VigiarOutrasVersoes, 500);
        }
        return cartao;
    }

    /// <summary>Espera a pessoa desocupar e o convite de apoio sair: dois cartões juntos, não.</summary>
    bool OutrasVersoesPodeAparecer => !_conviteArmado && OutrasVersoesDoApp.VisivelAgora;

    /// <summary>
    /// A cada meio segundo, enquanto o cartão está no Início: esconde se a pessoa ficou ocupada e, depois de 1 s inteiro na tela, conta o "mostrou". Uma vigia só,
    /// fora do cartão: o Início é refeito a cada mudança da sala.
    /// </summary>
    void VigiarOutrasVersoes()
    {
        if (_cartaoDasOutrasVersoes is not { IsAttachedToWindow: true } cartao || !_visivel || !EmInicioSemSubtela)
        {
            _vigiandoOutrasVersoes = false;
            _outrasVersoesVisivelDesde = 0;
            return;
        }
        bool mostrar = OutrasVersoesPodeAparecer;
        cartao.Visibility = mostrar ? ViewStates.Visible : ViewStates.Gone;
        long agora = Android.OS.SystemClock.ElapsedRealtime();
        // com a faixa dos emotes novos por cima, ou o "Transmitir" tapando o "Ver como", a pessoa não viu o cartão
        if (!mostrar || _avisoDeEmotes != null || !InteiroNaTela(cartao) || !VerComoLivre(cartao)) _outrasVersoesVisivelDesde = 0;
        else if (_outrasVersoesVisivelDesde == 0) _outrasVersoesVisivelDesde = agora;
        else if (agora - _outrasVersoesVisivelDesde >= 1000 && _contaDoCartao is { } conta) OutrasVersoesDoApp.Mostrou(conta);
        _raiz.PostDelayed(VigiarOutrasVersoes, 500);
    }

    /// <summary>Com a janela em foco (sem folha ou caixa por cima) e o cartão inteiro na área visível (ou, se for mais alto que ela, ocupando-a).</summary>
    bool InteiroNaTela(View cartao)
    {
        if (!HasWindowFocus || cartao.Height == 0 || _telaAtual == null) return false;
        var r = new Rect();
        return cartao.GetGlobalVisibleRect(r) && r.Height() >= Math.Min(cartao.Height, _telaAtual.Height) - 2;
    }

    /// <summary>O "Ver como" inteiro na tela e sem o botão fixo por cima.</summary>
    bool VerComoLivre(View cartao)
    {
        if (cartao.FindViewWithTag(Telas.MarcaDoVerComo) is not { } botao) return false;
        var ver = new Rect();
        if (!botao.GetGlobalVisibleRect(ver) || ver.Height() < botao.Height - 2) return false;
        var fixo = new Rect();
        return _botaoFixo is not { IsAttachedToWindow: true } b || !b.GetGlobalVisibleRect(fixo) || !Rect.Intersects(ver, fixo);
    }

    void IrParaOutrosAparelhos()
    {
        EsquecerSubtela();
        _irParaOutrosAparelhos = true;
        _aba = Aba.Mais;
        MostrarAba();
        AoEntrarNaAba(Aba.Mais);
    }

    /// <summary>
    /// Depois de a aba Mais ser medida, rola até a seção e leva o foco do leitor de tela. Com um redesenho marcado (o próprio toque no "Ver como" marca um) espera
    /// por ele: refazer a tela derrubaria o foco; a tela nova pede de novo.
    /// </summary>
    void RolarAteOutrosAparelhos(ScrollView tela) => tela.Post(() =>
    {
        if (!_irParaOutrosAparelhos || _redesenhoMarcado || !ReferenceEquals(tela, _telaAtual)) return;
        _irParaOutrosAparelhos = false;
        if (_aba != Aba.Mais || _subtela != Subtela.Nenhuma || tela.FindViewWithTag(Telas.MarcaDosOutrosAparelhos) is not { } secao) return;
        var r = new Rect();
        secao.GetDrawingRect(r);
        tela.OffsetDescendantRectToMyCoords(secao, r);
        tela.ScrollTo(0, r.Top);
        FocarNoLeitorDeTela(secao);
    });

    void FocarNoLeitorDeTela(View secao)
    {
#if DEBUG && STREEMU_DEV
        _secaoFocada = secao;
#endif
        secao.PerformAccessibilityAction(Android.Views.Accessibility.Action.AccessibilityFocus, null);
    }

    /// <summary>O leitor de tela está no título "Em outros aparelhos" desta tela: um redesenho precisa devolver o foco a ele.</summary>
    static bool FocoNosOutrosAparelhos(ScrollView? tela) => tela?.FindViewWithTag(Telas.MarcaDosOutrosAparelhos)?.IsAccessibilityFocused == true;

    void DevolverFocoAosOutrosAparelhos(ScrollView tela) => tela.Post(() =>
    {
        if (ReferenceEquals(tela, _telaAtual) && tela.FindViewWithTag(Telas.MarcaDosOutrosAparelhos) is { } secao) FocarNoLeitorDeTela(secao);
    });

#if DEBUG && STREEMU_DEV
    View? _secaoFocada;   // a última que recebeu o pedido de foco

    /// <summary>Sandbox: o toque no "Ver como" ou no ✕ do cartão que está no Início. Falso se não há cartão à mostra.</summary>
    internal bool SandboxTocarNasOutrasVersoes(bool ver) =>
        _cartaoDasOutrasVersoes is { IsShown: true } c && c.FindViewWithTag(ver ? Telas.MarcaDoVerComo : Telas.MarcaDoFecharOutras)?.PerformClick() == true;

    /// <summary>Sandbox: o pedido de foco foi para uma view que continua na tela (não caiu num redesenho), e se o leitor de tela ficou nela.</summary>
    internal (bool NaTela, bool ComFoco) SandboxFocoDosOutrosAparelhos => (_secaoFocada?.IsAttachedToWindow == true, _secaoFocada?.IsAccessibilityFocused == true);
#endif
}
