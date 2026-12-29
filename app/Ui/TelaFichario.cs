using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;

namespace Streemu.Proto.Ui;

/// <summary>
/// O fichário: o nível da conta (só no seu) e a grade das insígnias ganhas, com a arte estática de cada uma. Tocar numa abre a grande (<see cref="CartaGrande"/>).
/// Abre pela aba Mais (o seu) ou pelo toque longo numa pessoa da lista (o dela, de um grupo em comum). Mostra o que já tem guardado; sem rede não aparece erro.
/// </summary>
static partial class Telas
{
    /// <summary>Ex.: <c>Telas.Fichario(this, FecharSubtela, null, null, AbrirCarta)</c> (o seu) ou <c>Telas.Fichario(this, FecharSubtela, "c-abc…", "Ana", AbrirCarta)</c></summary>
    public static ScrollView Fichario(Context c, Action voltar, string? deConta, string? nick, Action<string> abrirCarta, Action? personalizar = null, Action? atelie = null)
    {
        var col = Tema.Coluna(c);
        int m = Margem(c);
        col.SetPadding(m, 0, m, m);
        col.AddView(TituloComVoltar(c, deConta == null ? "Fichário" : $"Fichário de {nick}", voltar));
        var f = deConta == null ? FicharioDoApp.Meu : FicharioDoApp.Amigo;
        if (f == null)
        {
            bool esperando = deConta == null ? FicharioDoApp.Carregando : !FicharioDoApp.AmigoFalhou;
            col.AddView(esperando ? EsperaDoFichario(c)
                : deConta != null && FicharioDoApp.AmigoIndisponivel ? Vazio(c, Resource.Drawable.mumu_dormindo, "Fichário indisponível", "Esse fichário não está disponível agora. Tente de novo mais tarde.")
                : Vazio(c, Resource.Drawable.mumu_dormindo, "Não deu para abrir agora", "Confira a internet e tente de novo daqui a pouco."));
            return Rolagem(c, col);
        }
        if (deConta == null && (f.Xp != null || f.NivelConta > 0)) col.AddView(ComMargemDeCima(c, CartaoDoNivel(c, f, null), 8));
        // a presença do atelie na resposta é a liberação: sem ele a entrada não existe
        if (deConta == null && atelie != null && f.Liberada && f.Atelie is { } meuAtelie)
        {
            var entrada = Tema.Botao(c, meuAtelie.Novos.Count > 0 ? "Ateliê · Novo" : "Ateliê", principal: false);
            entrada.ContentDescription = meuAtelie.Novos.Count > 0 ? "Ateliê, com enfeite novo" : "Ateliê";
            entrada.Click += (_, _) => atelie();
            col.AddView(ComMargemDeCima(c, entrada, 12));
        }
        if (f.Insignias.Count == 0)
        {
            col.AddView(Vazio(c, Resource.Drawable.mumu_dormindo, "Nenhuma insígnia ainda", deConta == null ? "As insígnias chegam com o uso do Streemu." : "Esta pessoa ainda não tem insígnias."));
            return Rolagem(c, col);
        }
        if (deConta == null && personalizar != null && f.Liberada)
        {
            var botao = Tema.Botao(c, "Personalizar o fichário", principal: false);
            botao.Click += (_, _) => personalizar();
            col.AddView(ComMargemDeCima(c, botao, 12));
        }
        if (f.Destaque.Count > 0)
        {
            col.AddView(TituloDeSecao(c, "Em destaque", f.Destaque.Count.ToString()));
            col.AddView(GradeDeInsignias(c, f, f.Destaque, abrirCarta));
        }
        var titulo = TituloDeSecao(c, f.Visual?.Nome ?? "Insígnias", f.Insignias.Count.ToString());
        col.AddView(titulo);
        if (f.Visual?.Cor is { } corId && CoresDoFichario.TryGetValue(corId, out var cor))
        {
            var faixa = new View(c) { Background = Tema.Forma(c, cor.Claro, 2) };
            col.AddView(faixa, Tema.Lp(Tema.Cheio, Tema.Dp(c, 3)));
            ((LinearLayout.LayoutParams)faixa.LayoutParameters!).BottomMargin = Tema.Dp(c, 10);
        }
        col.AddView(GradeDeInsignias(c, f, deConta == null ? OrdemDoFichario.Aplicar(f.Insignias, FicharioDoApp.OrdemDaConta.Local) : f.Insignias, abrirCarta));
        var tela = Rolagem(c, col);
        if (deConta == null && FundoDoFichario.Criar(c, FundoDoFichario.Ler(c)) is { } fundo) tela.Background = fundo;   // textura só do celular, escolhida em "Personalizar o fichário"
        return tela;
    }

    /// <summary>As cores do fichário (ids do servidor; tons da capa e do filete, os mesmos do app Windows). Aqui só pintam o filete do título; id desconhecido fica no padrão.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Nome, Color Base, Color Claro)> CoresDoFichario = new Dictionary<string, (string, Color, Color)>
    {
        ["ameixa"] = ("Ameixa", Color.ParseColor("#4A1F45"), Color.ParseColor("#7D4A78")),
        ["lavanda"] = ("Lavanda", Color.ParseColor("#5B4B8A"), Color.ParseColor("#9A8AD0")),
        ["menta"] = ("Menta", Color.ParseColor("#2F6B5E"), Color.ParseColor("#6FB8A2")),
        ["pessego"] = ("Pêssego", Color.ParseColor("#9A5A4A"), Color.ParseColor("#E8A98F")),
        ["areia"] = ("Areia", Color.ParseColor("#8A7458"), Color.ParseColor("#CDB892")),
        ["noite"] = ("Noite", Color.ParseColor("#1F2747"), Color.ParseColor("#4F5F9A")),
        ["rosa"] = ("Rosa", Color.ParseColor("#8E3F6C"), Color.ParseColor("#E58BB5")),
        ["musgo"] = ("Musgo", Color.ParseColor("#4A5A32"), Color.ParseColor("#94A872")),
    };

    static View EsperaDoFichario(Context c)
    {
        var col = Tema.Coluna(c);
        col.SetGravity(GravityFlags.Center);
        col.SetPadding(0, Tema.Dp(c, 64), 0, 0);
        var giro = new ProgressBar(c) { Indeterminate = true };
        giro.IndeterminateTintList = Android.Content.Res.ColorStateList.ValueOf(Tema.Destaque);
        col.AddView(giro, Tema.Lp(Tema.Dp(c, 40), Tema.Dp(c, 40)));
        return col;
    }

    /// <summary>Duas a três colunas no celular (720 px de largura), mais em tela larga. A miniatura tem 5:7.</summary>
    static View GradeDeInsignias(Context c, FicharioDaConta f, IReadOnlyList<string> ids, Action<string> abrirCarta)
    {
        int margem = Margem(c), vao = Tema.Dp(c, 10);
        int largura = Math.Min(c.Resources!.DisplayMetrics!.WidthPixels, Tema.Dp(c, 720)) - 2 * margem;
        int colunas = Math.Clamp((int)(largura / (float)Tema.Dp(c, 96)), 2, 6);
        int lado = (largura - (colunas - 1) * vao) / colunas;
        var grade = Tema.Coluna(c);
        for (int i = 0; i < ids.Count; i += colunas)
        {
            var linha = Tema.Linha(c, GravityFlags.Top);
            for (int k = 0; k < colunas; k++)
            {
                var lp = Tema.Lp(lado, Tema.Ajusta);
                if (k > 0) lp.LeftMargin = vao;
                if (i + k < ids.Count) linha.AddView(CelulaDaInsignia(c, f, ids[i + k], lado, abrirCarta), lp);
                else linha.AddView(new View(c), lp);
            }
            var lpL = Tema.Lp(Tema.Cheio, Tema.Ajusta);
            lpL.BottomMargin = vao;
            grade.AddView(linha, lpL);
        }
        return grade;
    }

    static View CelulaDaInsignia(Context c, FicharioDaConta f, string id, int lado, Action<string> abrirCarta)
    {
        var celula = Tema.Coluna(c);
        celula.Clickable = true;
        var catalogo = FicharioDoApp.Da(id);
        string nome = catalogo?.Nome ?? "Insígnia";
        celula.ContentDescription = id == f.EmUso ? nome + ", em uso" : nome;
        celula.Click += (_, _) => abrirCarta(id);
        var moldura = new FrameLayout(c) { Background = Tema.Forma(c, Tema.Cartao, 10, id == f.EmUso ? Tema.Destaque : null) };
        var img = new ImageView(c);
        img.SetScaleType(ImageView.ScaleType.FitCenter);
        img.ImportantForAccessibility = ImportantForAccessibility.No;
        moldura.AddView(img, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        celula.AddView(moldura, Tema.Lp(lado, lado * 7 / 5));
        FicharioDoApp.Mostrar(img, id, f, lado, comMoldura: true);
        if (id == f.EmUso)
        {
            var selo = Tema.Selo(c, "EM USO", Tema.Destaque);
            moldura.AddView(selo, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Top | GravityFlags.Start) { LeftMargin = Tema.Dp(c, 6), TopMargin = Tema.Dp(c, 6) });
        }
        var n = Tema.Texto(c, nome, 12, Tema.TextoApagado);
        n.SetMaxLines(1); n.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        n.SetPadding(Tema.Dp(c, 2), Tema.Dp(c, 4), Tema.Dp(c, 2), 0);
        celula.AddView(n);
        return celula;
    }

    /// <summary>
    /// "Nível 7", a barra e "28/72 XP · 12 insígnias", com a insígnia em uso à esquerda. Os números são os do servidor; sem o <c>xp_conta</c> (conta sem a interface nova) a barra usa só a fração e o texto não traz XP.
    /// Com <paramref name="tocar"/> o cartão inteiro é um botão (a aba Mais abre o fichário por ele).
    /// </summary>
    static View CartaoDoNivel(Context c, FicharioDaConta f, Action? tocar)
    {
        var cartao = Cartao(c);
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 12), Tema.Dp(c, 12), Tema.Dp(c, 12));
        if (tocar != null)
        {
            linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
            linha.Clickable = true;
            linha.Click += (_, _) => tocar();
        }
        if (f.EmUso is { } uso)
        {
            var moldura = new FrameLayout(c) { Background = Tema.Forma(c, Tema.Campo, 8) };
            var img = new ImageView(c);
            img.SetScaleType(ImageView.ScaleType.FitCenter);
            moldura.AddView(img, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            linha.AddView(moldura, Tema.Lp(Tema.Dp(c, 48), Tema.Dp(c, 67)));
            FicharioDoApp.Mostrar(img, uso, f, Tema.Dp(c, 48), comMoldura: true);
            moldura.ContentDescription = "Insígnia em uso: " + (FicharioDoApp.Da(uso)?.Nome ?? "");
        }
        var textos = Tema.Coluna(c);
        textos.SetPadding(f.EmUso != null ? Tema.Dp(c, 14) : 0, 0, Tema.Dp(c, 8), 0);
        textos.AddView(Tema.Texto(c, $"Nível {f.Xp?.Nivel ?? f.NivelConta}", 18, negrito: true));
        double fracao = f.Xp?.Fracao ?? f.FracaoConta;
        textos.AddView(Barra(c, fracao), BarraLp(c));
        string detalhe = f.Xp != null ? $"{f.Xp.Atual}/{f.Xp.Proximo} XP" : "";
        if (f.Insignias.Count > 0) detalhe += (detalhe.Length > 0 ? " · " : "") + (f.Insignias.Count == 1 ? "1 insígnia" : $"{f.Insignias.Count} insígnias");
        if (detalhe.Length > 0) textos.AddView(Tema.Texto(c, detalhe, 13, Tema.TextoApagado));
        if (f.EmUso is { } e && FicharioDoApp.Da(e) is { } cat)
            textos.AddView(Tema.Texto(c, "Em uso: " + cat.Nome, 13, Tema.DestaqueSuave));
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        if (tocar != null) linha.AddView(Tema.Icone(c, Resource.Drawable.ic_seta, Tema.TextoApagado));
        cartao.AddView(linha);
        return cartao;
    }

    static LinearLayout.LayoutParams BarraLp(Context c)
    {
        var lp = Tema.Lp(Tema.Cheio, Tema.Dp(c, 8));
        lp.TopMargin = Tema.Dp(c, 8); lp.BottomMargin = Tema.Dp(c, 6);
        return lp;
    }

    /// <summary>A barra de XP: trilho e preenchimento (dois pedaços com peso, sem animação nem redesenho caro).</summary>
    static View Barra(Context c, double fracao)
    {
        var trilho = Tema.Linha(c);
        trilho.Background = Tema.Forma(c, Tema.Selecionado, 4);
        trilho.ClipToOutline = true;
        float f = (float)Math.Clamp(fracao, 0, 1);
        if (f > 0) trilho.AddView(new View(c) { Background = Tema.Forma(c, Tema.Destaque, 4) }, Tema.Lp(0, Tema.Cheio, f));
        trilho.AddView(new View(c), Tema.Lp(0, Tema.Cheio, 1 - f));
        trilho.ContentDescription = $"{(int)(f * 100)}% para o próximo nível";
        return trilho;
    }
}
