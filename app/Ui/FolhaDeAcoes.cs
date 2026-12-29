using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace Streemu.Proto.Ui;

/// <summary>Uma linha da <see cref="FolhaDeAcoes"/>: ícone, texto e o que fazer. <see cref="Perigosa"/> pinta de vermelho (remover, sair); <see cref="Marcada"/> põe o visto (a escolha de agora).</summary>
sealed record AcaoDaFolha(int Icone, string Texto, Action Executar, bool Perigosa = false, bool Marcada = false);

/// <summary>
/// O menu de ações do app: uma folha que sobe da borda de baixo, nas cores da tela (claro e escuro; no player, sempre a escura), no lugar do PopupMenu do Android, que sai com a cara do
/// sistema. Toque fora ou numa ação fecha. Sobre o vídeo é translúcida, como a <see cref="CaixaDoApp"/>. Tem de ser chamada da thread da tela.
/// Uso: <c>FolhaDeAcoes.Mostrar(this, "Sua foto de perfil", new[] { new AcaoDaFolha(Resource.Drawable.ic_imagem, "Escolher foto ou GIF", Escolher) });</c>
/// </summary>
static class FolhaDeAcoes
{
    const int LarguraMaximaDp = 560, RaioDp = 24;

    /// <param name="detalhe">Uma linha só de leitura debaixo do título (ex.: "Adicionado por Fulano").</param>
    public static Dialog Mostrar(Activity tela, string titulo, IReadOnlyList<AcaoDaFolha> acoes, string? detalhe = null)
    {
        var dialogo = new Dialog(tela);
        dialogo.RequestWindowFeature((int)WindowFeatures.NoTitle);
        dialogo.SetContentView(Montar(tela, titulo, detalhe, acoes, dialogo.Dismiss));
        dialogo.SetCanceledOnTouchOutside(true);
        var janela = dialogo.Window!;
        janela.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
        janela.SetGravity(GravityFlags.Bottom);
        CaixaDoApp.Escurecer(tela, janela);
        janela.SetLayout(Math.Min(Tema.Dp(tela, LarguraMaximaDp), tela.Resources!.DisplayMetrics!.WidthPixels), ViewGroup.LayoutParams.WrapContent);
        dialogo.Show();
        return dialogo;
    }

    static View Montar(Activity tela, string titulo, string? detalhe, IReadOnlyList<AcaoDaFolha> acoes, Action fechar)
    {
        var folha = Tema.Coluna(tela);
        folha.Background = FundoDaFolha(tela);
        folha.SetPadding(0, Tema.Dp(tela, 10), 0, Tema.Dp(tela, 8));
        folha.SetOnApplyWindowInsetsListener(new MargemDeBaixo(Tema.Dp(tela, 8)));
        folha.AddView(Puxador(tela), new LinearLayout.LayoutParams(Tema.Dp(tela, 36), Tema.Dp(tela, 4)) { Gravity = GravityFlags.CenterHorizontal });
        var p = Paleta.De(tela);
        var cabecalho = Tema.Texto(tela, titulo, 15, p.TextoApagado, negrito: true);
        cabecalho.SetPadding(Tema.Dp(tela, 20), Tema.Dp(tela, 14), Tema.Dp(tela, 20), Tema.Dp(tela, 6));
        folha.AddView(cabecalho);
        if (detalhe != null)
        {
            var linha = Tema.Texto(tela, detalhe, 13, p.TextoApagado);
            linha.SetPadding(Tema.Dp(tela, 20), 0, Tema.Dp(tela, 20), Tema.Dp(tela, 6));
            folha.AddView(linha);
        }
        var lista = Tema.Coluna(tela);
        foreach (var acao in acoes) lista.AddView(Linha(tela, acao, fechar));
        var rolagem = new RolagemLimitada(tela, (int)(tela.Resources!.DisplayMetrics!.HeightPixels * 0.6));   // muitos itens (grupos) rolam em vez de cobrir a tela
        rolagem.AddView(lista);
        folha.AddView(rolagem);
        return folha;
    }

    /// <summary>ScrollView que cresce com o conteúdo até um teto de altura.</summary>
    sealed class RolagemLimitada : ScrollView
    {
        readonly int _maximo;
        public RolagemLimitada(Context c, int maximoPx) : base(c) { _maximo = maximoPx; OverScrollMode = OverScrollMode.Never; }
        protected override void OnMeasure(int larguraSpec, int alturaSpec) =>
            base.OnMeasure(larguraSpec, MeasureSpec.MakeMeasureSpec(Math.Min(MeasureSpec.GetSize(alturaSpec), _maximo), MeasureSpecMode.AtMost));
    }

    /// <summary>Cartão com os cantos de cima redondos e o fio da borda: a mesma pele dos cartões do app, colada embaixo.</summary>
    static Drawable FundoDaFolha(Activity c)
    {
        float r = Tema.Dp(c, RaioDp);
        var fundo = new GradientDrawable();
        fundo.SetColor(CaixaDoApp.Fundo(c));
        fundo.SetCornerRadii(new[] { r, r, r, r, 0f, 0f, 0f, 0f });
        fundo.SetStroke(Tema.Dp(c, 1), Paleta.De(c).Borda);
        return fundo;
    }

    static View Puxador(Context c) => new(c) { Background = Tema.Forma(c, Paleta.De(c).Borda, 2) };

    static View Linha(Activity tela, AcaoDaFolha acao, Action fechar)
    {
        var p = Paleta.De(tela);
        var cor = acao.Perigosa ? p.Erro : p.CorTexto;
        var linha = Tema.Linha(tela);
        linha.SetPadding(Tema.Dp(tela, 20), 0, Tema.Dp(tela, 20), 0);
        linha.SetMinimumHeight(Tema.Dp(tela, 56));
        linha.Background = Tema.Tocavel(tela, Color.Transparent, 0);   // o fundo é o da folha (translúcido no player)
        linha.Clickable = true;
        linha.Click += (_, _) => { fechar(); acao.Executar(); };
        linha.AddView(Tema.Icone(tela, acao.Icone, acao.Perigosa ? p.Erro : p.DestaqueSuave));
        var texto = Tema.Texto(tela, acao.Texto, 16, cor);
        texto.SetPadding(Tema.Dp(tela, 16), 0, 0, 0);
        linha.AddView(texto, Tema.Lp(0, Tema.Ajusta, 1));
        if (acao.Marcada)
        {
            linha.AddView(Tema.Icone(tela, Resource.Drawable.ic_check, p.DestaqueSuave));
            linha.Selected = true;   // o leitor de tela diz qual é a escolha de agora
        }
        return linha;
    }

    /// <summary>Folga embaixo para a barra de gestos ou de botões não cobrir a última ação (a janela do diálogo pode desenhar por baixo dela).</summary>
    sealed class MargemDeBaixo : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        readonly int _minimo;
        public MargemDeBaixo(int minimo) { _minimo = minimo; }

        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            int barra = OperatingSystem.IsAndroidVersionAtLeast(30)
                ? insets.GetInsets(WindowInsets.Type.SystemBars()).Bottom
#pragma warning disable CA1422 // antes do Android 11 não há outro jeito
                : insets.SystemWindowInsetBottom;
#pragma warning restore CA1422
            v.SetPadding(0, v.PaddingTop, 0, Math.Max(_minimo, barra));
            return insets;
        }
    }
}
