using Streemu.Util;

namespace Streemu.Net;

/// <summary>Onde a ordem fica neste aparelho, por conta: a cópia local e a marca de "o servidor ainda não confirmou". No app são preferências; no teste, um dicionário.</summary>
public interface IGuardaDaOrdem
{
    IReadOnlyList<string> Ler(string conta);
    void Gravar(string conta, IReadOnlyList<string> ordem);
    bool Pendente(string conta);
    void MarcarPendente(string conta, bool pendente);
}

/// <summary>A resposta do <c>POST /conta/fichario-ordem</c>: a ordem que o servidor guardou, ou a falha. <see cref="ItemIndisponivel"/> = algum id não é da conta e nada foi gravado.</summary>
public sealed record EnvioDaOrdem(bool Ok, IReadOnlyList<string>? Ordem = null, bool ItemIndisponivel = false);

/// <summary>
/// A ordem que a pessoa deu às insígnias é da CONTA, como no app Windows: a cópia local responde na hora, a mudança fica pendente (em disco) até o servidor confirmar, e a leitura da conta
/// decide quem vale. C# puro, para testar em testes/Rede. Segura entre threads: a tela arruma e a leitura chega por Task.
/// </summary>
public sealed class OrdemDoFichario
{
    /// <summary>Quantos ids a ordem leva no máximo (o mesmo teto do servidor).</summary>
    public const int Teto = 500;
    public static readonly TimeSpan IntervaloEntreEnvios = TimeSpan.FromSeconds(2);

    readonly IGuardaDaOrdem _guarda;
    readonly Func<string?> _contaAtual;
    readonly Func<string, IReadOnlyList<string>, Task<EnvioDaOrdem>> _enviar;
    readonly Func<Task> _reler;
    readonly Action _mudou;
    readonly TimeSpan _intervalo;
    readonly Func<long> _agora;
    readonly Func<TimeSpan, Task> _esperar;

    readonly object _trava = new();
    string? _conta;                 // de quem é o que está na memória
    HashSet<string>? _posse;        // os itens que o servidor disse que a conta tem; nula = ainda não leu nesta execução
    bool? _naConta;                 // a última leitura trouxe o campo "ordem"; nulo = ainda não leu
    int _versao;                    // sobe a cada mudança local e a cada envio aceito: leitura que saiu antes está velha
    bool _pedido, _recusada;
    bool _pendenteSemSaber;         // a pendência nasceu antes da primeira leitura, sem saber se o servidor guarda a ordem
    object? _envio;                 // o bilhete do laço de envio em curso; nulo = parado. Trocar de conta o descarta, e a trava não fica presa
    long? _enviadaEm;

    /// <param name="contaAtual">A conta que está no aparelho agora (nula = nenhuma).</param>
    /// <param name="enviar">Grava a ordem na conta dita (o primeiro parâmetro) e em nenhuma outra: a conta do aparelho pode trocar no caminho.</param>
    /// <param name="reler">Relê a conta (e passa o resultado a <see cref="Lida"/>): usada uma vez quando o servidor recusa um id.</param>
    /// <param name="mudou">A resposta de um envio trocou a cópia local: a tela precisa saber.</param>
    /// <param name="agora">Relógio monotônico em milissegundos.</param>
    public OrdemDoFichario(IGuardaDaOrdem guarda, Func<string?> contaAtual, Func<string, IReadOnlyList<string>, Task<EnvioDaOrdem>> enviar, Func<Task> reler, Action mudou,
        TimeSpan? intervalo = null, Func<long>? agora = null, Func<TimeSpan, Task>? esperar = null)
    {
        _guarda = guarda; _contaAtual = contaAtual; _enviar = enviar; _reler = reler; _mudou = mudou;
        _intervalo = intervalo ?? IntervaloEntreEnvios;
        _agora = agora ?? (() => Environment.TickCount64);
        _esperar = esperar ?? Task.Delay;
    }

    /// <summary>A cópia local da conta de agora (vazia sem conta).</summary>
    public IReadOnlyList<string> Local => _contaAtual() is { } c ? _guarda.Ler(c) : [];

    /// <summary>Há mudança desta conta que o servidor ainda não confirmou.</summary>
    public bool Pendente => _contaAtual() is { } c && _guarda.Pendente(c);

    /// <summary>A última leitura disse que o servidor guarda a ordem; nulo = ainda não leu.</summary>
    public bool? NaConta { get { lock (_trava) { Conferir(); return _naConta; } } }

    /// <summary>Anote antes de pedir a conta ao servidor e passe a <see cref="Lida"/>: é o que impede uma resposta velha de desfazer o que mudou no meio.</summary>
    public int Versao { get { lock (_trava) { Conferir(); return _versao; } } }

    /// <summary>Sair da conta: zera a memória (o disco é por conta e fica, com a pendência).</summary>
    public void Esquecer() { lock (_trava) Zerar(null); }

    /// <summary>
    /// A pessoa arrumou: <paramref name="pedida"/> são as insígnias que a tela mostra, na ordem nova. A que ela não cita fica no MESMO lugar (<see cref="Encaixar"/>); vazia limpa de propósito.
    /// A cópia local é gravada na hora; o envio, se o servidor guarda a ordem, vai em segundo plano.
    /// </summary>
    public void Arrumar(IReadOnlyList<string> pedida)
    {
        lock (_trava)
        {
            if (Conferir() is not { } conta) return;
            var guardar = pedida.Count == 0 ? new List<string>() : Encaixar(Antiga(conta), pedida.Distinct().ToList(), Teto);
            // sem leitura ainda não se sabe se o servidor guarda: fica pendente para não ser desfeita pela primeira leitura. A marca vai antes da cópia: se o app morrer no meio, reenviar a velha não estraga nada
            if (_naConta == null && !_guarda.Pendente(conta)) _pendenteSemSaber = true;
            if (_naConta != false) _guarda.MarcarPendente(conta, true);
            _guarda.Gravar(conta, guardar);
            _versao++;
            _recusada = false;
            if (_naConta == true && _posse != null) _pedido = true;
        }
        Disparar();
    }

    /// <summary>
    /// A leitura da conta chegou. <paramref name="versao"/> é a <see cref="Versao"/> anotada antes de pedir. Devolve se a cópia local mudou (a tela precisa redesenhar).
    /// Sem o campo (servidor antigo ou conta não liberada): nada muda e nada é enviado. Com o campo: a mudança pendente vale e é reenviada; sem pendência, vale a ordem da conta; e se a conta nunca
    /// guardou, a do aparelho sobe (migração, sem marcar pendência: a próxima leitura ainda vê "nunca guardou").
    /// </summary>
    public bool Lida(string? conta, FicharioDaConta lido, int versao)
    {
        bool mudou = false;
        lock (_trava)
        {
            if (conta == null || Conferir() != conta) return false;
            if (lido.Posse is { } posse) _posse = posse.ToHashSet(StringComparer.Ordinal);
            _naConta = lido.OrdemNaConta;
            // a marca posta às cegas sai quando o servidor diz que não guarda: esquecida no disco, um dia ela passaria por cima da ordem arrumada no computador. A que já era pendência fica
            bool asCegas = _pendenteSemSaber;
            _pendenteSemSaber = false;
            if (!lido.OrdemNaConta) { _pedido = false; if (asCegas) _guarda.MarcarPendente(conta, false); return false; }
            if (_envio != null) return false;   // o laço em curso leva a cópia local; se ele parar antes, a pendência sobe na leitura seguinte
            if (_guarda.Pendente(conta)) _pedido = _posse != null;
            else if (versao != _versao) return false;
            else if (lido.Ordem is not { } daConta) _pedido = _posse != null && Antiga(conta).Count > 0;
            else if (!_guarda.Ler(conta).SequenceEqual(daConta)) { _guarda.Gravar(conta, daConta); mudou = true; }
        }
        Disparar();
        return mudou;
    }

    /// <summary>
    /// A ordem pedida (<paramref name="nova"/>) encaixada na <paramref name="antiga"/>: cada lugar da antiga cujo id está na nova é uma vaga, preenchida em sequência com os ids da nova; quem ela não
    /// cita fica no mesmo lugar; o que sobrar vai no fim. As duas listas vêm sem repetir. É a mesma conta do app Windows.
    /// </summary>
    public static List<string> Encaixar(IReadOnlyList<string> antiga, IReadOnlyList<string> nova, int teto)
    {
        var citadas = nova.ToHashSet(StringComparer.Ordinal);
        var fila = new Queue<string>(nova);
        var saida = new List<string>();
        foreach (var id in antiga) saida.Add(citadas.Contains(id) ? fila.Dequeue() : id);
        saida.AddRange(fila);
        return saida.Take(teto).ToList();
    }

    /// <summary>As insígnias na ordem da pessoa; as que a ordem não cita vão no fim, na ordem em que vieram. É a conta da página do fichário, para as telas nativas.</summary>
    public static List<string> Aplicar(IReadOnlyList<string> insignias, IReadOnlyList<string> ordem)
    {
        var tem = insignias.ToHashSet(StringComparer.Ordinal);
        return ordem.Where(tem.Contains).Concat(insignias).Distinct().ToList();
    }

    // a cópia local só com o que a conta tem. Filtra pela posse do servidor, nunca pelo catálogo: com o catálogo por carregar a lista sairia cortada e apagaria a ordem em todos os aparelhos.
    // Sem a posse ainda, nada é cortado.
    List<string> Antiga(string conta) => _guarda.Ler(conta).Where(i => _posse?.Contains(i) != false).Distinct().Take(Teto).ToList();

    string? Conferir()
    {
        var conta = _contaAtual();
        if (conta != _conta) Zerar(conta);
        return conta;
    }

    void Zerar(string? conta)
    {
        _conta = conta; _posse = null; _naConta = null; _pedido = _recusada = _pendenteSemSaber = false; _envio = null; _enviadaEm = null; _versao++;
    }

    void Disparar()
    {
        string conta;
        object meu;
        lock (_trava)
        {
            if (!_pedido || _envio != null || _conta is not { } c) return;
            conta = c;
            _envio = meu = new object();
        }
        _ = EnviarAsync(conta, meu);
    }

    // um envio por vez e só o último vale: o que vai é a cópia local da hora. Falha não desfaz nem avisa: a pendência fica e a próxima leitura boa reenvia
    async Task EnviarAsync(string conta, object meu)
    {
        bool mudou = false, reler = false;
        bool Trocou() => !ReferenceEquals(_envio, meu) || _contaAtual() != conta;
        try
        {
            while (true)
            {
                TimeSpan falta;
                List<string> enviada = [];
                int versao;
                lock (_trava)
                {
                    if (Trocou()) return;
                    if (!_pedido) { _envio = null; break; }   // decidir parar e soltar a trava juntos: o arrasto que chegar depois abre outro laço
                    falta = _enviadaEm is { } ultimo ? _intervalo - TimeSpan.FromMilliseconds(_agora() - ultimo) : TimeSpan.Zero;
                    versao = _versao;
                    if (falta <= TimeSpan.Zero) { _pedido = false; enviada = Antiga(conta); _enviadaEm = _agora(); }
                }
                if (falta > TimeSpan.Zero) { await _esperar(falta); continue; }
                EnvioDaOrdem r;
                try { r = await _enviar(conta, enviada); }
                catch (Exception e) when (e is not OutOfMemoryException) { Log.Info("[insignias] enviar ordem: " + e.GetType().Name); r = new(false); }
                lock (_trava)
                {
                    if (Trocou()) return;   // a resposta é de outra conta: a pendência dela fica para quando voltar
                    if (!r.Ok)
                    {
                        _pedido = false; _envio = null;
                        // algum id não é mais da conta: relê para reenviar filtrada. Uma vez só, senão recusa e releitura se chamariam sem parar
                        if (r.ItemIndisponivel && !_recusada) { _recusada = true; reler = true; }
                        break;
                    }
                    bool arrumouNoMeio = versao != _versao;
                    _versao++;
                    _recusada = false;
                    if (_pedido) continue;   // arrumou de novo no meio: vale a nova
                    if (arrumouNoMeio) { _envio = null; break; }   // a nova não pode sair agora (a leitura disse que o servidor não guarda mais): a resposta velha não passa por cima dela, e a pendência fica
                    _guarda.MarcarPendente(conta, false);
                    if (r.Ordem is { } guardada && !_guarda.Ler(conta).SequenceEqual(guardada)) { _guarda.Gravar(conta, guardada); mudou = true; }
                }
            }
            if (mudou) _mudou();
            if (reler) await _reler();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Info("[insignias] ordem: " + e.GetType().Name); }
        finally { lock (_trava) if (ReferenceEquals(_envio, meu)) _envio = null; }
    }
}
