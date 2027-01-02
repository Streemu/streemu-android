using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>O cartão "outras versões" do Início (spec 063, 4): título, apoio, "Ver como" e ✕. Parado: sem animação, som ou contador.</summary>
static partial class Telas
{
    public const string MarcaDoVerComo = "outras-versoes-ver", MarcaDoFecharOutras = "outras-versoes-fechar";

    public static View CartaoDasOutrasVersoes(Context c, IReadOnlyList<string> faltam, Action ver, Action fechar)
    {
        var cartao = new FrameLayout(c) { Background = Tema.Forma(c, Tema.Cartao, Tema.RaioCartao, Tema.Borda) };

        var col = Tema.Coluna(c);
        int p = Tema.Dp(c, 16);
        col.SetPadding(p, p, Tema.Dp(c, 48), p);   // à direita fica o ✕
        col.AddView(Tema.Titulo(Tema.Texto(c, OutrasVersoes.Titulo(faltam), 16, negrito: true)));
        var apoio = Tema.Texto(c, OutrasVersoes.Apoio, 14, Tema.TextoApagado);
        apoio.SetPadding(0, Tema.Dp(c, 2), 0, 0);
        col.AddView(apoio);
        var botao = Tema.Botao(c, "Ver como", principal: false);
        botao.SetMinHeight(Tema.Dp(c, 48));
        botao.SetPadding(Tema.Dp(c, 18), Tema.Dp(c, 8), Tema.Dp(c, 18), Tema.Dp(c, 8));   // com a fonte grande o texto não encosta na borda
        botao.Click += (_, _) => ver();
        botao.Tag = MarcaDoVerComo;
        var lpB = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
        lpB.TopMargin = Tema.Dp(c, 12);
        col.AddView(botao, lpB);
        cartao.AddView(col, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta));

        var x = new FrameLayout(c) { Clickable = true, Focusable = true, ContentDescription = "Fechar o aviso sobre as outras versões" };
        x.Background = Tema.Tocavel(c, Color.Transparent, Tema.RaioCartao);
        var icone = Tema.Icone(c, Resource.Drawable.ic_fechar, Tema.TextoApagado, 18);
        icone.ImportantForAccessibility = ImportantForAccessibility.No;
        x.AddView(icone, new FrameLayout.LayoutParams(Tema.Dp(c, 18), Tema.Dp(c, 18), GravityFlags.Center));
        x.Click += (_, _) => fechar();
        x.Tag = MarcaDoFecharOutras;
        cartao.AddView(x, new FrameLayout.LayoutParams(Tema.Dp(c, 48), Tema.Dp(c, 48), GravityFlags.Top | GravityFlags.End));
        return cartao;
    }
}
