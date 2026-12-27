using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Text.Style;
using Android.Widget;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>
/// O nome enfeitado do Ateliê (spec 057, seção 6) no celular: fonte só com as famílias do sistema, efeito e placa simples, tudo parado. O desenho caprichado é o do PC.
/// Chamar no lugar do <see cref="NomeColorido.Aplicar"/>, num TextView recém-criado. Ex.: <c>NomeEnfeitado.Aplicar(nome, vis?.Cor, vis?.Estilo)</c>
/// </summary>
static class NomeEnfeitado
{
    public static void Aplicar(TextView t, string? cor, EstiloDoNome? estilo)
    {
        Fonte(t, estilo?.Fonte); // antes da cor: o degradê é medido com a fonte certa
        if (estilo?.Efeito != "horizonte") NomeColorido.Aplicar(t, cor); // o Horizonte tem a cor dele, e o degradê voltaria a cada layout (letra escura na faixa escura)
        Placa(t, estilo?.Placa);
        Efeito(t, cor, estilo?.Efeito);
    }

    static Color Hex(string c) => Color.ParseColor(c);

    static void Fonte(TextView t, string? fonte)
    {
        (string Familia, TypefaceStyle Estilo)? f = fonte switch
        {
            "livro" => ("serif", TypefaceStyle.Bold),
            "caderno" => ("casual", TypefaceStyle.Normal),
            "carta" => ("cursive", TypefaceStyle.Normal),
            "gibi" => ("casual", TypefaceStyle.Bold),
            "terminal" => ("monospace", TypefaceStyle.Bold),
            "cartaz" => ("sans-serif-condensed", TypefaceStyle.Bold),
            "conto" => ("serif", TypefaceStyle.Italic),
            "rabisco" => ("cursive", TypefaceStyle.Bold),
            _ => null,
        };
        if (f is not { } escolhida) return;
        t.SetTypeface(Typeface.Create(escolhida.Familia, escolhida.Estilo), escolhida.Estilo);
        if (fonte == "cartaz") t.SetAllCaps(true);
    }

    /// <summary>Uma faixa suave atrás do nome: fraca o bastante para o texto continuar legível nos dois temas.</summary>
    static void Placa(TextView t, string? placa)
    {
        (string A, string B)? p = placa switch
        {
            "xadrez" => ("#C2576B", "#E0A93A"), "bolinhas" => ("#E58BB5", "#9A8AD0"), "cozinha" => ("#E8A98F", "#E0A93A"), "noite" => ("#4F5F9A", "#7D4A78"),
            "bosque" => ("#4A8A52", "#94A872"), "fogueira" => ("#D9622B", "#E0A93A"), "vitral" => ("#3E8ED0", "#C0569A"), "fliperama" => ("#8E5BD6", "#2FA3C0"),
            "aurora" => ("#2FC08F", "#8E5BD6"), _ => null,
        };
        if (p is not { } cores) return;
        Color a = Hex(cores.A), b = Hex(cores.B);
        var fundo = new GradientDrawable(GradientDrawable.Orientation.LeftRight!, new int[] { Color.Argb(80, a.R, a.G, a.B).ToArgb(), Color.Argb(40, b.R, b.G, b.B).ToArgb() });
        Faixa(t, fundo);
    }

    static void Faixa(TextView t, GradientDrawable fundo)
    {
        var c = t.Context!;
        fundo.SetCornerRadius(Tema.Dp(c, 8));
        t.Background = fundo;
        t.SetPadding(Tema.Dp(c, 6), t.PaddingTop, Tema.Dp(c, 6), t.PaddingBottom);
    }

    static void Efeito(TextView t, string? cor, string? efeito)
    {
        if (efeito == null) return;
        var c = t.Context!;
        bool claro = Tema.Atual.Claro;
        switch (efeito)
        {
            case "contorno": t.SetShadowLayer(Tema.Dp(c, 2), 0, 0, Hex(claro ? "#9A74B8" : "#8F59BD")); break;
            case "pop": t.SetShadowLayer(1, Tema.Dp(c, 2), Tema.Dp(c, 2), Hex(claro ? "#EFA8AE" : "#8F59BD")); break;
            case "costura": t.Paint!.UnderlineText = true; break;
            case "ouro":
                if (cor == null) NomeColorido.PintarDegrade(t, Cores(claro, ["#8A5A00", "#B47E0A", "#8A5A00"], ["#FFE9A8", "#E0A93A", "#FFD36E"]), null, vertical: true);
                else t.SetShadowLayer(1, Tema.Dp(c, 1), Tema.Dp(c, 1), Hex("#D9A11F"));
                break;
            case "neon": t.SetShadowLayer(Tema.Dp(c, 6), 0, 0, Hex("#B896FF")); break;
            case "aurora":
                if (cor == null) NomeColorido.PintarDegrade(t, Cores(claro, ["#0F7A58", "#3D55C0", "#7A2FB0"], ["#5CF0BC", "#8FA8FF", "#D39BFF"]), null, vertical: false);
                else t.SetShadowLayer(Tema.Dp(c, 6), 0, 0, Hex("#34E8AA"));
                break;
            case "encanto":
                if (cor == null) NomeColorido.PintarDegrade(t, Cores(claro, ["#6E3BB0", "#A0468F"], ["#EBD2FF", "#C39BFF"]), null, vertical: true);
                t.SetShadowLayer(Tema.Dp(c, 5), 0, 0, Hex("#BE82FF"));
                break;
            case "aovivo": Sinais(t, "● ", "", Tema.AoVivo); break;
            case "estelar": Sinais(t, "✦ ", " ✦", Hex(claro ? "#C78A00" : "#FFE39A")); break;
            case "horizonte":
                t.SetTextColor(Hex("#E9FFF6"));
                var fundo = new GradientDrawable();
                fundo.SetColor(Hex("#0B1014"));
                Faixa(t, fundo);
                break;
        }
    }

    static int[] Cores(bool claro, string[] noClaro, string[] noEscuro) => (claro ? noClaro : noEscuro).Select(x => Hex(x).ToArgb()).ToArray();

    /// <summary>Um sinal colorido antes e depois do nome; o leitor de tela continua lendo só o nome.</summary>
    static void Sinais(TextView t, string antes, string depois, Color cor)
    {
        var nome = t.Text ?? "";
        var texto = new SpannableString(antes + nome + depois);
        texto.SetSpan(new ForegroundColorSpan(cor), 0, antes.Length, SpanTypes.ExclusiveExclusive);
        if (depois.Length > 0) texto.SetSpan(new ForegroundColorSpan(cor), antes.Length + nome.Length, antes.Length + nome.Length + depois.Length, SpanTypes.ExclusiveExclusive);
        t.TextFormatted = texto;
        t.ContentDescription = nome;
    }
}
