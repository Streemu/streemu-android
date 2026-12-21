using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;

namespace Streemu.Proto.Ui;

/// <summary>
/// A insígnia grande: a arte estática (a miniatura do catálogo e, quando o pacote chega, a arte parada em alta montada sem o motor de efeitos do PC), o nome, a raridade, o nível dela e a frase.
/// Na sua própria conta oferece "Usar como insígnia" (a que os amigos veem) ou "Tirar", "Destacar" (até 3 no cartão dos amigos) e a moldura (0 ao nível alcançado).
/// A escolha vai ao servidor pelo <c>escolher</c> (nulo tira); a caixa fecha ao tocar e o resultado aparece num aviso curto.
/// Ex.: <c>CartaGrande.Mostrar(this, "mumu-pipoca", FicharioDoApp.Meu!, propria: true, EscolherInsignia)</c>
/// </summary>
static class CartaGrande
{
    public static void Mostrar(Activity tela, string id, FicharioDaConta dono, bool propria, Action<string?> escolher, Action<string>? alternarDestaque = null, Func<string, int?, Task<string?>>? definirMoldura = null)
    {
        var catalogo = FicharioDoApp.Da(id);
        var dialogo = new Dialog(tela);
        dialogo.RequestWindowFeature((int)WindowFeatures.NoTitle);
        var cartao = CaixaDoApp.Cartao(tela, catalogo?.Nome ?? "Insígnia", null);
        cartao.SetGravity(GravityFlags.CenterHorizontal);

        int lado = LadoDaCarta(tela);
        var lpImg = Tema.Lp(lado, lado * 7 / 5);
        lpImg.TopMargin = Tema.Dp(tela, 14);
        cartao.AddView(Arte(tela, id, dono, lado), lpImg);

        var linha = Tema.Linha(tela, GravityFlags.Center);
        if (catalogo != null) linha.AddView(Tema.Selo(tela, Rotulo(catalogo.Raridade), CorDaRaridade(catalogo.Raridade)));
        if (dono.Niveis.TryGetValue(id, out var nivel) && propria)
        {
            var n = Tema.Texto(tela, $"Nível {nivel}", 13, Tema.TextoApagado);
            n.SetPadding(Tema.Dp(tela, 10), 0, 0, 0);
            linha.AddView(n);
        }
        var lpL = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
        lpL.TopMargin = Tema.Dp(tela, 14);
        cartao.AddView(linha, lpL);
        if (!string.IsNullOrWhiteSpace(catalogo?.Frase))
        {
            var frase = Tema.Texto(tela, catalogo!.Frase, 14, Tema.TextoApagado);
            frase.Gravity = GravityFlags.Center;
            frase.SetPadding(0, Tema.Dp(tela, 8), 0, 0);
            cartao.AddView(frase);
        }

        if (propria && definirMoldura != null && dono.Niveis.TryGetValue(id, out var nivelDaCarta) && nivelDaCarta > 0)
            cartao.AddView(LinhaDaMoldura(tela, id, nivelDaCarta, dono.Molduras.TryGetValue(id, out var escolhida) ? escolhida : nivelDaCarta, definirMoldura), CaixaDoApp.MargemDeCima(tela, 14));

        var botoes = new List<View>();
        var fechar = Tema.Botao(tela, "Fechar", principal: false);
        fechar.Click += (_, _) => dialogo.Dismiss();
        if (propria)
        {
            bool emUso = dono.EmUso == id;
            var usar = Tema.Botao(tela, emUso ? "Tirar da vitrine" : "Usar como insígnia", principal: !emUso);
            usar.Click += (_, _) => { dialogo.Dismiss(); escolher(emUso ? null : id); };
            botoes.Add(fechar);
            botoes.Add(usar);
        }
        else botoes.Add(fechar);
        if (propria && alternarDestaque != null)
        {
            var destaque = Tema.Botao(tela, dono.Destaque.Contains(id) ? "Tirar do destaque" : "Destacar", principal: false);
            destaque.Click += (_, _) => { dialogo.Dismiss(); alternarDestaque(id); };
            cartao.AddView(destaque, CaixaDoApp.MargemDeCima(tela, 18));
        }
        cartao.AddView(CaixaDoApp.LinhaDeBotoes(tela, botoes), CaixaDoApp.MargemDeCima(tela, propria && alternarDestaque != null ? 10 : 18));

        var rolagem = new ScrollView(tela) { VerticalScrollBarEnabled = false };   // deitado a altura não comporta a carta inteira
        rolagem.AddView(cartao);
        dialogo.SetContentView(rolagem);
        CaixaDoApp.Exibir(tela, dialogo, teclado: false);
    }

    /// <summary>A largura da carta grande, em px (também usada pela revelação).</summary>
    internal static int LadoDaCarta(Activity tela) => Math.Min(Tema.Dp(tela, 220), tela.Resources!.DisplayMetrics!.WidthPixels - Tema.Dp(tela, 120));

    /// <summary>
    /// A moldura da carta com a arte: a miniatura (240 px) na hora e, fora de transmissão, a arte parada em alta no lugar dela assim que o pacote chega e é montado
    /// (<see cref="FicharioDoApp.MostrarGrande"/>; no cache em disco é imediato). Sem arte, o fundo do cartão fica à mostra.
    /// </summary>
    internal static FrameLayout Arte(Activity tela, string id, FicharioDaConta dono, int lado, bool arteEmAlta = true, Action? aoAparecer = null)
    {
        var moldura = new FrameLayout(tela) { Background = Tema.Forma(tela, Tema.Campo, 14) };
        moldura.ClipToOutline = true;
        var img = new ImageView(tela);
        img.SetScaleType(ImageView.ScaleType.FitCenter);
        moldura.AddView(img, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        FicharioDoApp.Mostrar(img, id, dono, lado, aoAparecer);
        FicharioDoApp.MostrarGrande(img, id, dono, lado, baixar: arteEmAlta);   // a revelação não baixa o pacote: só a miniatura e o que já está no cache
        moldura.ContentDescription = FicharioDoApp.Da(id)?.Nome ?? "Insígnia";
        InclinarCarta.Ligar(tela, moldura);   // mimo só do celular: parallax e brilho suave ao inclinar (o sensor só liga com a carta na tela)
        return moldura;
    }

    /// <summary>"Moldura  −  7  +": a moldura que os amigos veem na insígnia, de 0 (sem) até o nível alcançado. Voltar ao nível volta a acompanhá-lo (o servidor guarda "sem escolha").</summary>
    static View LinhaDaMoldura(Activity tela, string id, int nivel, int atual, Func<string, int?, Task<string?>> definir)
    {
        var linha = Tema.Linha(tela, GravityFlags.Center);
        linha.AddView(Tema.Texto(tela, "Moldura", 14, Tema.TextoApagado));
        var valor = Tema.Texto(tela, atual == 0 ? "sem" : atual.ToString(), 16, negrito: true);
        valor.Gravity = GravityFlags.Center;
        var menos = Tema.Botao(tela, "−", principal: false); var mais = Tema.Botao(tela, "+", principal: false);
        menos.SetMinWidth(Tema.Dp(tela, 52)); mais.SetMinWidth(Tema.Dp(tela, 52));
        menos.SetPadding(0, 0, 0, 0); mais.SetPadding(0, 0, 0, 0);
        menos.ContentDescription = "Moldura menor"; mais.ContentDescription = "Moldura maior";
        bool ocupado = false;
        void Atualizar() { valor.Text = atual == 0 ? "sem" : atual.ToString(); menos.Alpha = atual > 0 ? 1f : 0.4f; mais.Alpha = atual < nivel ? 1f : 0.4f; }
        async void Mudar(int novo)
        {
            if (ocupado || novo < 0 || novo > nivel || novo == atual) return;
            ocupado = true;
            try
            {
                var erro = await definir(id, novo == nivel ? null : novo);
                if (erro != null) { Toast.MakeText(tela, erro, ToastLength.Short)?.Show(); return; }
                atual = novo; Atualizar();
            }
            catch (Exception) { }
            finally { ocupado = false; }
        }
        menos.Click += (_, _) => Mudar(atual - 1);
        mais.Click += (_, _) => Mudar(atual + 1);
        Atualizar();
        var lpV = Tema.Lp(Tema.Dp(tela, 56), Tema.Ajusta);
        var lpM = Tema.Lp(Tema.Ajusta, Tema.Dp(tela, 44)); lpM.LeftMargin = Tema.Dp(tela, 14);
        linha.AddView(menos, lpM); linha.AddView(valor, lpV); linha.AddView(mais, Tema.Lp(Tema.Ajusta, Tema.Dp(tela, 44)));
        return linha;
    }

    internal static string Rotulo(string raridade) => raridade switch
    {
        "incomum" => "Incomum", "rara" => "Rara", "ultrarara" => "Ultrarara", "única" or "unica" => "Única", _ => "Comum",
    };

    internal static Color CorDaRaridade(string raridade) => raridade switch
    {
        "incomum" => Color.ParseColor("#2E9E6B"),
        "rara" => Color.ParseColor("#3B82F6"),
        "ultrarara" => Color.ParseColor("#A855F7"),
        "única" or "unica" => Color.ParseColor("#C98A0B"),
        _ => Color.ParseColor("#6B7280"),
    };
}
