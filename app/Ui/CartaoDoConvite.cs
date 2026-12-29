using Android.Content;
using Android.Views;
using Android.Widget;

namespace Streemu.Proto.Ui;

/// <summary>
/// O cartão do convite para a tela Apoiar, no topo do Início (a lógica de quando aparecer fica em <see cref="ConviteApoio"/> e em MainActivity.Apoio.cs).
/// </summary>
static partial class Telas
{
    /// <summary>
    /// Mumu, coração, "Conhecer" e "×". Toque no cartão ou em "Conhecer" chama <paramref name="conhecer"/>; o "×" chama <paramref name="dispensar"/>.
    /// Ex.: <c>var cartao = Telas.CartaoDoConvite(this, Conhecer, Dispensar);</c>
    /// </summary>
    public static LinearLayout CartaoDoConvite(Context c, Action conhecer, Action dispensar)
    {
        var cartao = Tema.Linha(c);
        cartao.Background = Tema.Tocavel(c, Tema.Cartao, Tema.RaioCartao, Tema.Borda);
        cartao.Clickable = true;
        cartao.SetPadding(Tema.Dp(c, 12), Tema.Dp(c, 12), Tema.Dp(c, 4), Tema.Dp(c, 12));
        cartao.Click += (_, _) => conhecer();

        var mumu = new ImageView(c);
        mumu.SetImageResource(Resource.Drawable.mumu_apoio);
        mumu.SetScaleType(ImageView.ScaleType.CenterCrop);
        mumu.Background = Tema.Forma(c, Tema.Campo, 14);
        mumu.OutlineProvider = ViewOutlineProvider.Background;
        mumu.ClipToOutline = true;
        mumu.ImportantForAccessibility = ImportantForAccessibility.No;
        cartao.AddView(mumu, Tema.Lp(Tema.Dp(c, 56), Tema.Dp(c, 56)));

        var meio = Tema.Coluna(c);
        var topo = Tema.Linha(c);
        topo.AddView(Tema.Icone(c, Resource.Drawable.ic_coracao, Tema.Destaque, 16));
        var titulo = Tema.Texto(c, "Curtindo o Streemu? Conheça quem faz", 15, Tema.CorTexto, negrito: true);
        var lpT = Tema.Lp(0, Tema.Ajusta, 1);
        lpT.LeftMargin = Tema.Dp(c, 6);
        topo.AddView(titulo, lpT);
        meio.AddView(topo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        var rotulo = Tema.Texto(c, "Conhecer", 14, Tema.DestaqueSuave, negrito: true);
        rotulo.SetPadding(0, Tema.Dp(c, 6), Tema.Dp(c, 16), Tema.Dp(c, 6));
        meio.AddView(rotulo, Tema.Lp(Tema.Ajusta, Tema.Ajusta));
        var lpM = Tema.Lp(0, Tema.Ajusta, 1);
        lpM.LeftMargin = Tema.Dp(c, 12);
        cartao.AddView(meio, lpM);

        var fechar = Tema.Texto(c, "×", 22, Tema.TextoApagado);
        fechar.Gravity = GravityFlags.Center;
        fechar.ContentDescription = "Dispensar";
        fechar.Clickable = true;
        fechar.Click += (_, _) => dispensar();
        cartao.AddView(fechar, new LinearLayout.LayoutParams(Tema.Dp(c, 40), Tema.Dp(c, 40)) { Gravity = GravityFlags.Top });
        return cartao;
    }

    /// <summary>A largura que o cartão tem na lista do Início (a tela menos as margens e, deitado, a barra lateral): para medir a altura antes da entrada animada.</summary>
    public static int LarguraDaListaDoInicio(Context c)
    {
        bool larga = Tema.LarguraDp(c) >= 600;
        return c.Resources!.DisplayMetrics!.WidthPixels - 2 * Margem(c) - (larga ? Tema.Dp(c, 88) : 0);
    }
}
