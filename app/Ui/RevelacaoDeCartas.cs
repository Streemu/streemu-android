using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;

namespace Streemu.Proto.Ui;

/// <summary>
/// A revelação das insígnias novas: uma carta por vez, que aparece com um fade e uma escala suave (uma entrada só, uns 450 ms, sem brilho, sem piscada e sem nada que se repita: há relato de sensibilidade a
/// luz que pisca). Com "remover animações" ligado no Android (escala 0) a carta já aparece parada. Cada carta é marcada como vista (<c>aoVirar</c>) quando a imagem aparece ou no toque em "Próxima"/"Pronto" (não ao abrir a caixa);
/// fechar a caixa no meio deixa as outras como novas para a próxima vez. Sem rede de propósito: usa a arte que o fichário já tem.
/// Ex.: <c>RevelacaoDeCartas.Mostrar(this, novas, FicharioDoApp.Meu!, FicharioDoApp.MarcarVista)</c>
/// </summary>
static class RevelacaoDeCartas
{
    const long DuracaoMs = 450;

    public static void Mostrar(Activity tela, IReadOnlyList<string> ids, FicharioDaConta dono, Action<string> aoVirar, Action? aoFechar = null)
    {
        if (ids.Count == 0) return;
        var dialogo = new Dialog(tela);
        dialogo.RequestWindowFeature((int)WindowFeatures.NoTitle);
        var cartao = CaixaDoApp.Cartao(tela, ids.Count == 1 ? "Insígnia nova" : "Insígnias novas", null);
        cartao.SetGravity(GravityFlags.CenterHorizontal);
        var palco = Tema.Coluna(tela);
        palco.SetGravity(GravityFlags.CenterHorizontal);
        cartao.AddView(palco, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        var proxima = Tema.Botao(tela, "Próxima");
        var botaoLp = CaixaDoApp.MargemDeCima(tela, 18);
        cartao.AddView(proxima, botaoLp);
        int atual = -1;
        var marcadas = new HashSet<string>();
        // a carta só conta como vista depois de aparecer de fato (ou no toque em "Próxima"/"Pronto"): abrir a caixa sem a imagem não gasta a revelação
        void Marcar(string id) { if (marcadas.Add(id)) aoVirar(id); }

        void Virar()
        {
            atual++;
            if (atual >= ids.Count) { dialogo.Dismiss(); return; }
            var id = ids[atual];
            var catalogo = FicharioDoApp.Da(id);
            palco.RemoveAllViews();
            var corpo = Tema.Coluna(tela);
            corpo.SetGravity(GravityFlags.CenterHorizontal);
            int lado = CartaGrande.LadoDaCarta(tela);
            var lpArte = Tema.Lp(lado, lado * 7 / 5);
            lpArte.TopMargin = Tema.Dp(tela, 14);
            corpo.AddView(CartaGrande.Arte(tela, id, dono, lado, arteEmAlta: false, aoAparecer: () => { if (dialogo.IsShowing) Marcar(id); }), lpArte);
            var nome = Tema.Texto(tela, catalogo?.Nome ?? "Insígnia", 18, negrito: true);
            nome.Gravity = GravityFlags.Center;
            nome.SetPadding(0, Tema.Dp(tela, 14), 0, 0);
            corpo.AddView(nome);
            if (catalogo != null)
            {
                var selo = Tema.Selo(tela, CartaGrande.Rotulo(catalogo.Raridade), CartaGrande.CorDaRaridade(catalogo.Raridade));
                var lpSelo = Tema.Lp(Tema.Ajusta, Tema.Ajusta); lpSelo.TopMargin = Tema.Dp(tela, 8);
                corpo.AddView(selo, lpSelo);
                if (!string.IsNullOrWhiteSpace(catalogo.Frase))
                {
                    var frase = Tema.Texto(tela, catalogo.Frase, 14, Tema.TextoApagado);
                    frase.Gravity = GravityFlags.Center;
                    frase.SetPadding(0, Tema.Dp(tela, 8), 0, 0);
                    corpo.AddView(frase);
                }
            }
            if (ids.Count > 1)
            {
                var conta = Tema.Texto(tela, $"{atual + 1} de {ids.Count}", 12, Tema.TextoApagado);
                conta.SetPadding(0, Tema.Dp(tela, 10), 0, 0);
                corpo.AddView(conta);
            }
            palco.AddView(corpo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
            proxima.Text = atual + 1 < ids.Count ? "Próxima" : "Pronto";
            Entrar(tela, corpo);
        }

        proxima.Click += (_, _) => { if (atual >= 0 && atual < ids.Count) Marcar(ids[atual]); Virar(); };
        dialogo.DismissEvent += (_, _) => aoFechar?.Invoke();
        var rolagem = new ScrollView(tela) { VerticalScrollBarEnabled = false };
        rolagem.AddView(cartao);
        dialogo.SetContentView(rolagem);
        CaixaDoApp.Exibir(tela, dialogo, teclado: false);
        Virar();
    }

    /// <summary>Uma entrada só: de transparente e um pouco menor até o tamanho cheio, desacelerando. Sem "remover animações" no sistema, já entra parada.</summary>
    static void Entrar(Activity tela, View v)
    {
        if (!Tema.AnimacoesLigadas(tela)) return;
        v.Alpha = 0f; v.ScaleX = 0.94f; v.ScaleY = 0.94f;
        v.Animate()!.Alpha(1f).ScaleX(1f).ScaleY(1f).SetDuration(DuracaoMs).SetInterpolator(new DecelerateInterpolator())!.Start();
    }
}
