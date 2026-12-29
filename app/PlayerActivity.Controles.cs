using Android.App;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Streemu.Proto.Player;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

// Os controles, todos por cima do vídeo e sem fundo sólido: a barra de cima (de quem está tocando o som), a parte de baixo (as reações, a pílula "Mensagem" e os
// botões), "Mais opções", os números, o aviso do vídeo e o motivo que a peça pequena não mostra.
public partial class PlayerActivity
{
    FaixaDeControles _barra = null!, _baixo = null!;
    LinearLayout _linhaDeBotoes = null!, _motivo = null!;
    FileiraDeReacoes _rapidas = null!;
    TextView _numeros = null!, _avisoVideo = null!, _barNome = null!, _barSub = null!, _pilula = null!, _motivoDetalhe = null!, _motivoAviso = null!;
    Avatar _barAvatar = null!;
    ImageView _icSom = null!, _icGirar = null!, _btMais = null!, _btModo = null!;
    Dialog? _caixa, _editorProporcao;   // a caixa ou folha aberta agora, e o editor de proporção (que fecha se a live parar)
    Toast? _avisoControle;
    Enquadramento _enquadramento;
    MolduraDaPeca? _aproximada;   // a que os dois toques aproximaram (só aparece assim enquanto é a principal)
    (int Largura, int Altura)? _proporcaoPersonalizada;
    bool _controlesVisiveis, _mostrarNumeros, _mudoGlobal;
    long _controlesDesde;   // quando apareceram
    int _linhasDeBaixo = 1;   // uma ou duas fileiras na parte de baixo dos controles

    void MontarControles()
    {
        // por cima do vídeo: a barra de cima (voltar, quem, o jogo) num degradê. O "AO VIVO" fica junto do voltar, longe do aviso de qualidade, no canto oposto.
        _barra = new FaixaDeControles(this, ControlesPegamToque) { Orientation = Android.Widget.Orientation.Horizontal };
        _barra.SetGravity(GravityFlags.CenterVertical);
        _barra.Background = new GradientDrawable(GradientDrawable.Orientation.TopBottom!, new int[] { Color.Argb(190, 0, 0, 0), Color.Transparent });
        _barra.AddView(BotaoRedondo(Resource.Drawable.ic_voltar, "Voltar", Finish));
        var lpSelo = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
        lpSelo.LeftMargin = lpSelo.RightMargin = Tema.Dp(this, 4);
        _barra.AddView(Tema.Selo(this, "AO VIVO", Tema.Escuro.AoVivo), lpSelo);
        _barAvatar = new Avatar(this);
        var lpAv = Tema.Lp(Tema.Dp(this, 36), Tema.Dp(this, 36));
        lpAv.LeftMargin = Tema.Dp(this, 4);
        _barra.AddView(_barAvatar, lpAv);
        var textos = Tema.Coluna(this);
        textos.SetPadding(Tema.Dp(this, 10), 0, 0, 0);
        _barNome = Tema.Texto(this, "", 16, Color.White, negrito: true);
        textos.AddView(_barNome);
        _barSub = Tema.Texto(this, "", 13, Color.Argb(220, 255, 255, 255));
        _barSub.SetMaxLines(1);
        _barSub.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        textos.AddView(_barSub);
        _barra.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        foreach (var t in new[] { _barNome, _barSub }) t.SetShadowLayer(Tema.Dp(this, 3), 0, Tema.Dp(this, 1), Color.Argb(220, 0, 0, 0));
        _barra.Visibility = ViewStates.Gone;
        _raiz.AddView(_barra, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, GravityFlags.Top));
        MontarParteDeBaixo();

        _numeros = Tema.Texto(this, "", 12, Color.White);
        _numeros.Typeface = Typeface.Monospace;
        _numeros.Background = Tema.Forma(this, Color.Argb(170, 0, 0, 0), 10);
        _numeros.SetPadding(Tema.Dp(this, 10), Tema.Dp(this, 8), Tema.Dp(this, 10), Tema.Dp(this, 8));
        _numeros.Visibility = ViewStates.Gone;
        _raiz.AddView(_numeros, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Top | GravityFlags.Start));

        // o aviso de que o celular talvez não dê conta da live, por cima do vídeo por alguns segundos quando a imagem abre
        _avisoVideo = Tema.Texto(this, "", 13, Color.White);
        _avisoVideo.Background = Tema.Forma(this, Color.Argb(200, 0, 0, 0), 10);
        _avisoVideo.SetPadding(Tema.Dp(this, 14), Tema.Dp(this, 8), Tema.Dp(this, 14), Tema.Dp(this, 8));
        _avisoVideo.Visibility = ViewStates.Gone;
        _raiz.AddView(_avisoVideo, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Top | GravityFlags.CenterHorizontal));
        MontarMotivo();
        MontarReacoes();
    }

    /// <summary>De ponta a ponta, num degradê: as reações de um toque e a linha com a pílula "Mensagem" e os botões (deitado, pode ser tudo numa linha só).</summary>
    void MontarParteDeBaixo()
    {
        _baixo = new FaixaDeControles(this, ControlesPegamToque) { Orientation = Android.Widget.Orientation.Vertical };
        _baixo.SetGravity(GravityFlags.CenterVertical);
        _baixo.Background = new GradientDrawable(GradientDrawable.Orientation.BottomTop!, new int[] { Color.Argb(190, 0, 0, 0), Color.Transparent });
        _rapidas = new FileiraDeReacoes(this, AbrirEmotes, MandarRapido);
        _baixo.AddView(_rapidas, Tema.Lp(Tema.Cheio, Tema.Ajusta));

        _linhaDeBotoes = Tema.Linha(this, GravityFlags.CenterVertical | GravityFlags.End);
        _pilula = Tema.Texto(this, "Mensagem", 15, Color.White);
        _pilula.SetMaxLines(1);
        // com a letra grande do sistema a palavra sairia cortada: encolhe até caber
        int maior = Math.Max(Tema.Dp(this, 13), (int)_pilula.TextSize);
        _pilula.SetAutoSizeTextTypeUniformWithConfiguration(Tema.Dp(this, 12), maior, 1, (int)Android.Util.ComplexUnitType.Px);
        _pilula.Gravity = GravityFlags.CenterVertical;
        _pilula.SetPadding(Tema.Dp(this, 18), 0, Tema.Dp(this, 18), 0);
        _pilula.Background = new RippleDrawable(Android.Content.Res.ColorStateList.ValueOf(Color.Argb(80, 255, 255, 255)),
                                                Tema.Forma(this, Color.Argb(110, 0, 0, 0), 24, Color.Argb(90, 255, 255, 255)), null);   // escura: sobre um jogo claro, a branca apagava o texto
        _pilula.SetShadowLayer(Tema.Dp(this, 3), 0, Tema.Dp(this, 1), Color.Argb(220, 0, 0, 0));
        _pilula.Clickable = _pilula.Focusable = true;
        _pilula.Click += (_, _) => AbrirCampo(teclado: true);
        var lpPilula = Tema.Lp(0, Tema.Dp(this, 48), 1);
        lpPilula.LeftMargin = Tema.Dp(this, 8);
        _linhaDeBotoes.AddView(_pilula, lpPilula);
        _icSom = BotaoRedondo(Resource.Drawable.ic_som, "Sem som", AlternarSom);
        _btMais = BotaoRedondo(Resource.Drawable.ic_mais_live, "Assistir mais uma live", AdicionarLive);
        _btModo = BotaoRedondo(Resource.Drawable.ic_destaque, "Uma live grande e as outras embaixo", AlternarModo);
        _icGirar = BotaoRedondo(Resource.Drawable.ic_tela_cheia, "Tela cheia", GirarTela);
        var opcoes = BotaoRedondo(Resource.Drawable.ic_mais, "Mais opções", MaisOpcoes);
        foreach (var b in new View[] { _icSom, _btMais, _btModo, _icGirar, opcoes }) _linhaDeBotoes.AddView(b);
        _baixo.AddView(_linhaDeBotoes, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        _baixo.Visibility = ViewStates.Gone;
        _raiz.AddView(_baixo, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, GravityFlags.Bottom));
    }

    void MontarMotivo()
    {
        _motivo = Tema.Coluna(this);
        _motivo.Background = Tema.Forma(this, Color.Argb(178, 0, 0, 0), 12);
        _motivo.SetPadding(Tema.Dp(this, 14), Tema.Dp(this, 8), Tema.Dp(this, 14), Tema.Dp(this, 8));
        _motivoDetalhe = Tema.Texto(this, "", 13, Color.White);
        _motivoAviso = Tema.Texto(this, "", 13, Tema.Escuro.Aviso);
        foreach (var t in new[] { _motivoDetalhe, _motivoAviso })
        {
            t.Gravity = GravityFlags.CenterHorizontal;
            t.SetMaxWidth(Tema.Dp(this, 420));
            t.Visibility = ViewStates.Gone;
            _motivo.AddView(t);
        }
        _motivo.Visibility = ViewStates.Gone;
        // as mensagens sobem o que ele ocupa
        _motivo.LayoutChange += (_, e) => { if (e.Bottom - e.Top != e.OldBottom - e.OldTop) MarcarArrumar(); };
        _raiz.AddView(_motivo, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Bottom | GravityFlags.CenterHorizontal));
    }

    /// <summary>A peça pequena não tem onde escrever o motivo da espera ou do erro (o título ela mostra): o da live do som vai num aviso embaixo.</summary>
    void AtualizarMotivo()
    {
        var m = _doSom;
        bool esconde = !_emMinitela && m is { Compacta: true, EsperaAVista: true };
        foreach (var (v, texto) in new[] { (_motivoDetalhe, esconde ? m!.Peca.Detalhe : ""), (_motivoAviso, esconde ? m!.Peca.Aviso : "") })
        {
            if (v.Text != texto) v.Text = texto;
            Ver(v, texto.Length > 0);
        }
        Ver(_motivo, _motivoDetalhe.Length() + _motivoAviso.Length() > 0);
    }

    // só mexe se mudou
    static void Ver(View v, bool sim)
    {
        var ver = sim ? ViewStates.Visible : ViewStates.Gone;
        if (v.Visibility != ver) v.Visibility = ver;
    }

    /// <summary>O que vai na parte de baixo, e em quantas fileiras, para a largura de agora e o que a live do som aceita.</summary>
    void ArrumarBotoes()
    {
        int alvo = Tema.Dp(this, 48), folga = Tema.Dp(this, 8);
        int largura = _raiz.Width - _bordas.Esq - _bordas.Dir - 2 * folga;
        bool pode = _doSom?.Peca.PodeReagir == true;
        var (umaLinha, mais, layout) = DisposicaoDoPlayer.LinhaDeBaixo(largura, _raiz.Height < Tema.Dp(this, 480), alvo, pode ? _rapidas.Quantos : 0, Tema.Dp(this, 128), 3,
                                                                       PodeAbrirMais, _molduras.Count > 1);
        // reconectando ela deixa de aceitar por um instante: o lugar fica guardado, senão as miniaturas desceriam e subiriam a cada queda
        if (pode || _doSom?.Peca.Fase is FaseDaPeca.Tocando or FaseDaPeca.Erro) _linhasDeBaixo = pode && !umaLinha ? 2 : 1;
        Ver(_rapidas, pode);
        Ver(_pilula, pode);
        Ver(_btMais, mais);
        Ver(_btModo, layout);
        var (icone, texto) = ProximoLayout();
        _btModo.SetImageResource(icone);
        _btModo.ContentDescription = texto;
        bool deitado = _raiz.Width > _raiz.Height;
        _icGirar.SetImageResource(deitado ? Resource.Drawable.ic_sair_da_tela_cheia : Resource.Drawable.ic_tela_cheia);
        _icGirar.ContentDescription = deitado ? "Sair da tela cheia" : "Tela cheia";

        _baixo.Orientation = umaLinha ? Android.Widget.Orientation.Horizontal : Android.Widget.Orientation.Vertical;
        var fila = (LinearLayout.LayoutParams)_rapidas.LayoutParameters!;
        int larguraDaFila = umaLinha ? alvo * _rapidas.Quantos : Tema.Cheio;
        if (fila.Width != larguraDaFila) { fila.Width = larguraDaFila; _rapidas.LayoutParameters = fila; }
        var linha = (LinearLayout.LayoutParams)_linhaDeBotoes.LayoutParameters!;
        int larguraDaLinha = umaLinha ? 0 : Tema.Cheio;
        if (linha.Width != larguraDaLinha) { (linha.Width, linha.Weight) = (larguraDaLinha, umaLinha ? 1 : 0); _linhaDeBotoes.LayoutParameters = linha; }
        _rapidas.Caber(umaLinha ? _rapidas.Quantos : largura / alvo);
    }

    bool PodeAbrirMais => _molduras.Count < MaximoDePecas && _codigoTeste == null;

    /// <summary>O ícone e o texto do botão de layout: o do desenho para o qual o toque leva.</summary>
    (int Icone, string Texto) ProximoLayout() =>
        _destaque ? (Resource.Drawable.ic_grade, "Dividir as lives em grade") : (Resource.Drawable.ic_destaque, "Uma live grande e as outras embaixo");

    /// <summary>Quanto a parte de baixo dos controles tapa (px), sem a sombra de cima, que é quase transparente.</summary>
    int AlturaDosBotoes() => _barrasEmbaixo + Tema.Dp(this, 12 + 48 * _linhasDeBaixo);

    ImageView BotaoRedondo(int icone, string descricao, Action tocar)
    {
        var b = Tema.Icone(this, icone, Color.White, 48);
        b.SetPadding(Tema.Dp(this, 12), Tema.Dp(this, 12), Tema.Dp(this, 12), Tema.Dp(this, 12));
        b.Background = new RippleDrawable(Android.Content.Res.ColorStateList.ValueOf(Color.Argb(80, 255, 255, 255)), null, Tema.Forma(this, Color.White, 24));
        b.ContentDescription = descricao;
        b.Clickable = true;
        b.Click += (_, _) => { tocar(); if (_controlesVisiveis) Controles(true); };
        return b;
    }

    /// <summary>Mostra (e agenda para esconder em 3 s) ou esconde os controles, com um esmaecer curto.</summary>
    void Controles(bool mostrar)
    {
        if (_emMinitela) mostrar = false;   // na minitela nada fica por cima do vídeo
        ControlesNormal(mostrar);
    }

    void ControlesNormal(bool mostrar)
    {
        _ui.RemoveCallbacks(_esconder);
        if (mostrar && !_controlesVisiveis) _controlesDesde = Android.OS.SystemClock.UptimeMillis();
        _controlesVisiveis = mostrar;
        if (mostrar) AtualizarBarra();   // o "há 12 min" envelhece
        ArrumarBotoes();
        Esmaecer(_barra, mostrar);
        Esmaecer(_baixo, mostrar);
        AvisarAsPecasDaBarra();
        AtualizarReacoes();
        if (!mostrar) TelaCheia();
        else if (_editorProporcao == null && _caixa == null) _ui.PostDelayed(_esconder, TempoDosControles());
    }

    // O segundo de dois toques cairia num botão que acabou de aparecer: mandaria um emoji ou sairia do player. Sumindo, também não pegam toque.
    // Vale a hora em que o dedo desceu: num celular lento o toque só chega aqui bem depois.
    bool ControlesPegamToque(long desceu) => _controlesVisiveis && desceu - _controlesDesde > ViewConfiguration.DoubleTapTimeout;

    /// <summary>Uma faixa dos controles, que deixa o toque passar para o vídeo enquanto <paramref name="pega"/> é falso.</summary>
    sealed class FaixaDeControles(Android.Content.Context c, Func<long, bool> pega) : LinearLayout(c)
    {
        public override bool DispatchTouchEvent(MotionEvent? e) => (e?.ActionMasked != MotionEventActions.Down || pega(e.EventTime)) && base.DispatchTouchEvent(e);
    }

    void Esmaecer(View v, bool mostrar)
    {
        v.Animate()!.Cancel();
        if (mostrar)
        {
            if (v.Visibility != ViewStates.Visible) { v.Alpha = 0; v.Visibility = ViewStates.Visible; }
            v.Animate()!.Alpha(1).SetDuration(150).Start();
        }
        else v.Animate()!.Alpha(0).SetDuration(200).WithEndAction(new Java.Lang.Runnable(() => { if (!_controlesVisiveis) v.Visibility = ViewStates.Gone; })).Start();
    }

    // a barra de cima ocupa 56 dp abaixo do recorte (8 de folga e o botão de 48)
    void AvisarAsPecasDaBarra()
    {
        int fim = _controlesVisiveis ? _bordas.Topo + Tema.Dp(this, 56) : 0;
        foreach (var m in _molduras) m.AbaixoDaBarra = fim;
    }

    /// <summary>3 s, ou o que a pessoa pediu nas opções de acessibilidade do Android (10+): com o leitor de tela, 3 s não dão para chegar aos botões.</summary>
    int TempoDosControles()
    {
        const int padrao = 3000;
        if (!OperatingSystem.IsAndroidVersionAtLeast(29) || GetSystemService(AccessibilityService) is not Android.Views.Accessibility.AccessibilityManager am) return padrao;
        return am.GetRecommendedTimeoutMillis(padrao, Android.Views.Accessibility.ContentMode.Controls);
    }

    /// <summary>Caixa ou folha aberta por cima do player: os controles esperam ela fechar.</summary>
    void Abrir(Dialog caixa)
    {
        _caixa = caixa;
        _ui.RemoveCallbacks(_esconder);
        caixa.DismissEvent += (_, _) =>
        {
            if (_caixa != caixa) return;   // outra já tomou o lugar dela
            _caixa = null;
            if (!_fechando && !IsFinishing && !CampoAberto) Controles(true);
        };
    }

    /// <summary>O avatar, o nome e o jogo na barra de cima: os da live que está tocando o som.</summary>
    void AtualizarBarra()
    {
        if (_doSom == null) return;
        var p = _doSom.Peca;
        _barAvatar.Mostrar(p.Conta, p.Apelido, Sessao.Avatar(p.Conta), aoVivo: true);
        _barNome.Text = p.CodigoTeste != null ? "Modo de teste" : p.Apelido;
        string sub = string.Join(" · ", new[] { p.Jogo, p.Qualidade, Tema.AoVivoHa(p.Desde) }.Where(s => s.Length > 0));
        _barSub.Text = sub;
        _barSub.Visibility = sub.Length > 0 ? ViewStates.Visible : ViewStates.Gone;
    }

    void AtualizarNumeros()
    {
        var ativas = _molduras.Where(m => m.Peca.Numeros.Length > 0).ToList();
        _numeros.Text = ativas.Count == 1 && _molduras.Count == 1 ? ativas[0].Peca.Numeros
            : string.Join("\n\n", ativas.Select(m => $"{m.Peca.Apelido}\n{m.Peca.Numeros}"));
    }

    /// <summary>O mesmo aviso da espera, por cima do vídeo por 6 s quando a imagem abre numa live que o celular talvez não acompanhe.</summary>
    void MostrarAvisoDeVideo(string texto)
    {
        if (_avisoVideo.Visibility == ViewStates.Visible) return;
        _avisoVideo.Text = texto;
        _avisoVideo.Alpha = 1;
        _avisoVideo.Visibility = ViewStates.Visible;
        _avisoVideo.Animate()!.Alpha(0).SetStartDelay(6000).SetDuration(400).WithEndAction(new Java.Lang.Runnable(() => _avisoVideo.Visibility = ViewStates.Gone)).Start();
    }

    void AlternarSom()
    {
        _mudoGlobal = !_mudoGlobal;
        AplicarSom();
        _icSom.SetImageResource(_mudoGlobal ? Resource.Drawable.ic_sem_som : Resource.Drawable.ic_som);
        _icSom.ContentDescription = _mudoGlobal ? "Ligar o som" : "Sem som";
    }

    // ================================================================================================ tela cheia e rotação

    /// <summary>"Tela cheia" deita; deitado, o mesmo botão sai e volta para em pé.</summary>
    void GirarTela()
    {
        bool deitado = RequestedOrientation switch
        {
            ScreenOrientation.Landscape => true,
            ScreenOrientation.Portrait => false,
            _ => Resources!.Configuration!.Orientation == Android.Content.Res.Orientation.Landscape,
        };
        RequestedOrientation = deitado ? ScreenOrientation.Portrait : ScreenOrientation.Landscape;
        AvisarControle(deitado ? "Vertical" : "Horizontal");
    }

    void SeguirRotacao()
    {
        RequestedOrientation = ScreenOrientation.User;
        AvisarControle("Rotação do sistema");
    }

    // ================================================================================================ mais opções e a proporção

    void MaisOpcoes()
    {
        var acoes = new List<AcaoDaFolha>();
        // primeiro o que não coube na linha de baixo
        if (PodeAbrirMais && _btMais.Visibility != ViewStates.Visible) acoes.Add(new(Resource.Drawable.ic_mais_live, "Assistir mais uma live", AdicionarLive));
        if (_molduras.Count > 1 && _btModo.Visibility != ViewStates.Visible) acoes.Add(new(ProximoLayout().Icone, ProximoLayout().Texto, AlternarModo));
        if (_molduras.Count > 1 && _destaque)
            acoes.Add(new(Resource.Drawable.ic_olho, _minisEscondidas ? "Mostrar as miniaturas" : "Esconder as miniaturas", AlternarMiniaturas));
        // com o leitor de tela os dois toques são dele: a aproximação também fica aqui
        if (GetSystemService(AccessibilityService) is Android.Views.Accessibility.AccessibilityManager { IsTouchExplorationEnabled: true }
            && Principal() is { Peca.EstaTocando: true } m && (_aproximada == m || m.PodeAproximar))
            acoes.Add(new(Resource.Drawable.ic_tela_cheia, _aproximada == m ? "Voltar a imagem ao tamanho normal" : "Aproximar a imagem", () => AlternarAproximacao(m)));
        acoes.Add(new(Resource.Drawable.ic_proporcao, "Proporção do vídeo: " + NomeDaProporcao(_enquadramento), EscolherProporcao));
        acoes.Add(new(Resource.Drawable.ic_info, _mostrarNumeros ? "Esconder os números da conexão" : "Mostrar os números da conexão", AlternarNumeros));
        acoes.Add(new(Resource.Drawable.ic_girar, "Seguir a rotação do celular", SeguirRotacao, Marcada: RequestedOrientation == ScreenOrientation.User));
        Abrir(FolhaDeAcoes.Mostrar(this, "Mais opções", acoes));
    }

    void AlternarAproximacao(MolduraDaPeca m)
    {
        if (_aproximada == m) _aproximada = null;
        else if (m.PodeAproximar) _aproximada = m;
        else return;
        Organizar();
    }

    void AlternarNumeros()
    {
        _mostrarNumeros = !_mostrarNumeros;
        _numeros.Visibility = _mostrarNumeros ? ViewStates.Visible : ViewStates.Gone;
    }

    string NomeDaProporcao(Enquadramento modo) => modo switch
    {
        Enquadramento.Ampliar => "Ampliar",
        Enquadramento.Preencher => "Preencher",
        Enquadramento.Widescreen => "16:9",
        Enquadramento.Classico => "4:3",
        Enquadramento.Ultrawide => "21:9",
        Enquadramento.Vertical => "9:16",
        Enquadramento.Personalizado when _proporcaoPersonalizada is { } p => $"{p.Largura}:{p.Altura}",
        _ => "Original",
    };

    void EscolherProporcao()
    {
        var acoes = Enum.GetValues<Enquadramento>().Select(modo => new AcaoDaFolha(Resource.Drawable.ic_proporcao,
            modo == Enquadramento.Personalizado ? "Personalizada..." : NomeDaProporcao(modo),
            () => { if (modo == Enquadramento.Personalizado) EditarProporcao(); else SelecionarProporcao(modo); },
            Marcada: modo == _enquadramento)).ToList();
        Abrir(FolhaDeAcoes.Mostrar(this, "Proporção do vídeo", acoes));
    }

    void EditarProporcao()
    {
        if (_editorProporcao != null) return;
        if (_doSom?.Peca.EstaTocando != true) { AvisarControle("Espere a live abrir."); return; }
        var (larguraAtual, alturaAtual) = _proporcaoPersonalizada ?? (16, 9);
        var caixa = CaixaDeTexto.Mostrar(this, "Proporção personalizada", "Digite largura:altura, por exemplo 19:9.", $"{larguraAtual}:{alturaAtual}", 20, texto =>
        {
            if (texto.Split(':') is not { Length: 2 } partes
                || !int.TryParse(partes[0], out int largura) || !int.TryParse(partes[1], out int altura)
                || largura <= 0 || altura <= 0)
                return Task.FromResult<string?>("Use dois números inteiros positivos, como 19:9.");
            _proporcaoPersonalizada = (largura, altura);
            SelecionarProporcao(Enquadramento.Personalizado);
            return Task.FromResult<string?>(null);
        }, () => _editorProporcao = null, rotuloSalvar: "Aplicar", dica: "Largura:altura");
        _editorProporcao = caixa;
        Abrir(caixa);
    }

    void SelecionarProporcao(Enquadramento modo)
    {
        _enquadramento = modo;
        _aproximada = null;
        Organizar();
        AvisarControle(NomeDaProporcao(modo));
    }

    void AvisarControle(string texto)
    {
        _avisoControle?.Cancel();
        _avisoControle = Toast.MakeText(this, texto, ToastLength.Short);
        _avisoControle?.Show();
    }
}
