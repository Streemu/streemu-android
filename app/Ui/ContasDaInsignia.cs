using Streemu.Proto.Player;

namespace Streemu.Proto.Ui;

/// <summary>Onde ficam a insígnia, os textos e o rodapé das telas cheias, em px da área útil (já sem as barras do sistema).</summary>
readonly record struct ArranjoDaInsignia(Ret Carta, Ret Texto, Ret Rodape);

/// <summary>
/// As contas puras da insígnia em tela cheia (revelação e insígnia grande), sem view: tamanho e posição, ordem por raridade, colunas da grade e cores. Testadas em testes/Qualidade.
/// Uso: <c>var a = ContasDaInsignia.Arranjar(1080, 2200, texto: 500, rodape: 0, topo: 170, folga: 26, ladoMinimo: 350, ladoMaximo: 1150, coluna: 900);</c>
/// </summary>
static class ContasDaInsignia
{
    const int AlfaDoSelo = 22, AlfaDoSeloNoEscuro = 14;   // a cor da raridade sobre o fundo, em %; no escuro menos, para a cor cheia do texto passar de 4,5:1

    const int Orelhas = 15;   // % da largura

    /// <summary>Deitado (mais largo que alto), a largura da coluna da direita; em pé, 0.</summary>
    public static int Coluna(int largura, int altura, int coluna) => largura > altura ? Math.Min(coluna, largura / 2) : 0;

    /// <summary>
    /// Em pé: insígnia em cima (até 84% da largura), os textos logo abaixo e o rodapé no pé; a sobra de altura se divide acima da insígnia (2/5) e abaixo dos textos, para o nome nunca ficar longe dela.
    /// Deitado: insígnia à esquerda, textos e rodapé na coluna da direita. Com texto grande a insígnia encolhe até o mínimo e os textos ganham o que sobrar (quem chama deixa rolar).
    /// <paramref name="topo"/> é a faixa dos cantos (o "×" e o contador), dos lados e de altura: uma insígnia estreita o bastante passa entre eles e usa essa altura.
    /// </summary>
    public static ArranjoDaInsignia Arranjar(int largura, int altura, int texto, int rodape, int topo, int folga, int ladoMinimo, int ladoMaximo, int coluna)
    {
        int col = Coluna(largura, altura, coluna);
        if (col > 0)
        {
            // as orelhas da moldura do motor passam 15% da largura acima da insígnia: deitado, sem este espaço, o topo da tela as corta
            int area = largura - col, cabe = Math.Max(1, (altura - 2 * folga) * 100 / (140 + Orelhas));
            int l = Math.Min(Math.Clamp(Math.Min(area * 78 / 100, cabe), ladoMinimo, ladoMaximo), cabe);
            int a = l * 7 / 5;
            return new(new Ret((area - l) / 2, (altura - a + l * Orelhas / 100) / 2, l, a), new Ret(area, topo, col, Math.Max(0, altura - topo - rodape)), new Ret(area, altura - rodape, col, rodape));
        }
        int porLargura = largura * 84 / 100;
        int porAltura = (altura - topo - 2 * folga - texto - rodape) * 5 / 7;
        // tela baixa: a insígnia que cabe entre os dois cantos sobe até a beirada em vez de encolher
        int entreOsCantos = Math.Min((altura - 2 * folga - texto - rodape) * 5 / 7, largura - 2 * topo);
        if (entreOsCantos > porAltura && porAltura < porLargura) { porAltura = entreOsCantos; topo = 0; }
        int lado = Math.Min(Math.Clamp(Math.Min(porLargura, porAltura), ladoMinimo, ladoMaximo), porLargura);
        int h = lado * 7 / 5;
        int sobra = Math.Max(0, altura - topo - 2 * folga - h - texto - rodape);
        int y = topo + folga + sobra * 2 / 5;
        int textoY = y + h + folga;
        return new(new Ret((largura - lado) / 2, y, lado, h), new Ret(0, textoY, largura, Math.Max(0, altura - rodape - textoY)), new Ret(0, altura - rodape, largura, rodape));
    }

    static int Peso(string? raridade) => raridade switch { "incomum" => 1, "rara" => 2, "ultrarara" => 3, "única" or "unica" => 4, _ => 0 };

    /// <summary>Da mais comum para a melhor; dentro da raridade fica a ordem em que vieram.</summary>
    public static List<string> Ordenar(IEnumerable<string> ids, Func<string, string?> raridade) => ids.OrderBy(id => Peso(raridade(id))).ToList();

    /// <summary>3 por linha no celular em pé, mais em tela larga.</summary>
    public static int Colunas(int larguraDp) => Math.Clamp(larguraDp / 130, 3, 6);

    /// <summary>Quando a insígnia <paramref name="i"/> de <paramref name="total"/> vira na grade, em ms: 70 entre uma e outra, e a última começa até os 600 ms (com a virada, ~800).</summary>
    public static int AtrasoDaCascata(int i, int total) => total <= 1 ? 0 : i * Math.Min(70, 600 / (total - 1));

    /// <summary>A força do halo atrás da insígnia (0 a 255): discreto na comum, mais presente nas melhores.</summary>
    public static int AlfaDoHalo(string? raridade) => Peso(raridade) switch { 4 => 112, 3 => 100, 2 => 68, 1 => 54, _ => 36 };

    /// <summary>As cores do app Windows (0xRRGGBB); no claro, as versões escuras delas.</summary>
    public static int CorDaRaridade(string? raridade, bool claro) => Peso(raridade) switch
    {
        1 => claro ? 0x2F8F52 : 0x7FE39A,
        2 => claro ? 0x2A6FC4 : 0x6FB6FF,
        3 => claro ? 0x8F3FC0 : 0xD58BFF,
        4 => claro ? 0x0F7D62 : 0x7DFFD6,
        _ => claro ? 0x5C6675 : 0xD8DDE6,
    };

    public static int Misturar(int cor, int fundo, int porCento)
    {
        int Canal(int d) => (((cor >> d) & 255) * porCento + ((fundo >> d) & 255) * (100 - porCento)) / 100;
        return Canal(16) << 16 | Canal(8) << 8 | Canal(0);
    }

    /// <summary>A razão de contraste da WCAG, de 1 a 21.</summary>
    public static double Contraste(int a, int b)
    {
        static double Linear(int v) { double c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        static double Luz(int c) => 0.2126 * Linear((c >> 16) & 255) + 0.7152 * Linear((c >> 8) & 255) + 0.0722 * Linear(c & 255);
        double la = Luz(a), lb = Luz(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    public static int FundoDoSelo(string? raridade, bool claro, int fundo) => Misturar(CorDaRaridade(raridade, claro), fundo, claro ? AlfaDoSelo : AlfaDoSeloNoEscuro);

    /// <summary>O texto do selo: no escuro, a cor cheia da raridade; no claro, ela puxada para a cor do texto até dar 4,5:1 sobre o fundo do selo.</summary>
    public static int TextoDoSelo(string? raridade, bool claro, int fundo, int texto)
    {
        int cheia = CorDaRaridade(raridade, claro), cor = cheia, selo = FundoDoSelo(raridade, claro, fundo);
        for (int p = 90; claro && p >= 0 && Contraste(cor, selo) < 4.5; p -= 10) cor = Misturar(cheia, texto, p);
        return cor;
    }
}
