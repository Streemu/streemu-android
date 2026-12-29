using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Text.Style;
using Android.Util;
using Android.Views;
using Android.Widget;
using Streemu.Net;

namespace Streemu.Proto.Ui;

// O desenho dos emotes: no meio do texto (TextoComEmotes), sozinho num botão (BotaoDeEmote) e o relógio que os mexe. Cada quadro só invalida: o texto e o layout não são refeitos.

/// <summary>Quem desenha emote que se mexe.</summary>
interface IComEmotes
{
    View Vista { get; }
    /// <summary>Invalida se o quadro mudou e devolve em quantos ms olhar de novo; nulo = nada mais se mexe.</summary>
    long? Passo(long agora);
}

/// <summary>Um relógio só por janela (spec 060). Só roda com emote animado à vista: quem some (tela parada, view fora, camada inativa) sai dele pelo aviso de visibilidade.</summary>
static class RelogioDeEmotes
{
    sealed class DaJanela
    {
        public readonly HashSet<IComEmotes> Quem = [];
        public Java.Lang.Runnable Passo = null!;
    }

    // na grade são muitos ritmos diferentes: sem juntar os passos, cada um acordaria a tela na sua hora, com os vídeos rodando
    const int PassoMinimoMs = 33;
    static readonly Dictionary<View, DaJanela> _janelas = [];
    static readonly Dictionary<IComEmotes, View> _onde = [];

    public static void Entrar(IComEmotes quem)
    {
        if (quem.Vista.RootView is not { } raiz) return;
        if (_onde.TryGetValue(quem, out var antes) && antes != raiz) Sair(quem);
        if (!_janelas.TryGetValue(raiz, out var j))
        {
            _janelas[raiz] = j = new DaJanela();
            j.Passo = new Java.Lang.Runnable(() => Passo(raiz));
        }
        j.Quem.Add(quem);
        _onde[quem] = raiz;
        raiz.RemoveCallbacks(j.Passo);
        raiz.Post(j.Passo);
    }

    public static void Sair(IComEmotes quem)
    {
        if (!_onde.Remove(quem, out var raiz) || !_janelas.TryGetValue(raiz, out var j)) return;
        j.Quem.Remove(quem);
        if (j.Quem.Count > 0) return;
        raiz.RemoveCallbacks(j.Passo);
        _janelas.Remove(raiz);
    }

    static void Passo(View raiz)
    {
        if (!_janelas.TryGetValue(raiz, out var j)) return;
        long agora = SystemClock.UptimeMillis();
        long? proximo = null;
        foreach (var quem in j.Quem.ToList())
        {
            if (quem.Passo(agora) is not { } ms) Sair(quem);
            else if (proximo == null || ms < proximo) proximo = ms;
        }
        if (proximo is { } daqui && _janelas.ContainsKey(raiz)) raiz.PostDelayed(j.Passo, Math.Max(PassoMinimoMs, daqui));
    }

    /// <summary>O quadro de um emote <paramref name="passados"/> ms depois de começar; -1 = parado. <paramref name="porMs"/> nulo = enquanto à vista; senão, em voltas inteiras.</summary>
    public static int Quadro(Emote e, long passados, long? porMs)
    {
        if (!e.Animado || e.Ms <= 0) return -1;
        long volta = e.Quadros * (long)e.Ms;
        if (porMs is { } p && passados >= (p + volta - 1) / volta * volta) return -1;
        return (int)(passados / e.Ms % e.Quadros);
    }

    public static long AteMudar(Emote e, long passados) => e.Ms - passados % e.Ms;
}

/// <summary>O texto de uma mensagem com os emotes no meio. Começa parado; <see cref="Mexer"/> liga o movimento.</summary>
sealed class TextoComEmotes : TextView, IComEmotes
{
    readonly List<EmoteNoTexto> _emotes = [];
    readonly Rect _visivel = new();
    readonly bool _animacoes;
    long _desde;
    long? _porMs;
    bool _mexendo, _aVista;

#if DEBUG && STREEMU_DEV
    /// <summary>Só no sandbox de DEV: cada vez que um quadro diferente foi desenhado.</summary>
    public Action? AoTrocarQuadro;
#endif

    public TextoComEmotes(Context c, Color cor) : base(c)
    {
        _animacoes = Tema.AnimacoesLigadas(c);
        SetTextColor(cor);
        SetTextSize(ComplexUnitType.Sp, 15);
    }

    /// <summary>O que o leitor de tela diz no lugar das imagens; nulo = o próprio texto. Só no nó: trocar a descrição da view faria o TalkBack falar cada ×N.</summary>
    public string? Descricao { get; set; }

    public override void OnInitializeAccessibilityNodeInfo(Android.Views.Accessibility.AccessibilityNodeInfo? info)
    {
        base.OnInitializeAccessibilityNodeInfo(info);
        if (info != null && Descricao != null) info.ContentDescription = Descricao;
    }

    public View Vista => this;
    public int Emotes => _emotes.Count;

    /// <summary>Antes de montar um texto novo.</summary>
    public void Esvaziar() => _emotes.Clear();

    /// <summary>A imagem que entra no lugar de um caractere do texto.</summary>
    public ReplacementSpan Imagem(Emote emote, int lado)
    {
        var e = new EmoteNoTexto(this, emote, lado);
        _emotes.Add(e);
        return e;
    }

    /// <summary>Os animados se mexem a partir de agora por <paramref name="porMs"/> (nulo = enquanto estiverem à vista).</summary>
    public void Mexer(long? porMs)
    {
        (_desde, _porMs, _mexendo) = (SystemClock.UptimeMillis(), porMs, true);
        Ligar();
    }

    /// <summary>Entra no relógio ou sai dele, conforme o que há para mexer. Chamar depois de trocar o texto.</summary>
    public void Ligar()
    {
        if (_mexendo && _animacoes && _aVista && _emotes.Any(x => x.Qual.Animado)) RelogioDeEmotes.Entrar(this);
        else RelogioDeEmotes.Sair(this);
    }

    int QuadroAgora(Emote e) => _mexendo && _animacoes ? RelogioDeEmotes.Quadro(e, SystemClock.UptimeMillis() - _desde, _porMs) : -1;

    long? IComEmotes.Passo(long agora)
    {
        long passados = agora - _desde;
        long? proximo = null;
        bool mudou = false;
        foreach (var e in _emotes)
        {
            if (!e.Qual.Animado) continue;
            int quadro = ImagensDosEmotes.NaoVem(e.Qual, e.Lado) ? -1 : RelogioDeEmotes.Quadro(e.Qual, passados, _porMs);
            mudou |= quadro != e.Desenhado;
            if (quadro < 0) continue;
            long ms = RelogioDeEmotes.AteMudar(e.Qual, passados);
            if (proximo == null || ms < proximo) proximo = ms;
        }
        // o último desenho (o parado) vale também fora da tela: rolar a lista não redesenha a linha
        if (mudou && (proximo == null || GetGlobalVisibleRect(_visivel))) Invalidate();
        return proximo;
    }

    public override void OnVisibilityAggregated(bool isVisible)
    {
        base.OnVisibilityAggregated(isVisible);
        _aVista = isVisible;
        Ligar();
    }

    sealed class EmoteNoTexto(TextoComEmotes dono, Emote qual, int lado) : ReplacementSpan
    {
        static readonly Paint Pinta = new(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
        readonly int _folga = Tema.Dp(dono.Context!, 1);

        public Emote Qual => qual;
        public int Lado => lado;
        /// <summary>O quadro que está no desenho; -1 = o parado.</summary>
        public int Desenhado { get; private set; } = -1;

        // com reticências, o Android entrega o texto já cortado: ali é "…" (ou nada), e não a imagem
        static string? Cortado(Java.Lang.ICharSequence? texto, int i) => texto == null || texto.CharAt(i) == '￼' ? null : texto.CharAt(i).ToString();

        public override int GetSize(Paint paint, Java.Lang.ICharSequence? text, int start, int end, Paint.FontMetricsInt? fm)
        {
            if (Cortado(text, start) is { } resto) return (int)Math.Ceiling(paint.MeasureText(resto));
            if (fm != null)
            {
                // a linha cresce o bastante para a imagem ficar centrada nas letras
                var letras = paint.GetFontMetricsInt()!;
                int topo = (letras.Ascent + letras.Descent) / 2 - lado / 2;
                fm.Ascent = Math.Min(letras.Ascent, topo);
                fm.Top = Math.Min(letras.Top, fm.Ascent);
                fm.Descent = Math.Max(letras.Descent, topo + lado);
                fm.Bottom = Math.Max(letras.Bottom, fm.Descent);
            }
            return lado + _folga * 2;
        }

        public override void Draw(Canvas canvas, Java.Lang.ICharSequence? text, int start, int end, float x, int top, int y, int bottom, Paint paint)
        {
            if (Cortado(text, start) is { } resto) { canvas.DrawText(resto, x, y, paint); return; }
            int quadro = dono.QuadroAgora(qual);
            var imagem = quadro >= 0 ? ImagensDosEmotes.Quadro(dono.Resources!, qual, lado, quadro) : null;
            if (imagem == null) quadro = -1;
#if DEBUG && STREEMU_DEV
            if (quadro >= 0 && quadro != Desenhado) dono.AoTrocarQuadro?.Invoke();
#endif
            Desenhado = quadro;
            imagem ??= ImagensDosEmotes.Parado(dono.Resources!, qual, lado);
            if (imagem == null) return;
            float cima = y + (paint.Ascent() + paint.Descent()) / 2 - lado / 2f;
            using var onde = new RectF(x + _folga, cima, x + _folga + lado, cima + lado);
            canvas.DrawBitmap(imagem, null, onde, Pinta);
        }
    }
}

/// <summary>
/// Um emote sozinho num alvo de toque: a carinha do botão que abre o menu (parada) e cada um da grade. A grade diz quais se mexem (os à vista, até o teto); o resto se mexe sob o dedo ou o foco.
/// Sem imagem, um quadrado suave do mesmo tamanho, e nada pula quando ela chega.
/// </summary>
sealed class BotaoDeEmote : View, IComEmotes
{
    static readonly Paint Pinta = new(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
    readonly int _lado;
    readonly bool _animacoes;
    readonly Paint _vazio = new(PaintFlags.AntiAlias);
    readonly Rect _visivel = new();
    bool _anima, _aVista, _andando;
    long _desde;
    int _desenhado = -1;

    public BotaoDeEmote(Context c, int lado) : base(c)
    {
        _lado = LadoDosQuadros = lado;
        _animacoes = Tema.AnimacoesLigadas(c);
        _vazio.Color = Color.Argb(28, 128, 118, 150);
        Clickable = Focusable = true;
    }

    public Emote? Emote { get; private set; }

    /// <summary>O lado (px) dos quadros da animação; menor que o do desenho quando há muitos à vista, e o desenho estica.</summary>
    public int LadoDosQuadros { get; init; }

    /// <summary>Se este se mexe enquanto aparece (a grade controla o teto).</summary>
    public bool Anima
    {
        get => _anima;
        set { if (_anima == value) return; _anima = value; Ligar(); }
    }

    /// <summary>Célula reaproveitada ou catálogo novo.</summary>
    public void Definir(Emote? e)
    {
        if (e?.Id != Emote?.Id) _desenhado = -1;
        Emote = e;
        Ligar();
        Invalidate();
    }

    /// <summary>Chegou uma imagem: redesenha e, se agora há quadros, volta a se mexer.</summary>
    public void Refazer() { Ligar(); Invalidate(); }

    public View Vista => this;
    public override Java.Lang.ICharSequence? AccessibilityClassNameFormatted => new Java.Lang.String("android.widget.Button");

    bool Mexendo => _animacoes && _aVista && Emote is { Animado: true } && (_anima || Pressed || IsFocused);

    void Ligar()
    {
        bool mexe = Mexendo;
        if (mexe && !_andando) _desde = SystemClock.UptimeMillis();
        _andando = mexe;
        if (mexe) RelogioDeEmotes.Entrar(this);
        else { RelogioDeEmotes.Sair(this); if (_desenhado >= 0) Invalidate(); }
    }

    protected override void DrawableStateChanged()
    {
        base.DrawableStateChanged();
        Ligar();
    }

    int QuadroAgora() => _andando && Emote is { } e ? RelogioDeEmotes.Quadro(e, SystemClock.UptimeMillis() - _desde, null) : -1;

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (Emote is not { } e) return;
        int quadro = QuadroAgora();
        var imagem = quadro >= 0 ? ImagensDosEmotes.Quadro(Resources!, e, LadoDosQuadros, quadro) : null;
        _desenhado = imagem == null ? -1 : quadro;
        imagem ??= ImagensDosEmotes.Parado(Resources!, e, _lado);
        float x = (Width - _lado) / 2f, y = (Height - _lado) / 2f;
        using var onde = new RectF(x, y, x + _lado, y + _lado);
        if (imagem != null) { canvas.DrawBitmap(imagem, null, onde, Pinta); return; }
        float raio = _lado / 4f;
        onde.Inset(_lado / 14f, _lado / 14f);
        canvas.DrawRoundRect(onde, raio, raio, _vazio);
    }

    long? IComEmotes.Passo(long agora)
    {
        if (!_andando || Emote is not { } e || ImagensDosEmotes.NaoVem(e, LadoDosQuadros)) return null;
        long passados = agora - _desde;
        if (RelogioDeEmotes.Quadro(e, passados, null) != _desenhado && GetGlobalVisibleRect(_visivel)) Invalidate();
        return RelogioDeEmotes.AteMudar(e, passados);
    }

    public override void OnVisibilityAggregated(bool isVisible)
    {
        base.OnVisibilityAggregated(isVisible);
        _aVista = isVisible;
        Ligar();
    }
}
