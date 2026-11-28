using Android.App;
using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;

namespace Streemu.Proto.Ui;

/// <summary>
/// A tela "Apoiar" (a mesma ideia do app de PC, plano 035): a Mumu e o gato pondo uma moeda no pote, um balão com o recado e o botão que leva à página de apoio no
/// navegador. O app não mostra valor, Pix nem cartão: o site faz isso. Em pé: arte em cima, balão com o rabinho apontando para ela e o botão no rodapé (a zona do
/// polegar). Deitado: arte à esquerda, recado e botão à direita. Aqui só se monta a vista; a navegação, as animações e o clique ficam na <see cref="ApoiarActivity"/>.
/// </summary>
sealed class ApoiarTela
{
    // Os textos são os da tela do PC, palavra por palavra.
    public const string Recado = "Oi! O Streemu é feito por dois amigos, nas horas livres, e não tem anúncio. Se ele deixou suas jogatinas e sessões de filme melhores, você pode dar uma força para mantê-lo no ar.";
    public const string Assinatura = "— Mumu e Streemu";
    public const string TextoDoBotao = "Apoiar no site";
    public const string DescricaoDoBotao = "Apoiar o Streemu";
    public const string AvisoSemNavegador = "Não deu para abrir o navegador. Copie o endereço: streemu.com.br/apoie";
    public const string TextoCopiar = "Copiar link";
    public const string UrlApoio = "https://www.streemu.com.br/apoie";

    public required View Raiz { get; init; }
    public required View Voltar { get; init; }
    /// <summary>A arte inteira (a caixa que entra com fade e subida) e a imagem dentro dela (a que "respira").</summary>
    public required View ArteCaixa { get; init; }
    public required ImageView Arte { get; init; }
    public required View Balao { get; init; }
    public required View Rodape { get; init; }
    public required View Botao { get; init; }
    public required ImageView Coracao { get; init; }
    /// <summary>O aviso de "sem navegador" com o botão Copiar link; começa escondido.</summary>
    public required View Aviso { get; init; }
    public required View Copiar { get; init; }

    const int LarguraMaxDp = 520;

    public static ApoiarTela Montar(Activity a, bool paisagem)
    {
        var c = (Android.Content.Context)a;
        var raiz = Tema.Coluna(c);
        raiz.SetBackgroundColor(Tema.Fundo);
        Janela.AplicarMargens(raiz);

        // topo: voltar e título
        var topo = Tema.Linha(c);
        topo.SetPadding(Tema.Dp(c, 4), 0, Tema.Dp(c, 16), 0);
        var voltar = new FrameLayout(c) { Clickable = true, Focusable = true, ContentDescription = "Voltar" };
        voltar.Background = Tema.Tocavel(c, Tema.Fundo, 24);
        var seta = Tema.Icone(c, Resource.Drawable.ic_voltar, Tema.CorTexto);
        voltar.AddView(seta, new FrameLayout.LayoutParams(Tema.Dp(c, 24), Tema.Dp(c, 24), GravityFlags.Center));
        topo.AddView(voltar, Tema.Lp(Tema.Dp(c, 48), Tema.Dp(c, 48)));
        var titulo = Tema.Texto(c, "Apoiar", 20, negrito: true);
        titulo.SetPadding(Tema.Dp(c, 8), 0, 0, 0);
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) titulo.AccessibilityHeading = true;
        topo.AddView(titulo, Tema.Lp(Tema.Ajusta, Tema.Ajusta));
        raiz.AddView(topo, Tema.Lp(Tema.Cheio, Tema.Dp(c, 56)));

        DefinirPecas(c, paisagem, out var arteCaixa, out var arte, out var balao, out var rodape, out var botao, out var coracao, out var aviso, out var copiar);

        int m = Tema.Dp(c, 16);
        if (paisagem)
        {
            // arte à esquerda; à direita o recado e o botão, roláveis se o aparelho for baixo demais
            var linha = Tema.Linha(c, GravityFlags.Center);
            var esquerda = new FrameLayout(c);
            esquerda.SetPadding(m, 0, m / 2, m);
            arte.SetAdjustViewBounds(false);
            arteCaixa.LayoutParameters = new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio);
            ((FrameLayout)arteCaixa).SetClipChildren(false);
            esquerda.AddView(arteCaixa);
            linha.AddView(esquerda, Tema.Lp(0, Tema.Cheio, 1f));

            var col = Tema.Coluna(c);
            col.SetGravity(GravityFlags.CenterVertical);
            col.SetPadding(m / 2, 0, m, m);
            col.AddView(balao, Tema.Lp(Tema.Cheio, Tema.Ajusta));
            var lpR = Tema.Lp(Tema.Cheio, Tema.Ajusta);
            lpR.TopMargin = Tema.Dp(c, 16);
            col.AddView(rodape, lpR);
            linha.AddView(Rolagem(c, col), Tema.Lp(0, Tema.Cheio, 1.15f));
            raiz.AddView(linha, Tema.Lp(Tema.Cheio, 0, 1f));
        }
        else
        {
            // em pé: arte e balão rolam; o botão fica fixo embaixo, onde o polegar chega
            var col = Tema.Coluna(c);
            col.SetClipChildren(false);
            col.SetPadding(m, 0, m, m);
            col.AddView(arteCaixa, Tema.Lp(Tema.Cheio, Tema.Ajusta));
            var lpB = Tema.Lp(Tema.Cheio, Tema.Ajusta);
            lpB.TopMargin = Tema.Dp(c, 4);
            col.AddView(balao, lpB);
            raiz.AddView(Rolagem(c, Centrada(c, col)), Tema.Lp(Tema.Cheio, 0, 1f));

            rodape.SetPadding(m, Tema.Dp(c, 8), m, Tema.Dp(c, 16));
            raiz.AddView(Centrada(c, rodape), Tema.Lp(Tema.Cheio, Tema.Ajusta));
        }

        return new ApoiarTela { Raiz = raiz, Voltar = voltar, ArteCaixa = arteCaixa, Arte = arte, Balao = balao, Rodape = rodape, Botao = botao, Coracao = coracao, Aviso = aviso, Copiar = copiar };
    }

    static void DefinirPecas(Android.Content.Context c, bool paisagem, out View arteCaixa, out ImageView arte, out View balao, out View rodape,
                                    out View botao, out ImageView coracao, out View aviso, out View copiar)
    {
        // a arte: imagem única, proporcional; em pé limitada a 40% da altura da tela para o balão e o botão caberem sem rolar muito
        var caixa = new FrameLayout(c);
        caixa.SetClipChildren(false);
        arte = new ImageView(c);
        arte.SetImageResource(Resource.Drawable.mumu_apoio);
        arte.SetScaleType(ImageView.ScaleType.FitCenter);
        arte.ContentDescription = "Mumu e o gato do Streemu colocando uma moeda no pote";
        if (!paisagem)
        {
            arte.SetAdjustViewBounds(true);
            arte.SetMaxHeight((int)(c.Resources!.DisplayMetrics!.HeightPixels * 0.40f));
        }
        caixa.AddView(arte, new FrameLayout.LayoutParams(Tema.Cheio, paisagem ? Tema.Cheio : Tema.Ajusta));
        arteCaixa = caixa;

        balao = MontarBalao(c, paisagem);

        // o botão pílula: coração à esquerda, texto, link externo à direita
        var pilula = Tema.Linha(c, GravityFlags.Center);
        pilula.SetMinimumHeight(Tema.Dp(c, 56));
        pilula.SetPadding(Tema.Dp(c, 22), 0, Tema.Dp(c, 22), 0);
        pilula.Background = Tema.Tocavel(c, Tema.Destaque, 40);   // o raio passa da metade da altura: o Android limita à metade, e vira pílula
        pilula.Clickable = true; pilula.Focusable = true;
        pilula.ContentDescription = DescricaoDoBotao;
        coracao = Tema.Icone(c, Resource.Drawable.ic_coracao, Color.White, 22);
        coracao.ImportantForAccessibility = ImportantForAccessibility.No;
        pilula.AddView(coracao);
        var t = Tema.Texto(c, TextoDoBotao, 17, Color.White, negrito: true);
        t.ImportantForAccessibility = ImportantForAccessibility.No;
        t.SetPadding(Tema.Dp(c, 12), 0, Tema.Dp(c, 12), 0);
        pilula.AddView(t);
        var link = Tema.Icone(c, Resource.Drawable.ic_link_externo, Color.White, 18);
        link.ImportantForAccessibility = ImportantForAccessibility.No;
        pilula.AddView(link);
        botao = pilula;

        // sem navegador: o endereço para copiar
        var avisoCol = Tema.Coluna(c);
        avisoCol.Visibility = ViewStates.Gone;
        var txt = Tema.Texto(c, AvisoSemNavegador, 14, Tema.TextoApagado);
        txt.Gravity = GravityFlags.Center;
        txt.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        avisoCol.AddView(txt, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        var cp = Tema.Botao(c, TextoCopiar, principal: false);
        var lpC = Tema.Lp(Tema.Cheio, Tema.Ajusta);
        lpC.TopMargin = Tema.Dp(c, 10);
        avisoCol.AddView(cp, lpC);
        aviso = avisoCol; copiar = cp;

        var col = Tema.Coluna(c);
        col.AddView(pilula, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        var lpA = Tema.Lp(Tema.Cheio, Tema.Ajusta);
        lpA.TopMargin = Tema.Dp(c, 12);
        col.AddView(avisoCol, lpA);
        rodape = col;
    }

    /// <summary>O balão com o recado e a assinatura. O rabinho aponta para a Mumu: para cima em pé, para a esquerda deitado.</summary>
    static View MontarBalao(Android.Content.Context c, bool paisagem)
    {
        var b = new BalaoComBico(c, paisagem ? BalaoComBico.Lado.Esquerda : BalaoComBico.Lado.Cima);

        var texto = Tema.Texto(c, "", 17);
        texto.SetLineSpacing(0, 1.3f);
        var sb = new SpannableStringBuilder(Recado);
        sb.Append(' ');
        // um coraçãozinho roxo logo depois do ponto final, como no PC (no lugar do emoji, que sairia em preto e branco)
        int pos = sb.Length();
        sb.Append('￼');
        var d = c.GetDrawable(Resource.Drawable.ic_coracao)!.Mutate();
        d.SetTint(Tema.Destaque.ToArgb());
        int lado = Tema.Dp(c, 18);
        d.SetBounds(0, 0, lado, lado);
        sb.SetSpan(new ImageSpan(d, SpanAlign.Bottom), pos, pos + 1, SpanTypes.ExclusiveExclusive);
        texto.TextFormatted = sb;
        b.AddView(texto, Tema.Lp(Tema.Cheio, Tema.Ajusta));

        var ass = Tema.Texto(c, Assinatura, 24, Tema.DestaqueSuave);
        ass.SetTypeface(Tema.Manuscrita(), TypefaceStyle.Normal);
        ass.Gravity = GravityFlags.End;
        var lp = Tema.Lp(Tema.Cheio, Tema.Ajusta);
        lp.TopMargin = Tema.Dp(c, 12);
        b.AddView(ass, lp);
        return b;
    }

    static ScrollView Rolagem(Android.Content.Context c, View conteudo)
    {
        var r = new ScrollView(c) { FillViewport = true, VerticalScrollBarEnabled = false };
        r.SetClipChildren(false);
        r.AddView(conteudo);
        return r;
    }

    /// <summary>Em tela larga (tablet em pé) a coluna fica com largura de leitura, centralizada.</summary>
    static View Centrada(Android.Content.Context c, View coluna)
    {
        var envelope = Tema.Coluna(c);
        envelope.SetGravity(GravityFlags.CenterHorizontal);
        envelope.SetClipChildren(false);
        envelope.AddView(coluna, new LinearLayout.LayoutParams(Math.Min(Tema.Dp(c, LarguraMaxDp), c.Resources!.DisplayMetrics!.WidthPixels), Tema.Ajusta));
        return envelope;
    }
}

/// <summary>
/// Balão de fala: cantos arredondados e um rabinho que sai do lado de cima (apontando para a arte acima) ou da esquerda (arte ao lado). O contorno é um caminho só,
/// então a borda não tem emenda entre o corpo e o rabinho. Fundo e borda vêm do <see cref="Tema"/>.
/// </summary>
sealed class BalaoComBico : LinearLayout
{
    public enum Lado { Cima, Esquerda }

    readonly Lado _lado;
    readonly Paint _fundo = new(PaintFlags.AntiAlias);
    readonly Paint _borda = new(PaintFlags.AntiAlias);
    readonly Android.Graphics.Path _forma = new();
    readonly float _raio, _altBico, _largBico, _traco, _alturaDoBico;

    public BalaoComBico(Android.Content.Context c, Lado lado) : base(c)
    {
        _lado = lado;
        Orientation = Android.Widget.Orientation.Vertical;
        SetWillNotDraw(false);
        _raio = Tema.Dp(c, 20);
        _altBico = Tema.Dp(c, 14);
        _largBico = Tema.Dp(c, 26);
        _traco = Tema.Dp(c, 1);
        _alturaDoBico = Tema.Dp(c, 44);
        _fundo.SetStyle(Paint.Style.Fill);
        _fundo.Color = Tema.Cartao;
        _borda.SetStyle(Paint.Style.Stroke);
        _borda.StrokeWidth = _traco;
        _borda.StrokeJoin = Paint.Join.Round;
        _borda.Color = Tema.Borda;
        int h = Tema.Dp(c, 20), v = Tema.Dp(c, 18);
        SetPadding(h + (lado == Lado.Esquerda ? (int)_altBico : 0), v + (lado == Lado.Cima ? (int)_altBico : 0), h, v);
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        float s = _traco / 2f;
        float esq = s + (_lado == Lado.Esquerda ? _altBico : 0), topo = s + (_lado == Lado.Cima ? _altBico : 0), dir = w - s, baixo = h - s, r = _raio, d = r * 2;
        var p = _forma;
        p.Reset();
        p.MoveTo(esq + r, topo);
        if (_lado == Lado.Cima)
        {
            // o rabinho fica a cerca de um terço da largura: onde está o rosto da Mumu na arte
            float cx = Math.Clamp(esq + (dir - esq) * 0.32f, esq + r + _largBico / 2, dir - r - _largBico / 2);
            p.LineTo(cx - _largBico / 2, topo);
            p.LineTo(cx, s);
            p.LineTo(cx + _largBico / 2, topo);
        }
        p.LineTo(dir - r, topo);
        p.ArcTo(new RectF(dir - d, topo, dir, topo + d), 270, 90);
        p.LineTo(dir, baixo - r);
        p.ArcTo(new RectF(dir - d, baixo - d, dir, baixo), 0, 90);
        p.LineTo(esq + r, baixo);
        p.ArcTo(new RectF(esq, baixo - d, esq + d, baixo), 90, 90);
        if (_lado == Lado.Esquerda)
        {
            // o rabinho fica na parte de cima, perto do rosto da Mumu
            float cy = Math.Clamp(topo + _alturaDoBico, topo + r + _largBico / 2, baixo - r - _largBico / 2);
            p.LineTo(esq, cy + _largBico / 2);
            p.LineTo(s, cy);
            p.LineTo(esq, cy - _largBico / 2);
        }
        p.LineTo(esq, topo + r);
        p.ArcTo(new RectF(esq, topo, esq + d, topo + d), 180, 90);
        p.Close();
    }

    protected override void OnDraw(Canvas canvas)
    {
        canvas.DrawPath(_forma, _fundo);
        canvas.DrawPath(_forma, _borda);
        base.OnDraw(canvas);
    }
}
