using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Views.Accessibility;
using Android.Widget;
using Streemu.Net;
using Streemu.Ui.ReacoesNaTela;

namespace Streemu.Proto.Ui;

/// <summary>
/// As mensagens sobre o vídeo de uma live (spec 041), no canto de baixo à esquerda (ou, com <see cref="NoAlto"/>, logo abaixo do vídeo). Não pega toque. Quem manda no tempo é a <see cref="PilhaDeReacoes"/> (a mesma do Windows): só há trabalho por
/// quadro nos ~200 ms de entrar e sair; parada, um aviso para a hora de a próxima sair; vazia, nada roda. Só na thread da tela.
/// </summary>
sealed class CamadaDeReacoes : LinearLayout
{
    readonly PilhaDeReacoes _pilha = new(5, () => Sessao.Emotes);
    readonly List<(PilhaDeReacoes.Item Item, CartaoDeReacao Cartao)> _cartoes = [];
    readonly Java.Lang.Runnable _passo;
    readonly bool _animado;
    bool _ativa = true, _noAlto;

    public CamadaDeReacoes(Context c) : base(c)
    {
        _passo = new Java.Lang.Runnable(Passo);
        _animado = Tema.AnimacoesLigadas(c);
        Orientation = Android.Widget.Orientation.Vertical;
        SetGravity(GravityFlags.Bottom | GravityFlags.Start);
        LayoutDirection = Android.Views.LayoutDirection.Ltr;
        SetClipToPadding(false);
        int folga = Tema.Dp(c, 12);
        SetPadding(folga, folga, folga, folga);
        Visibility = ViewStates.Gone;
    }

    /// <summary>Miniatura, minitela ou mensagens escondidas: nada entra e o que havia some.</summary>
    public bool Ativa
    {
        get => _ativa;
        set { if (_ativa == value) return; _ativa = value; if (!value) Limpar(); }
    }

    /// <summary>Abaixo do vídeo as mensagens começam no alto da camada; sobre ele, ficam no pé.</summary>
    public bool NoAlto
    {
        set
        {
            if (_noAlto == value) return;
            _noAlto = value;
            SetGravity((value ? GravityFlags.Top : GravityFlags.Bottom) | GravityFlags.Start);
        }
    }

    public int Quantas => _pilha.Itens.Count;
    public IEnumerable<string> TextosAVista => _pilha.Itens.Select(i => i.Mensagem.Texto);
#if DEBUG && STREEMU_DEV
    public int EmotesAVista => _cartoes.Sum(x => x.Cartao.Emotes);
    public int QuadrosTrocados { get; private set; }
#endif

    public void Acrescentar(MensagemDeReacao m)
    {
        if (!_ativa || !IsAttachedToWindow) return;
        bool nova = _pilha.Acrescentar(m, Agora());
        Passo();
        if (!nova) return;   // a repetida só vira ×N no cartão: falar cada uma encheria a fila de quem usa leitor de tela
        // o leitor de tela diz só a nova. Região viva na camada relia as antigas a cada entrada e saída (visto no TalkBack do Android 16). Quem não quer ouvir usa o olho do campo
#pragma warning disable CA1422
        AnnounceForAccessibility($"{m.Nome}: {m.Texto}");
#pragma warning restore CA1422
    }

    public void Limpar()
    {
        RemoveCallbacks(_passo);
        _pilha.Limpar();
        _cartoes.Clear();
        RemoveAllViews();
        Visibility = ViewStates.Gone;
    }

    // chegou a imagem que faltava (ou o catálogo mudou): o que está à vista troca o código pela imagem
    void AoMudarEmotes() { foreach (var (_, cartao) in _cartoes) cartao.Reescrever(); }

    protected override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        ImagensDosEmotes.Mudaram += AoMudarEmotes;
    }

    static long Agora() => Android.OS.SystemClock.UptimeMillis();   // o mesmo relógio do PostDelayed

    void Passo()
    {
        RemoveCallbacks(_passo);
        long agora = Agora();
        int? proximo = _pilha.Avancar(agora);
        for (int i = _cartoes.Count - 1; i >= 0; i--)
            if (!_pilha.Itens.Contains(_cartoes[i].Item)) { RemoveView(_cartoes[i].Cartao); _cartoes.RemoveAt(i); }
        foreach (var item in _pilha.Itens)
        {
            var cartao = _cartoes.Find(x => x.Item == item).Cartao;
            if (cartao == null)
            {
                cartao = new CartaoDeReacao(Context!, item.Mensagem);
#if DEBUG && STREEMU_DEV
                cartao.AoTrocarQuadro = () => QuadrosTrocados++;
#endif
                _cartoes.Add((item, cartao));
                var lp = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
                lp.TopMargin = Tema.Dp(Context!, 6);
                AddView(cartao, lp);
            }
            cartao.Vezes(item.Vezes);
            double presenca = item.Presenca(agora);
            cartao.Alpha = _animado ? (float)presenca : agora < item.Sai ? 1 : 0;
        }
        Visibility = _cartoes.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
        if (proximo is not { } ms) return;
        if (ms == 0) PostOnAnimation(_passo); else PostDelayed(_passo, ms);
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        // a peça pequena mostra menos; com a letra grande do sistema cabe menos ainda
        float dp = h / Resources!.DisplayMetrics!.Density / Math.Max(1f, Resources.Configuration!.FontScale);
        _pilha.Maximo = dp < 150 ? 1 : dp < 260 ? 2 : dp < 420 ? 3 : 5;
    }

    // cada mensagem na sua altura inteira: a coluna do Android espreme a última no que sobrou, e a mais nova sairia cortada em vez de a mais antiga sair de vista
    protected override void MeasureChildWithMargins(View? child, int parentWidthMeasureSpec, int widthUsed, int parentHeightMeasureSpec, int heightUsed) =>
        base.MeasureChildWithMargins(child, parentWidthMeasureSpec, widthUsed, MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified), 0);

    // com o campo e o menu abertos sobra pouca altura: a que ficaria cortada em cima sai de vista, a mais antiga primeiro
    protected override void OnLayout(bool changed, int l, int t, int r, int b)
    {
        base.OnLayout(changed, l, t, r, b);
        // no alto, o que não cabe passaria do pé e sumiria a mais nova: sobe tudo, e quem sai é a mais antiga, como no pé
        if (_noAlto && ChildCount > 0 && GetChildAt(ChildCount - 1)!.Bottom - (b - t - PaddingBottom) is > 0 and var passou)
            for (int i = 0; i < ChildCount; i++) GetChildAt(i)!.OffsetTopAndBottom(-passou);
        for (int i = 0; i < ChildCount - 1; i++)
            if (GetChildAt(i) is { } cartao && cartao.Top < 0) cartao.Layout(cartao.Left, 0, cartao.Left, 0);
    }

    protected override void OnDetachedFromWindow()
    {
        ImagensDosEmotes.Mudaram -= AoMudarEmotes;
        Limpar();
        base.OnDetachedFromWindow();
    }
}

/// <summary>Uma mensagem: pílula escura translúcida nos dois temas (atrás há um vídeo), a foto ou a inicial, o nome na cor da pessoa e o texto com os emotes. Só emoji ou emote aparece grande.</summary>
sealed class CartaoDeReacao : LinearLayout
{
    readonly MensagemDeReacao _m;
    readonly TextoComEmotes _texto;
    readonly Color _cor;
    int _vezes;

    public CartaoDeReacao(Context c, MensagemDeReacao m) : base(c)
    {
        _m = m;
        _cor = CorDaPessoa(m.De);
        SetGravity(GravityFlags.CenterVertical);
        Background = Tema.Forma(c, Color.Argb(128, 0, 0, 0), 13);   // meio transparente: a live aparece atrás, e a sombra do texto segura a leitura
        SetPadding(Tema.Dp(c, 9), Tema.Dp(c, 6), Tema.Dp(c, 9), Tema.Dp(c, 6));
        var foto = new Avatar(c) { ImportantForAccessibility = ImportantForAccessibility.No };
        foto.Mostrar(m.De, m.Nome, Sessao.Avatar(m.De));
        AddView(foto, Tema.Lp(Tema.Dp(c, 24), Tema.Dp(c, 24)));
        ImportantForAccessibility = ImportantForAccessibility.Yes;
        _texto = new TextoComEmotes(c, Color.Rgb(250, 247, 252));
        _texto.Mexer(porMs: null);   // sobre o vídeo, enquanto estiver à vista
        _texto.ImportantForAccessibility = ImportantForAccessibility.No;
        _texto.SetPadding(Tema.Dp(c, 9), 0, 0, 0);
        _texto.SetShadowLayer(Tema.Dp(c, 2), 0, Tema.Dp(c, 1), Color.Argb(200, 0, 0, 0));
        _texto.SetMaxWidth(Math.Min(Tema.Dp(c, 340), (int)(c.Resources!.DisplayMetrics!.WidthPixels * 0.72)));
        _texto.SetMaxLines(5);
        _texto.Ellipsize = TextUtils.TruncateAt.End;
        AddView(_texto, Tema.Lp(Tema.Ajusta, Tema.Ajusta));
    }

    public void Vezes(int vezes)
    {
        if (_vezes == vezes) return;
        _vezes = vezes;
        Escrever(_texto, _m, vezes, _cor);
    }

    public void Reescrever() { if (_vezes > 0 && _m.Texto.Contains(':')) Escrever(_texto, _m, _vezes, _cor); }

#if DEBUG && STREEMU_DEV
    public int Emotes => _texto.Emotes;
    public System.Action? AoTrocarQuadro { set => _texto.AoTrocarQuadro = value; }
#endif

    // a descrição vai só no nó, e o texto sai da árvore: mudar qualquer um dos dois faz o TalkBack falar cada ×N quando o foco está no vídeo
    public override void OnInitializeAccessibilityNodeInfo(AccessibilityNodeInfo? info)
    {
        base.OnInitializeAccessibilityNodeInfo(info);
        if (info != null) info.ContentDescription = $"{_m.Nome}: {_m.Texto}" + (_vezes > 1 ? $", {_vezes} vezes" : "");
    }

    /// <summary>Nome na cor da pessoa, o texto (o código de cada emote vira imagem) e o ×N. As marcas isolam a direção: um nome em árabe não inverte a mensagem ao lado.</summary>
    public static void Escrever(TextoComEmotes onde, MensagemDeReacao m, int vezes, Color cor)
    {
        var emotes = Sessao.Emotes;
        bool falta = false;
        // quem ainda não tem a imagem mostra o código; perguntar já pede o que falta
        var pedacos = Reacoes.Partir(m.Texto, emotes, m.Ids).Select(p =>
        {
            var e = p.Emote is { } n ? emotes.Achar(n, m.Ids?.GetValueOrDefault(n)) : null;
            if (e != null && ImagensDosEmotes.Parado(onde.Resources!, e, Tema.Dp(onde.Context!, 28)) == null) { e = null; falta = true; }
            return (p.Texto, Emote: e);
        }).ToList();
        // um caractere só no lugar de cada código: com reticências, o Android não parte a imagem ao meio
        string nome = $"\u2068{m.Nome}\u2069  ", corpo = string.Concat(pedacos.Select(p => p.Emote == null ? p.Texto : "\uFFFC")), vez = vezes > 1 ? $"  ×{vezes}" : "";
        var s = new SpannableString(nome + corpo + vez);
        int fimDoTexto = nome.Length + corpo.Length;
        void Pintar(int de, int ate)
        {
            s.SetSpan(new ForegroundColorSpan(cor), de, ate, SpanTypes.ExclusiveExclusive);
            s.SetSpan(new StyleSpan(TypefaceStyle.Bold), de, ate, SpanTypes.ExclusiveExclusive);
        }
        Pintar(0, nome.Length);
        if (vez.Length > 0) Pintar(fimDoTexto, s.Length());
        bool grande = !falta && Reacoes.SoEmoji(m.Texto, emotes, m.Ids);
        if (grande) s.SetSpan(new RelativeSizeSpan(2f), nome.Length, fimDoTexto, SpanTypes.ExclusiveExclusive);
        onde.Esvaziar();
        int lado = Tema.Dp(onde.Context!, grande ? 56 : 28), i = nome.Length;
        foreach (var p in pedacos)
        {
            if (p.Emote is not { } emote) { i += p.Texto.Length; continue; }
            s.SetSpan(onde.Imagem(emote, lado), i, i + 1, SpanTypes.ExclusiveExclusive);
            i++;
        }
        onde.TextFormatted = s;
        onde.Ligar();
    }

    static readonly int[] NoEscuro = [0xFFB3C7, 0xFFD08A, 0xF4E48B, 0xB9E88F, 0x8FE6C4, 0x8FD9F5, 0xA9C1FF, 0xD9B6FF];
    static readonly int[] NoClaro = [0xA82A55, 0x8A5200, 0x6E5E00, 0x3B6B12, 0x0B6B50, 0x0C6285, 0x3350B0, 0x7440B5];

    /// <summary>A cor do nome: a que a pessoa escolheu no fichário, ou uma fixa pelo id, a mesma em todos os aparelhos e no PC (CartaoDeReacao.cs do Windows).</summary>
    public static Color CorDaPessoa(string id, bool claro = false)
    {
        if (NomeColorido.Solida(Sessao.Achar(id)?.Visual?.Cor, claro) is { } escolhida) return escolhida;
        uint soma = 2166136261;
        foreach (char ch in id) soma = unchecked((soma ^ ch) * 16777619);
        int rgb = (claro ? NoClaro : NoEscuro)[soma % (uint)NoEscuro.Length];
        return Color.Rgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
    }
}
