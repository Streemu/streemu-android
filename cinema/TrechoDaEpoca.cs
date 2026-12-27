namespace Streemu.Filme;

/// <summary>
/// O que o envio do filme guarda da época para quem conecta: tudo desde o último quadro-chave ANTES da posição da Sessão até o fim do que já foi lido, sem buraco. O equivalente do
/// <c>TrechoDaEpoca</c> do Windows, sobre os blocos da <see cref="IFonteTs"/> (que já dizem onde está o quadro-chave). Uma cópia só: as filas dos espectadores apontam para os mesmos bytes.
/// <para>
/// Começar do ÚLTIMO quadro-chave lido não serve: o envio lê até 30 s à frente, então esse quadro costuma estar à frente da posição. Quem voltava de uma queda ficava sem o ponto, e a
/// <see cref="RegraDeEpoca"/> abria outra época, derrubando todos.
/// </para>
/// Sem trava nem relógio: quem usa chama sempre sob a mesma trava e passa a posição.
/// </summary>
sealed class TrechoDaEpoca
{
    /// <summary>Teto do trecho guardado (menor que o do PC: é a memória do celular). Cobre os 30 s adiantados mais 10 s até o quadro-chave anterior em filmes de até ~9,5 Mbps; acima dele saem os quadros-chave mais antigos, nunca o meio, e quem volta pode precisar de outra época, como antes.</summary>
    public const int MaxBytes = 48_000_000;
    /// <summary>Folga (s) para trás da posição: a hora de quem assiste e a da Sessão nunca são exatamente a mesma.</summary>
    public const double FolgaS = 0.5;
    /// <summary>
    /// Até que quadro-chave à frente da posição o trecho é urgente (s). O mpv do PC só procura até o último quadro-chave FECHADO: quem volta de uma queda fica com a imagem parada até chegar o
    /// quadro-chave seguinte à posição (medido no Windows em 2026-12-23).
    /// </summary>
    public const double MargemS = 15;

    /// <summary>De um quadro-chave até o seguinte.</summary>
    sealed class Parte { public double Pts; public readonly List<byte[]> Blocos = []; public int Bytes; }

    readonly int _maxBytes;
    readonly LinkedList<Parte> _partes = new();

    public TrechoDaEpoca(int maxBytes = MaxBytes) { _maxBytes = maxBytes; }

    public int Bytes { get; private set; }
    /// <summary>Mbps deste pedaço do filme (0 com menos de dois quadros-chave): uma cena pesada passa muito da média do arquivo.</summary>
    public double Mbps => _partes.Count < 2 || _partes.Last!.Value.Pts <= _partes.First!.Value.Pts ? 0 : (Bytes - _partes.Last.Value.Bytes) * 8 / 1e6 / (_partes.Last.Value.Pts - _partes.First.Value.Pts);

    /// <summary>Época nova: nada do que foi guardado vale.</summary>
    public void Zerar() { _partes.Clear(); Bytes = 0; }

    /// <summary>Guarda o bloco e joga fora o que já venceu para <paramref name="pos"/>. Antes do primeiro quadro-chave (ou depois de um GOP maior que o teto) não há o que guardar.</summary>
    public void Guardar(BlocoTs b, double pos)
    {
        if (b is { Video: true, Chave: true }) _partes.AddLast(new Parte { Pts = b.PtsS });
        if (_partes.Last?.Value is not { } ultima) return;
        ultima.Blocos.Add(b.Dados); ultima.Bytes += b.Dados.Length; Bytes += b.Dados.Length;
        while (Bytes > _maxBytes) Tirar();
        Cortar(pos);
    }

    void Cortar(double pos)
    {
        while (_partes.First?.Next is { } segunda && segunda.Value.Pts <= pos - FolgaS) Tirar();
    }

    void Tirar() { Bytes -= _partes.First!.Value.Bytes; _partes.RemoveFirst(); }

    /// <summary>
    /// O que recebe quem conectou AGORA. <c>Inicio</c>: o quadro-chave em que começa (NaN sem nenhum guardado: vale o próximo). <c>Urgentes</c>: os bytes do começo até o fim do bloco que
    /// começa num quadro-chave <see cref="MargemS"/> ou mais à frente de <paramref name="pos"/>; sem esse quadro-chave, o trecho inteiro.
    /// </summary>
    public (List<(byte[] Dados, bool Chave)> Blocos, double Inicio, int Urgentes) Desde(double pos)
    {
        Cortar(pos);
        var l = new List<(byte[] Dados, bool Chave)>();
        int antes = 0, urgentes = 0;
        foreach (var p in _partes)
        {
            if (urgentes == 0 && antes > 0 && p.Pts >= pos + MargemS) urgentes = antes + p.Blocos[0].Length;
            for (int i = 0; i < p.Blocos.Count; i++) l.Add((p.Blocos[i], i == 0));
            antes += p.Bytes;
        }
        return (l, _partes.First?.Value.Pts ?? double.NaN, urgentes == 0 ? antes : urgentes);
    }
}

/// <summary>
/// Com que ritmo o trecho guardado sai para quem conectou: a conta é a da <c>FilaDoEspectador</c> do Windows, com as medidas dela (2026-12-23). Solto de uma vez, o SRT "live" descarta por
/// atraso, ou seja, abre outro buraco. A parte urgente (até o quadro-chave seguinte à posição) sai mais depressa que o resto.
/// </summary>
sealed class RitmoDaVolta(int bytesUrgentes)
{
    /// <summary>Teto do ritmo urgente (Mbps): num link real de 15 Mbps, 15 quase não perdeu e 16 já perdeu 4,8 MB em 9 s.</summary>
    public const double UrgenteMaxMbps = 15;
    /// <summary>Quanto do upload suposto a parte urgente e quem já está em dia usam juntos.</summary>
    public const double ParteDoUpload = 0.85;
    /// <summary>Quanto de atraso o envio recupera de uma vez (s): tudo de uma vez seria a rajada que perde dados.</summary>
    public const double RecuperaMaxS = 0.25;

    long _mandados;
    double _planejadoS;

    /// <summary>Ainda há parte urgente para sair (lido de outras threads, para dividir o upload).</summary>
    public bool NaUrgencia => Interlocked.Read(ref _mandados) < bytesUrgentes;

    /// <summary>
    /// Mbps do que passa da parte urgente: nunca menos de 1,5x o filme, nem menos do que a fonte pode ler. <paramref name="alcancando"/>: a época ainda não passou da posição, e a fonte daqui lê
    /// a até 4x (<see cref="EnvioFilmeCopia.Ritmo"/>), mais que a do PC. Sair mais devagar que ela atrasaria a imagem de todos depois de cada pulo.
    /// </summary>
    public static double DoTrecho(double uploadMbps, double fluxoMbps, int espectadores, bool alcancando = false) =>
        fluxoMbps * Math.Max(Math.Max(1.5, EnvioFilmeCopia.Ritmo(uploadMbps, fluxoMbps, espectadores, alcancando)),
            Math.Min(4.0, uploadMbps * 0.5 / (Math.Max(0.1, fluxoMbps) * Math.Max(1, espectadores))));

    /// <summary>Mbps da parte urgente, constante desde o primeiro byte: o que sobra do upload depois de quem já passou dela, dividido entre os <paramref name="naUrgencia"/> que estão nela.</summary>
    public static double Urgente(double uploadMbps, double fluxoMbps, int espectadores, int naUrgencia = 1, bool alcancando = false)
    {
        int n = Math.Max(1, espectadores), u = Math.Clamp(naUrgencia, 1, n);
        return Math.Max(DoTrecho(uploadMbps, fluxoMbps, n, alcancando), Math.Min(UrgenteMaxMbps, (ParteDoUpload * uploadMbps - (n - u) * fluxoMbps) / u));
    }

    /// <summary>Saiu um bloco, <paramref name="passouS"/> s depois do começo: quanto esperar (ms) antes do próximo. O que passar do teto de 1 s fica para a espera seguinte. Só a thread do SRT chama.</summary>
    public int Mandou(int bytes, double passouS, double mbpsUrgente, double mbps)
    {
        long urgentes = Math.Clamp(bytesUrgentes - _mandados, 0, bytes);
        Interlocked.Add(ref _mandados, bytes);
        if (!(mbpsUrgente > 0) || !(mbps > 0)) return 0;
        _planejadoS = Math.Max(_planejadoS, passouS - RecuperaMaxS) + urgentes * 8 / (mbpsUrgente * 1e6) + (bytes - urgentes) * 8 / (mbps * 1e6);
        return (int)Math.Clamp((_planejadoS - passouS) * 1000, 0, 1000);
    }
}
