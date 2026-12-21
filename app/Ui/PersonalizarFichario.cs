using Android.App;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Widget;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>
/// "Personalizar o fichário": o tipo (couro, tecido, fosco), a cor (as 8 da paleta) e o nome que os amigos veem, num pedido só (<c>POST /conta/fichario-visual</c>).
/// Tocar de novo na escolha atual volta ao padrão daquele item. Só mexe na caixa: quem grava é <c>aoSalvar</c>, que devolve nulo se deu certo ou a frase de erro (a caixa fica aberta e a mostra).
/// Ex.: <c>PersonalizarFichario.Mostrar(this, FicharioDoApp.Meu?.Visual, FicharioDoApp.DefinirVisualAsync)</c>
/// </summary>
static class PersonalizarFichario
{
    static readonly (string Id, string Nome)[] Tipos = { ("couro", "Couro"), ("tecido", "Tecido"), ("fosco", "Fosco") };

    public static void Mostrar(Activity tela, VisualDoFichario? atual, Func<string?, string?, string?, Task<string?>> aoSalvar, Action? aoMudarFundo = null)
    {
        string? tipo = atual?.Tipo, cor = atual?.Cor, fundo = FundoDoFichario.Ler(tela);
        var bolinhas = new Dictionary<string, View>();
        var chipsFundo = new Dictionary<string, TextView>();
        var dialogo = new Dialog(tela);
        dialogo.RequestWindowFeature((int)WindowFeatures.NoTitle);
        var cartao = CaixaDoApp.Cartao(tela, "Personalizar o fichário", "É como os amigos veem o seu fichário.");

        cartao.AddView(Rotulo(tela, "Tipo"), CaixaDoApp.MargemDeCima(tela, 16));
        var linhaTipos = Tema.Linha(tela);
        var chips = new Dictionary<string, TextView>();
        foreach (var (id, nome) in Tipos)
        {
            var chip = Tema.Texto(tela, nome, 14, negrito: true);
            chip.Gravity = GravityFlags.Center;
            chip.SetPadding(Tema.Dp(tela, 8), Tema.Dp(tela, 10), Tema.Dp(tela, 8), Tema.Dp(tela, 10));
            chip.Clickable = true;
            chip.Click += (_, _) => { tipo = tipo == id ? null : id; Pintar(); };
            chips[id] = chip;
            var lp = Tema.Lp(0, Tema.Ajusta, 1); if (linhaTipos.ChildCount > 0) lp.LeftMargin = Tema.Dp(tela, 8);
            linhaTipos.AddView(chip, lp);
        }
        cartao.AddView(linhaTipos, CaixaDoApp.MargemDeCima(tela, 6));

        cartao.AddView(Rotulo(tela, "Cor"), CaixaDoApp.MargemDeCima(tela, 16));
        var gradeCores = Tema.Linha(tela, GravityFlags.CenterVertical);
        int lado = Tema.Dp(tela, 32);
        foreach (var (id, c) in Telas.CoresDoFichario)
        {
            var bolinha = new View(tela) { Clickable = true, ContentDescription = c.Nome };
            bolinha.Click += (_, _) => { cor = cor == id ? null : id; Pintar(); };
            bolinhas[id] = bolinha;
            var lp = Tema.Lp(lado, lado); lp.RightMargin = Tema.Dp(tela, 6);
            gradeCores.AddView(bolinha, lp);
        }
        var rolagemCores = new HorizontalScrollView(tela) { HorizontalScrollBarEnabled = false };
        rolagemCores.AddView(gradeCores);
        cartao.AddView(rolagemCores, CaixaDoApp.MargemDeCima(tela, 6));

        // só no celular: a textura do fundo da tela do fichário; fica neste aparelho, os amigos não a veem
        cartao.AddView(Rotulo(tela, "Só no celular"), CaixaDoApp.MargemDeCima(tela, 16));
        var linhaFundos = Tema.Linha(tela);
        foreach (var (id, nome) in FundoDoFichario.Opcoes)
        {
            var chip = Tema.Texto(tela, nome, 13, negrito: true);
            chip.Gravity = GravityFlags.Center;
            chip.SetPadding(Tema.Dp(tela, 4), Tema.Dp(tela, 10), Tema.Dp(tela, 4), Tema.Dp(tela, 10));
            chip.Clickable = true;
            chip.Click += (_, _) => { fundo = fundo == id ? null : id; Pintar(); };
            chipsFundo[id] = chip;
            var lp = Tema.Lp(0, Tema.Ajusta, 1); if (linhaFundos.ChildCount > 0) lp.LeftMargin = Tema.Dp(tela, 6);
            linhaFundos.AddView(chip, lp);
        }
        cartao.AddView(linhaFundos, CaixaDoApp.MargemDeCima(tela, 6));

        cartao.AddView(Rotulo(tela, "Nome"), CaixaDoApp.MargemDeCima(tela, 16));
        var campo = new EditText(tela) { Text = atual?.Nome ?? "" };
        campo.SetFilters(new IInputFilter[] { new InputFilterLengthFilter(ContaLeve.NomeDoFicharioMaximo) });
        campo.SetSingleLine(true);
        campo.Hint = "Sem nome";
        campo.SetTextColor(Tema.CorTexto);
        campo.SetHintTextColor(Tema.TextoApagado);
        campo.Background = Tema.Forma(tela, Tema.Campo, 12, Tema.Borda);
        campo.SetPadding(Tema.Dp(tela, 14), Tema.Dp(tela, 12), Tema.Dp(tela, 14), Tema.Dp(tela, 12));
        cartao.AddView(campo, CaixaDoApp.MargemDeCima(tela, 6));

        var erro = Tema.Texto(tela, "", 14, Tema.Erro);
        erro.Visibility = ViewStates.Gone;
        erro.SetPadding(Tema.Dp(tela, 4), Tema.Dp(tela, 8), 0, 0);
        cartao.AddView(erro);

        var cancelar = Tema.Botao(tela, "Cancelar", principal: false);
        var salvar = Tema.Botao(tela, "Salvar");
        cancelar.Click += (_, _) => dialogo.Dismiss();
        bool salvando = false;
        salvar.Click += async (_, _) =>
        {
            if (salvando) return;
            salvando = true; salvar.Text = "Salvando...";
            string? resposta;
            try { resposta = await aoSalvar(tipo, cor, campo.Text); }
            catch (Exception) { resposta = "Não deu certo. Tente de novo."; }
            salvando = false; salvar.Text = "Salvar";
            if (resposta == null)
            {
                if (fundo != FundoDoFichario.Ler(tela)) { FundoDoFichario.Gravar(tela, fundo); aoMudarFundo?.Invoke(); }
                dialogo.Dismiss(); return;
            }
            erro.Text = resposta; erro.Visibility = ViewStates.Visible;
        };
        cartao.AddView(CaixaDoApp.LinhaDeBotoes(tela, new View[] { cancelar, salvar }), CaixaDoApp.MargemDeCima(tela, 20));

        void Pintar()
        {
            foreach (var (id, chip) in chips)
            {
                bool ligado = tipo == id;
                chip.Background = Tema.Forma(tela, ligado ? Tema.Selecionado : Tema.Campo, 12, ligado ? Tema.Destaque : Tema.Borda);
                chip.SetTextColor(ligado ? Tema.CorTexto : Tema.TextoApagado);
            }
            foreach (var (id, chip) in chipsFundo)
            {
                bool ligado = fundo == id;
                chip.Background = Tema.Forma(tela, ligado ? Tema.Selecionado : Tema.Campo, 12, ligado ? Tema.Destaque : Tema.Borda);
                chip.SetTextColor(ligado ? Tema.CorTexto : Tema.TextoApagado);
            }
            foreach (var (id, bolinha) in bolinhas)
            {
                bool ligado = cor == id;
                var forma = Tema.Forma(tela, Telas.CoresDoFichario[id].Base, 16, Telas.CoresDoFichario[id].Claro);
                // o anel fino no roxo do tema sumia ao lado do filete da própria cor: a escolhida leva um anel grosso na cor do texto
                if (ligado) forma.SetStroke(Tema.Dp(tela, 3), Tema.CorTexto);
                bolinha.Background = forma;
                bolinha.Selected = ligado;
            }
        }
        Pintar();

        var rolagem = new ScrollView(tela) { VerticalScrollBarEnabled = false };
        rolagem.AddView(cartao);
        dialogo.SetContentView(rolagem);
        CaixaDoApp.Exibir(tela, dialogo, teclado: false);
    }

    static TextView Rotulo(Activity tela, string t) => Tema.Texto(tela, t, 13, Tema.DestaqueSuave, negrito: true);
}
