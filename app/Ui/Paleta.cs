using Android.Content;
using Android.Graphics;

namespace Streemu.Proto.Ui;

/// <summary>Marca a tela que fica escura nos dois temas (player e filme: o fundo é o vídeo). <see cref="Paleta.De"/> devolve a escura para ela.</summary>
interface IFixoEscuro { }

/// <summary>
/// Os valores de cor de um tema: os tokens <c>--tela-*</c> do app Windows (<c>web/src/tokens.css</c>), a identidade ameixa (plano 007).
/// Os nomes daqui são os do Android; o token do Windows vem no comentário.
/// Uso: <c>var fundo = Paleta.Clara.Fundo;</c> ou, para uma tela, <c>Paleta.De(contexto).CorTexto</c>.
/// </summary>
sealed record Paleta
{
    public required bool Claro { get; init; }
    public required Color Fundo { get; init; }            // fundo
    public required Color Cartao { get; init; }           // cartao
    public required Color Campo { get; init; }            // campo
    public required Color Barra { get; init; }            // titulo
    public required Color Borda { get; init; }            // borda-suave: a de cartão
    public required Color BordaForte { get; init; }       // borda: a de controle
    public required Color Fio { get; init; }              // borda-suave a 45%: a linha entre as partes de um cartão, mais discreta que uma borda
    public required Color CorTexto { get; init; }         // texto
    public required Color TextoApagado { get; init; }     // texto-suave
    public required Color Destaque { get; init; }         // realce: o pé do degradê do botão principal
    public required Color DestaqueClaro { get; init; }    // o topo do degradê (realce-hover no escuro)
    public required Color DestaqueSuave { get; init; }    // realce-suave
    public required Color Selecionado { get; init; }      // selecionado
    public required Color Neutro { get; init; }
    public required Color TextoNeutro { get; init; }
    public required Color Ok { get; init; }
    public required Color Aviso { get; init; }
    public required Color Erro { get; init; }             // erro-texto: texto de erro e de "ao vivo"
    public required Color AoVivo { get; init; }           // perigo: FUNDO de selo, anel, ponto e botão perigoso
    public required Color SeloFundo { get; init; }        // selo-fundo: o selo de novidade
    public required Color SeloTexto { get; init; }        // selo-texto
    public required Color Luz { get; init; }              // a luz quente de um canto (FundoDaSala)
    public required Color Brilho { get; init; }           // o ripple do toque: véu branco no escuro, véu escuro no claro
    public required Color TrilhoDesligado { get; init; }  // a Chave desligada
    public required Color PuxadorLigado { get; init; }    // SwitchThumbOn
    public required Color PuxadorDesligado { get; init; } // SwitchThumbOff
    public required BotaoDeTemaCores Botao { get; init; }

    /// <summary>A paleta de uma tela: a escura fixa para as <see cref="IFixoEscuro"/>, a ativa para as outras. Ex.: <c>Paleta.De(this).Fundo</c></summary>
    public static Paleta De(Context c) => c is IFixoEscuro ? Escura : Atual;

    static Color Hex(string html) => Color.ParseColor(html);

    public static readonly Paleta Escura = new()
    {
        Claro = false,
        Fundo = Hex("#33283D"), Cartao = Hex("#3E3249"), Campo = Hex("#2B2135"), Barra = Hex("#2E2438"), Borda = Hex("#52425E"), BordaForte = Hex("#8F7C9B"),
        Fio = Color.Argb(115, 0x52, 0x42, 0x5E), CorTexto = Hex("#F6EEF4"), TextoApagado = Hex("#CDBBD6"),
        Destaque = Hex("#7D47AE"), DestaqueClaro = Hex("#8F59BD"), DestaqueSuave = Hex("#CBA9DA"), Selecionado = Hex("#4B3558"),
        Neutro = Hex("#4A3C57"), TextoNeutro = Hex("#F6EEF4"),
        Ok = Hex("#3DDC6A"), Aviso = Hex("#F0B232"), Erro = Hex("#FF8C92"), AoVivo = Hex("#C73A45"),
        SeloFundo = Hex("#EFA8AE"), SeloTexto = Hex("#26063F"), Luz = Color.Argb(34, 0xEF, 0xA8, 0xAE),
        Brilho = Color.Argb(60, 255, 255, 255), TrilhoDesligado = Hex("#4A3C57"), PuxadorLigado = Color.White, PuxadorDesligado = Color.White,
        Botao = new BotaoDeTemaCores
        {
            TrilhoA = Hex("#43364E"), TrilhoB = Hex("#2F2539"), BordaDoTrilho = Hex("#6B5A78"), Ocioso = Hex("#B9A5C6"),
            PuxadorA = Hex("#A06BCB"), PuxadorB = Hex("#7D47AE"), Brilhinho = Hex("#CBA9DA"), Sombra = Color.Argb(70, 8, 6, 18),
            Lua = Hex("#F6F1FF"), Sol = Hex("#FFF9ED"), Aro = Color.Argb(107, 0xC9, 0xBC, 0xFF),
        },
    };

    public static readonly Paleta Clara = new()
    {
        Claro = true,
        Fundo = Hex("#F9F4F6"), Cartao = Hex("#F0E8EF"), Campo = Hex("#FFFFFF"), Barra = Hex("#EADFEA"), Borda = Hex("#DDCFDD"), BordaForte = Hex("#8E7A99"),
        Fio = Color.Argb(115, 0xDD, 0xCF, 0xDD), CorTexto = Hex("#2A1740"), TextoApagado = Hex("#65506F"),
        Destaque = Hex("#785890"), DestaqueClaro = Hex("#8669A0"), DestaqueSuave = Hex("#664A7E"), Selecionado = Hex("#E8DCEA"),
        Neutro = Hex("#E6DAE6"), TextoNeutro = Hex("#3C2A4A"),
        Ok = Hex("#0F6E3E"), Aviso = Hex("#8B5B08"), Erro = Hex("#BD3544"), AoVivo = Hex("#BD3544"),
        SeloFundo = Hex("#EFA8AE"), SeloTexto = Hex("#26063F"), Luz = Color.Argb(46, 0xEF, 0xA8, 0xAE),
        Brilho = Color.Argb(40, 52, 49, 68), TrilhoDesligado = Hex("#CDB9D2"), PuxadorLigado = Color.White, PuxadorDesligado = Hex("#8E7A99"),
        Botao = new BotaoDeTemaCores
        {
            TrilhoA = Hex("#EFE5F0"), TrilhoB = Hex("#E4D7E6"), BordaDoTrilho = Hex("#CDB9D2"), Ocioso = Hex("#8E7A99"),
            PuxadorA = Hex("#9A74B8"), PuxadorB = Hex("#785890"), Brilhinho = Hex("#664A7E"), Sombra = Color.Argb(41, 52, 43, 74),
            Lua = Hex("#F6F1FF"), Sol = Hex("#FFF9ED"), Aro = Color.Argb(107, 0xC9, 0xBC, 0xFF),
        },
    };

    /// <summary>A paleta que vale para as telas normais: a escolhida (<see cref="Tema.Aplicar"/>). O padrão, até alguém escolher, é a escura. Fica depois de
    /// <see cref="Escura"/> de propósito: os campos estáticos são inicializados na ordem do texto.</summary>
    public static Paleta Atual { get; set; } = Escura;
}

/// <summary>As cores do botão sol/lua (o pacote "Botão" do app Windows: <c>ThemePalette.Toggle*</c>).</summary>
sealed record BotaoDeTemaCores
{
    public required Color TrilhoA { get; init; }
    public required Color TrilhoB { get; init; }
    public required Color BordaDoTrilho { get; init; }
    public required Color Ocioso { get; init; }
    public required Color PuxadorA { get; init; }
    public required Color PuxadorB { get; init; }
    public required Color Brilhinho { get; init; }
    public required Color Sombra { get; init; }
    public required Color Lua { get; init; }
    public required Color Sol { get; init; }
    public required Color Aro { get; init; }
}
