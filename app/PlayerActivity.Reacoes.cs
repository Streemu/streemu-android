using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Streemu.Proto.Player;
using Streemu.Proto.Ui;
using Streemu.Ui.ReacoesNaTela;

namespace Streemu.Proto;

// As reações no player (spec 041): o botão Reagir junto dos controles, o campo na borda de baixo e as mensagens sobre cada vídeo. O campo fala com a live que está tocando o som, a mesma da barra de cima.
// Com o teclado aberto o vídeo encolhe para o espaço que sobra em vez de ficar atrás dele. Nada aqui reconecta nem reabre vídeo.
public partial class PlayerActivity
{
    const int LarguraMaximaDoCampoDp = 680;

    CampoDeReagir _campo = null!;
    LinearLayout _faixaDoCampo = null!;
    ImageView _btReagir = null!;
    MolduraDaPeca? _reagindoEm;
    int _teclado, _barrasEmbaixo;   // px
    (int Esq, int Dir) _bordas;     // recorte da câmera e barras do sistema dos lados
    Java.Lang.Object? _voltarDoCampo;
    bool _arrumarMarcado;

    bool CampoAberto => _faixaDoCampo.Visibility == ViewStates.Visible;

    void MontarReacoes()
    {
        Window!.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateHidden);
        _btReagir = BotaoRedondo(Resource.Drawable.ic_mensagem, "Reagir", AbrirCampo);
        _btReagir.Background = new RippleDrawable(Android.Content.Res.ColorStateList.ValueOf(Color.Argb(80, 255, 255, 255)), Tema.Forma(this, Color.Argb(150, 0, 0, 0), 24), null);
        _btReagir.Visibility = ViewStates.Gone;
        // acima dos outros botões, do lado do polegar: na fileira deles não cabe mais um alvo de 48 dp num celular em pé
        var lpB = new FrameLayout.LayoutParams(Tema.Dp(this, 48), Tema.Dp(this, 48), GravityFlags.Bottom | GravityFlags.End);
        lpB.SetMargins(0, 0, Tema.Dp(this, 12), Tema.Dp(this, 68));
        _raiz.AddView(_btReagir, lpB);

        _campo = new CampoDeReagir(this, Reagir, MostrarMensagens);
        // a grade fecha o teclado, que deixaria as barras do sistema para trás
        _campo.GradeMudou += aberta => { if (aberta) TelaCheia(); MarcarArrumar(); };
        _faixaDoCampo = Tema.Linha(this, GravityFlags.Center);
        _faixaDoCampo.SetBackgroundColor(Color.Argb(225, 0x17, 0x15, 0x23));
        _faixaDoCampo.Clickable = true;   // tocar entre os botões não é tocar no vídeo
        _faixaDoCampo.Visibility = ViewStates.Gone;
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) _faixaDoCampo.AccessibilityPaneTitle = "Reagir";
        _faixaDoCampo.AddView(_campo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        _faixaDoCampo.LayoutChange += (_, e) => { if (e.Bottom - e.Top != e.OldBottom - e.OldTop) MarcarArrumar(); };
        _raiz.AddView(_faixaDoCampo, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, GravityFlags.Bottom));
        // antes do Android 11 não há medida do teclado: numa janela em tela cheia, só a área visível da janela conta que ele abriu
        if (!OperatingSystem.IsAndroidVersionAtLeast(30)) _raiz.ViewTreeObserver!.GlobalLayout += (_, _) => { if (CampoAberto) MedirTecladoAntigo(); };
    }

    void OuvirReacoes(MolduraDaPeca m)
    {
        m.Peca.ReacoesMudaram += AtualizarReacoes;
        m.Peca.ReacaoChegou += msg => m.Reacoes.Acrescentar(msg);
    }

    string? Reagir(string texto) => _reagindoEm is { } m && _molduras.Contains(m) ? m.Peca.Reagir(texto) : "Esta live acabou.";

    void MostrarMensagens(bool ligado)
    {
        PreferenciasDeReacoes.SobreOVideo = ligado;
        MostrarOuEsconderCamadas();
    }

    /// <summary>A miniatura não mostra mensagens, nem a minitela.</summary>
    void MostrarOuEsconderCamadas()
    {
        foreach (var m in _molduras) m.Reacoes.Ativa = !m.Sobreposta && !_emMinitela && PreferenciasDeReacoes.SobreOVideo;
    }

    /// <summary>O botão aparece com os controles, se a live do som aceita. Trocar de live com o campo aberto o fecha e apaga: o texto era para outra pessoa.</summary>
    void AtualizarReacoes()
    {
        if (_fechando) return;
        // a live só parar de aceitar (a ligação oscilou) não fecha o campo no meio da escrita: quem recusa, com o motivo, é o envio
        if (CampoAberto && (_reagindoEm != _doSom || _doSom?.Peca.Fase == FaseDaPeca.Erro)) FecharCampo(limpar: true);
        bool mostrar = _controlesVisiveis && !_emMinitela && !CampoAberto && _doSom?.Peca.PodeReagir == true;
        _btReagir.Visibility = mostrar ? ViewStates.Visible : ViewStates.Gone;
        MarcarArrumar();
    }

    void AbrirCampo()
    {
        if (CampoAberto || _doSom is not { } m || !m.Peca.PodeReagir) return;
        if (_reagindoEm != m) _campo.Soltar(limpar: true);   // sobrou texto de outra live
        _reagindoEm = m;
        _campo.Dica = _molduras.Count > 1 ? $"Mensagem para {m.Peca.Apelido}" : "Mande uma mensagem";
        _faixaDoCampo.Visibility = ViewStates.Visible;
        _faixaDoCampo.BringToFront();
        Controles(false);
        RegistrarVoltarDoCampo();
        MarcarArrumar();
    }

    void FecharCampo(bool limpar = false)
    {
        if (!CampoAberto) return;
        _faixaDoCampo.Visibility = ViewStates.Gone;
        _campo.Soltar(limpar);
        _teclado = 0;
        TirarVoltarDoCampo();
        TelaCheia();   // o teclado traz as barras do sistema de volta
        AtualizarReacoes();
    }

    // ================================================================================================ o teclado e o lugar de cada coisa

    void AoMudarMargens(WindowInsets insets)
    {
        int esq = 0, dir = 0, baixo = 0;
        if (OperatingSystem.IsAndroidVersionAtLeast(28) && insets.DisplayCutout is { } c) (esq, dir) = (c.SafeInsetLeft, c.SafeInsetRight);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var barras = insets.GetInsets(WindowInsets.Type.SystemBars());
            (esq, dir, baixo) = (Math.Max(esq, barras.Left), Math.Max(dir, barras.Right), barras.Bottom);
            _teclado = insets.GetInsets(WindowInsets.Type.Ime()).Bottom;   // já conta a barra de baixo
        }
        else
#pragma warning disable CA1422
            // deitado, a barra de três botões fica do lado e o teclado a traz de volta: sem a margem, ela cobriria o Enviar
            (esq, dir) = (Math.Max(esq, insets.SystemWindowInsetLeft), Math.Max(dir, insets.SystemWindowInsetRight));
#pragma warning restore CA1422
        (_bordas, _barrasEmbaixo) = ((esq, dir), baixo);
        MarcarArrumar();
    }

    void MedirTecladoAntigo()
    {
        var visivel = new Rect();
        _raiz.GetWindowVisibleDisplayFrame(visivel);
        var local = new int[2];
        _raiz.GetLocationOnScreen(local);
        int coberto = Math.Max(0, local[1] + _raiz.Height - visivel.Bottom);
        // menos que isto é a barra de navegação
        int teclado = coberto > Tema.Dp(this, 100) ? coberto : 0, barra = teclado > 0 ? 0 : coberto;
        if (teclado == _teclado && barra == _barrasEmbaixo) return;
        (_teclado, _barrasEmbaixo) = (teclado, barra);
        MarcarArrumar();
    }

    /// <summary>Fora do layout em curso: mudar margens dentro dele se perde.</summary>
    void MarcarArrumar()
    {
        if (_arrumarMarcado) return;
        _arrumarMarcado = true;
        _raiz.Post(() => { _arrumarMarcado = false; if (!_fechando) Arrumar(); });
    }

    void Arrumar()
    {
        bool aberto = CampoAberto, comTeclado = aberto && _teclado > 0;
        int embaixo = comTeclado ? _teclado : _barrasEmbaixo;
        if (_faixaDoCampo.LayoutParameters is FrameLayout.LayoutParams lp && lp.BottomMargin != (comTeclado ? _teclado : 0)) { lp.BottomMargin = comTeclado ? _teclado : 0; _faixaDoCampo.LayoutParameters = lp; }
        // em tela larga o campo fica com uma largura de leitura, no meio
        int sobra = Math.Max(0, (_raiz.Width - _bordas.Esq - _bordas.Dir - Tema.Dp(this, LarguraMaximaDoCampoDp)) / 2), folga = Tema.Dp(this, 8);
        _faixaDoCampo.SetPadding(_bordas.Esq + sobra + folga, folga, _bordas.Dir + sobra + folga, folga + (comTeclado ? 0 : _barrasEmbaixo));
        int margemDoVideo = comTeclado ? embaixo + _faixaDoCampo.Height : 0;
        if (_area.LayoutParameters is FrameLayout.LayoutParams lpA && lpA.BottomMargin != margemDoVideo) { lpA.BottomMargin = margemDoVideo; _area.LayoutParameters = lpA; }
        if (_btReagir.LayoutParameters is FrameLayout.LayoutParams lpB && lpB.RightMargin != _bordas.Dir + Tema.Dp(this, 12)) { lpB.RightMargin = _bordas.Dir + Tema.Dp(this, 12); _btReagir.LayoutParameters = lpB; }
        LevantarMensagens(comTeclado ? 0 : aberto ? _faixaDoCampo.Height : _controlesVisiveis ? AlturaDosBotoes() : _barrasEmbaixo, comCampo: aberto);
    }

    /// <summary>Quanto os botões de baixo tapam das mensagens: nada quando sobra largura para os dois.</summary>
    int AlturaDosBotoes()
    {
        int alto = _btReagir.Visibility == ViewStates.Visible ? Tema.Dp(this, 120) : _botoes.Height;
        return _raiz.Width - _botoes.Width >= Tema.Dp(this, 400) ? _barrasEmbaixo : alto;
    }

    /// <summary>
    /// Sobe as mensagens de cada peça que encosta no que está embaixo da tela, e as da principal acima da fileira de miniaturas. Com o campo aberto sobem o que for preciso
    /// (nada fica cortado atrás do menu; o que não couber sai, a mais antiga primeiro); só com os botões, até a metade do vídeo.
    /// </summary>
    void LevantarMensagens(int tapado, bool comCampo)
    {
        int topoDasMinis = _molduras.Where(m => m.Sobreposta && m.Visibility == ViewStates.Visible).Select(m => (m.LayoutParameters as FrameLayout.LayoutParams)?.TopMargin ?? _area.Height).DefaultIfEmpty(_area.Height).Min();
        foreach (var m in _molduras)
        {
            if (m.LayoutParameters is not FrameLayout.LayoutParams p) continue;
            int altura = p.Height > 0 ? p.Height : _area.Height, fim = p.TopMargin + altura;
            int subir = Math.Max(0, Math.Max(tapado, m.Sobreposta ? 0 : _area.Height - topoDasMinis) - (_area.Height - fim));
            m.LevantarReacoes(Math.Min(subir, comCampo ? altura : altura / 2), p.LeftMargin < _bordas.Esq ? _bordas.Esq - p.LeftMargin : 0);
        }
    }

    // ================================================================================================ o voltar fecha a busca dos emotes, a grade e depois o campo

    void VoltarNoCampo()
    {
        if (!_campo.Voltar()) FecharCampo();
    }

    void RegistrarVoltarDoCampo()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || _voltarDoCampo != null) return;
        var v = new VoltarDoCampo(VoltarNoCampo);
        _voltarDoCampo = v;
        OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, v);
    }

    void TirarVoltarDoCampo()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || _voltarDoCampo is not VoltarDoCampo v) return;
        OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(v);
        _voltarDoCampo = null;
    }

#pragma warning disable CS0672, CA1422
    public override void OnBackPressed()
    {
        if (CampoAberto) { VoltarNoCampo(); return; }
        base.OnBackPressed();
    }
#pragma warning restore CS0672, CA1422

    sealed class VoltarDoCampo(Action fechar) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => fechar();
    }
}
