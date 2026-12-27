using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;

namespace Streemu.Proto.Ui;

/// <summary>
/// A cor do nome de uma pessoa (a escolhida no fichário, que os amigos veem): as 6 cores do catálogo do Windows (lilás sólido; roxo, rosa e dourado em degradê horizontal;
/// preto-branco e cromo-gelo em degradê vertical de 5 paradas), na variante do tema de agora. Cor que o app não conhece não muda nada.
/// </summary>
static class NomeColorido
{
    record Degrade(Color EsqClaro, Color DirClaro, Color EsqEscuro, Color DirEscuro);

    static Color Rgb(int r, int g, int b) => Color.Rgb(r, g, b);
    static Color Hex(int rgb) => Color.Rgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    static readonly Color LilasClaro = Rgb(118, 64, 214), LilasEscuro = Rgb(184, 150, 255);

    static readonly Dictionary<string, Degrade> Degrades = new()
    {
        ["roxo-degrade"] = new(Rgb(56, 60, 200), Rgb(150, 30, 160), Rgb(146, 168, 255), Rgb(240, 140, 255)),
        ["rosa-degrade"] = new(Rgb(184, 12, 92), Rgb(178, 60, 20), Rgb(255, 120, 196), Rgb(255, 176, 136)),
        ["dourado-degrade"] = new(Rgb(164, 66, 0), Rgb(116, 96, 0), Rgb(255, 160, 60), Rgb(250, 230, 100)),
    };

    /// <summary>Cromo: posição (0 = topo da altura das letras, 1 = base) e cor, por tema. O corte seco do horizonte fica em 0,50-0,51.</summary>
    static readonly float[] PosicoesDoCromo = [0f, .50f, .51f, .75f, 1f];
    static readonly Dictionary<string, (int[] Claro, int[] Escuro)> Cromos = new()
    {
        ["preto-branco"] = ([0x5E6672, 0x7A828E, 0x121418, 0x2E333C, 0x5E6674], [0xFFFFFF, 0xE4E8EE, 0x7C828D, 0xA9B1BE, 0xEEF1F5]),
        ["cromo-gelo"] = ([0x506280, 0x6F82A2, 0x0B1220, 0x263C5E, 0x4C6590], [0xF6FAFF, 0xD7E3F2, 0x6F82A6, 0x9FBCDD, 0xE8F4FF]),
    };

    /// <summary>Uma cor só, para onde o degradê não cabe (o nome no meio de uma mensagem): a do começo do degradê. Nulo = cor desconhecida ou nenhuma.</summary>
    public static Color? Solida(string? cor, bool claro) => cor switch
    {
        null => null,
        "lilas" => claro ? LilasClaro : LilasEscuro,
        _ when Degrades.TryGetValue(cor, out var d) => claro ? d.EsqClaro : d.EsqEscuro,
        _ when Cromos.TryGetValue(cor, out var c) => Hex((claro ? c.Claro : c.Escuro)[0]),
        _ => null,
    };

    /// <summary>
    /// Pinta o texto do <paramref name="t"/> com a cor <paramref name="cor"/>. O degradê é medido pelo texto que de fato aparece (largura da linha depois do layout, com reticências e centralização),
    /// então começa onde o texto começa. Nada anima. Ex.: <c>NomeColorido.Aplicar(nome, vis?.Cor)</c>
    /// </summary>
    public static void Aplicar(TextView t, string? cor)
    {
        if (cor == null) return;
        bool claro = Tema.Atual.Claro;
        if (cor == "lilas") { t.SetTextColor(claro ? LilasClaro : LilasEscuro); return; }
        int[]? cores = null; float[]? posicoes = null; bool vertical = false;
        if (Degrades.TryGetValue(cor, out var d))
            cores = claro ? [d.EsqClaro.ToArgb(), d.DirClaro.ToArgb()] : [d.EsqEscuro.ToArgb(), d.DirEscuro.ToArgb()];
        else if (Cromos.TryGetValue(cor, out var c))
        {
            cores = (claro ? c.Claro : c.Escuro).Select(x => Hex(x).ToArgb()).ToArray();
            posicoes = PosicoesDoCromo; vertical = true;
        }
        if (cores != null) PintarDegrade(t, cores, posicoes, vertical);
    }

    /// <summary>Um degradê medido pelo texto que de fato aparece (serve também aos efeitos do nome, <see cref="NomeEnfeitado"/>).</summary>
    public static void PintarDegrade(TextView t, int[] cores, float[]? posicoes, bool vertical)
    {
        t.SetTextColor(new Color(cores[0]));
        float x0 = float.NaN, x1 = 0, y0 = 0, y1 = 0;
        void Ajustar()
        {
            var texto = t.Text ?? ""; var paint = t.Paint!;
            if (texto.Length == 0) return;
            var layout = t.Layout;
            float esquerda = 0, largura = paint.MeasureText(texto), baseline = -paint.Ascent();
            if (layout != null && layout.LineCount > 0)
            {
                esquerda = layout.GetLineLeft(0);
                largura = layout.GetLineWidth(0);
                baseline = layout.GetLineBaseline(0);
            }
            if (largura < 1f) return;
            float ny0 = baseline + paint.Ascent(), ny1 = baseline + paint.Descent();
            if (esquerda == x0 && esquerda + largura == x1 && ny0 == y0 && ny1 == y1) return;
            x0 = esquerda; x1 = esquerda + largura; y0 = ny0; y1 = ny1;
            paint.SetShader(vertical
                ? new LinearGradient(x0, y0, x0, y1, cores, posicoes, Shader.TileMode.Clamp!)
                : new LinearGradient(x0, 0, x1, 0, cores, null, Shader.TileMode.Clamp!));
            t.Invalidate();
        }
        Ajustar();
        t.LayoutChange += (_, _) => Ajustar();
    }
}

/// <summary>As 17 molduras de 128 px (<c>drawable-nodpi/moldura_&lt;faixa&gt;_&lt;n&gt;.png</c>), decodificadas uma vez cada.</summary>
static class MolduraDaInsignia
{
    static readonly Dictionary<string, int> Recursos = new()
    {
        ["cobre-1"] = Resource.Drawable.moldura_cobre_1, ["cobre-2"] = Resource.Drawable.moldura_cobre_2, ["cobre-3"] = Resource.Drawable.moldura_cobre_3, ["cobre-4"] = Resource.Drawable.moldura_cobre_4,
        ["prata-1"] = Resource.Drawable.moldura_prata_1, ["prata-2"] = Resource.Drawable.moldura_prata_2, ["prata-3"] = Resource.Drawable.moldura_prata_3, ["prata-4"] = Resource.Drawable.moldura_prata_4,
        ["ouro-1"] = Resource.Drawable.moldura_ouro_1, ["ouro-2"] = Resource.Drawable.moldura_ouro_2, ["ouro-3"] = Resource.Drawable.moldura_ouro_3, ["ouro-4"] = Resource.Drawable.moldura_ouro_4,
        ["ametista-1"] = Resource.Drawable.moldura_ametista_1, ["ametista-2"] = Resource.Drawable.moldura_ametista_2, ["ametista-3"] = Resource.Drawable.moldura_ametista_3, ["ametista-4"] = Resource.Drawable.moldura_ametista_4,
        ["lendario-1"] = Resource.Drawable.moldura_lendario_1,
    };
    static readonly Dictionary<string, Bitmap?> Prontas = new();

    public static Bitmap? Obter(Context c, string faixa, int n)
    {
        var chave = faixa + "-" + n;
        if (!Recursos.TryGetValue(chave, out var recurso)) return null;
        lock (Prontas)
        {
            if (Prontas.TryGetValue(chave, out var pronta)) return pronta;
            return Prontas[chave] = BitmapFactory.DecodeResource(c.Resources, recurso, new BitmapFactory.Options { InScaled = false });
        }
    }
}

/// <summary>
/// O rosto da insígnia em uso com a moldura por fora, parado (nenhuma animação). Quadrado composto: a arte ocupa 28/36 do lado quando há moldura (sem moldura ocupa tudo) e a moldura vai por cima.
/// Sem a arte ainda (o pacote chega em segundo plano) não desenha nada, mas o espaço é o mesmo: o layout não pula quando ela chega. Ex.: <c>rosto.Definir("mumu-pipoca", 7, null)</c>
/// </summary>
sealed class RostoDaInsignia : View
{
    readonly Paint _pinta = new(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
    string? _id, _conta;
    int _nivel;

    public RostoDaInsignia(Context c) : base(c) { ImportantForAccessibility = ImportantForAccessibility.No; }

    /// <summary>A insígnia (<paramref name="conta"/> = o amigo dono, nulo se é a própria) e o nível da moldura (0 = sem moldura).</summary>
    public void Definir(string? id, int nivelDaMoldura, string? conta)
    {
        _id = VisualPublico.IdValido(id); _nivel = Math.Max(0, nivelDaMoldura); _conta = conta;
        if (_id != null && RostosDoApp.Obter(_id) == null) RostosDoApp.Pedir(Context!, _id, _conta, this);
        Invalidate();
    }

    /// <summary>A arte chegou (ou já estava): redesenha.</summary>
    public void Atualizar() => Invalidate();

    protected override void OnDraw(Canvas canvas)
    {
        if (_id == null || RostosDoApp.Obter(_id) is not { } arte) return;
        int lado = Math.Min(Width, Height);
        if (lado <= 0) return;
        float ox = (Width - lado) / 2f, oy = (Height - lado) / 2f;
        var faixa = VisualPublico.FaixaDoNivel(_nivel);
        var moldura = faixa is { } f ? MolduraDaInsignia.Obter(Context!, f.Faixa, f.N) : null;
        float lArte = moldura != null ? lado * 28f / 36f : lado, folga = (lado - lArte) / 2f;
        canvas.DrawBitmap(arte, null, new RectF(ox + folga, oy + folga, ox + folga + lArte, oy + folga + lArte), _pinta);
        if (moldura != null) canvas.DrawBitmap(moldura, null, new RectF(ox, oy, ox + lado, oy + lado), _pinta);
    }

    /// <summary>
    /// O rosto dentro de uma área tocável (de 44 a 48 dp, pelo layout de quem chama) que abre a insígnia: o rosto de <paramref name="ladoDp"/> fica no centro.
    /// O tamanho da área é o <c>LayoutParams</c> que quem chama der; a área é transparente e só existe para o toque.
    /// </summary>
    public static FrameLayout Tocavel(Context c, string id, int nivelDaMoldura, string? conta, int ladoDp, string descricao, Action<string, string?>? abrir)
    {
        var area = new FrameLayout(c);
        var rosto = new RostoDaInsignia(c);
        rosto.Definir(id, nivelDaMoldura, conta);
        area.AddView(rosto, new FrameLayout.LayoutParams(Tema.Dp(c, ladoDp), Tema.Dp(c, ladoDp), GravityFlags.Center));
        area.ContentDescription = descricao;
        if (abrir != null)
        {
            area.Background = Tema.Tocavel(c, Color.Transparent, 22);
            area.Clickable = true;
            area.Click += (_, _) => abrir(id, conta);
        }
        return area;
    }
}

/// <summary>
/// O nome com o rosto logo depois dele: o rosto tem o espaço dele primeiro e o nome ocupa o que sobra (reticências), então o rosto nunca é empurrado para fora.
/// Uma linha só; a altura é a do maior dos dois.
/// </summary>
sealed class NomeComRosto : ViewGroup
{
    readonly View _nome, _rosto;

    public NomeComRosto(Context c, View nome, View rosto, int larguraDoRostoPx, int alturaDoRostoPx) : base(c)
    {
        _nome = nome; _rosto = rosto;
        AddView(nome, new LayoutParams(Tema.Ajusta, Tema.Ajusta));
        AddView(rosto, new LayoutParams(larguraDoRostoPx, alturaDoRostoPx));
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        var modo = MeasureSpec.GetMode(widthMeasureSpec); int disponivel = MeasureSpec.GetSize(widthMeasureSpec);
        _rosto.Measure(MeasureSpec.MakeMeasureSpec(_rosto.LayoutParameters!.Width, MeasureSpecMode.Exactly), MeasureSpec.MakeMeasureSpec(_rosto.LayoutParameters!.Height, MeasureSpecMode.Exactly));
        int resto = modo == MeasureSpecMode.Unspecified ? 0 : Math.Max(0, disponivel - _rosto.MeasuredWidth);
        _nome.Measure(MeasureSpec.MakeMeasureSpec(resto, modo == MeasureSpecMode.Unspecified ? MeasureSpecMode.Unspecified : MeasureSpecMode.AtMost), MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
        int largura = _nome.MeasuredWidth + _rosto.MeasuredWidth, altura = Math.Max(_nome.MeasuredHeight, _rosto.MeasuredHeight);
        SetMeasuredDimension(ResolveSize(largura, widthMeasureSpec), ResolveSize(altura, heightMeasureSpec));
    }

    protected override void OnLayout(bool changed, int l, int t, int r, int b)
    {
        int h = b - t;
        int yNome = (h - _nome.MeasuredHeight) / 2, yRosto = (h - _rosto.MeasuredHeight) / 2;
        _nome.Layout(0, yNome, _nome.MeasuredWidth, yNome + _nome.MeasuredHeight);
        _rosto.Layout(_nome.MeasuredWidth, yRosto, _nome.MeasuredWidth + _rosto.MeasuredWidth, yRosto + _rosto.MeasuredHeight);
    }
}
