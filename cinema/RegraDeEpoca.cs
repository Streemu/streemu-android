namespace Streemu.Filme;

/// <summary>
/// O que o <see cref="EnvioFilmeCopia"/> sabe, num instante, para decidir se abre uma "época" nova (a fonte do envio recomeça e o SRT de todo espectador cai).
/// Tudo em s do filme ou s de relógio; NaN onde ainda não se sabe.
/// </summary>
/// <param name="Pos">Posição da Sessão do anfitrião.</param>
/// <param name="PuloPendente">A Sessão pulou (mais de 1 s fora do que o relógio previa) e esse pulo ainda não foi atendido.</param>
/// <param name="FonteAberta">Há uma fonte de envio viva (a primeira época ainda não abriu quando é falso).</param>
/// <param name="FonteParou">A fonte do envio parou no meio, ou não chegou a abrir.</param>
/// <param name="EpocaInicio">Ponto da Sessão em que a época atual foi pedida.</param>
/// <param name="IdadeS">Há quanto tempo a época atual abriu.</param>
/// <param name="SemAvancoS">Há quanto tempo o maior carimbo mandado não sobe (conta desde a abertura da época).</param>
/// <param name="PtsMax">Maior carimbo mandado na época (NaN até o primeiro quadro).</param>
/// <param name="PtsChave">Carimbo do último quadro-chave mandado.</param>
/// <param name="InicioDeTodos">O começo do que TODOS os espectadores conectados têm (o maior "primeiro quadro-chave" entre eles); NaN se nenhum contou o seu.</param>
/// <param name="MaiorPos">A maior posição que a Sessão teve nesta época (voltar não devolve o que o mpv já descartou).</param>
/// <param name="FimDoArquivo">O envio leu o arquivo até o fim.</param>
/// <param name="Seguidas">Quantas reaberturas SEM pulo vieram uma depois da outra (zera com pulo real, espectador novo, troca de arquivo ou época longa).</param>
/// <param name="Tocando">A Sessão está tocando.</param>
/// <param name="HaQuantoAlcancouS">Há quanto tempo o envio "alcançou" nesta época (o último quadro-chave mandado esteve <see cref="RegraDeEpoca.AlcanceAteS"/> à frente da Sessão, ou o arquivo acabou): NaN até acontecer; depois não volta atrás (tocando, o último quadro-chave volta a ficar perto da posição entre um quadro-chave e o seguinte).</param>
/// <param name="NoMesmoPonto">Quantas reaberturas seguidas, com a Sessão parada, recomeçaram no mesmo ponto da época anterior (zera com pulo, espectador novo, troca de arquivo ou ao voltar a tocar).</param>
public readonly record struct EstadoDeEpoca(
    double Pos, bool PuloPendente, bool FonteAberta, bool FonteParou,
    double EpocaInicio, double IdadeS, double SemAvancoS,
    double PtsMax, double PtsChave, double InicioDeTodos, double MaiorPos,
    bool FimDoArquivo, int Seguidas, bool Tocando = true, int NoMesmoPonto = 0, double HaQuantoAlcancouS = double.NaN);

/// <summary>
/// A resposta da regra. <see cref="Abrir"/> falso e <see cref="Segurou"/> não nulo = precisava reabrir mas o freio segurou (o texto vai para o log, uma vez por época).
/// </summary>
/// <param name="Pulo">A época é por causa de um pulo real da Sessão (os outros motivos não são pulo e passam pelo freio).</param>
/// <param name="Livre">Primeira época (ninguém assistia até agora): abre na hora e não entra na conta do freio.</param>
/// <param name="Parou">A época é por causa da fonte do envio que parou ou não abriu (não entra na conta do "mesmo ponto parado").</param>
public readonly record struct DecisaoDeEpoca(bool Abrir, string Motivo, bool Pulo, bool Livre, string? Segurou, bool Parou = false)
{
    public static readonly DecisaoDeEpoca Nada = new(false, "", false, false, null);
}

/// <summary>
/// Espelho da <c>RegraDeEpoca</c> do Windows (<c>app/Streemu/Filme/RegraDeEpoca.cs</c>, 2026-12-20): mudou lá, mude aqui.
/// Quando o envio do filme abre uma época nova (spec 011), como regra pura: sem relógio, processo, rede ou trava, para o teste simular o tempo em passos de 400 ms.
/// Caso de campo de 2026-12-05 e 06 (anfitrião com rede e CPU sobrando, cópia direta, quadro-chave a cada ~10 s): um filme teve 110 épocas em 14 min, e cada época derrubava o
/// SRT de todos os espectadores e fazia o player recarregar. Três laços sem ninguém pular: (A) a época começa no quadro-chave ANTERIOR ao ponto e o envio a reabria antes de
/// alcançá-lo, (B) a saída contava a reabertura por troca de época como "rápida" e dormia 5 s, e ao voltar estava "antes do que quem assiste tem guardado", (C) o primeiro quadro-chave
/// da época não contava como início do espectador e o seguinte, já à frente da posição, reabria no mesmo ponto, para sempre.
/// </summary>
public static class RegraDeEpoca
{
    /// <summary>Quanto atrás da posição o mpv de quem assiste ainda tem (o <c>--demuxer-max-back-bytes</c> da <c>StreamTela</c>): pular para trás dentro disso não recarrega.</summary>
    public const double AtrasS = 40;
    /// <summary>Uma época recém-aberta, sem pulo, tem esse tempo para mandar algo e alcançar a Sessão antes de ser reaberta (arquivo grande leva s para soltar o 1º bloco).</summary>
    public const double AberturaMaxS = 10;
    /// <summary>Uma fonte atrasada que ainda anda não é motivo para reabrir: reabrir recomeça do mesmo quadro-chave (~10 s antes do ponto) e joga fora o que já foi mandado.</summary>
    public const double SemAvancoMaxS = 3;
    /// <summary>Menor intervalo entre duas reaberturas sem pulo; dobra a cada reabertura seguida, até <see cref="IntervaloTetoS"/>.</summary>
    public const double IntervaloBaseS = 3;
    public const double IntervaloTetoS = 24;
    /// <summary>Uma época que viveu mais que isso foi uma época de verdade: a troca dela não conta como laço.</summary>
    public const double EpocaLongaS = 30;
    /// <summary>Enquanto o adiantado é menor que isso, o envio está alcançando a posição e pode ir mais rápido.</summary>
    public const double AlcanceAteS = 2;
    /// <summary>O espectador repete o pedido de recarga a cada 4 a 6 s (Windows e Android): um pedido sem repetição há mais que isso, com a Sessão tocando, já não vale.</summary>
    public const double PedidoVenceS = 7;
    /// <summary>Uma época ainda alcançando a posição não guarda pedido de recarga (reabrir só recomeça do quadro-chave e, quando ela alcançasse, o pedido guardado abriria outra época antes de o espectador mostrar a imagem), mas só até essa idade.</summary>
    public const double AlcancandoTetoS = 180;
    /// <summary>Depois de alcançar, a rede ainda leva isto para entregar ao espectador o quadro-chave seguinte: o mpv só procura (e só mostra o ponto) até o fim da faixa procurável, que só cresce quando chega o quadro-chave SEGUINTE.</summary>
    public const double AlcancouFolgaS = 2;
    /// <summary>Pedido que chega com a época menos velha que isso foi feito antes de o espectador receber a época nova (ele pede de novo se ainda precisar): descartado.</summary>
    public const double PedidoCedoDemaisS = 1.5;
    /// <summary>Com a Sessão parada, reabrir no mesmo ponto (a menos de <see cref="MesmoPontoS"/>) dá o mesmo resultado: só se tenta isso <see cref="MesmoPontoMax"/> vezes seguidas.</summary>
    public const double MesmoPontoS = 0.5;
    public const int MesmoPontoMax = 2;

    /// <summary>
    /// Tempo mínimo de vida da época para ela ser trocada sem pulo, depois de <paramref name="seguidas"/> reaberturas sem pulo seguidas: 3, 6, 12, 24 s (teto). É o freio contra
    /// qualquer laço, qualquer que seja a causa.
    /// </summary>
    public static double IntervaloMinimoS(int seguidas) => Math.Min(IntervaloTetoS, IntervaloBaseS * Math.Pow(2, Math.Clamp(seguidas, 0, 10)));

    /// <summary>A conta do freio depois de abrir uma época: pulo real zera; trocar uma época que viveu mais de <see cref="EpocaLongaS"/> zera; senão mais uma seguida.</summary>
    public static int ProximaContagem(int seguidas, bool pulo, double idadeDaEpocaTrocadaS) => pulo || idadeDaEpocaTrocadaS > EpocaLongaS ? 0 : seguidas + 1;

    public static DecisaoDeEpoca Decidir(in EstadoDeEpoca e)
    {
        if (!e.FonteAberta && !e.FonteParou) return new(true, "alguém começou a assistir", false, true, null);
        if (e.FonteParou)
        {
            // pulo real com a fonte parada: a fonte não vai mandar o ponto, então abre na hora e conta como pulo (zera o freio)
            if (e.PuloPendente) return Abre($"pulo para {e.Pos:0.#} s com a fonte do envio parada", true) with { Parou = true };
            var parou = ComFreio(e, e.FonteAberta ? "a fonte do envio parou" : "a fonte do envio não abriu") with { Parou = true };
            if (parou.Abrir) return parou;
        }
        bool pulo = e.PuloPendente;
        // época que ainda está abrindo, ou fonte atrasada que ainda anda: sem pulo de verdade ela tem tempo (caso de 22/11 no Android: reabrir a cada 400 ms deixava o filme preto)
        bool abrindo = !pulo && e.FonteAberta && !e.FonteParou && (e.IdadeS < AberturaMaxS || e.SemAvancoS < SemAvancoMaxS);
        if (double.IsNaN(e.PtsMax))
        {
            // a época acabou de abrir: os dados do ponto dela estão vindo
            if (Math.Abs(e.Pos - e.EpocaInicio) < 2 || abrindo) return DecisaoDeEpoca.Nada;
            return pulo
                ? Abre($"pulo para {e.Pos:0.#} s antes de a época anterior mandar algo", true)
                : ComFreio(e, $"a época não mandou nada em {AberturaMaxS:0} s (a Sessão está em {e.Pos:0.#} s)");
        }
        double inicio = double.IsNaN(e.InicioDeTodos) ? e.EpocaInicio - 10 : e.InicioDeTodos;
        double atras = Math.Max(inicio, e.MaiorPos - AtrasS);
        if (e.Pos < atras - 0.2)
            return pulo
                ? Abre($"pulo para {e.Pos:0.#} s, antes do que quem assiste tem guardado ({atras:0.#} s)", true)
                : ParadoNoMesmoPonto(e)
                    ? new(false, "", false, false, $"a Sessão está parada em {e.Pos:0.#} s e a época já recomeçou {e.NoMesmoPonto} vezes nesse ponto sem o espectador ter o início ({atras:0.#} s); sem reabrir até pulo, espectador novo ou voltar a tocar")
                    : ComFreio(e, $"a Sessão está em {e.Pos:0.#} s, antes do que quem assiste tem guardado ({atras:0.#} s)");
        double frente = e.FimDoArquivo ? double.MaxValue : pulo ? e.PtsChave : e.PtsMax + 2;
        if (e.Pos > frente && !abrindo)
            return pulo
                ? Abre($"pulo para {e.Pos:0.#} s, além do que já foi mandado ({e.PtsChave:0.#} s)", true)
                : ComFreio(e, $"a Sessão está em {e.Pos:0.#} s, além do que já foi mandado ({e.PtsMax:0.#} s)");
        return DecisaoDeEpoca.Nada;
    }

    static DecisaoDeEpoca Abre(string motivo, bool pulo) => new(true, motivo, pulo, false, null);

    /// <summary>
    /// O envio "alcançou" a posição para quem assiste: o último QUADRO-CHAVE mandado está <see cref="AlcanceAteS"/> à frente da Sessão (o carimbo de qualquer quadro, PtsMax, não serve: medido com o mpv real,
    /// a faixa procurável só cresce quando chega o quadro-chave seguinte, e <c>PosicionarAsync</c> só dá Pronto com o alvo dentro dela), ou o arquivo foi lido até o fim. O EnvioFilmeCopia guarda o instante uma vez por época.
    /// </summary>
    public static bool Alcancou(double ptsChave, double pos, bool fimDoArquivo) => fimDoArquivo || (!double.IsNaN(ptsChave) && ptsChave >= pos + AlcanceAteS);

    /// <summary>Sessão parada, e a época já recomeçou <see cref="MesmoPontoMax"/> vezes seguidas no ponto em que está: reabrir de novo recomeçaria do mesmo quadro-chave (laço C).</summary>
    static bool ParadoNoMesmoPonto(in EstadoDeEpoca e) => !e.Tocando && Math.Abs(e.Pos - e.EpocaInicio) < MesmoPontoS && e.NoMesmoPonto >= MesmoPontoMax;

    /// <summary>A conta do "mesmo ponto parado" depois de abrir uma época: soma só reabertura sem pulo, com a Sessão parada, que recomeça a menos de <see cref="MesmoPontoS"/> da anterior; a da fonte que parou fica como está.</summary>
    public static int ProximoNoMesmoPonto(int atual, bool tocando, bool pulo, bool livre, bool porParada, double posNova, double epocaInicioAnterior)
    {
        if (porParada) return atual;
        return !tocando && !pulo && !livre && Math.Abs(posNova - epocaInicioAnterior) < MesmoPontoS ? atual + 1 : 0;
    }

    /// <summary>
    /// O pedido de recarga de quem assiste (Windows repete a cada 4-5 s, Android a cada 6 s). O anfitrião guarda um por espectador, só se o pedido espera o freio ou um pulo pendente, e os reavalia a cada passada
    /// de 400 ms, sem temporizador. Desistir (não guarda; o espectador repete se ainda precisar): a época já mudou, quem pediu saiu, a época tem menos de <see cref="PedidoCedoDemaisS"/> (o pedido é de antes de ele
    /// receber a época nova), a Sessão está parada no mesmo ponto pela terceira vez, tocando o pedido tem mais de <see cref="PedidoVenceS"/> (pausado não vence por tempo), ou a época ainda está alcançando a
    /// posição: o envio ainda não "alcançou" (<see cref="Alcancou"/>, visto uma vez na época) ou alcançou há menos de <see cref="AlcancouFolgaS"/> (a rede entrega o quadro-chave seguinte), enquanto a fonte avança (avançou há menos de
    /// <see cref="SemAvancoMaxS"/>; sem avançar há mais que isso libera o pedido, para um GOP maior que a leitura adiantada não prender), ou nada mandado e menos de <see cref="AberturaMaxS"/> de idade; até
    /// <see cref="AlcancandoTetoS"/> de idade. Reabrir alcançando só recomeça do quadro-chave anterior, e um pedido guardado abriria outra época no instante em que ela alcançasse, antes de a imagem aparecer.
    /// Esperar: há pulo pendente (a época dele já vem) ou a época ainda não tem o intervalo mínimo do freio (recalculado a cada passada: espectador novo zera o freio e vale na hora). Abrir: o resto.
    /// </summary>
    public static PedidoDeRecarga DecidirPedido(in EstadoDeEpoca e, int epocaDoPedido, int epocaAtual, bool quemPediuAssiste, double idadeDoPedidoS)
    {
        if (epocaDoPedido != epocaAtual || !quemPediuAssiste) return PedidoDeRecarga.Desistir;
        if (e.Tocando && idadeDoPedidoS > PedidoVenceS) return PedidoDeRecarga.Desistir;
        if (ParadoNoMesmoPonto(e)) return PedidoDeRecarga.Desistir;
        if (e.IdadeS < PedidoCedoDemaisS) return PedidoDeRecarga.Desistir;
        bool alcancando = e.IdadeS < AlcancandoTetoS
            && (double.IsNaN(e.PtsMax) ? e.IdadeS < AberturaMaxS
                : double.IsNaN(e.HaQuantoAlcancouS) ? e.SemAvancoS < SemAvancoMaxS : e.HaQuantoAlcancouS < AlcancouFolgaS);
        if (alcancando) return PedidoDeRecarga.Desistir;
        return e.PuloPendente || e.IdadeS < IntervaloMinimoS(e.Seguidas) ? PedidoDeRecarga.Esperar : PedidoDeRecarga.Abrir;
    }

    /// <summary>Reabertura sem pulo: só com a época velha o bastante para o intervalo mínimo da conta de agora.</summary>
    static DecisaoDeEpoca ComFreio(in EstadoDeEpoca e, string motivo)
    {
        double minimo = IntervaloMinimoS(e.Seguidas);
        if (e.IdadeS >= minimo) return Abre(motivo, false);
        return new(false, "", false, false, $"{motivo}; reabertura segurada: a época tem {e.IdadeS:0.#} s e o intervalo mínimo agora é {minimo:0} s");
    }
}

public enum PedidoDeRecarga { Abrir, Esperar, Desistir }
