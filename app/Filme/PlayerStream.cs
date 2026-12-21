using Android.Content;
using Android.Views;
using Streemu.Filme;
using Logcat = Android.Util.Log;

namespace Streemu.Proto.Filme;

/// <summary>
/// O player de quem assiste o filme pela transmissão (spec 028, 5.1), no lugar do mpv da <c>StreamTela</c> do Windows: um <see cref="IPlayerFilme"/> que a <see cref="Sessao"/>
/// comanda como a de quem tem o arquivo. Por baixo, um <see cref="PlayerFilme"/> (ExoPlayer) toca o <see cref="CacheTs"/> da época.
/// <para>
/// <b>Épocas.</b> O anfitrião abre o envio num ponto (época) e manda <c>filme_stream_epoca</c>: <see cref="Epoca"/> abre um SRT novo e um cache novo. A época velha deixa de ser lida.
/// </para>
/// <para>
/// <b>Carimbos.</b> O anfitrião manda o MPEG-TS no tempo do filme (<c>-output_ts_offset</c> do ffmpeg, igual ao <c>--rebase-start-time=no</c> do mpv): o PTS é a posição do
/// filme em segundos. O extrator de TS do ExoPlayer leva o primeiro carimbo que vê a 0, então a posição do filme é <c>base + posição do ExoPlayer</c>, com a base sendo o PTS
/// do quadro-chave em que a fonte começou (a fonte sempre começa num quadro-chave do índice do cache, com a PAT e a PMT na frente). Cada abertura guarda a sua base.
/// </para>
/// <para>
/// <b>Pulo (v1).</b> <see cref="Ir"/> procura o quadro-chave do ponto no cache da época mais nova: tendo, abre uma fonte que começa nele e o ExoPlayer vai ao ponto exato
/// (descarta o que está entre o quadro-chave e o ponto); o ponto ainda não chegou, espera; ficou antes do que o cache tem, pede <c>filme_stream_recarregar</c> (<see cref="Recarregar"/>)
/// e espera a época nova, como o Windows. Sem índice PTS dentro do cache além dos quadros-chave que ele guarda (a v2 da spec).
/// </para>
/// </summary>
public sealed class PlayerStream : IPlayerFilme
{
    readonly PlayerFilme _p;
    readonly string _pasta;
    readonly object _g = new();
    CacheTs? _ultima;          // a época mais nova
    IDisposable? _leitorUltima;
    CacheTs? _tocando;         // o cache que o ExoPlayer lê agora
    CacheTs? _trechoAnterior;  // sob _g: o começo da época atual, de antes de o SRT cair e voltar (o player ainda o toca)
    readonly RitmoDeReconexao _ritmo = new();
    double _base;              // PTS (s do filme) em que a fonte atual começou: posição do filme = _base + posição do ExoPlayer
    double _inicioPts = double.NaN;
    int _epoca = -1, _irGen, _aberturas;
    long _buracoLogadoEm = long.MinValue / 2;   // a Sessao repete o Ir: o aviso do buraco não pode virar uma linha por tentativa
    readonly PedidosDeRecarga _pedidos = new();

    /// <summary>Logcat e log do app: só o log do app vai para a telemetria, e o congelamento de 23/11 num celular de espectador ficou sem prova porque isto só ia para o Logcat.</summary>
    static void Registrar(string mensagem)
    {
        Logcat.Info("Streemu", mensagem);
        Streemu.Util.Log.Info("[filme] " + mensagem);
    }
    volatile bool _fechado;

    /// <summary>O player não achou o ponto no que chegou: pede ao anfitrião para reabrir o envio nele (<c>filme_stream_recarregar</c>).</summary>
    public event Action? Recarregar;
    /// <summary>Uma época nova entrou (número).</summary>
    public event Action<int>? EpocaNova;
    public event Action<string>? Falhou;

    /// <summary>Só o teste mexe: tetos do cache (RAM e anel do arquivo) para exercitar a passagem para o arquivo com um TS pequeno.</summary>
    public long LimiteRam { get; set; } = 64L << 20;
    public long CapArquivo { get; set; } = 512L << 20;

    public int EpocasRecebidas { get; private set; }
    public int Reaberturas => _aberturas;
    public int RecargasPedidas { get; private set; }

    public PlayerStream(Context contexto, SurfaceView superficie, bool comecarTocando = false)
    {
        _pasta = Path.Combine(contexto.CacheDir!.AbsolutePath, "filme-stream");
        try { if (Directory.Exists(_pasta)) foreach (var f in Directory.GetFiles(_pasta, "filme-*.ts")) try { File.Delete(f); } catch { } } catch { }
        _p = new PlayerFilme(contexto, superficie, comecarTocando, terminaNoFim: false);
        _p.Falhou += m => { Logcat.Error("Streemu", "FILME stream: " + m); Falhou?.Invoke(m); };
    }

    public bool Saiu => _fechado || _p.Saiu;
    public double AtrasoPartidaS => _p.AtrasoPartidaS;
    public double VelocidadeMaxDesvio => _p.VelocidadeMaxDesvio;
    public double VelocidadeDesvioPequeno => _p.VelocidadeDesvioPequeno;
    public double ZonaMortaS => _p.ZonaMortaS;

    /// <summary>Duração (s) que o anfitrião informou (o fluxo ao vivo não tem).</summary>
    public double Duracao { get; set; } = double.NaN;

    // ------------------------------------------------------------------ épocas

    /// <summary>O anfitrião abriu o envio num ponto novo (<c>filme_stream_epoca</c>): lê o SRT dela para um cache novo. Números velhos são ignorados.</summary>
    public void Epoca(int numero, double pos, int porta, string senha) =>
        Epoca(numero, pos, c => new LeitorSrt(() => new ConexaoSrt(porta, senha), c, new Retomada(NovoCache, novo => ContinuarEpoca(numero, novo), TemOFim, _ritmo)));

    CacheTs NovoCache() => new(_pasta, LimiteRam, CapArquivo);

    /// <summary>A menos de 5 s do fim do filme o fluxo acabou de propósito (o mesmo corte do Windows). Sem a duração, não dá para saber: vale como queda.</summary>
    bool TemOFim(CacheTs c) => Duracao > 0 && c.PtsMax >= Duracao - 5;

    /// <summary>
    /// O SRT caiu no meio da época e voltou: o que chega agora está num cache novo, que passa a ser o de procurar. O player continua no velho até o ponto dele existir no novo; se o novo começa depois desse
    /// ponto, o anfitrião abre outra época sozinho. Falso se a época já mudou.
    /// </summary>
    bool ContinuarEpoca(int numero, CacheTs novo)
    {
        lock (_g)
        {
            if (_fechado || numero != _epoca) return false;
            var velha = _ultima;
            _ultima = novo;
            if (velha != null && velha == _tocando) _trechoAnterior = velha;
            else if (velha != null) velha.Dispose();
        }
        int gen = _irGen;
        if (_tocando != null) _ = Task.Run(() => SeguirEpocaAsync(novo, gen));
        return true;
    }

    /// <summary>Igual, com quem escreve o cache escolhido por quem chama (o teste escreve de um arquivo).</summary>
    public void Epoca(int numero, double pos, Func<CacheTs, IDisposable?> leitor)
    {
        if (_fechado) return;
        CacheTs c; IDisposable? l;
        lock (_g)
        {
            if (numero <= _epoca) return;
            _epoca = numero;
            c = NovoCache();
            _trechoAnterior = null;
            l = leitor(c);
            _leitorUltima?.Dispose();
            var velha = _ultima;
            _ultima = c; _leitorUltima = l;
            if (velha != null && velha != _tocando) velha.Dispose();
        }
        EpocasRecebidas++;
        Registrar(FormattableString.Invariant($"FILME época {numero} recebida: o anfitrião manda a partir de {pos:F1} s."));
        EpocaNova?.Invoke(numero);
        int gen = _irGen;
        if (_tocando != null) _ = Task.Run(() => SeguirEpocaAsync(c, gen));
    }

    /// <summary>
    /// Época nova com o player já tocando (troca de perfil, de faixa, mais um espectador: o anfitrião reabre o envio no mesmo ponto, sem pulo na Sessão): quando a época velha
    /// acaba e a nova já tem o ponto de agora, passa para ela sem mudar o play/pause. Um <see cref="Ir"/> no meio assume e este desiste.
    /// </summary>
    async Task SeguirEpocaAsync(CacheTs nova, int gen)
    {
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool avisouBuraco = false;
            while (!_fechado && gen == _irGen && sw.ElapsedMilliseconds < 60000)   // o trecho novo pode começar dezenas de s à frente do ponto; acaba antes se vier outro cache
            {
                var velha = _tocando;
                if (velha == null || velha == nova) return;
                lock (_g) if (_ultima != nova) return;   // já veio outra: esta pode estar fechada
                if (velha.Terminou)
                {
                    double pos = await PosicaoAsync();
                    var r = nova.Procurar(pos, out long kp, out double kf);
                    if (r == CacheTs.Lugar.Pronto && gen == _irGen)
                    {
                        Registrar(FormattableString.Invariant($"FILME a época anterior acabou em {pos:F1} s: passando para a nova."));
                        await Reabrir(nova, kp, kf, pos, gen);
                        return;
                    }
                    if (r == CacheTs.Lugar.Buraco && !avisouBuraco)
                    {
                        // o trecho de antes da queda já não recebe nada (o player ainda toca o que ele guardou), e o ponto de agora cai num buraco do trecho novo: quando o player esgotar o
                        // velho o erro da Sessao passa de 1 s e o Ir dela (que cancela este laço pelo _irGen) decide: esperar o fim do buraco ou pedir recarga
                        avisouBuraco = true;
                        Registrar(FormattableString.Invariant($"FILME o trecho de antes da queda parou de receber; o ponto {pos:F1} s cai num buraco do trecho novo (imagem só em {kf:F1} s): o Ir da Sessão decide."));
                    }
                }
                await Task.Delay(150);
            }
        }
        catch (Exception e) { Registrar("FILME seguir a época: " + e.Message); }
    }

    // ------------------------------------------------------------------ IPlayerFilme

    public Task Velocidade(double v) => _p.Velocidade(v);
    public Task Pausar(bool pausar) => _p.Pausar(pausar);

    /// <summary>Vai para o ponto do filme; espera o dado dele chegar (ou a época nova, 12 s), como a StreamTela. O <see cref="EsperarIrAsync"/> espera o primeiro quadro.</summary>
    public async Task Ir(double s)
    {
        int gen = Interlocked.Increment(ref _irGen);
        s += _p.FolgaIrS;   // o pulo do ExoPlayer leva ~1 s até READY: mira à frente nesse tanto (só tocando)
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var plano = new PlanoDoIr(s, 0, _pedidos);   // a decisão (ponto do relógio, buraco, pedidos de recarga) é do plano, que o teste também roda
        string? avisou = null;
        while (!_fechado && gen == _irGen)
        {
            CacheTs? c; lock (_g) c = _ultima;
            if (c != null)
            {
                CacheTs? antes; lock (_g) antes = _trechoAnterior;
                var p = plano.Proximo(c, antes, sw.ElapsedMilliseconds, _p.QuerTocar);
                if (p.NoBuraco && Environment.TickCount64 - _buracoLogadoEm > 5000)
                {
                    _buracoLogadoEm = Environment.TickCount64;   // a Sessao repete o Ir: uma linha, não uma por tentativa
                    Registrar(FormattableString.Invariant($"FILME o ponto {p.Ponto:F1} s caiu num buraco do que chegou ({(double.IsNaN(p.FimDoBuraco) ? "o quadro-chave de depois ainda não veio" : $"volta a ter imagem em {p.FimDoBuraco:F1} s")})."));
                }
                if (p.Acao == PlanoDoIr.Acao.Abrir)
                {
                    await Reabrir(p.Cache!, p.Pos, p.Chave, p.Ponto, gen);
                    if (p.Cache != c) _ = Task.Run(() => SeguirEpocaAsync(c, gen));   // aberto no trecho de antes da queda: este Ir cancelou quem passaria dele para o novo
                    return;
                }
                if (p.Acao == PlanoDoIr.Acao.Recarregar) PedirRecarregar(p.Motivo!);
                avisou = FormattableString.Invariant($"o ponto {p.Ponto:F1} s ainda não chegou (cache: {c.PrimeiraChave:F1} a {c.PtsMax:F1} s)");   // o de agora: o do começo da espera não diz se o fluxo andou
            }
            if (sw.ElapsedMilliseconds > 15000) { Registrar("FILME " + (avisou ?? "sem época") + ": desisti de esperar."); return; }
            await Task.Delay(150);
        }
    }

    void PedirRecarregar(string motivo)
    {
        RecargasPedidas++;
        Registrar("FILME pedindo ao anfitrião para reabrir o envio: " + motivo + ".");
        Recarregar?.Invoke();
    }

    async Task Reabrir(CacheTs c, long pos, double kf, double s, int gen)
    {
        if (_fechado || gen != _irGen) return;
        _pedidos.Abriu();
        // o ponto está na fonte que já toca e perto do começo dela: o ExoPlayer só relê o cache do começo da fonte e descarta até o ponto
        if (c == _tocando && s >= _base - 0.001 && s - _base < 6)
        {
            await _p.IrNaFonte((long)Math.Max(0, (s - _base) * 1000));
            return;
        }
        var fonte = FabricaFonteCache.Criar(c, pos);
        CacheTs? antigo = null;
        await _p.Abrir(fonte, (long)Math.Max(0, (s - kf) * 1000), () =>
        {
            antigo = _tocando; _tocando = c; _base = kf; _inicioPts = kf;
        });
        _aberturas++;
        Registrar(FormattableString.Invariant($"FILME fonte aberta no cache: ponto {s:F2} s, quadro-chave {kf:F2} s (byte {pos}), base {kf:F2}."));
        if (antigo != null && antigo != c) { bool deMenos; lock (_g) { deMenos = antigo != _ultima; if (deMenos && _trechoAnterior == antigo) _trechoAnterior = null; } if (deMenos) antigo.Dispose(); }
    }

    public Task<bool> EsperarIrAsync() => _p.EsperarIrAsync();

    /// <summary>Posição do filme pelo áudio (o relógio do ExoPlayer é o do áudio): base da fonte + posição do player. NaN sem fonte.</summary>
    public Task<double> PosicaoAudioAsync() => PosicaoAsync();

    public Task<double> PosicaoAsync() => _p.NoPrincipal(() => _tocando == null ? double.NaN : _base + _p.PosicaoDireta);

    /// <summary>Para o log do teste: carimbo base e posição do ExoPlayer.</summary>
    public Task<(double Base, double Player)> BaseEPlayerAsync() => _p.NoPrincipal(() => (_base, _p.PosicaoDireta));

    public Task<(int Estado, double Buffer)> EstadoAsync() => _p.EstadoAsync();

    public Task<double> DuracaoAsync() => Task.FromResult(Duracao);

    public CacheTs? CacheAtual { get { lock (_g) return _ultima; } }

    public void Fechar()
    {
        if (_fechado) return;
        _fechado = true;
        Interlocked.Increment(ref _irGen);
        CacheTs? a, b; IDisposable? l;
        lock (_g) { a = _ultima; b = _tocando; l = _leitorUltima; _ultima = null; _leitorUltima = null; _trechoAnterior = null; }
        l?.Dispose();
        _p.Fechar();
        // o ExoPlayer solta a fonte no Release (já postado); fechar o cache antes só faz a leitura acabar
        a?.Dispose(); if (b != a) b?.Dispose();
    }

    void IDisposable.Dispose() => Fechar();
}
