namespace Streemu.Filme;

/// <summary>
/// A fila de blocos de UM espectador do filme pela transmissão (spec 028, 5.2). O <see cref="EnvioFilmeCopia"/> enfileira (nunca espera); a thread de SRT dele chama <see cref="Proximo"/>.
/// Uma saída vive enquanto o espectador está na sessão; a cada época o SRT dele reabre e a saída é <see cref="EnvioFilmeCopia.Conectar"/>-ada de novo.
/// Quem não dá conta do upload não atrasa os outros: passou de <see cref="FilaMaxBytes"/> (mais o teto do trecho guardado, enquanto ele sai), a fila dele é jogada fora e recomeça no próximo quadro-chave.
/// </summary>
public sealed class SaidaFilme
{
    /// <summary>Teto da fila em dia: ~3 s de um filme de 40 Mbps. O SRT live descarta por atraso; acumular mais só atrasa quem assiste.</summary>
    public const int FilaMaxBytes = 16_000_000;

    public string Id { get; }
    public string Apelido { get; }
    /// <summary>A época em que esta saída foi conectada; o laço de SRT fecha a conexão quando o envio passa para outra.</summary>
    public int EpocaConectada { get; internal set; } = -1;
    public long BytesEnviados;
    public long BlocosDescartados;

    internal double Inicio = double.NaN;   // só sob o _dist do envio: s do primeiro quadro-chave que este espectador recebeu na época
    internal bool Ativa;                   // só sob o _dist do envio

    readonly object _g = new();
    readonly Queue<(byte[] Dados, bool Chave)> _fila = new();
    int _bytes, _maximo = FilaMaxBytes;
    volatile RitmoDaVolta? _volta;
    readonly System.Diagnostics.Stopwatch _comecou = new();
    bool _esperaChave = true, _fechada;

    public SaidaFilme(string id, string apelido) { Id = id; Apelido = apelido; }

    public int BytesNaFila => Volatile.Read(ref _bytes);

    /// <summary>O ritmo do trecho guardado, enquanto a fila ainda não esvaziou uma vez; nulo com ela em dia.</summary>
    internal RitmoDaVolta? Volta => _volta;
    internal double DesdeQueComecouS { get { lock (_g) return _comecou.Elapsed.TotalSeconds; } }

    /// <summary>O espectador conectou: a fila passa a ser o trecho guardado (vazio = espera o próximo quadro-chave).</summary>
    internal void Comecar(List<(byte[] Dados, bool Chave)> trecho, int bytesUrgentes)
    {
        lock (_g)
        {
            _fila.Clear(); _bytes = 0;
            foreach (var b in trecho) { _fila.Enqueue(b); _bytes += b.Dados.Length; }
            // pelo teto do trecho, não pelo que há agora: quem conecta logo que a época abre pega um trecho pequeno, e a fonte ainda vai ler rápido até passar da posição
            _maximo = (_bytes == 0 ? 0 : TrechoDaEpoca.MaxBytes) + FilaMaxBytes;
            _esperaChave = _bytes == 0;
            _volta = _bytes == 0 ? null : new RitmoDaVolta(bytesUrgentes);
            _comecou.Restart();
            Monitor.Pulse(_g);
        }
    }

    /// <summary>Chamado pela thread da época: nunca espera.</summary>
    internal void Enfileirar(byte[] bloco, bool chave)
    {
        lock (_g)
        {
            if (_fechada) return;
            if (_esperaChave)
            {
                if (!chave) return;
                _esperaChave = false;
            }
            if (_bytes + bloco.Length > _maximo)
            {
                Interlocked.Add(ref BlocosDescartados, _fila.Count + 1);
                _fila.Clear(); _bytes = 0;
                if (!chave) { _esperaChave = true; return; }
            }
            _fila.Enqueue((bloco, chave));
            _bytes += bloco.Length;
            Monitor.Pulse(_g);
        }
    }

    /// <summary>O próximo bloco para o SRT, ou nulo se nada chegou em <paramref name="esperaMs"/> (ou a saída fechou).</summary>
    public byte[]? Proximo(int esperaMs)
    {
        lock (_g)
        {
            if (_fila.Count == 0) { _volta = null; _maximo = FilaMaxBytes; }   // em dia
            if (_fila.Count == 0 && !_fechada) Monitor.Wait(_g, esperaMs);
            if (_fila.Count == 0) return null;
            var b = _fila.Dequeue().Dados;
            _bytes -= b.Length;
            return b;
        }
    }

    /// <summary>A conexão caiu ou a época mudou: o que sobrou não serve mais, e guardado seguraria dezenas de MB até a próxima conexão.</summary>
    internal void Esvaziar()
    {
        lock (_g) { _fila.Clear(); _bytes = 0; _esperaChave = true; _volta = null; _maximo = FilaMaxBytes; Monitor.Pulse(_g); }
    }

    /// <summary>A espera do ritmo: até <paramref name="ms"/>, mas acaba se a saída fechar ou o trecho não valer mais (época nova: o laço do SRT precisa aceitar a conexão dela já).</summary>
    public void Esperar(int ms)
    {
        var t = System.Diagnostics.Stopwatch.StartNew();
        lock (_g) while (!_fechada && _volta != null && t.ElapsedMilliseconds < ms) Monitor.Wait(_g, (int)Math.Max(1, ms - t.ElapsedMilliseconds));
    }

    /// <summary>
    /// O SRT não deu conta de um bloco: o que vem depois não decodifica sem um quadro-chave novo. Com o trecho guardado ainda saindo, vai só até o próximo quadro-chave da fila: jogar tudo fora
    /// deixaria quem voltou sem o ponto por até 30 s, e o pedido de recarga dele derrubaria todos.
    /// </summary>
    public void PerderAteChave()
    {
        lock (_g)
        {
            Interlocked.Increment(ref BlocosDescartados);
            while (_fila.Count > 0 && (_volta == null || !_fila.Peek().Chave)) { _bytes -= _fila.Dequeue().Dados.Length; Interlocked.Increment(ref BlocosDescartados); }
            if (_fila.Count == 0) { _esperaChave = true; _volta = null; }
        }
    }

    internal void Fechar()
    {
        lock (_g) { _fechada = true; _fila.Clear(); _bytes = 0; Monitor.PulseAll(_g); }
    }
}
