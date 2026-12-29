namespace Streemu.Proto.Player;

/// <summary>Um retângulo em pixels dentro da área do player.</summary>
readonly record struct Ret(int X, int Y, int W, int H);

/// <summary>
/// Onde fica cada coisa no player (spec 003), como conta pura: sem view, só números e retângulos.
/// Grade: as peças do mesmo tamanho, no número de colunas que deixa cada vídeo maior (a última linha incompleta fica centralizada).
/// Destaque: a principal ocupa a área inteira e as outras ficam em miniaturas numa fileira horizontal no canto de baixo à esquerda,
/// cada uma 16:9 e a fileira com no máximo 1/4 da altura (a mesma ideia da ênfase do Windows, TileLayout.cs).
/// Também ficam aqui o tamanho da aproximação, o que cabe na linha de botões e onde vão as mensagens.
/// Uso: <c>var r = DisposicaoDoPlayer.Grade(4, 1280, 720, gap: 8);</c>
/// </summary>
static class DisposicaoDoPlayer
{
    public const double Proporcao = 16.0 / 9;
    const double AlturaMaximaDasMiniaturas = 0.25;
    const double LarguraMaximaDaMiniatura = 0.40;   // em pé, uma miniatura sozinha ocupava a tela quase toda
    const double AproximacaoMaxima = 2;

    public static Ret[] Grade(int quantas, int largura, int altura, int gap)
    {
        if (quantas <= 0 || largura <= 0 || altura <= 0) return [];
        int melhor = 1; double melhorLado = -1;
        for (int colunas = 1; colunas <= quantas; colunas++)
        {
            int linhas = (quantas + colunas - 1) / colunas;
            double lado = LadoDoVideo((largura - gap * (colunas - 1)) / (double)colunas, (altura - gap * (linhas - 1)) / (double)linhas);
            if (lado >= melhorLado) { melhorLado = lado; melhor = colunas; }   // empate: mais colunas (janela larga fica lado a lado)
        }
        return Colocar(quantas, melhor, largura, altura, gap);
    }

    public static Ret[] Destaque(int quantas, int principal, int largura, int altura, int gap, int margem, int margemInferior)
    {
        if (quantas <= 0 || largura <= 0 || altura <= 0) return [];
        var r = new Ret[quantas];
        r[principal] = new Ret(0, 0, largura, altura);
        int minis = quantas - 1;
        if (minis == 0) return r;
        int dispoLargura = largura - 2 * margem - gap * (minis - 1);
        int mw = Math.Max(1, (int)Math.Min(Math.Min(altura * AlturaMaximaDasMiniaturas * Proporcao, dispoLargura / (double)minis), largura * LarguraMaximaDaMiniatura));
        int mh = Math.Max(1, (int)Math.Round(mw / Proporcao));
        int y = altura - margemInferior - mh;
        for (int i = 0, k = 0; i < quantas; i++)
            if (i != principal) r[i] = new Ret(margem + k++ * (mw + gap), Math.Max(0, y), mw, mh);
        return r;
    }

    /// <summary>
    /// Dois toques na live: o vídeo (<paramref name="w"/> por <paramref name="h"/>) cresce até preencher a altura da peça, no máximo ao dobro, e as laterais saem da tela.
    /// Quem já preenche a altura fica como está.
    /// </summary>
    public static (int W, int H) Aproximar(int w, int h, int alturaDaPeca)
    {
        if (w <= 0 || h <= 0 || h >= alturaDaPeca) return (w, h);
        double f = Math.Min(AproximacaoMaxima, (double)alturaDaPeca / h);
        return ((int)Math.Round(w * f), (int)Math.Round(h * f));
    }

    /// <summary>
    /// A parte de baixo dos controles: os emojis (<paramref name="emojis"/> botões, com a carinha; zero se a live não aceita mensagens), a pílula "Mensagem" e os ícones
    /// (<paramref name="fixos"/> estão sempre lá). "+" (mais uma live) e o de layout entram na linha se a pílula ainda ficar com <paramref name="pilula"/>; senão vão para
    /// "Mais opções". Com a tela <paramref name="baixa"/> (deitado) e largura para tudo, é uma linha só.
    /// </summary>
    public static (bool UmaLinha, bool Mais, bool Layout) LinhaDeBaixo(int largura, bool baixa, int alvo, int emojis, int pilula, int fixos, bool querMais, bool querLayout)
    {
        int livre = largura - fixos * alvo - (emojis > 0 ? pilula : 0);
        bool mais = querMais && livre >= alvo;
        if (mais) livre -= alvo;
        bool layout = querLayout && livre >= alvo;
        if (layout) livre -= alvo;
        return (emojis > 0 && baixa && livre >= emojis * alvo, mais, layout);
    }

    /// <summary>
    /// As margens das mensagens dentro de uma peça. Logo abaixo do vídeo (<paramref name="fimDoVideo"/>), se ali sobram <paramref name="minimo"/> px fora do que está
    /// <paramref name="tapado"/> e do que os controles vão tapar (<paramref name="reserva"/>: sem ela as mensagens pulariam a cada toque); senão sobre o vídeo, no pé (<c>Cima</c> zero), subindo o que está tapado até o <paramref name="limite"/>.
    /// </summary>
    public static (int Cima, int Baixo) Mensagens(int alturaDaPeca, int fimDoVideo, bool podeAbaixo, int tapado, int reserva, int limite, int minimo) =>
        podeAbaixo && alturaDaPeca - fimDoVideo - Math.Max(tapado, reserva) >= minimo ? (fimDoVideo, tapado) : (0, Math.Min(tapado, limite));

    /// <summary>O maior vídeo 16:9 que cabe numa célula do tamanho dado (a largura do vídeo).</summary>
    static double LadoDoVideo(double w, double h) => Math.Min(w, h * Proporcao);

    static Ret[] Colocar(int quantas, int colunas, int largura, int altura, int gap)
    {
        int linhas = (quantas + colunas - 1) / colunas;
        int cw = (largura - gap * (colunas - 1)) / colunas, ch = (altura - gap * (linhas - 1)) / linhas;
        var r = new Ret[quantas];
        for (int i = 0; i < quantas; i++)
        {
            int linha = i / colunas, coluna = i % colunas;
            int naLinha = Math.Min(colunas, quantas - linha * colunas);
            int sobra = (colunas - naLinha) * (cw + gap) / 2;   // a última linha incompleta fica centralizada
            r[i] = new Ret(sobra + coluna * (cw + gap), linha * (ch + gap), cw, ch);
        }
        return r;
    }
}
