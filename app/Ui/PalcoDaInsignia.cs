using Android.Animation;
using Android.App;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Streemu.Proto.Player;

namespace Streemu.Proto.Ui;

/// <summary>
/// As peças comuns da insígnia em tela cheia (<see cref="RevelacaoDeCartas"/> e <see cref="CartaGrande"/>): a janela, o fundo com a luz e o halo da raridade, o verso, o selo e o botão de fechar.
/// Tudo parado: nada de desfoque nem animação sem fim (há quem seja sensível a luz que pisca). As contas moram em <see cref="ContasDaInsignia"/>.
/// Uso: <c>var raiz = PalcoDaInsignia.Raiz(tela, out var luzes); var d = new PalcoDaInsignia.TelaCheia(tela); PalcoDaInsignia.Exibir(d, raiz, comMotor);</c>
/// </summary>
static class PalcoDaInsignia
{
    const int TopoDp = 64, ColunaDp = 340, LadoMinimoDp = 132, LadoMaximoDp = 440, FolgaDp = 10;
    /// <summary>A largura máxima do painel e dos botões: em tablet eles não esticam de ponta a ponta.</summary>
    public const int LarguraDoPainelDp = 480;

    /// <summary>A janela em tela cheia; o voltar passa primeiro por quem abriu (o zoom).</summary>
    internal sealed class TelaCheia : Dialog
    {
        readonly Activity _tela;
        readonly Func<bool>? _voltar;
        Android.Content.PM.ScreenOrientation _antes;
        public TelaCheia(Activity tela, Func<bool>? voltar = null) : base(tela, Android.Resource.Style.ThemeTranslucentNoTitleBar) { _tela = tela; _voltar = voltar; }
        // inclinar o celular é o gesto desta tela: sem travar, a rotação automática recriava a Activity e fechava a insígnia no meio
        protected override void OnStart() { base.OnStart(); _antes = _tela.RequestedOrientation is var o && o == Android.Content.PM.ScreenOrientation.Locked ? Android.Content.PM.ScreenOrientation.Unspecified : o; _tela.RequestedOrientation = Android.Content.PM.ScreenOrientation.Locked; }
        protected override void OnStop() { base.OnStop(); if (!_tela.IsDestroyed) _tela.RequestedOrientation = _antes; }
#pragma warning disable CS0672, CA1422 // o Dialog registra ele mesmo o voltar preditivo (Android 13+) e chega aqui em todas as versões
        public override void OnBackPressed() { if (_voltar?.Invoke() != true) base.OnBackPressed(); }
#pragma warning restore CS0672, CA1422
    }

    public static Color Cor(int rgb) => new((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
    static int Rgb(Color c) => c.R << 16 | c.G << 8 | c.B;

    /// <summary>A raiz da tela: opaca (o fichário não aparece por trás), dentro das barras do sistema, com as luzes no fundo dela.</summary>
    public static FrameLayout Raiz(Activity tela, out Luzes luzes)
    {
        var raiz = new FrameLayout(tela);
        raiz.SetFitsSystemWindows(true);
        luzes = new Luzes();
        raiz.Background = luzes.Desenho;
        return raiz;
    }

    public static void Exibir(Dialog dialogo, View raiz, bool comMotor)
    {
        dialogo.SetContentView(raiz);
        var janela = dialogo.Window!;
        janela.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
#pragma warning disable CA1422
            janela.AddFlags(WindowManagerFlags.DrawsSystemBarBackgrounds);
            janela.SetStatusBarColor(Tema.Fundo);
            janela.SetNavigationBarColor(Tema.Fundo);
#pragma warning restore CA1422
        }
        if (comMotor) CadenciaDoMotor(janela);
        dialogo.Show();
        janela.SetLayout(Tema.Cheio, Tema.Cheio);
        Janela.IconesDasBarras(janela, Tema.Atual.Claro);
    }

    /// <summary>O motor anima no ritmo da tela: a 120 Hz a insígnia inclinando esquentava o celular até o Android reduzir a velocidade, e aí engasgava. O pedido é desta janela e some com ela.</summary>
    public static void CadenciaDoMotor(Window janela)
    {
        if (CartaDoMotor.QuadrosPorSegundo <= 0 || janela.Attributes is not { } a || a.PreferredRefreshRate == CartaDoMotor.QuadrosPorSegundo) return;
        a.PreferredRefreshRate = CartaDoMotor.QuadrosPorSegundo;
        janela.Attributes = a;
    }

    /// <summary>O "×" no canto de cima, já posto na <paramref name="raiz"/>.</summary>
    public static void BotaoDeFechar(Activity tela, FrameLayout raiz, Action fechar)
    {
        var x = Tema.Icone(tela, Resource.Drawable.ic_fechar, Tema.CorTexto);
        x.SetScaleType(ImageView.ScaleType.CenterInside);
        x.Background = Tema.Tocavel(tela, Tema.Cartao, 24, Tema.Borda);
        x.ContentDescription = "Fechar"; x.Clickable = true; x.Focusable = true;
        x.Click += (_, _) => fechar();
        raiz.AddView(x, new FrameLayout.LayoutParams(Tema.Dp(tela, 48), Tema.Dp(tela, 48), GravityFlags.Top | GravityFlags.Right) { TopMargin = Tema.Dp(tela, 8), RightMargin = Tema.Dp(tela, 12) });
    }

    /// <summary>"Tamanho normal", no pé da <paramref name="raiz"/>, escondido até haver zoom.</summary>
    public static TextView BotaoDeTamanhoNormal(Activity tela, FrameLayout raiz, Action voltar)
    {
        var normal = Tema.Botao(tela, "Tamanho normal", principal: false);
        normal.Visibility = ViewStates.Gone;
        normal.Click += (_, _) => voltar();
        raiz.AddView(normal, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Bottom | GravityFlags.CenterHorizontal) { BottomMargin = Tema.Dp(tela, 24) });
        return normal;
    }

    /// <summary>A área útil da raiz (sem as barras), em px.</summary>
    public static (int Largura, int Altura) Area(View raiz) => (raiz.Width - raiz.PaddingLeft - raiz.PaddingRight, raiz.Height - raiz.PaddingTop - raiz.PaddingBottom);

    public static int Coluna(Activity tela, int largura, int altura) => ContasDaInsignia.Coluna(largura, altura, Tema.Dp(tela, ColunaDp));

    public static ArranjoDaInsignia Arranjar(Activity tela, int largura, int altura, int texto, int rodape) =>
        ContasDaInsignia.Arranjar(largura, altura, texto, rodape, Tema.Dp(tela, TopoDp), Tema.Dp(tela, FolgaDp), Tema.Dp(tela, LadoMinimoDp), Tema.Dp(tela, LadoMaximoDp), Tema.Dp(tela, ColunaDp));

    public static void Posicionar(View v, Ret r) =>
        v.LayoutParameters = new FrameLayout.LayoutParams(r.W, r.H, GravityFlags.Top | GravityFlags.Left) { LeftMargin = r.X, TopMargin = r.Y };

    /// <summary>A altura que a vista pede nesta largura.</summary>
    public static int AlturaNatural(View v, int largura)
    {
        v.Measure(View.MeasureSpec.MakeMeasureSpec(largura, MeasureSpecMode.Exactly), View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
        return v.MeasuredHeight;
    }

    /// <summary>Dois botões lado a lado cabem na largura? Com letra grande ou tela estreita, um embaixo do outro.</summary>
    public static bool Empilhar(Activity tela, TextView botao, int largura, params string[] rotulos) =>
        rotulos.Max(r => botao.Paint!.MeasureText(r)) + Tema.Dp(tela, 40) > (largura - Tema.Dp(tela, 12)) / 2;

    public static TextView Selo(Activity tela) => Tema.Selo(tela, "", Color.Transparent);

    public static void VestirSelo(TextView selo, string raridade)
    {
        var p = Tema.Atual;
        selo.Text = CartaGrande.Rotulo(raridade);
        selo.Background = Tema.Forma(selo.Context!, Cor(ContasDaInsignia.FundoDoSelo(raridade, p.Claro, Rgb(p.Fundo))), 40);
        selo.SetTextColor(Cor(ContasDaInsignia.TextoDoSelo(raridade, p.Claro, Rgb(p.Fundo), Rgb(p.CorTexto))));
    }

    /// <summary>O verso de tecido ameixa, igual para toda raridade (não entrega o que vem). O remendo com a silhueta da Mumu é o primeiro filho; <see cref="MedirVerso"/> dá o tamanho dele.</summary>
    public static FrameLayout Verso(Activity tela)
    {
        var tecido = new GradientDrawable(GradientDrawable.Orientation.TopBottom!, new int[] { Cor(0x5A3D6E).ToArgb(), Cor(0x3E2A4F).ToArgb() });
        tecido.SetCornerRadius(Tema.Dp(tela, 16));
        var verso = new FrameLayout(tela) { Background = Tema.Costurado(tela, tecido, 16, Color.Argb(89, 255, 255, 255), 6) };
        // a arte é um círculo cheio: num remendo costurado ela parece bordada no tecido, e não um recorte solto
        var remendo = new FrameLayout(tela) { Background = Tema.Costurado(tela, Tema.Forma(tela, Color.Argb(26, 255, 255, 255), 400), 400, Color.Argb(89, 255, 255, 255), 5), ClipToOutline = true };
        var mumu = new ImageView(tela) { ImportantForAccessibility = ImportantForAccessibility.No };
        mumu.SetImageResource(Resource.Drawable.verso_mumu);
        // um tom claro só, com a opacidade tirada da luz do desenho (~0,2 no mais claro): pintar chapado viraria um disco, porque a arte é um círculo cheio
        mumu.SetColorFilter(new ColorMatrixColorFilter(new float[] { 0, 0, 0, 0, 0xF6, 0, 0, 0, 0, 0xEE, 0, 0, 0, 0, 0xF4, 0.068f, 0.229f, 0.023f, 0, -20 }));
        remendo.AddView(mumu, new FrameLayout.LayoutParams(0, 0, GravityFlags.Center));
        verso.AddView(remendo, new FrameLayout.LayoutParams(0, 0, GravityFlags.Center));
        return verso;
    }

    public static void MedirVerso(FrameLayout verso, int lado)
    {
        var remendo = (FrameLayout)verso.GetChildAt(0)!;
        int fora = lado * 50 / 100, dentro = lado * 58 / 100;   // a arte passa do remendo, que a corta redonda: ela tem as laterais retas
        remendo.LayoutParameters = new FrameLayout.LayoutParams(fora, fora, GravityFlags.Center);
        remendo.GetChildAt(0)!.LayoutParameters = new FrameLayout.LayoutParams(dentro, dentro, GravityFlags.Center);
    }

    /// <summary>O fundo da tela: a cor do tema, a luz quente atrás da insígnia e o halo da raridade, que sobe uma vez e fica parado.</summary>
    internal sealed class Luzes
    {
        readonly GradientDrawable _luz = Radial(), _halo = Radial();
        ValueAnimator? _subindo;

        public Drawable Desenho { get; }

        public Luzes()
        {
            Color luz = Tema.Atual.Luz;
            Pintar(_luz, luz, luz.A);
            _halo.SetAlpha(0);
            Desenho = new LayerDrawable(new Drawable[] { new ColorDrawable(Tema.Fundo), _luz, _halo });
        }

        static GradientDrawable Radial()
        {
            var g = new GradientDrawable();
            g.SetGradientType(GradientType.RadialGradient);
            return g;
        }

        static void Pintar(GradientDrawable g, Color c, int alfa) =>
            g.SetColors(new int[] { Color.Argb(alfa, c.R, c.G, c.B).ToArgb(), Color.Argb(alfa / 2, c.R, c.G, c.B).ToArgb(), Color.Argb(0, c.R, c.G, c.B).ToArgb() });

        /// <summary>Põe a luz e o halo atrás da <paramref name="carta"/> (px da área útil da <paramref name="raiz"/>).</summary>
        public void Centrar(View raiz, Ret carta)
        {
            float w = Math.Max(1, raiz.Width), h = Math.Max(1, raiz.Height);
            float x = (raiz.PaddingLeft + carta.X + carta.W / 2f) / w, y = (raiz.PaddingTop + carta.Y + carta.H / 2f) / h;
            _luz.SetGradientCenter(x, y); _luz.SetGradientRadius(Math.Max(w, h) * 0.55f);
            _halo.SetGradientCenter(x, y); _halo.SetGradientRadius(Math.Max(1, carta.H * 0.85f));
        }

        public void Halo(string? raridade, bool animar)
        {
            SemHalo();
            Pintar(_halo, Cor(ContasDaInsignia.CorDaRaridade(raridade, Tema.Atual.Claro)), ContasDaInsignia.AlfaDoHalo(raridade));
            if (!animar) { _halo.SetAlpha(255); return; }
            _subindo = ValueAnimator.OfInt(0, 255)!;
            _subindo.SetDuration(300);
            _subindo.Update += (_, e) => _halo.SetAlpha((int)e.Animation!.AnimatedValue!);
            _subindo.Start();
        }

        public void SemHalo()
        {
            _subindo?.Cancel(); _subindo = null;
            _halo.SetAlpha(0);
        }
    }

#if DEBUG && STREEMU_DEV
    /// <summary>Só no build DEV: a tela de insígnia aberta agora, para o sandbox ler e acionar sem tocar.</summary>
    internal sealed record Aberta(string Tela, Func<(string Id, bool Virada, int Posicao, int Total, int[]? NaTela)> Estado, Func<string> Motor, Action Fechar,
        Func<bool>? Virar = null, Func<bool>? Proxima = null, Func<bool>? Todas = null);

    internal static Aberta? DoSandbox;

    /// <summary>A <paramref name="carta"/> (px da área útil) em px da tela: esquerda, topo, direita, base.</summary>
    internal static int[] NaTela(View raiz, Ret carta)
    {
        var p = new int[2];
        raiz.GetLocationOnScreen(p);
        int x = p[0] + raiz.PaddingLeft + carta.X, y = p[1] + raiz.PaddingTop + carta.Y;
        return new[] { x, y, x + carta.W, y + carta.H };
    }
#endif
}
