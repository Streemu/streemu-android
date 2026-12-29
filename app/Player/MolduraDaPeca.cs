using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Streemu.Proto.Ui;

namespace Streemu.Proto.Player;

enum Enquadramento { Original, Ampliar, Preencher, Widescreen, Classico, Ultrawide, Vertical, Personalizado }

/// <summary>
/// A tela de uma peça (spec 003): a Surface do vídeo, a espera com o passo atual (ou o erro com "Tentar de novo"), e, com mais de uma peça, o nome,
/// o som e o "×". O player só muda o tamanho e a posição das molduras; quem decide a camada é <see cref="TrocarVideo"/>: a SurfaceView da principal fica
/// atrás da janela, a das miniaturas é "media overlay" e fica por cima dela (a ordem entre duas SurfaceViews na mesma camada não é garantida, por isso a
/// camada é escolhida ao criar a view, e a peça que muda de papel ganha uma view nova e o decodificador troca a saída sem reabrir).
/// </summary>
sealed class MolduraDaPeca : FrameLayout, ISurfaceHolderCallback
{
    public PecaDoPlayer Peca { get; }
    /// <summary>As mensagens sobre este vídeo (spec 041).</summary>
    public CamadaDeReacoes Reacoes { get; }
    public Enquadramento Modo { get; set; }
    public (int Largura, int Altura)? Personalizada { get; set; }
    public bool Sobreposta { get; private set; }
    /// <summary><see cref="DuasVezes"/> é o segundo toque seguido e perto do primeiro, que já saiu como <see cref="Tocada"/>.</summary>
    public event Action<MolduraDaPeca>? Tocada, DuasVezes, FecharPedido, SomPedido, DeNovoPedido;
    /// <summary>A espera apareceu ou sumiu, ou a peça passou a ser pequena: o player escreve o que ela não mostra.</summary>
    public event Action<MolduraDaPeca>? EsperaMudou;
    public bool EsperaAVista => _espera.Visibility == ViewStates.Visible;
    /// <summary>Peça pequena: sem a Mumu, o nome, o detalhe e o aviso.</summary>
    public bool Compacta => _compacta;
    /// <summary>Aproximada com dois toques: preenche a altura, até o dobro. Vale no próximo <see cref="Ajustar"/>.</summary>
    public bool Aproximada { get; set; }
    /// <summary>Aproximar mudaria o que se vê (o vídeo ainda não preenche a altura).</summary>
    public bool PodeAproximar => TamanhoNormal(Width, Height).H < Height;

    /// <summary>Onde acaba a barra de cima dos controles (px da janela; 0 = escondida): o aviso de qualidade desce para não encostar no "AO VIVO".</summary>
    public int AbaixoDaBarra
    {
        set
        {
            if (_abaixoDaBarra == value) return;
            _abaixoDaBarra = value;
            SairDaBarra();
            PosicionarIndicador();
        }
    }
    int _abaixoDaBarra;

    /// <summary>Na peça que encosta no alto da tela, a barra dos controles diz o nome e tem o som: a etiqueta sai enquanto ela aparece, e o "×" desce para baixo dela.</summary>
    void SairDaBarra()
    {
        int desce = 0;
        if (_multi && _abaixoDaBarra > 0)
        {
            GetLocationInWindow(_local);
            desce = Math.Max(0, _abaixoDaBarra - _local[1]);
        }
        var ver = !_multi ? ViewStates.Gone : desce > 0 ? ViewStates.Invisible : ViewStates.Visible;
        if (_rotulo.Visibility != ver) _rotulo.Visibility = ver;
        _fechar.TranslationY = desce;
    }

    SurfaceView? _video, _velho;
    readonly LinearLayout _espera, _acoes, _rotulo;
    readonly ImageView _mumu, _icSom;
    readonly ProgressBar _giro;
    readonly TextView _estado, _detalhe, _aviso, _nome;
    readonly ImageView _fechar;
    TextView _botaoSair = null!;
    bool _compacta, _multi;
    int _forma;   // 0 inteira, 1 pequena com botões de 48 dp, 2 miniatura

    public MolduraDaPeca(Context c, PecaDoPlayer peca) : base(c)
    {
        Peca = peca;
        SetBackgroundColor(Color.Black);
        Clickable = true;
        Click += (_, _) => Tocar();

        Reacoes = new CamadaDeReacoes(c);   // por cima do vídeo e por baixo da espera
        AddView(Reacoes, new LayoutParams(Tema.Cheio, Tema.Cheio));

        _espera = Tema.Coluna(c);
        _espera.SetGravity(GravityFlags.Center);
        _espera.Background = new GradientDrawable(GradientDrawable.Orientation.TopBottom!, new int[] { Tema.Escuro.Fundo, Tema.Escuro.Barra });
        _mumu = new ImageView(c);
        _mumu.SetImageResource(ArteDoTema.Para(c, Resource.Drawable.mumu_pipoca));
        _mumu.SetScaleType(ImageView.ScaleType.FitCenter);
        // deitado, a altura é pouca (~400 dp num celular): o Mumu encolhe para o aviso e os botões caberem
        int ladoMumu = Math.Clamp((int)(Math.Min(c.Resources!.Configuration!.ScreenHeightDp, c.Resources.Configuration.ScreenWidthDp) * 0.26), 72, 150);
        _espera.AddView(_mumu, Tema.Lp(Tema.Dp(c, ladoMumu), Tema.Dp(c, ladoMumu)));
        var quem = Tema.Texto(c, peca.CodigoTeste != null ? "Modo de teste" : peca.Apelido, 22, negrito: true);
        quem.Gravity = GravityFlags.Center;
        quem.SetPadding(0, Tema.Dp(c, 12), 0, 0);
        _quem = quem;
        _espera.AddView(quem);
        if (peca.Jogo.Length > 0) { _jogo = Tema.Texto(c, peca.Jogo, 15, Tema.Escuro.TextoApagado); _jogo.Gravity = GravityFlags.Center; _espera.AddView(_jogo); }
        var linhaEstado = Tema.Linha(c, GravityFlags.Center);
        linhaEstado.SetPadding(0, Tema.Dp(c, 20), 0, 0);
        _linhaEstado = linhaEstado;
        _giro = new ProgressBar(c) { Indeterminate = true };
        _giro.IndeterminateTintList = Android.Content.Res.ColorStateList.ValueOf(Tema.Escuro.DestaqueSuave);
        linhaEstado.AddView(_giro, Tema.Lp(Tema.Dp(c, 20), Tema.Dp(c, 20)));
        _estado = Tema.Texto(c, peca.Titulo, 15);
        _estado.SetPadding(Tema.Dp(c, 10), 0, 0, 0);
        linhaEstado.AddView(_estado, Tema.Lp(Tema.Ajusta, Tema.Ajusta));
        _espera.AddView(linhaEstado);
        _detalhe = Tema.Texto(c, "", 13, Tema.Escuro.TextoApagado);
        _detalhe.Gravity = GravityFlags.Center;
        _detalhe.SetMaxWidth(Tema.Dp(c, 420));
        _detalhe.SetPadding(Tema.Dp(c, 24), Tema.Dp(c, 6), Tema.Dp(c, 24), 0);
        _espera.AddView(_detalhe);
        _aviso = Tema.Texto(c, "", 13, Tema.Escuro.Aviso);
        _aviso.Gravity = GravityFlags.Center;
        _aviso.SetMaxWidth(Tema.Dp(c, 440));
        _aviso.SetPadding(Tema.Dp(c, 24), Tema.Dp(c, 10), Tema.Dp(c, 24), 0);
        _aviso.Visibility = ViewStates.Gone;
        _espera.AddView(_aviso);
        _acoes = Tema.Linha(c, GravityFlags.Center);
        _acoes.SetPadding(0, Tema.Dp(c, 20), 0, 0);
        _acoes.Visibility = ViewStates.Gone;
        _botaoSair = Tema.Botao(c, "Voltar", principal: false);
        _botaoSair.Click += (_, _) => FecharPedido?.Invoke(this);
        _acoes.AddView(_botaoSair, Tema.Lp(Tema.Ajusta, Tema.Ajusta));
        _botaoDeNovo = Tema.Botao(c, "Tentar de novo");
        _botaoDeNovo.Click += (_, _) => DeNovoPedido?.Invoke(this);
        var lpDeNovo = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
        lpDeNovo.LeftMargin = Tema.Dp(c, 12);
        _acoes.AddView(_botaoDeNovo, lpDeNovo);
        if (peca.CodigoTeste != null) _botaoDeNovo.Visibility = ViewStates.Gone;
        _espera.AddView(_acoes);
        AddView(_espera, new LayoutParams(Tema.Cheio, Tema.Cheio));

        // com mais de uma peça: o nome e o som no canto de cima à esquerda, e o "×" no de cima à direita
        _rotulo = Tema.Linha(c);
        _rotulo.Background = Tema.Forma(c, Color.Argb(150, 0, 0, 0), 12);
        _rotulo.SetPadding(Tema.Dp(c, 2), 0, Tema.Dp(c, 10), 0);
        _icSom = Tema.Icone(c, Resource.Drawable.ic_sem_som, Color.White, 28);
        _icSom.SetPadding(Tema.Dp(c, 4), Tema.Dp(c, 4), Tema.Dp(c, 4), Tema.Dp(c, 4));
        _icSom.Clickable = true;
        _icSom.ContentDescription = $"Ouvir {peca.Apelido}";
        _icSom.Click += (_, _) => SomPedido?.Invoke(this);
        _rotulo.AddView(_icSom, Tema.Lp(Tema.Dp(c, 32), Tema.Dp(c, 32)));
        _nome = Tema.Texto(c, peca.Apelido, 12, Color.White, negrito: true);
        _nome.SetMaxLines(1);
        _nome.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _nome.SetMaxWidth(Tema.Dp(c, 110));
        _rotulo.AddView(_nome);
        _rotulo.Visibility = ViewStates.Gone;
        var lpRotulo = new LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Top | GravityFlags.Start);
        lpRotulo.SetMargins(Tema.Dp(c, 6), Tema.Dp(c, 6), 0, 0);
        AddView(_rotulo, lpRotulo);

        _fechar = Tema.Icone(c, Resource.Drawable.ic_fechar, Color.White, 28);
        _fechar.SetPadding(Tema.Dp(c, 5), Tema.Dp(c, 5), Tema.Dp(c, 5), Tema.Dp(c, 5));
        _fechar.Background = Tema.Forma(c, Color.Argb(150, 0, 0, 0), 16);
        _fechar.Clickable = true;
        _fechar.ContentDescription = $"Fechar a live de {peca.Apelido}";
        _fechar.Click += (_, _) => FecharPedido?.Invoke(this);
        _fechar.Visibility = ViewStates.Gone;
        var lpFechar = new LayoutParams(Tema.Dp(c, 32), Tema.Dp(c, 32), GravityFlags.Top | GravityFlags.End);
        lpFechar.SetMargins(0, Tema.Dp(c, 6), Tema.Dp(c, 6), 0);
        AddView(_fechar, lpFechar);

        // o aviso de qualidade: por último, então fica por cima da SurfaceView (a da principal está atrás da janela e a da miniatura é media overlay)
        if (AvisoDeQualidade.Ligado(c))
        {
            _indicador = new IndicadorDeQualidade(c);
            AddView(_indicador, new LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Top | GravityFlags.End));
            peca.QualidadeMudou += () => { _indicador.Mostrar(Peca.QualidadeAtual); PosicionarIndicador(); };
        }
    }

    readonly IndicadorDeQualidade? _indicador;
    readonly int[] _local = new int[2];

    readonly TextView _quem;
    readonly TextView? _jogo;
    readonly LinearLayout _linhaEstado;
    readonly TextView _botaoDeNovo;

    // ================================================================================================ o toque e os dois toques

    // O clique do Android vem depois do toque, e num celular lento dois toques podem chegar antes do primeiro clique: cada dedo que sobe entra na fila com as horas do
    // próprio toque. Clique sem toque na fila é do leitor de tela ou do teclado.
    sealed class Toque { public bool Segundo; }
    readonly List<Toque> _toques = [];
    (long Em, float X, float Y)? _primeiro;
    bool _segundo;

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e?.ActionMasked == MotionEventActions.Down)
        {
            float raio = ViewConfiguration.Get(Context!)!.ScaledDoubleTapSlop;
            _segundo = _primeiro is { } p && e.EventTime - p.Em <= ViewConfiguration.DoubleTapTimeout
                && (e.GetX() - p.X) * (e.GetX() - p.X) + (e.GetY() - p.Y) * (e.GetY() - p.Y) <= raio * raio;
        }
        if (e?.ActionMasked != MotionEventActions.Up) return base.OnTouchEvent(e);
        var toque = new Toque { Segundo = _segundo };
        _primeiro = _segundo ? null : (e.EventTime, e.GetX(), e.GetY());
        _segundo = false;
        _toques.Add(toque);
        bool r = base.OnTouchEvent(e);   // aqui o clique entra na fila da tela
        Post(() => _toques.Remove(toque));   // o que não virou clique (o dedo saiu da peça) não sobra para o próximo
        return r;
    }

    // o primeiro toque age na hora (nada espera o segundo)
    void Tocar()
    {
        bool segundo = false;
        if (_toques.Count > 0) { segundo = _toques[0].Segundo; _toques.RemoveAt(0); }
        if (segundo) DuasVezes?.Invoke(this);
        else Tocada?.Invoke(this);
    }

    /// <summary>O toque serviu para outra coisa (pôr em destaque, fechar o campo): o próximo não conta como o segundo.</summary>
    public void EsquecerToque()
    {
        _primeiro = null;
        _segundo = false;
        foreach (var t in _toques) t.Segundo = false;
    }

    // ================================================================================================ a Surface

    /// <summary>
    /// Põe uma SurfaceView nova nesta moldura, na camada pedida. A anterior só sai quando a nova tem Surface (e o decodificador já mostra nela),
    /// para a imagem não piscar.
    /// </summary>
    public void TrocarVideo(bool sobreposta)
    {
        if (_video != null && Sobreposta == sobreposta) return;
        var sv = new SurfaceView(Context);
        sv.SetZOrderMediaOverlay(sobreposta);
        Sobreposta = sobreposta;
        sv.Holder!.AddCallback(this);
        if (_velho != null && _video != null) { var intermediaria = _video; intermediaria.Holder?.RemoveCallback(this); RemoveView(intermediaria); }   // trocas seguidas: a que nunca ganhou Surface sai, a que está mostrando fica até a nova nascer
        else _velho = _video;
        _video = sv;
        AddView(sv, 0, _velho?.LayoutParameters ?? new LayoutParams(Tema.Cheio, Tema.Cheio, GravityFlags.Center));
    }

    public void SurfaceCreated(ISurfaceHolder holder)
    {
        if (_video?.Holder is not { } atual || (holder as Java.Lang.Object)?.Handle != (atual as Java.Lang.Object)?.Handle) return;
        Peca.DefinirSurface(holder.Surface!);
        if (_velho is not { } velho) return;
        _velho = null;
        velho.Holder?.RemoveCallback(this);
        RemoveView(velho);
    }
    public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height) { }
    public void SurfaceDestroyed(ISurfaceHolder holder)
    {
        // a atual, ou a antiga de uma troca de camada que ainda não terminou (o decodificador segue mostrando nela até a nova nascer; numa miniatura
        // escondida a nova pode nem nascer). Terminada a troca, a antiga já saiu sem este aviso.
        if (EhDe(_video) || EhDe(_velho)) Peca.PerderSurface();
        bool EhDe(SurfaceView? v) => v?.Holder is { } h && (holder as Java.Lang.Object)?.Handle == (h as Java.Lang.Object)?.Handle;
    }

    /// <summary>
    /// Põe as mensagens no seu lugar: com <paramref name="cima"/> maior que zero, a partir dali para baixo (logo abaixo do vídeo); senão no pé. <paramref name="baixo"/>
    /// as afasta do que tapa a borda de baixo (controles, campo, miniaturas) e <paramref name="esquerda"/>, do recorte da câmera.
    /// </summary>
    public void PosicionarReacoes(int cima, int baixo, int esquerda)
    {
        Reacoes.NoAlto = cima > 0;
        if (Reacoes.LayoutParameters is not LayoutParams p || (p.TopMargin == cima && p.BottomMargin == baixo && p.LeftMargin == esquerda)) return;
        (p.TopMargin, p.BottomMargin, p.LeftMargin) = (cima, baixo, esquerda);
        Reacoes.LayoutParameters = p;
    }

    // ================================================================================================ o que aparece

    /// <summary>Com mais de uma peça aparecem o nome, o som e o "×"; o botão da espera passa a ser "Fechar" (com uma só, "Voltar" fecha o player).</summary>
    public void Multi(bool multi)
    {
        _multi = multi;
        _fechar.Visibility = multi ? ViewStates.Visible : ViewStates.Gone;
        _botaoSair.Text = multi ? "Fechar" : "Voltar";
        SairDaBarra();
        PosicionarIndicador();
    }

    public void SomLigado(bool ligado)
    {
        _icSom.SetImageResource(ligado ? Resource.Drawable.ic_som : Resource.Drawable.ic_sem_som);
        _icSom.ContentDescription = ligado ? $"Som de {Peca.Apelido}" : $"Ouvir {Peca.Apelido}";
    }

    /// <summary>Redesenha a espera e o vídeo a partir do estado da peça (vem de <see cref="PecaDoPlayer.Mudou"/>, na thread da tela).</summary>
    public void Atualizar()
    {
        bool antes = EsperaAVista;
        bool tocando = Peca.Fase == FaseDaPeca.Tocando, erro = Peca.Fase == FaseDaPeca.Erro;
        _estado.Text = Peca.Titulo;
        _estado.SetTextColor(erro ? Tema.Escuro.Erro : Tema.Escuro.CorTexto);
        _giro.Visibility = erro ? ViewStates.Gone : ViewStates.Visible;
        _detalhe.Text = Peca.Detalhe;
        _detalhe.Visibility = _compacta || Peca.Detalhe.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        _aviso.Text = Peca.Aviso;
        _aviso.Visibility = Peca.Aviso.Length > 0 && !_compacta ? ViewStates.Visible : ViewStates.Gone;
        _acoes.Visibility = erro ? ViewStates.Visible : ViewStates.Gone;
        AtualizarEspera(tocando, erro);
        Ajustar();
        if (antes != EsperaAVista) EsperaMudou?.Invoke(this);
    }

    // A espera (gradiente escuro opaco com a Mumu) cobre o vídeo inteiro. Relato de campo de 2026-12-19 (Huawei MRD-LX1N, perda de rede em quase toda live):
    // cada reconexão trocava o último quadro por tela escura em 0 ms e voltava em 250 ms, uma piscada claro/escuro por queda, com risco para quem tem
    // fotossensibilidade. Depois que a live já tocou, a espera só aparece se a queda passar de 1 s, entra e sai devagar, e nunca troca de estado mais de
    // uma vez a cada 2 s; enquanto isso fica o último quadro. Antes do primeiro quadro, e no erro, a espera aparece na hora (não há quadro a segurar).
    const long AtrasoParaMostrarMs = 1000, EntradaMs = 600, SaidaMs = 450, IntervaloMinimoMs = 2000;
    bool _jaTocou, _mostrarAgendado, _esconderAgendado;
    long _mostradaEm = -IntervaloMinimoMs, _escondidaEm = -IntervaloMinimoMs;
    Java.Lang.Runnable? _mostrarEspera, _esconderEspera;

    static long Agora() => Android.OS.SystemClock.ElapsedRealtime();

    void AtualizarEspera(bool tocando, bool erro)
    {
        _mostrarEspera ??= new Java.Lang.Runnable(MostrarEspera);
        _esconderEspera ??= new Java.Lang.Runnable(EsconderEspera);
        if (tocando)
        {
            _jaTocou = true;
            if (_mostrarAgendado) { RemoveCallbacks(_mostrarEspera); _mostrarAgendado = false; }
            if (_espera.Visibility == ViewStates.Visible && !_esconderAgendado)
            {
                // só sai depois de ficar um tempo mínimo na tela: senão entrar e sair seguidos seriam uma piscada
                long resta = Math.Max(0, IntervaloMinimoMs - (Agora() - _mostradaEm));
                _esconderAgendado = true;
                PostDelayed(_esconderEspera, resta);
            }
        }
        else if (erro || !_jaTocou)
        {
            CancelarEspera();
            _espera.Animate()!.Cancel(); _espera.Alpha = 1; _espera.Visibility = ViewStates.Visible;
        }
        else
        {
            // reconectando depois de ter tocado: segura o último quadro
            if (_esconderAgendado) { RemoveCallbacks(_esconderEspera); _esconderAgendado = false; }
            if (_espera.Visibility == ViewStates.Visible)
            {
                if (_espera.Alpha < 1) _espera.Animate()!.Alpha(1).SetDuration(EntradaMs).Start();
            }
            else if (!_mostrarAgendado)
            {
                long resta = Math.Max(AtrasoParaMostrarMs, IntervaloMinimoMs - (Agora() - _escondidaEm));
                _mostrarAgendado = true;
                PostDelayed(_mostrarEspera, resta);
            }
        }
    }

    void CancelarEspera()
    {
        if (_mostrarAgendado) { RemoveCallbacks(_mostrarEspera); _mostrarAgendado = false; }
        if (_esconderAgendado) { RemoveCallbacks(_esconderEspera); _esconderAgendado = false; }
    }

    void MostrarEspera()
    {
        _mostrarAgendado = false;
        if (Peca.Fase == FaseDaPeca.Tocando) return;   // voltou a tocar a tempo: nem aparece
        _espera.Animate()!.Cancel();
        _espera.Alpha = 0;
        _espera.Visibility = ViewStates.Visible;
        _mostradaEm = Agora();
        _espera.Animate()!.Alpha(1).SetDuration(EntradaMs).Start();
        EsperaMudou?.Invoke(this);
    }

    void EsconderEspera()
    {
        _esconderAgendado = false;
        if (Peca.Fase != FaseDaPeca.Tocando) return;
        _espera.Animate()!.Alpha(0).SetDuration(SaidaMs).WithEndAction(new Java.Lang.Runnable(() =>
        {
            if (Peca.Fase != FaseDaPeca.Tocando) return;
            _espera.Visibility = ViewStates.Gone;
            _escondidaEm = Agora();
            EsperaMudou?.Invoke(this);
        })).Start();
    }

    protected override void OnDetachedFromWindow()
    {
        CancelarEspera();
        base.OnDetachedFromWindow();
    }

    /// <summary>Peça pequena (miniatura ou célula da grade): sem o Mumu, o detalhe e o aviso, e com texto e botões menores.</summary>
    void AjustarCompacta(int largura, int altura)
    {
        float dp = Context!.Resources!.DisplayMetrics!.Density;
        bool compacta = largura / dp < 320 || altura / dp < 220;
        int forma = !compacta ? 0 : altura / dp >= 150 ? 1 : 2;
        if (forma == _forma) return;
        _forma = forma;
        _compacta = compacta;
        _mumu.Visibility = _quem.Visibility = compacta ? ViewStates.Gone : ViewStates.Visible;
        // miniatura: só o ícone do som e um "×" menor (o nome cobria quase todo o vídeo; quem é a live aparece ao pôr em destaque)
        _nome.Visibility = compacta ? ViewStates.Gone : ViewStates.Visible;
        _rotulo.SetPadding(Tema.Dp(Context!, 2), 0, Tema.Dp(Context!, compacta ? 2 : 10), 0);
        _rotulo.LayoutParameters = new LayoutParams(compacta ? Tema.Dp(Context!, 36) : Tema.Ajusta, Tema.Ajusta, GravityFlags.Top | GravityFlags.Start) { LeftMargin = Tema.Dp(Context!, 6), TopMargin = Tema.Dp(Context!, 6) };
        int lado = Tema.Dp(Context!, compacta ? 24 : 32);
        if (_fechar.LayoutParameters is LayoutParams lpf) { lpf.Width = lpf.Height = lado; _fechar.LayoutParameters = lpf; }
        if (_jogo != null) _jogo.Visibility = compacta ? ViewStates.Gone : ViewStates.Visible;
        _linhaEstado.SetPadding(0, compacta ? 0 : Tema.Dp(Context, 20), 0, 0);
        _estado.SetTextSize(Android.Util.ComplexUnitType.Sp, compacta ? 12 : 15);
        _estado.Gravity = GravityFlags.Center;
        // com altura para isso, a peça pequena ainda dá um alvo de 48 dp; na miniatura não cabe
        int alvo = forma == 0 ? 52 : forma == 1 ? 48 : 30, folga = forma == 0 ? 20 : forma == 1 ? 14 : 8;
        foreach (var b in new[] { _botaoSair, _botaoDeNovo })
        {
            b.SetTextSize(Android.Util.ComplexUnitType.Sp, forma == 0 ? 16 : forma == 1 ? 14 : 12);
            b.SetMinHeight(Tema.Dp(Context, alvo));
            b.SetPadding(Tema.Dp(Context, folga), 0, Tema.Dp(Context, folga), 0);
        }
        _acoes.SetPadding(0, Tema.Dp(Context, compacta ? 4 : 20), 0, 0);
        Atualizar();
        EsperaMudou?.Invoke(this);
    }

    // antes de medir o que está dentro: mudar tamanho de texto e de botão já no meio do layout se perderia, e a espera ficaria fora do meio
    protected override void OnMeasure(int larguraSpec, int alturaSpec)
    {
        int w = MeasureSpec.GetSize(larguraSpec), h = MeasureSpec.GetSize(alturaSpec);
        if (w > 0 && h > 0) AjustarCompacta(w, h);
        base.OnMeasure(larguraSpec, alturaSpec);
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        Ajustar();
        PosicionarIndicador();
    }

    protected override void OnLayout(bool changed, int l, int t, int r, int b)
    {
        base.OnLayout(changed, l, t, r, b);
        if (changed) Post(SairDaBarra);   // mudar a visibilidade no meio do layout se perderia
        PosicionarIndicador();
    }

    public override WindowInsets? OnApplyWindowInsets(WindowInsets? insets)
    {
        var r = base.OnApplyWindowInsets(insets);
        PosicionarIndicador();
        return r;
    }

    /// <summary>
    /// Põe o aviso no canto de cima à direita da área visível do vídeo (dentro das barras pretas), a 8 dp da borda, somando as barras do sistema e o recorte
    /// da câmera onde a peça encosta na borda da tela. Usa só o deslocamento da view (sem novo layout), então pode rodar a cada layout.
    /// </summary>
    void PosicionarIndicador()
    {
        if (_indicador is not { Visibility: ViewStates.Visible } || Width <= 0 || Height <= 0) return;
        var c = Context!;
        float dp = c.Resources!.DisplayMetrics!.Density;
        bool pequena = Width / dp < 240;
        if (_indicadorPequeno != pequena) { _indicadorPequeno = pequena; _indicador.Tamanho(pequena); }
        _indicador.Limitar((int)(Width * 0.7f));
        // retângulo visível do vídeo, em coordenadas da moldura
        int vw = Width, vh = Height;
        if (_video?.LayoutParameters is { } lp && lp.Width > 0 && lp.Height > 0) (vw, vh) = (lp.Width, lp.Height);
        int esq = Math.Max(0, (Width - vw) / 2), topo = Math.Max(0, (Height - vh) / 2), dir = Math.Min(Width, (Width + vw) / 2);
        // barras do sistema e recorte: só pesam onde a peça encosta na borda da janela
        int insetTopo = 0, insetDir = 0;
        if (RootWindowInsets is { } wi && RootView is { } raiz)
        {
            int t, r;
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var i = wi.GetInsetsIgnoringVisibility(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                (t, r) = (i.Top, i.Right);
            }
            else
            {
#pragma warning disable CA1422
                (t, r) = (wi.SystemWindowInsetTop, wi.SystemWindowInsetRight);
#pragma warning restore CA1422
            }
            GetLocationInWindow(_local);
            insetTopo = Math.Max(0, t - _local[1] - topo);
            insetDir = Math.Max(0, r - (raiz.Width - (_local[0] + Width)) - (Width - dir));
        }
        int margem = Tema.Dp(c, 8), folga = Tema.Dp(c, pequena ? 19 : 12);   // a área de toque tem folga em volta da pílula
        int xFora = (_multi ? Tema.Dp(c, (_compacta ? 24 : 32) + 12) : 0);   // com mais de uma peça o "×" ocupa esse canto
        int y = topo + insetTopo + margem - folga;
        if (_abaixoDaBarra > 0)
        {
            GetLocationInWindow(_local);
            y = Math.Max(y, _abaixoDaBarra - _local[1] + margem - folga);
        }
        _indicador.TranslationX = -(Width - dir + insetDir + margem - folga + xFora);
        _indicador.TranslationY = y;
    }

    bool _indicadorPequeno;

    /// <summary>O tamanho do vídeo numa moldura de <paramref name="tw"/> por <paramref name="th"/>, pelo enquadramento escolhido. Sem tamanho conhecido, a moldura toda.</summary>
    (int W, int H) TamanhoNormal(int tw, int th)
    {
        int vw = Peca.VideoW, vh = Peca.VideoH;
        if (tw <= 0 || th <= 0 || vw <= 0 || vh <= 0) return (tw, th);
        double proporcao = Modo switch
        {
            Enquadramento.Widescreen => 16d / 9,
            Enquadramento.Classico => 4d / 3,
            Enquadramento.Ultrawide => 21d / 9,
            Enquadramento.Vertical => 9d / 16,
            Enquadramento.Personalizado when Personalizada is { } p => (double)p.Largura / p.Altura,
            Enquadramento.Preencher => (double)tw / th,
            _ => (double)vw / vh,
        };
        // No modo Ampliar, a Surface mantém a proporção e as bordas passam dos limites da janela.
        bool cabePelaAltura = proporcao <= (double)tw / th;
        bool usarAltura = Modo == Enquadramento.Ampliar ? !cabePelaAltura : cabePelaAltura;
        int w = usarAltura ? Math.Max(1, (int)Math.Round(th * proporcao)) : tw;
        int h = usarAltura ? th : Math.Max(1, (int)Math.Round(tw / proporcao));
        return (w, h);
    }

    (int W, int H) TamanhoDoVideo(int tw, int th)
    {
        var (w, h) = TamanhoNormal(tw, th);
        return Aproximada ? DisposicaoDoPlayer.Aproximar(w, h, th) : (w, h);
    }

    /// <summary>Onde acaba o vídeo (centralizado) numa moldura desse tamanho, contado do topo dela.</summary>
    public int FimDoVideo(int largura, int altura) => (altura + Math.Min(altura, TamanhoDoVideo(largura, altura).H)) / 2;

    /// <summary>O vídeo cabe na moldura mantendo a proporção do enquadramento escolhido (ou a do vídeo), sem esticar. Só a aproximação passa dos lados.</summary>
    public void Ajustar()
    {
        int tw = Width, th = Height;
        if (_video == null || tw <= 0 || th <= 0 || Peca.VideoW <= 0 || Peca.VideoH <= 0) return;
        var (w, h) = TamanhoDoVideo(tw, th);
        if (_video.LayoutParameters is not LayoutParams p2 || p2.Width != w || p2.Height != h)
        {
            var lp = new LayoutParams(w, h, GravityFlags.Center);
            _video.LayoutParameters = lp;
            if (_velho != null) _velho.LayoutParameters = new LayoutParams(w, h, GravityFlags.Center);
        }
    }
}
