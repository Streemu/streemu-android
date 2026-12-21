using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>
/// Os recursos que contam como uso, na ordem e com os nomes que o servidor lê em <c>r</c> (relay/uso.js, <c>RECURSOS</c>). Recurso novo entra no fim, por emenda da spec 042, 7.7.
/// Cada campo é nulo quando o recurso não está em uso agora; quando está, traz os ids de conta do outro lado (pode ser vazio: transmitir sem plateia ainda é uso).
/// </summary>
public readonly record struct UsoAgora(
    IReadOnlyCollection<string>? Transmite = null, IReadOnlyCollection<string>? Assiste = null,
    IReadOnlyCollection<string>? Filme = null, IReadOnlyCollection<string>? Arquivo = null)
{
    public bool Algum => Transmite != null || Assiste != null || Filme != null || Arquivo != null;
}

/// <summary>
/// Pulso de uso por conta (spec 042, 7.7; plano 043, fatia 5): junta, minuto a minuto, o recurso em uso e as contas do outro lado, e entrega a mensagem
/// <c>{t:"uso", m:[{min, r:[...], com:[...]}]}</c> que a sala do relay valida (relay/uso.js, <c>normalizarPulso</c>). Só em memória: nada vai a disco, e quem perde
/// a conexão perde o que tinha acumulado (a spec manda assim: o PC não guarda fila de uso).
/// Regra pura, sem rede nem relógio próprio: quem chama passa a hora (a cada 1 s, só marca um minuto no dicionário; a mensagem sai no máximo uma vez por cinco minutos).
/// <list type="bullet">
/// <item>Um minuto vale quando algum recurso esteve em uso em algum segundo dele. Dois recursos no mesmo minuto são um minuto só, com os dois em <c>r</c>.</item>
/// <item>Sai a cada 5 minutos fechados (o intervalo da spec) e mais uma vez quando o último recurso para. Minuto em curso só vai nessa última, porque a sala recusa minuto no futuro.</item>
/// <item>A sala ignora um pulso quando o anterior da mesma conta saiu há menos de 30 s: <see cref="RitmoMinimo"/> segura o envio até passar (o que sobra fica para o próximo passo).</item>
/// <item>Sem conta logada ou sem sala conectada nada é guardado, e o que já havia some.</item>
/// </list>
/// </summary>
public sealed class PulsoDeUso
{
    /// <summary>Quantos minutos entram em cada mensagem (o bloco da spec; a sala lê no máximo 5).</summary>
    public const int MinutosPorPulso = 5;
    /// <summary>Espaço mínimo entre duas mensagens: a sala descarta o que vier em menos de 30 s (<c>USO_RITMO_MS</c>), com uma folga para o relógio dela.</summary>
    public static readonly TimeSpan RitmoMinimo = TimeSpan.FromSeconds(31);
    /// <summary>A sala só aceita minuto cujo início tenha no máximo 6 minutos. Um minuto com mais de 5 minutos de idade (mais a demora do envio) já arrisca passar disso: é descartado aqui, sem gastar mensagem.</summary>
    const int IdadeMaximaEmMinutos = 5;
    /// <summary>Os mesmos limites da sala: recurso e contas por minuto.</summary>
    public const int ContasPorMinuto = 16;
    /// <summary>Segundos do minuto corrente que precisam ter passado para ele entrar no último envio: com o relógio do PC adiantado em relação ao do servidor, o minuto "do futuro" seria recusado.</summary>
    const int FolgaDoRelogio = 10;

    static readonly string[] Nomes = { "transmite", "assiste", "filme", "arquivo" };

    sealed class Minuto { public int Recursos; public readonly List<string> Com = new(); }

    readonly SortedDictionary<long, Minuto> _pendentes = new();
    DateTime _ultimoEnvio = DateTime.MinValue;

    /// <summary>Minutos que ainda não saíram (para o teste e para o relatório).</summary>
    public int Pendentes => _pendentes.Count;

    /// <summary>
    /// Um passo, a cada segundo: marca o minuto de <paramref name="agoraUtc"/> com o que está em uso e devolve a mensagem quando é hora de mandar (senão <c>null</c>).
    /// <paramref name="pronto"/> é "há conta logada e a sala está conectada"; falso zera o que havia.
    /// </summary>
    public JsonObject? Passo(DateTime agoraUtc, bool pronto, in UsoAgora uso)
    {
        if (!pronto) { _pendentes.Clear(); return null; }
        long atual = MinutoDe(agoraUtc);
        bool ativo = uso.Algum;
        if (ativo) Marcar(atual, uso);
        Podar(atual);
        if (_pendentes.Count == 0) return null;
        int fechados = 0;
        foreach (var k in _pendentes.Keys) if (k < atual) fechados++;
        // vai quando há 5 minutos fechados, ou quando o último recurso parou e sobrou algo
        bool porBloco = fechados >= MinutosPorPulso, porParada = !ativo;
        if (!porBloco && !porParada) return null;
        if (agoraUtc - _ultimoEnvio < RitmoMinimo) return null;
        return Montar(agoraUtc, atual, incluirAtual: porParada);
    }

    /// <summary>
    /// O app vai fechar (ou a pessoa saiu da conta): manda o que acumulou, mesmo que um recurso ainda esteja em uso e sem esperar o ritmo (se a sala descartar, nada se perde
    /// além do que já se perderia). Devolve <c>null</c> quando não há nada ou não está pronto.
    /// </summary>
    public JsonObject? Encerrar(DateTime agoraUtc, bool pronto, in UsoAgora uso)
    {
        if (!pronto) { _pendentes.Clear(); return null; }
        long atual = MinutoDe(agoraUtc);
        if (uso.Algum) Marcar(atual, uso);
        Podar(atual);
        return _pendentes.Count == 0 ? null : Montar(agoraUtc, atual, incluirAtual: true);
    }

    static long MinutoDe(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds() / 60000;

    void Marcar(long minuto, in UsoAgora uso)
    {
        if (!_pendentes.TryGetValue(minuto, out var m)) _pendentes[minuto] = m = new Minuto();
        Juntar(m, 0, uso.Transmite); Juntar(m, 1, uso.Assiste); Juntar(m, 2, uso.Filme); Juntar(m, 3, uso.Arquivo);
    }

    static void Juntar(Minuto m, int bit, IReadOnlyCollection<string>? com)
    {
        if (com == null) return;
        m.Recursos |= 1 << bit;
        foreach (var id in com)
            if (m.Com.Count < ContasPorMinuto && GroupRoom.ContaValida(id) && !m.Com.Contains(id)) m.Com.Add(id);
    }

    /// <summary>Tira o que a sala recusaria de qualquer jeito (início do minuto com mais de 6 min).</summary>
    void Podar(long atual)
    {
        if (_pendentes.Count == 0) return;
        long velho = atual - IdadeMaximaEmMinutos;
        List<long>? tirar = null;
        foreach (var k in _pendentes.Keys) if (k < velho) (tirar ??= new()).Add(k);
        if (tirar != null) foreach (var k in tirar) _pendentes.Remove(k);
    }

    JsonObject? Montar(DateTime agoraUtc, long atual, bool incluirAtual)
    {
        // o minuto em curso só entra no último envio, e só depois de FolgaDoRelogio segundos dele (ver a constante)
        bool atualEntra = incluirAtual && agoraUtc.Second >= FolgaDoRelogio;
        var saem = _pendentes.Keys.Where(k => k < atual || (k == atual && atualEntra)).TakeLast(MinutosPorPulso).ToList();
        if (saem.Count == 0) return null;
        var lista = new JsonArray();
        foreach (var k in saem)
        {
            var m = _pendentes[k];
            var r = new JsonArray();
            for (int b = 0; b < Nomes.Length; b++) if ((m.Recursos & (1 << b)) != 0) r.Add(Nomes[b]);
            var com = new JsonArray();
            foreach (var id in m.Com) com.Add(id);
            lista.Add(new JsonObject { ["min"] = k, ["r"] = r, ["com"] = com });
            _pendentes.Remove(k);
        }
        _ultimoEnvio = agoraUtc;
        return new JsonObject { ["t"] = "uso", ["m"] = lista };
    }
}
