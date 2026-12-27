using System.Diagnostics;
using Streemu.Util;

namespace Streemu.Filme;

/// <summary>
/// O anfitrião manda o próprio arquivo como mpegts, em cópia direta (spec 028, 5.2): o espelho do <c>EnvioStream</c> do Windows (spec 011), sem ffmpeg. Quem lê o arquivo e monta o mpegts é a
/// <see cref="IFonteTs"/>; aqui ficam o protocolo de épocas, o envio adiantado e a repartição para as <see cref="SaidaFilme"/>. O SRT de cada espectador é de quem usa esta classe.
/// <para>
/// <b>Época</b> = um ponto de partida da fonte. Abre quando alguém começa a assistir, quando a Sessão pula para fora do que já foi mandado (ou para antes do que todos guardam) ou quando quem
/// assiste pede <see cref="Recarregar"/>. Cada época avisa o espectador (<see cref="Mudou"/>), que abre o SRT de novo. Pausar e continuar não abrem época: o envio lê até
/// <see cref="AdiantadoS"/> à frente da posição da Sessão e segura a fonte aí; quem assiste guarda o que chega e segue o relógio comum.
/// </para>
/// Quando uma época abre e quando NÃO abre (o freio contra laços de reabertura) é a <see cref="RegraDeEpoca"/>, a mesma do Windows, pura e testada em <c>testes/FilmeEpoca</c>.
/// Quem chega no meio da época começa do último quadro-chave antes da posição (<see cref="TrechoDaEpoca"/>), no ritmo da <see cref="RitmoDaVolta"/>. Quem manda no tempo é a Sessão: este objeto só a segue (<see cref="Seguir"/>).
/// Uso: <c>var e = new EnvioFilmeCopia(info, () =&gt; new MinhaFonte()); var s = e.Adicionar(id, nome); e.Seguir(sessao.Posicao, sessao.Tocando);</c>
/// </summary>
public sealed class EnvioFilmeCopia : IDisposable
{
    /// <summary>Quanto o envio corre à frente da posição da Sessão: o que quem assiste tem guardado para pular para frente sem recarregar.</summary>
    public const double AdiantadoS = 30;
    /// <summary>Quanto atrás da posição quem assiste ainda tem guardado (o cache do <c>PlayerStream</c>): pular para trás dentro disso não recarrega.</summary>
    public const double AtrasS = RegraDeEpoca.AtrasS;
    /// <summary>Latência do SRT: cada época paga essa latência para voltar a tocar (o mesmo valor do Windows, spec 011).</summary>
    public const int LatenciaMs = 150;
    const double RajadaS = 1.0;
    /// <summary>
    /// Épocas seguidas em que a fonte abriu e não entregou nenhum bloco. Chegando a isso, o envio para de reabrir (cada reabertura derruba o SRT de quem assiste) e avisa por <see cref="Falhou"/>.
    /// Caso de 22/11: a fonte abria e terminava na hora, e o envio reabriu a época a cada 2 s, de 1 a 85.
    /// </summary>
    public const int MaxEpocasVazias = 3;

    volatile FonteInfo _info;
    Func<IFonteTs> _criarFonte;   // sob _gate
    readonly object _gate = new(), _dist = new();   // a ordem das travas é sempre _gate e depois _dist
    readonly Dictionary<string, SaidaFilme> _saidas = new();
    readonly List<SaidaFilme> _ativas = new();      // sob _dist: as saídas com o SRT conectado nesta época
    // cache da época (sob _dist): os blocos desde o último quadro-chave antes da posição e até onde ela já mandou (s do filme)
    readonly TrechoDaEpoca _trecho = new();
    double _ptsMax = double.NaN, _ptsChave = double.NaN;
    volatile IFonteTs? _fonte;   // a fonte da época em curso; nula = parada (sem espectador, ou época nova a caminho). A thread de cada fonte só vale enquanto ela é a atual
    double _pos, _epocaInicio, _maiorPos;
    bool _tocando, _fimDoArquivo, _fonteParou;
    readonly Stopwatch _posLida = Stopwatch.StartNew(), _epocaRelogio = new(), _avancou = new();   // _avancou: desde que o maior carimbo mandado subiu pela última vez (sob _dist)
    bool _avisouLenta;
    // o freio da RegraDeEpoca (sob _gate): reaberturas sem pulo seguidas, reaberturas com a Sessão parada no mesmo ponto, e quando o envio alcançou a posição nesta época (TickCount64; 0 = ainda não;
    // é um trinco: tocando, o último quadro-chave volta a ficar perto da posição entre um quadro-chave e o seguinte)
    int _reabertSeguidas, _noMesmoPonto;
    long _alcancouEm;
    bool _avisouFreio, _pedidoAvisado;   // uma linha de log por época
    // os pedidos de recarga que esperam o freio ou um pulo (um por espectador, o último de cada; sob _gate): reavaliados a cada passada do Seguir, sem temporizador; a época nova limpa todos
    sealed record PedidoGuardado(string Quem, int Epoca, long Em);
    readonly Dictionary<string, PedidoGuardado> _pedidos = new();
    volatile int _epoca;
    volatile bool _fim;
    long _bytesEnviados;
    double _velocidadeLeitura = double.NaN;

    public EnvioFilmeCopia(FonteInfo info, Func<IFonteTs> criarFonte) { _info = info; _criarFonte = criarFonte; }

    /// <summary>Upload que o envio pode usar (Mbps), dividido entre os espectadores: decide o ritmo do envio adiantado.</summary>
    public double UploadMbps { get; set; } = 30;
    /// <summary>A fonte falhou <see cref="MaxEpocasVazias"/> vezes seguidas sem mandar nada: o texto é para quem assiste. O envio não reabre mais até entrar um espectador novo.</summary>
    public event Action<string>? Falhou;
    volatile int _vazias;
    /// <summary>(época, ponto em que ela começa em s, tocando): chamado a cada época nova, para quem assiste reabrir o fluxo.</summary>
    public event Action<int, double, bool>? Mudou;

    public FonteInfo Info => _info;
    public int Epoca => _epoca;
    public bool Tocando { get { lock (_gate) return _tocando; } }
    public int Espectadores { get { lock (_gate) return _saidas.Count; } }
    public double Posicao { get { lock (_gate) return PosicaoLocked(); } }
    /// <summary>Quantos s do filme o envio já mandou à frente da posição (NaN sem época ou antes do primeiro quadro).</summary>
    public double Adiantado { get { double p = Posicao; lock (_dist) return _ptsMax - p; } }
    public bool LeuAteOFim { get { lock (_gate) return _fimDoArquivo; } }
    public long BytesEnviados => Interlocked.Read(ref _bytesEnviados);

    /// <summary>
    /// Quantos s de filme a fonte entregou por s de relógio nos últimos ~2 s desta época (NaN até medir). Abaixo de 1 com o envio querendo andar (não parado pelo adiantado) = a fonte não dá conta
    /// de alimentar quem assiste em tempo real: o filme do espectador acaba antes do próximo dado (caso de 22/11 com 3 espectadores).
    /// </summary>
    public double VelocidadeDeLeitura => Volatile.Read(ref _velocidadeLeitura);

    /// <summary>Soma ao total os bytes que o SRT de um espectador despachou (a tela mostra o Mbps).</summary>
    public void ContarBytes(long n) => Interlocked.Add(ref _bytesEnviados, n);

    double PosicaoLocked() => _tocando ? _pos + _posLida.Elapsed.TotalSeconds : _pos;

    // ------------------------------------------------------------------ espectadores

    /// <summary>Um espectador novo (a saída dele só recebe blocos depois do <see cref="Conectar"/>). O mesmo id duas vezes devolve a mesma saída.</summary>
    public SaidaFilme? Adicionar(string id, string apelido)
    {
        lock (_gate)
        {
            if (_fim) return null;
            if (_saidas.TryGetValue(id, out var ja)) return ja;
            if (_saidas.Count == 0) _vazias = 0;   // alguém novo chegou: outra chance
            _reabertSeguidas = _noMesmoPonto = 0;   // quem entra pode precisar de uma época: o freio recomeça
            return _saidas[id] = new SaidaFilme(id, apelido);
        }
    }

    public void Remover(string id)
    {
        SaidaFilme? s;
        lock (_gate)
        {
            if (!_saidas.Remove(id, out s)) return;
            if (_saidas.Count == 0) PararFonteLocked();   // sem espectadores não há buffer a alimentar nem motivo para manter o arquivo aberto
        }
        Desconectar(s);
        s.Fechar();
    }

    /// <summary>O SRT do espectador conectou nesta época: ele começa pelo último quadro-chave antes da posição (ou pelo próximo, se nada foi guardado) e segue ao vivo.</summary>
    public void Conectar(SaidaFilme s)
    {
        double pos = Posicao;   // antes do _dist: pega o _gate
        lock (_dist)
        {
            var (blocos, inicio, urgentes) = _trecho.Desde(pos);
            s.EpocaConectada = _epoca;
            s.Inicio = inicio;
            s.Comecar(blocos, urgentes);
            Log.Info($"[filme] {s.Apelido} entrou no envio (época {_epoca}): começa em {(double.IsNaN(inicio) ? "um quadro-chave que ainda vem" : $"{inicio:0.#} s")}, Sessão em {pos:0.#} s, {s.BytesNaFila / 1e6:0.0} MB guardados.");
            s.Ativa = true;
            if (!_ativas.Contains(s)) _ativas.Add(s);
        }
    }

    /// <summary>O SRT do espectador caiu (ele reabriu o player, ou a época mudou): para de receber até o próximo <see cref="Conectar"/>.</summary>
    public void Desconectar(SaidaFilme s)
    {
        lock (_dist) { s.Ativa = false; _ativas.Remove(s); s.Inicio = double.NaN; s.Esvaziar(); }
    }

    /// <summary>Saiu um bloco para este espectador: quanto a thread do SRT dele espera (ms) antes do próximo. 0 quando ele já está em dia: daí em diante o ritmo é o da fonte.</summary>
    public int EsperaDepoisDe(SaidaFilme s, int bytes)
    {
        if (s.Volta is not { } volta) return 0;
        int n = Espectadores, naUrgencia = 0;
        double fluxo;
        bool alcancando;
        lock (_dist)
        {
            foreach (var x in _ativas) if (x.Volta is { NaUrgencia: true }) naUrgencia++;
            fluxo = Math.Max(_info.Mbps, _trecho.Mbps);   // a fonte lê em s de filme: numa cena pesada, a média do arquivo deixaria a fila crescer
            alcancando = _alcancouEm == 0;
        }
        return volta.Mandou(bytes, s.DesdeQueComecouS, RitmoDaVolta.Urgente(UploadMbps, fluxo, n, naUrgencia, alcancando), RitmoDaVolta.DoTrecho(UploadMbps, fluxo, n, alcancando));
    }

    // ------------------------------------------------------------------ seguir a Sessão

    double _posAntes = double.NaN;
    bool _tocandoAntes, _saltoPendente, _emRajada;
    readonly Stopwatch _passada = new(), _ultimoSalto = new();
    int _saltosJuntos;

    /// <summary>
    /// A Sessão do anfitrião está em <paramref name="pos"/> (tocando ou não): chamar a cada mudança dela e a cada 400 ms. Abre uma época nova só quando quem assiste não tem esse ponto guardado.
    /// </summary>
    public void Seguir(double pos, bool tocando)
    {
        pos = Math.Max(0, pos);
        lock (_gate)
        {
            if (_fim) return;
            bool salto = RegistrarPosicaoLocked(pos, tocando);
            if (_saidas.Count == 0) return;   // ninguém assistindo: a primeira época abre quando alguém entra
            if (_vazias >= MaxEpocasVazias) { _saltoPendente = false; _saltosJuntos = 0; return; }   // a fonte não entrega nada: reabrir só derruba o SRT de quem assiste
            var d = RegraDeEpoca.Decidir(EstadoLocked(pos));
            if (!d.Abrir) { SemEpocaNovaLocked(pos, d.Segurou); return; }
            // uma rajada de pulos (seta segurada) vale só depois de 600 ms sem pulo novo: o primeiro vale na hora
            if (_saltoPendente && _emRajada && _ultimoSalto.ElapsedMilliseconds < 600) { if (salto) _saltosJuntos++; return; }
            if (_saltosJuntos > 0) Log.Info($"[filme] {_saltosJuntos + 1} pulos seguidos juntados numa época só.");
            _saltosJuntos = 0; _saltoPendente = false;
            ReabrirLocked(pos, d.Motivo, d.Pulo, d.Livre, d.Parou);
        }
    }

    /// <summary>Guarda a posição nova da Sessão; devolve se foi um pulo (mais de 1 s fora de onde ela andaria sozinha).</summary>
    bool RegistrarPosicaoLocked(double pos, bool tocando)
    {
        double passou = _passada.IsRunning ? _passada.Elapsed.TotalSeconds : 0;
        bool salto = !double.IsNaN(_posAntes) && Math.Abs(pos - (_posAntes + (_tocandoAntes ? passou : 0))) > 1.0;
        _posAntes = pos; _tocandoAntes = tocando; _passada.Restart();
        _pos = pos; _tocando = tocando; _posLida.Restart();
        _maiorPos = Math.Max(_maiorPos, pos);
        if (tocando) _noMesmoPonto = 0;
        if (!salto) return false;
        _emRajada = _ultimoSalto.IsRunning && _ultimoSalto.ElapsedMilliseconds < 1500;   // outro pulo há menos de 1,5 s
        _ultimoSalto.Restart();
        _saltoPendente = true;
        return true;
    }

    /// <summary>Quem assiste já tem o ponto, ou o freio segurou a reabertura: fecha a conta do pulo e reavalia os pedidos de recarga guardados.</summary>
    void SemEpocaNovaLocked(double pos, string? segurou)
    {
        if (segurou != null && !_avisouFreio) { _avisouFreio = true; Log.Info($"[filme] {segurou}."); }
        if (_saltoPendente && _saltosJuntos == 0 && segurou == null) Log.Info($"[filme] pulo para {pos:0.#} s sem reabrir o envio: quem assiste já tem esse trecho.");
        bool pulou = _saltoPendente;
        _saltoPendente = false; _saltosJuntos = 0;
        if (pulou) _pedidos.Clear();   // os pedidos eram de antes do pulo, que quem assiste atende com o que já tem
        else AvaliarPedidosLocked();
    }

    /// <summary>Abre uma época por decisão da <see cref="RegraDeEpoca"/> e atualiza a conta do freio.</summary>
    void ReabrirLocked(double pos, string motivo, bool pulo, bool livre, bool parou = false)
    {
        _noMesmoPonto = RegraDeEpoca.ProximoNoMesmoPonto(_noMesmoPonto, _tocando, pulo, livre, parou, pos, _epocaInicio);
        _reabertSeguidas = livre ? 0 : RegraDeEpoca.ProximaContagem(_reabertSeguidas, pulo, _epocaRelogio.Elapsed.TotalSeconds);
        IniciarEpocaLocked(pos, motivo);
    }

    /// <summary>
    /// O que a <see cref="RegraDeEpoca"/> precisa para decidir (pega <c>_dist</c> só para ler). Para trás vale o primeiro quadro-chave que o espectador que entrou por último recebeu (e <see cref="AtrasS"/>);
    /// para frente, o que já foi mandado; num pulo, só o último quadro-chave mandado (o player só procura entre quadros-chave guardados).
    /// </summary>
    EstadoDeEpoca EstadoLocked(double pos)
    {
        double idade = _epocaRelogio.Elapsed.TotalSeconds;
        lock (_dist)
        {
            double inicio = double.NaN;   // o começo do que TODOS os espectadores conectados têm (o maior "primeiro quadro-chave" entre eles)
            foreach (var s in _ativas) if (!double.IsNaN(s.Inicio) && (double.IsNaN(inicio) || s.Inicio > inicio)) inicio = s.Inicio;
            long agora = Environment.TickCount64;
            if (_alcancouEm == 0 && _fonte != null && RegraDeEpoca.Alcancou(_ptsChave, pos, _fimDoArquivo)) _alcancouEm = agora;
            double haQuanto = _alcancouEm == 0 ? double.NaN : (agora - _alcancouEm) / 1000.0;
            return new EstadoDeEpoca(pos, _saltoPendente, _fonte != null, _fonteParou, _epocaInicio, idade, _avancou.Elapsed.TotalSeconds, _ptsMax, _ptsChave, inicio, _maiorPos,
                _fimDoArquivo, _reabertSeguidas, _tocando, _noMesmoPonto, haQuanto);
        }
    }

    /// <summary>
    /// Quem assiste (<paramref name="id"/>, o mesmo do <see cref="Adicionar"/>) não tem o ponto: o cache dele começa depois, ou o fluxo não chegou. A <see cref="RegraDeEpoca.DecidirPedido"/> decide já e a
    /// cada passada do <see cref="Seguir"/>: abrir uma época no ponto da Sessão, esperar o freio ou descartar (a época ainda alcança a posição). O espectador repete o pedido enquanto precisa.
    /// </summary>
    public void Recarregar(string id, string quem)
    {
        lock (_gate)
        {
            if (_fim || _saidas.Count == 0 || _fonte == null || _vazias >= MaxEpocasVazias) return;   // sem fonte, a primeira época ainda vai abrir
            _pedidos[id] = new PedidoGuardado(quem, _epoca, Environment.TickCount64);
            AvaliarPedidosLocked();
        }
    }

    /// <summary>Reavalia os pedidos guardados: abre uma época se qualquer um mandar; tira os que desistiram; os que esperam ficam.</summary>
    void AvaliarPedidosLocked()
    {
        if (_pedidos.Count == 0) return;
        double pos = PosicaoLocked();
        var e = EstadoLocked(pos);
        string? abrirPor = null;
        foreach (var (id, p) in _pedidos.ToArray())
        {
            var r = RegraDeEpoca.DecidirPedido(e, p.Epoca, _epoca, _saidas.ContainsKey(id), (Environment.TickCount64 - p.Em) / 1000.0);
            if (r == PedidoDeRecarga.Abrir) { abrirPor ??= p.Quem; continue; }
            if (r == PedidoDeRecarga.Desistir) _pedidos.Remove(id);
            AvisarPedidoLocked(p.Quem, r, e);
        }
        if (abrirPor != null) ReabrirLocked(pos, $"{abrirPor} não tinha o trecho guardado", pulo: false, livre: false);   // a época nova limpa os pedidos
    }

    /// <summary>Uma linha por época: o espectador repete o pedido a cada ~6 s.</summary>
    void AvisarPedidoLocked(string quem, PedidoDeRecarga r, in EstadoDeEpoca e)
    {
        if (_pedidoAvisado) return;
        _pedidoAvisado = true;
        Log.Info($"[filme] pedido de {quem} para reabrir o envio {(r == PedidoDeRecarga.Desistir ? "descartado" : "esperando")} (época {_epoca} com {e.IdadeS:0.#} s; intervalo mínimo {RegraDeEpoca.IntervaloMinimoS(_reabertSeguidas):0} s; "
            + $"envio {(double.IsNaN(e.PtsMax) ? "sem nada mandado" : $"em {e.PtsMax:0.#} s")}, Sessão em {e.Pos:0.#} s, {(_tocando ? "tocando" : "pausada")}).");
    }

    // ------------------------------------------------------------------ épocas

    /// <summary>
    /// O anfitrião trocou a faixa de áudio que o envio manda (a fonte nova lê a faixa nova): com uma época aberta, abre outra no ponto da Sessão, como o <c>TrocarAudio</c> do Windows.
    /// Quem assiste reabre o SRT ao receber o <c>filme_stream_epoca</c>; o áudio antigo some no corte.
    /// </summary>
    public void TrocarFonte(FonteInfo nova, Func<IFonteTs> criarFonte, string motivo)
    {
        lock (_gate)
        {
            if (_fim) return;
            _info = nova; _criarFonte = criarFonte;
            if (_fonte != null) IniciarEpocaLocked(PosicaoLocked(), motivo);
        }
    }

    void IniciarEpocaLocked(double pos, string motivo)
    {
        PararFonteLocked();
        int ep = ++_epoca;
        _epocaInicio = _maiorPos = pos; _epocaRelogio.Restart(); _avancou.Restart(); _avisouLenta = _avisouFreio = false; _fimDoArquivo = _fonteParou = false;
        Log.Info($"[filme] época {ep}: envio a partir de {pos:0.#} s ({motivo}), {_saidas.Count} espectador(es), {(_tocando ? "tocando" : "pausado")}.");
        IFonteTs fonte;
        try { fonte = _fonte = _criarFonte(); }
        catch (Exception e) { Log.Info($"[filme] o envio do filme não abriu a fonte: {e.Message}"); _fonteParou = true; return; }
        new Thread(() => LerFonte(fonte, ep, pos)) { IsBackground = true, Name = "filme-copia-fonte" }.Start();
        bool tocando = _tocando;
        Task.Run(() => Mudou?.Invoke(ep, pos, tocando));
    }

    void PararFonteLocked()
    {
        _fonte = null;   // a thread da época vê que a época mudou e fecha a fonte dela
        _fonteParou = false;
        _alcancouEm = 0;
        _pedidos.Clear(); _pedidoAvisado = false;   // os pedidos de recarga de antes não valem mais
        lock (_dist)
        {
            _trecho.Zerar();
            _ptsMax = _ptsChave = double.NaN;
            foreach (var s in _ativas) { s.Ativa = false; s.Inicio = double.NaN; s.Esvaziar(); }
            _ativas.Clear();   // o SRT de cada um reabre na época nova e chama Conectar de novo
        }
    }

    /// <summary>A thread da época: abre a fonte no ponto, lê no ritmo certo e reparte. Ao acabar (outra época, fim do arquivo ou erro), fecha a fonte.</summary>
    void LerFonte(IFonteTs fonte, int epoca, double pos)
    {
        try
        {
            var abertura = Stopwatch.StartNew();
            fonte.Abrir(pos);
            Log.Info($"[filme] época {epoca}: fonte aberta em {abertura.ElapsedMilliseconds} ms.");
            if (!Vale(fonte)) return;
            Repartir(fonte, epoca);
        }
        catch (Exception e)
        {
            if (!Vale(fonte)) return;   // a época mudou ou o filme fechou no meio da leitura. Sem filtro no catch: a exceção que ele deixasse passar sairia da thread e fecharia o app
            Log.Info($"[filme] [aviso] a leitura do filme parou na época {epoca}: {e.Message}");
            bool desistiu = false;
            lock (_gate) if (Vale(fonte)) { _fonteParou = true; desistiu = ++_vazias == MaxEpocasVazias; }
            if (desistiu) Falhou?.Invoke("A transmissão do filme não conseguiu ler o arquivo no celular. Baixe o arquivo para assistir.");
        }
        finally { try { fonte.Dispose(); } catch (Exception e) { Log.Info("[filme] a fonte do envio não fechou direito: " + e.Message); } }
    }

    /// <summary>
    /// O ritmo é daqui: no máximo <see cref="RitmoAgora"/> s de filme por s (para caber no upload; uma rajada solta no SRT "live" vira bloco descartado por atraso) e nunca mais de
    /// <see cref="AdiantadoS"/> à frente da Sessão. Parar de ler segura a fonte, sem encerrar a época.
    /// </summary>
    void Repartir(IFonteTs fonte, int epoca)
    {
        double credito = RajadaS, ultimoPts = double.NaN, ptsAmostra = double.NaN;
        var relogio = Stopwatch.StartNew(); var amostra = Stopwatch.StartNew();
        long lidos = 0;
        Volatile.Write(ref _velocidadeLeitura, double.NaN);
        while (Vale(fonte))
        {
            double dt = relogio.Elapsed.TotalSeconds; relogio.Restart();
            double adiantado = Adiantado;
            credito = Math.Min(Math.Max(RajadaS, credito), credito + dt * RitmoAgora(alcancando: !(adiantado >= RegraDeEpoca.AlcanceAteS)));
            if (adiantado > AdiantadoS) { Thread.Sleep(100); continue; }
            if (credito <= 0) { Thread.Sleep(15); continue; }
            if (fonte.Proximo() is not { } bloco) { AcabouLeitura(fonte, epoca, lidos); return; }
            if (++lidos == 1) _vazias = 0;
            if (lidos == 1) Log.Info($"[filme] época {epoca}: primeiro bloco em {_epocaRelogio.ElapsedMilliseconds} ms ({(bloco.Chave ? "quadro-chave" : "sem quadro-chave")}, {bloco.Dados.Length} bytes).");
            if (!Publicar(bloco, fonte, out double pts)) return;
            if (double.IsNaN(pts)) continue;
            MedirLeitura(pts, ref ptsAmostra, amostra);
            if (!double.IsNaN(ultimoPts) && pts > ultimoPts) credito -= pts - ultimoPts;
            ultimoPts = double.IsNaN(ultimoPts) ? pts : Math.Max(ultimoPts, pts);
        }
    }

    /// <summary>Esta fonte ainda é a da época em curso? Falso depois de outra época, de o último espectador sair ou do <see cref="Dispose"/>.</summary>
    bool Vale(IFonteTs fonte) => !_fim && ReferenceEquals(_fonte, fonte);

    /// <summary>A cada ~2 s: s de filme lidos por s de relógio (<see cref="VelocidadeDeLeitura"/>). Só conta enquanto a fonte anda; quando o adiantado a segura, o laço nem passa por aqui.</summary>
    void MedirLeitura(double pts, ref double ptsAmostra, Stopwatch amostra)
    {
        if (double.IsNaN(ptsAmostra)) { ptsAmostra = pts; amostra.Restart(); return; }
        if (amostra.Elapsed.TotalSeconds < 2) return;
        double v = (pts - ptsAmostra) / amostra.Elapsed.TotalSeconds;
        Volatile.Write(ref _velocidadeLeitura, v);
        ptsAmostra = pts; amostra.Restart();
        if (v < 0.9 && Adiantado < 2 && !_avisouLenta)
        {
            _avisouLenta = true;
            Log.Info($"[filme] [aviso] a leitura do filme anda a {v:0.00}x do tempo real e o envio está atrasado em relação à posição (época {Epoca}): quem assiste vai travar. Provável: o celular não dá conta de ler, montar e mandar para {Espectadores} espectador(es).");
        }
    }

    void AcabouLeitura(IFonteTs fonte, int epoca, long lidos)
    {
        bool desistiu = false;
        lock (_gate)
        {
            if (!Vale(fonte)) return;
            if (lidos > 0) { _fimDoArquivo = true; Log.Info($"[filme] o envio leu o filme até o fim (época {epoca})."); }
            else
            {
                _fonteParou = true;
                desistiu = ++_vazias == MaxEpocasVazias;
                Log.Info($"[filme] [aviso] a fonte do envio acabou sem mandar nada (época {epoca}, {_vazias} seguida(s)).");
            }
        }
        if (desistiu) Falhou?.Invoke("A transmissão do filme não conseguiu ler o arquivo no celular. Baixe o arquivo para assistir.");
    }

    /// <summary>
    /// S de filme por s de relógio: o upload dividido pelo fluxo de cada espectador. No ritmo calmo (com folga de 30%) fica entre 1,1 e 2, como no Windows; <paramref name="alcancando"/> (o envio ainda
    /// não está <see cref="RegraDeEpoca.AlcanceAteS"/> à frente da posição) usa 90% do upload e vai até 4x: no campo de 22/11 o ritmo calmo (1,33x com 3 espectadores) levou ~10 s para alcançar a posição depois
    /// de cada época, e é esse o tempo em que quem assiste fica sem imagem. A bancada no celular (3 espectadores em loopback) rodou sem descartar nada a até ~20 Mbit/s no total.
    /// </summary>
    public static double Ritmo(double uploadMbps, double fluxoMbps, int espectadores, bool alcancando)
    {
        double r = uploadMbps * (alcancando ? 0.9 : 0.7) / (Math.Max(0.1, fluxoMbps) * Math.Max(1, espectadores));
        return Math.Clamp(double.IsFinite(r) ? r : 1.1, 1.1, alcancando ? 4.0 : 2.0);
    }

    double RitmoAgora(bool alcancando)
    {
        int n; lock (_gate) n = _saidas.Count;
        return Ritmo(UploadMbps, _info.Mbps, n, alcancando);
    }

    /// <summary>Guarda o bloco no cache da época e põe na fila de cada espectador conectado. Falso se a época mudou no meio (quem chamou para de ler). <paramref name="ptsMax"/>: até onde ela já mandou.</summary>
    bool Publicar(BlocoTs b, IFonteTs fonte, out double ptsMax)
    {
        double pos = Posicao;   // antes do _dist: pega o _gate
        lock (_dist)
        {
            ptsMax = _ptsMax;
            if (!Vale(fonte)) return false;
            Guardar(b, pos);
            foreach (var s in _ativas) s.Enfileirar(b.Dados, b.Chave);
            ptsMax = _ptsMax;
            return true;
        }
    }

    /// <summary>Sob <c>_dist</c>: o trecho para quem conectar e até onde a época já mandou.</summary>
    void Guardar(BlocoTs b, double pos)
    {
        if (b.Video)
        {
            if (double.IsNaN(_ptsMax) || b.PtsS > _ptsMax) { _ptsMax = b.PtsS; _avancou.Restart(); }
            if (b.Chave) NovoGop(b.PtsS);
        }
        _trecho.Guardar(b, pos);
    }

    void NovoGop(double pts)
    {
        _ptsChave = pts;
        foreach (var s in _ativas) if (double.IsNaN(s.Inicio)) s.Inicio = pts;   // quem conectou sem o trecho guardado começa a ter o que procurar daqui
    }

    public void Dispose()
    {
        List<SaidaFilme> todas;
        lock (_gate) { _fim = true; todas = _saidas.Values.ToList(); _saidas.Clear(); _tocando = false; PararFonteLocked(); }
        foreach (var s in todas) s.Fechar();
    }
}
