namespace Streemu.Proto.Transmissao;

/// <summary>
/// A fila de blocos do mux para um espectador do navegador: começa num quadro-chave e, se ele atrasa além do limite, joga tudo fora e volta no próximo.
/// É a mesma regra da fila de quem assiste pelo app (<c>Anfitriao.Espectador</c>). Quem põe nunca espera: a captura não pode travar por causa de um lento.
/// Ex.: <c>fila.Por(bloco, inicioDeChave); if (fila.Proximo(250) is { } b) ponte.Write(b, 0, b.Length);</c>
/// </summary>
sealed class FilaAteChave(int limiteEmBytes)
{
    readonly object _gate = new();
    readonly Queue<byte[]> _blocos = new();
    int _bytes;
    bool _esperaChave = true, _fim;
    long _descartados;

    public long Descartados => Interlocked.Read(ref _descartados);

    public void Por(byte[] bloco, bool inicioDeChave)
    {
        lock (_gate)
        {
            if (_fim) return;
            if (_esperaChave)
            {
                if (!inicioDeChave) return;
                _esperaChave = false;
            }
            if (_bytes + bloco.Length > limiteEmBytes)
            {
                Interlocked.Add(ref _descartados, _blocos.Count + 1);
                _blocos.Clear(); _bytes = 0;
                if (!inicioDeChave) { _esperaChave = true; return; }
            }
            _blocos.Enqueue(bloco);
            _bytes += bloco.Length;
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>O próximo bloco, esperando até <paramref name="esperaMs"/>; nulo = nada (ainda) ou fila fechada.</summary>
    public byte[]? Proximo(int esperaMs)
    {
        lock (_gate)
        {
            if (_blocos.Count == 0 && !_fim) Monitor.Wait(_gate, esperaMs);
            if (_blocos.Count == 0 || _fim) return null;
            var b = _blocos.Dequeue();
            _bytes -= b.Length;
            return b;
        }
    }

    public bool Fechada { get { lock (_gate) return _fim; } }

    public void Fechar()
    {
        lock (_gate) { _fim = true; _blocos.Clear(); _bytes = 0; Monitor.PulseAll(_gate); }
    }
}

/// <summary>
/// Um limite só por live para o quadro-chave que os navegadores pedem: o encoder é um para todos, e o limite de cada par não impede que vários com perda encham
/// a live de todo mundo de quadros-chave. Quem acabou de entrar não passa por aqui. O pedido recusado fica pendente e não se perde: o par tem a janela dele e só
/// pediria de novo dali a 2 s. Ex.: <c>if (limite.Pedir(agora)) captura.PedirChave();</c> e, a cada bloco do mux, o mesmo com <see cref="Atender"/>.
/// </summary>
sealed class LimiteDeChave
{
    public const int EntrePedidosMs = 2000;
    /// <summary>Um quadro-chave saiu há menos que isto: o pedido é de antes de ele chegar.</summary>
    public const int DepoisDeUmaChaveMs = 1000;
    readonly object _gate = new();
    long? _atendido, _saiu;
    volatile bool _pendente;

    /// <summary>Um quadro-chave saiu do mux: serve também a quem estava esperando.</summary>
    public void Saiu(long agoraMs) { lock (_gate) { _saiu = agoraMs; _pendente = false; } }

    /// <summary>Um par pediu. Verdadeiro: peça o quadro-chave agora. Falso: ficou pendente para o <see cref="Atender"/>.</summary>
    public bool Pedir(long agoraMs)
    {
        lock (_gate) { _pendente = true; return Liberar(agoraMs); }
    }

    /// <summary>Há pedido pendente que o limite já deixa atender? Barato quando não há nada: é chamado a cada bloco do mux.</summary>
    public bool Atender(long agoraMs)
    {
        if (!_pendente) return false;
        lock (_gate) return _pendente && Liberar(agoraMs);
    }

    bool Liberar(long agoraMs)
    {
        if (agoraMs - _saiu < DepoisDeUmaChaveMs || agoraMs - _atendido < EntrePedidosMs) return false;
        _atendido = agoraMs;
        _pendente = false;
        return true;
    }
}
