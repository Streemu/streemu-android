using System.Collections.Concurrent;
using System.Diagnostics;
using Streemu.Util;

namespace Streemu.Media;

/// <summary>Só números, para log e testes.</summary>
sealed record EstatisticasDaEntrada(long Quadros, long Chaves, long Descartados, long Recebidos, long Perdidos, long Recuperados, long PedidosDeChave,
    long ReenviosPedidos, long PacotesDeSom, long Silencios, long Kbps, long BandaKbps, long? CorrecaoDoSomMs, long Reaberturas, long Bytes);

/// <summary>
/// A ponte de entrada (spec 045, seção 13): recebe por WebRTC o que um navegador transmite, remonta, monta o MPEG-TS e entrega a quem toca (no celular,
/// direto ao demux; no Windows, ao ffmpeg). Uma thread própria faz tudo em ordem; as threads da biblioteca só enfileiram. Falha daqui fecha só esta live.
/// Ex.: <c>var ponte = new PonteEntrada(new ParDeEntradaSipSorcery(ice), () => destino); var sdp = ponte.Ofertar();</c>
/// </summary>
sealed class PonteEntrada : IDisposable
{
    const int EntrePedidosDeChaveMs = 500;
    const int ChaveACadaMs = 2000;
    /// <summary>Se o player demorou mais que isto para conectar, o que ficou parado esperando viraria atraso: recomeça de um quadro-chave novo.</summary>
    const int EsperaQueViraAtrasoMs = 400;
    /// <summary>Depois de o remuxador cair sozinho, a porta do SRT ainda pode estar presa: reabrir já cairia de novo.</summary>
    internal const int EsperaDepoisDaQuedaMs = 300;
    /// <summary>Quanto o quadro-chave pedido tem para chegar antes de o remuxador novo receber o último guardado: com a imagem andando ele chega antes.</summary>
    internal const int EsperaPelaChaveMs = 500;

    enum Tipo { Video, Som, Relatorio, Reabrir, Morreu, Conectou }
    readonly record struct Item(Tipo Tipo, PacoteRtp Pacote = default, bool Som = false, ulong Ntp = 0, uint Rtp = 0, IRemux? Remux = null);

    readonly IParDeEntrada _par;
    readonly Func<IRemux> _abrirRemux;
    readonly Action<byte[]>? _copia;
    readonly BlockingCollection<Item> _fila = new(20000);
    readonly CancellationTokenSource _fim = new();
    readonly Stopwatch _relogio = Stopwatch.StartNew();
    readonly ReordenadorRtp _ordem = new();
    readonly DesempacotadorH264 _video = new();
    readonly MontadorDoNavegador _montador;
    readonly BandaDoNavegador _banda = new();
    readonly List<EntregaRtp> _entregas = new();
    readonly List<ushort> _pedir = new();
    readonly Queue<long> _quedasEm = new();
    readonly Thread _thread;
    IRemux? _remux;
    long _reabrirEm = -1; // o remuxador caiu e o novo espera a porta
    QuadroH264? _ultimaChave; // um só (o desempacotador limita o tamanho dele): com a janela minimizada o navegador não manda outro
    long _repetirEm = -1;
    bool _repetirPorFalta; // a repetição de agora é por quem mostra ter perdido a imagem, e para quando ela voltar
    long _quadroEm; // o último quadro que o navegador mandou
    long _repetiuEm = long.MinValue / 2; // a última repetição: quem mostra pode perder a imagem de novo na hora (codec que abre e cai), e cada volta gasta uma reabertura dele
    bool _pronta;
    long _primeiroBlocoEm = -1, _pedidoDeChaveEm = -EntrePedidosDeChaveMs, _chaveEm, _segundoEm, _relatoEm;
    long _plis, _reenvios, _bytes, _bytesAntes, _recebidosAntes, _buracosAntes, _kbps, _reaberturas;
    EstatisticasDaEntrada _estatisticas = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, 0, 0);
    int _fechada;

    public bool Ligada => _par.Ligado;
    public EstatisticasDaEntrada Estatisticas => Volatile.Read(ref _estatisticas);

    public event Action? Ligou;
    public event Action<CandidatoDoPar>? CandidatoLocal;
    /// <summary>O primeiro quadro-chave está a caminho de quem toca.</summary>
    public event Action? Pronta;
    /// <summary>A conexão caiu, ou a ponte falhou (com a frase para a pessoa). Não vem do <see cref="Dispose"/>.</summary>
    public event Action<string?>? Encerrou;

    /// <param name="copia">Só teste: recebe uma cópia do TS.</param>
    public PonteEntrada(IParDeEntrada par, Func<IRemux> abrirRemux, Action<byte[]>? copia = null)
    {
        _par = par; _abrirRemux = abrirRemux; _copia = copia;
        _montador = new MontadorDoNavegador(Escrever);
        _par.Ligou += () => Ligou?.Invoke();
        _par.Encerrou += () => { if (Volatile.Read(ref _fechada) == 0) Encerrou?.Invoke(null); };
        _par.CandidatoLocal += c => CandidatoLocal?.Invoke(c);
        _par.Recebeu += (som, p) => _fila.TryAdd(new Item(som ? Tipo.Som : Tipo.Video, p));
        _par.Relatorio += (som, ntp, rtp) => _fila.TryAdd(new Item(Tipo.Relatorio, Som: som, Ntp: ntp, Rtp: rtp));
        _thread = new Thread(Laco) { IsBackground = true, Name = "navegador-entrada" };
        _thread.Start();
    }

    public string Ofertar() => _par.Ofertar();
    public void Responder(string sdp) => _par.Responder(sdp);
    public void AdicionarCandidato(CandidatoDoPar c) => _par.AdicionarCandidato(c);

    /// <summary>O player vai reabrir (conserto, travamento): um remuxador novo na mesma porta, a partir de um quadro-chave. Não conta como queda.</summary>
    public void Reabrir() => _fila.TryAdd(new Item(Tipo.Reabrir));

    void Laco()
    {
        try
        {
            while (!_fim.IsCancellationRequested)
            {
                if (_fila.TryTake(out var item, 20, _fim.Token)) Tratar(item);
                Tique();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            // a mensagem só quando o erro é nosso: a de um erro de rede pode trazer o IP de quem transmite
            Log.Info($"[navegador-entrada] a ponte parou: {e.GetType().Name}{(e is InvalidOperationException ? $": {e.Message}" : "")}");
            if (Volatile.Read(ref _fechada) == 0) Encerrou?.Invoke("Não deu para preparar a live do navegador para o player. Feche e assista de novo; se repetir, reinicie o programa.");
        }
        finally { _remux?.Dispose(); }
    }

    void Tratar(Item item)
    {
        long agora = _relogio.ElapsedMilliseconds;
        switch (item.Tipo)
        {
            case Tipo.Video:
                _bytes += item.Pacote.Dados.Length;
                _ordem.Receber(item.Pacote, agora, _entregas, _pedir);
                Entregar(agora);
                break;
            case Tipo.Som:
                _bytes += item.Pacote.Dados.Length;
                _montador.Som(item.Pacote.Tempo, item.Pacote.Dados, agora);
                break;
            case Tipo.Relatorio:
                _montador.Relatorio(item.Som, item.Ntp, item.Rtp);
                break;
            case Tipo.Reabrir:
                if (_remux == null) return; // nada aberto, ou o remuxador novo já está a caminho
                TrocarRemux();
                AbrirRemux();
                Recomecar();
                break;
            case Tipo.Morreu:
                // o aviso de um remuxador já trocado é a mesma queda que a troca: contar de novo fecharia a live com o player ainda se recuperando
                if (!ReferenceEquals(item.Remux, _remux)) return;
                _quedasEm.Enqueue(agora);
                while (agora - _quedasEm.Peek() > 30_000) _quedasEm.Dequeue();
                if (_quedasEm.Count > 5) throw new InvalidOperationException("o remuxador para o player caiu 5 vezes em 30 s");
                TrocarRemux();
                _reabrirEm = agora + EsperaDepoisDaQuedaMs;
                Recomecar();
                break;
            case Tipo.Conectou:
                if (!ReferenceEquals(item.Remux, _remux) || _primeiroBlocoEm < 0 || agora - _primeiroBlocoEm <= EsperaQueViraAtrasoMs) return;
                _remux?.Esvaziar();
                Recomecar();
                break;
        }
    }

    void Entregar(long agora)
    {
        foreach (var e in _entregas)
        {
            if (e.PerdeuAntes) PedirChave(agora);
            if (_video.Receber(e.Pacote, e.PerdeuAntes) is not { } quadro) continue;
            _quadroEm = agora;
            if (quadro.Chave) _ultimaChave = quadro;
            if (_remux == null)
            {
                if (!quadro.Chave || _reabrirEm >= 0) continue;
                AbrirRemux();
            }
            if (quadro.Chave) { _chaveEm = agora; _repetirEm = -1; _repetirPorFalta = false; } // antes de escrever: a fila cheia arma a repetição de novo
            _montador.Video(quadro, agora);
            if (!_pronta) { _pronta = true; Pronta?.Invoke(); }
        }
        _entregas.Clear();
        if (_pedir.Count > 0)
        {
            _reenvios += _pedir.Count;
            _par.PedirReenvio(_pedir);
            _pedir.Clear();
        }
    }

    void Tique()
    {
        long agora = _relogio.ElapsedMilliseconds;
        if (_reabrirEm >= 0 && agora >= _reabrirEm)
        {
            _reabrirEm = -1;
            AbrirRemux();
            Recomecar(); // o quadro-chave que chegou durante a espera foi jogado fora: pede outro
        }
        _ordem.Tique(agora, _entregas, _pedir);
        Entregar(agora);
        // Só sem quadro chegando: com a imagem andando, o chave pedido a cada 2 s resolve, e um velho no meio embaralharia os quadros seguintes
        bool semImagem = _remux?.SemImagem == true, semQuadro = agora - _quadroEm >= EsperaPelaChaveMs;
        if (semImagem && semQuadro && _repetirEm < 0 && _ultimaChave != null) (_repetirEm, _repetirPorFalta) = (Math.Max(agora, _repetiuEm + ChaveACadaMs), true);
        else if (_repetirPorFalta && !(semImagem && semQuadro)) (_repetirEm, _repetirPorFalta) = (-1, false);
        if (_repetirEm >= 0 && agora >= _repetirEm && _remux != null && _ultimaChave is { } guardada)
        {
            if (_repetirPorFalta) _video.Recomecar(); // o que o navegador mandar depois não se apoia no quadro repetido: espera um chave de verdade
            _repetiuEm = agora;
            _repetirEm = agora + ChaveACadaMs; // repete até o navegador voltar a mandar (no Windows o ffplay joga o primeiro fora ao reconhecer o fluxo)
            _montador.Repetir(guardada, agora);
            _montador.Repetir(guardada, agora); // duas vezes: um quadro grande vai sem tamanho no TS e o demux do celular só o fecha quando o próximo começa
        }
        _montador.Tique(agora);
        if (!_par.Ligado) return;
        // O navegador só manda quadro-chave quando alguém pede, e o player precisa deles de tempos em tempos: com "nobuffer" o ffplay joga fora o que leu
        // para reconhecer o fluxo (o primeiro IDR junto) e ficaria sem imagem e sem janela. O mesmo intervalo que o app usa ao transmitir (GOP de 2 s).
        if (_video.EsperandoChave || agora - _chaveEm >= ChaveACadaMs) PedirChave(agora);
        if (agora - _segundoEm < 1000 || _ordem.Recebidos == 0) return;
        long ms = Math.Max(1, agora - _segundoEm);
        _segundoEm = agora;
        _kbps = (_bytes - _bytesAntes) * 8 / ms;
        _par.AnunciarBanda(_banda.Medir(_ordem.Recebidos - _recebidosAntes, _ordem.Buracos - _buracosAntes));
        _bytesAntes = _bytes; _recebidosAntes = _ordem.Recebidos; _buracosAntes = _ordem.Buracos;
        var s = new EstatisticasDaEntrada(_video.Entregues, _video.Chaves, _video.Descartados, _ordem.Recebidos, _ordem.Perdidos, _ordem.Recuperados, _plis, _reenvios,
            _montador.QuadrosDeSom, _montador.Silencios, _kbps, _banda.Bps / 1000, _montador.CorrecaoDoSomMs, _reaberturas, _bytes);
        Volatile.Write(ref _estatisticas, s);
        if (agora - _relatoEm >= 10000)
        {
            _relatoEm = agora;
            Log.Info($"[navegador-entrada] {s.Quadros} quadros ({s.Chaves} chave, {s.Descartados} descartados), {s.Kbps} kb/s de {s.BandaKbps} pedidos, " +
                     $"perdidos {s.Perdidos}, recuperados {s.Recuperados}, PLI {s.PedidosDeChave}, som {s.PacotesDeSom} (silêncio {s.Silencios}, acerto {s.CorrecaoDoSomMs?.ToString() ?? "-"} ms)");
        }
    }

    void PedirChave(long agora)
    {
        if (agora - _pedidoDeChaveEm < EntrePedidosDeChaveMs) return;
        _pedidoDeChaveEm = agora;
        _plis++;
        _par.PedirQuadroChave();
    }

    void AbrirRemux()
    {
        var remux = _abrirRemux();
        remux.Abriu += () => _fila.TryAdd(new Item(Tipo.Conectou, Remux: remux));
        remux.Morreu += () => _fila.TryAdd(new Item(Tipo.Morreu, Remux: remux)); // quem diz se ainda é o atual é o laço, na ordem da fila
        _remux = remux;
        _primeiroBlocoEm = -1;
    }

    void TrocarRemux()
    {
        var velho = _remux;
        _remux = null;
        _reaberturas++;
        velho?.Dispose();
    }

    /// <summary>O remuxador ficou sem começo: espera o quadro-chave pedido e, se ele não vier, repete o último.</summary>
    void EsperarChaveNova()
    {
        _montador.Recomecar();
        _video.Recomecar();
        _repetirEm = _ultimaChave == null ? -1 : _relogio.ElapsedMilliseconds + EsperaPelaChaveMs;
        _repetirPorFalta = false;
    }

    /// <summary>Volta a começar de um quadro-chave e já pede um.</summary>
    void Recomecar()
    {
        _primeiroBlocoEm = -1;
        EsperarChaveNova();
        _pedidoDeChaveEm = -EntrePedidosDeChaveMs;
        PedirChave(_relogio.ElapsedMilliseconds);
    }

    void Escrever(byte[] bloco)
    {
        if (_remux == null) return;
        if (_primeiroBlocoEm < 0) _primeiroBlocoEm = _relogio.ElapsedMilliseconds;
        _copia?.Invoke(bloco);
        if (!_remux.Escrever(bloco)) EsperarChaveNova();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _fechada, 1) != 0) return;
        _fim.Cancel();
        // fechar o par e o ffmpeg pode levar um instante: não segura a janela
        Task.Run(() =>
        {
            _thread.Join(2000);
            try { _par.Dispose(); }
            catch (Exception e) { Log.Info($"[navegador-entrada] fechar a conexão: {e.GetType().Name}"); }
        });
    }
}
