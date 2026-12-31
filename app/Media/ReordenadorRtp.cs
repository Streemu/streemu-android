namespace Streemu.Media;

/// <summary>Um pacote RTP já aberto (sem cabeçalho) do navegador que transmite.</summary>
readonly record struct PacoteRtp(ushort Sequencia, uint Tempo, bool Marca, byte[] Dados);

/// <summary>Um pacote entregue em ordem; <paramref name="PerdeuAntes"/> diz que há um buraco sem volta logo antes dele.</summary>
readonly record struct EntregaRtp(PacoteRtp Pacote, bool PerdeuAntes);

/// <summary>
/// Põe os pacotes RTP em ordem e diz o que pedir de novo (NACK), porque a SIPSorcery entrega na ordem de chegada e não pede reenvio do que recebe.
/// Sem perda não segura nada (atraso zero); com buraco, espera o reenvio até <see cref="EsperaMs"/> e então segue, avisando a perda.
/// Sem thread nem relógio próprios: quem chama passa o instante em ms.
/// </summary>
sealed class ReordenadorRtp
{
    public const int EsperaMs = 300, RepetirNackMs = 60, TentativasDeNack = 4;
    /// <summary>Buraco maior que isto não vale pedir de novo (rajada ou salto de numeração): só o quadro-chave resolve.</summary>
    public const int MaiorBuracoPedido = 200;
    const int SaltoQueReinicia = 3000, MaximoNaFila = 2000;

    readonly SortedDictionary<long, PacoteRtp> _fila = new();
    readonly Dictionary<long, (long Desde, long Pedido, int Vezes)> _faltando = new();
    long _proximo, _maior;
    bool _comecou, _perdaPendente;

    /// <summary>Pacotes que não chegaram na vez deles (contam como perda de rede, mesmo que o reenvio os traga).</summary>
    public long Buracos { get; private set; }
    public long Recuperados { get; private set; }
    public long Perdidos { get; private set; }
    public long Recebidos { get; private set; }

    long Estender(ushort sequencia) => _maior + (short)(sequencia - unchecked((ushort)_maior));

    public void Receber(PacoteRtp p, long agoraMs, List<EntregaRtp> saida, List<ushort> pedir)
    {
        if (!_comecou) { _comecou = true; _proximo = p.Sequencia; _maior = p.Sequencia - 1L; }
        long n = Estender(p.Sequencia);
        if (Math.Abs(n - _maior) > SaltoQueReinicia)
        {
            _fila.Clear(); _faltando.Clear();
            _proximo = n; _maior = n - 1; _perdaPendente = true;
        }
        if (n < _proximo || _fila.ContainsKey(n)) return; // repetido, ou reenvio que chegou depois de a gente desistir
        Recebidos++;
        if (n > _maior + 1)
        {
            long buraco = n - _maior - 1;
            Buracos += buraco;
            if (buraco <= MaiorBuracoPedido)
                for (long s = _maior + 1; s < n; s++) { _faltando[s] = (agoraMs, agoraMs, 1); pedir.Add(unchecked((ushort)s)); }
        }
        if (_faltando.Remove(n)) Recuperados++;
        _fila[n] = p;
        _maior = Math.Max(_maior, n);
        Escoar(saida);
        if (_fila.Count > MaximoNaFila) Desistir(saida);
    }

    /// <summary>Chamar de tempos em tempos (~20 ms): repete o pedido de reenvio e desiste do que passou do prazo.</summary>
    public void Tique(long agoraMs, List<EntregaRtp> saida, List<ushort> pedir)
    {
        while (_fila.Count > 0 && (!_faltando.TryGetValue(_proximo, out var f) || agoraMs - f.Desde >= EsperaMs)) Desistir(saida);
        foreach (var (n, f) in _faltando.ToList())
        {
            if (f.Vezes >= TentativasDeNack || agoraMs - f.Pedido < RepetirNackMs) continue;
            _faltando[n] = (f.Desde, agoraMs, f.Vezes + 1);
            pedir.Add(unchecked((ushort)n));
        }
    }

    void Desistir(List<EntregaRtp> saida)
    {
        long primeiro = _fila.Keys.First();
        Perdidos += primeiro - _proximo;
        for (long s = _proximo; s < primeiro; s++) _faltando.Remove(s);
        _proximo = primeiro;
        _perdaPendente = true;
        Escoar(saida);
    }

    void Escoar(List<EntregaRtp> saida)
    {
        while (_fila.Remove(_proximo, out var p))
        {
            saida.Add(new EntregaRtp(p, _perdaPendente));
            _perdaPendente = false;
            _proximo++;
        }
    }
}
