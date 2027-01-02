using System.Globalization;
using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>Onde ficam, por conta, a resposta ao cartão que o servidor ainda não confirmou e o dia do último "mostrou". No app são preferências; no teste, um dicionário.</summary>
public interface IGuardaDasOutrasVersoes
{
    string? Ler(string chave);
    void Gravar(string chave, string? valor);
}

/// <summary>
/// A regra do cartão "outras versões" do Início (spec 063, 4): o que a resposta do servidor quer dizer, o título, quando mostrar, o "mostrou" de uma vez por dia e a
/// resposta que ainda não chegou ao servidor. C# puro, sem tela e sem rede, para testar em testes/Rede. Na dúvida, silêncio: nada daqui lança nem avisa a pessoa.
/// Segura entre threads: a tela pergunta e a consulta chega por Task.
/// </summary>
public sealed class OutrasVersoes
{
    public const string AcaoMostrou = "mostrou", AcaoVer = "ver", AcaoFechou = "fechou";
    public const string Apoio = "A mesma conta e os mesmos amigos.";
    /// <summary>Tempo em segundo plano a partir do qual voltar ao app conta como abri-lo de novo.</summary>
    public static readonly TimeSpan FundoQueReabre = TimeSpan.FromMinutes(30);

    readonly IGuardaDasOutrasVersoes _guarda;
    readonly Func<string, Task<IReadOnlyList<string>?>> _consultar;
    readonly Func<string, string, Task<bool>> _responder;
    readonly Action _mudou;
    readonly Func<DateTimeOffset> _agora;

    readonly object _trava = new();
    string? _conta;                     // de quem é o que está na memória
    bool _consultado;                   // nesta abertura, para esta conta
    IReadOnlyList<string>? _faltam;     // nulo = não mostra
    string? _diaDaConsulta;             // dia de Brasília em que esta abertura consultou
    DateTimeOffset? _saiuEm;            // quando o app foi para o segundo plano; nulo = está na frente
    string? _mostrouTentadoEm;          // um envio por dia e por abertura, mesmo que falhe
    int _geracao;                       // sobe ao trocar de conta, reabrir ou responder: resposta que saiu antes está velha

    /// <param name="consultar">O <c>GET</c> da conta dita; nulo = não mostrar (sem rota, sem rede, resposta estranha).</param>
    /// <param name="responder">O <c>POST</c> (conta, ação) na conta dita e em nenhuma outra; verdadeiro só se o servidor confirmou.</param>
    /// <param name="mudou">O que a tela mostra mudou (pode vir de qualquer thread).</param>
    public OutrasVersoes(IGuardaDasOutrasVersoes guarda, Func<string, Task<IReadOnlyList<string>?>> consultar, Func<string, string, Task<bool>> responder, Action mudou,
        Func<DateTimeOffset>? agora = null)
    {
        _guarda = guarda; _consultar = consultar; _responder = responder; _mudou = mudou;
        _agora = agora ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// O <c>faltam</c> de uma resposta do servidor, só com o que este aparelho oferece (<c>windows</c> e <c>web</c>). Nulo = não mostrar: <c>mostrar</c> não é
    /// <c>true</c>, a lista não veio ou não sobrou nada. Campo desconhecido é ignorado.
    /// </summary>
    public static IReadOnlyList<string>? LerFaltam(JsonObject? resposta)
    {
        try
        {
            if (resposta?["mostrar"] is not JsonValue m || !m.TryGetValue<bool>(out var mostrar) || !mostrar) return null;
            if (resposta["faltam"] is not JsonArray lista) return null;
            var veio = lista.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var t) ? t : null).ToHashSet();
            var faltam = new[] { "windows", "web" }.Where(veio.Contains).ToArray();
            return faltam.Length > 0 ? faltam : null;
        }
        catch (Exception) { return null; }   // campo repetido no JSON, por exemplo: só estoura na leitura
    }

    public static string Titulo(IReadOnlyList<string> faltam) =>
        faltam.Contains("windows") ? "O Streemu também está no computador" : "O Streemu também está no navegador";

    /// <summary>O app foi aberto de novo: vale consultar outra vez.</summary>
    public void NovaAbertura() { lock (_trava) Zerar(_conta); }

    /// <summary>O app saiu da frente (outro app, tela inicial, tela apagada).</summary>
    public void SaiuDaFrente() { lock (_trava) _saiuEm ??= _agora(); }

    /// <summary>
    /// O app voltou à frente. Vale como abrir de novo depois de <see cref="FundoQueReabre"/> fora, ou se o dia de Brasília mudou desde a consulta: a próxima
    /// <see cref="Conferir"/> consulta outra vez (ou reenvia a resposta pendente). Girar a tela ou voltar logo não muda nada.
    /// </summary>
    public void VoltouParaFrente()
    {
        lock (_trava)
        {
            var saiu = _saiuEm;
            _saiuEm = null;
            if ((saiu is { } s && _agora() - s >= FundoQueReabre) || (_consultado && _diaDaConsulta != Hoje())) Zerar(_conta);
        }
    }

    /// <summary>Saiu da conta: nada dela fica na memória (a resposta pendente continua em disco, presa à conta).</summary>
    public void Esquecer() { lock (_trava) Zerar(null); }

    void Zerar(string? conta)
    {
        _conta = conta; _consultado = false; _faltam = null; _diaDaConsulta = null; _mostrouTentadoEm = null;
        _geracao++;
    }

    /// <summary>
    /// Chamada a cada desenho do Início: na primeira vez por abertura (e quando a conta muda) consulta em segundo plano. Com uma resposta pendente, só tenta
    /// mandá-la: a pessoa já respondeu, então nesta abertura o cartão não aparece de qualquer jeito. A Task devolvida serve aos testes.
    /// </summary>
    public Task Conferir(string? conta)
    {
        int geracao;
        lock (_trava)
        {
            if (conta != _conta) Zerar(conta);
            if (conta == null || _consultado) return Task.CompletedTask;
            _consultado = true;
            _diaDaConsulta = Hoje();
            geracao = _geracao;
        }
        return Task.Run(async () =>
        {
            try
            {
                if (Pendente(conta) != null) { await EnviarPendenteAsync(conta); return; }
                var faltam = await _consultar(conta);
                lock (_trava)
                {
                    if (geracao != _geracao || faltam is not { Count: > 0 }) return;
                    _faltam = faltam;
                }
                _mudou();
            }
            catch (Exception) { }
        });
    }

    /// <summary>O que falta, se o cartão é para aparecer agora. <paramref name="ocupado"/>: transmitindo, assistindo ou num filme.</summary>
    public IReadOnlyList<string>? ParaMostrar(string? conta, bool ocupado)
    {
        lock (_trava)
        {
            // de um dia para o outro com o app aberto a resposta envelhece (o servidor conta os dias): some até a próxima abertura ou a próxima volta ao app
            if (ocupado || conta == null || conta != _conta || _faltam == null || _diaDaConsulta != Hoje()) return null;
            return Pendente(conta) == null ? _faltam : null;
        }
    }

    /// <summary>O cartão ficou de fato na tela: manda "mostrou", uma vez por dia (de Brasília).</summary>
    public Task Mostrou(string conta)
    {
        string hoje;
        lock (_trava)
        {
            hoje = Hoje();
            if (ParaMostrar(conta, ocupado: false) == null || _mostrouTentadoEm == hoje || _guarda.Ler(ChaveDoDia(conta)) == hoje) return Task.CompletedTask;
            _mostrouTentadoEm = hoje;
        }
        return Task.Run(async () =>
        {
            try { if (await _responder(conta, AcaoMostrou)) _guarda.Gravar(ChaveDoDia(conta), hoje); }
            catch (Exception) { }
        });
    }

    /// <summary>"Ver como" ou ✕: o cartão some na hora, e a resposta fica guardada até o servidor confirmar.</summary>
    public Task Responder(string conta, string acao)
    {
        lock (_trava)
        {
            if (conta != _conta || acao is not (AcaoVer or AcaoFechou)) return Task.CompletedTask;
            _guarda.Gravar(ChaveDaPendente(conta), acao);   // antes de mandar: se o app morrer no meio, vai na próxima abertura
            _faltam = null;
            _geracao++;
        }
        _mudou();
        return Task.Run(() => EnviarPendenteAsync(conta));
    }

    /// <summary>A resposta desta conta que o servidor ainda não confirmou.</summary>
    public string? Pendente(string conta) => _guarda.Ler(ChaveDaPendente(conta)) is { Length: > 0 } a ? a : null;

    async Task EnviarPendenteAsync(string conta)
    {
        try { if (Pendente(conta) is { } acao && await _responder(conta, acao)) _guarda.Gravar(ChaveDaPendente(conta), null); }
        catch (Exception) { }
    }

    static string ChaveDaPendente(string conta) => "outras_versoes_pendente:" + conta;
    static string ChaveDoDia(string conta) => "outras_versoes_mostrou:" + conta;

    // dias de Brasília, como o servidor conta (sem horário de verão desde 2019)
    string Hoje() => _agora().ToOffset(TimeSpan.FromHours(-3)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
