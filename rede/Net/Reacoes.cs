using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>Um pedaço de uma mensagem: texto, ou um emote (aí o <c>Texto</c> é o código dele, como veio).</summary>
public readonly record struct PedacoDeReacao(string Texto, string? Emote);

/// <summary>
/// As reações na live (spec 041): formato das mensagens de controle do túnel, limpeza do texto e limites. C# puro, sem janela, para o Android usar o mesmo arquivo.
/// O texto de uma pessoa nunca vai a log, telemetria nem disco.
/// </summary>
public static class Reacoes
{
    public const int Versao = 1, MaximoDeTexto = 140, MaximoDeNome = 32, MaximoDeId = 64, EmojisGrandes = 6;
    /// <summary>Os tipos no campo <c>type</c> (o do túnel). App antigo ignora tipo desconhecido.</summary>
    public const string Ola = "reacao_ola", Estado = "reacao_estado", Reacao = "reacao", ReacaoDe = "reacao_de";

    /// <summary>Quando repetir o <see cref="Ola"/> sem resposta, contado da conexão: o túnel já repete cada mensagem, isto cobre a perda das três.</summary>
    public static readonly IReadOnlyList<int> EsperasDoOlaMs = [2000, 6000, 15000];

    /// <summary>Os nomes e a tabela dos animados da lista embutida (a reserva, gerada de <c>emotes/emotes.json</c>). Quem resolve um código de verdade é o <see cref="IResolvedorDeEmotes"/>.</summary>
    public static IReadOnlyList<string> Emotes { get; } = [.. EmotesDaReserva.Lista.Where(e => e.Estado == EstadoDoEmote.Ativo).Select(e => e.Nome)];
    public static IReadOnlyDictionary<string, (int Quadros, int Ms)> Animados { get; } = EmotesDaReserva.Lista.Where(e => e.Animado).ToDictionary(e => e.Nome, e => (e.Quadros, e.Ms));

    /// <summary>A mensagem em pedaços, na ordem; juntar os <c>Texto</c> devolve o original. Só o código exato e minúsculo de um emote conhecido vira emote.</summary>
    /// <param name="emotes">Quem resolve os códigos; nulo = só os embutidos.</param>
    /// <param name="ids">O campo <c>emotes</c> da mensagem (nome e id), se veio.</param>
    public static IReadOnlyList<PedacoDeReacao> Partir(string texto, IResolvedorDeEmotes? emotes = null, IReadOnlyDictionary<string, string>? ids = null)
    {
        var pedacos = new List<PedacoDeReacao>();
        int solto = 0;
        for (int i = 0; i < texto.Length;)
        {
            if (EmoteEm(texto, i, emotes ?? ConjuntoDeEmotes.Reserva, ids) is not { } nome) { i++; continue; }
            if (i > solto) pedacos.Add(new(texto[solto..i], null));
            pedacos.Add(new(texto.Substring(i, nome.Length + 2), nome));
            solto = i += nome.Length + 2;
        }
        if (solto < texto.Length) pedacos.Add(new(texto[solto..], null));
        return pedacos;
    }

    static string? EmoteEm(string texto, int i, IResolvedorDeEmotes emotes, IReadOnlyDictionary<string, string>? ids)
    {
        if (texto[i] != ':' || i + 1 >= texto.Length) return null;
        int fim = texto.IndexOf(':', i + 1, Math.Min(21, texto.Length - i - 1));
        if (fim < 0) return null;
        string nome = texto[(i + 1)..fim];
        return RegrasDeEmotes.NomeValido(nome) && emotes.Achar(nome, ids?.GetValueOrDefault(nome)) != null ? nome : null;
    }

    public static JsonObject MontarOla() => new() { ["type"] = Ola, ["v"] = Versao };
    public static JsonObject MontarEstado(bool pode) => new() { ["type"] = Estado, ["v"] = Versao, ["pode"] = pode };
    public static JsonObject MontarReacao(string texto, IReadOnlyDictionary<string, string>? emotes = null) => ComEmotes(new() { ["type"] = Reacao, ["texto"] = texto }, emotes);
    public static JsonObject MontarReacaoDe(string de, string nome, string texto, IReadOnlyDictionary<string, string>? emotes = null) =>
        ComEmotes(new() { ["type"] = ReacaoDe, ["de"] = de, ["nome"] = nome, ["texto"] = texto }, emotes);

    static JsonObject ComEmotes(JsonObject msg, IReadOnlyDictionary<string, string>? emotes)
    {
        if (emotes is { Count: > 0 }) msg["emotes"] = new JsonObject(emotes.Take(RegrasDeEmotes.MaximoPorMensagem).Select(e => KeyValuePair.Create(e.Key, (JsonNode?)JsonValue.Create(e.Value))));
        return msg;
    }

    /// <summary>
    /// O campo opcional <c>emotes</c> (spec 061, 6.6): os ids dos emotes de grupo do texto. Confere a forma e se o <c>:nome:</c> está no texto (o host repassa o que não conhece), guarda até 10 pares e nulo = não veio nada que preste.
    /// O id recebido nunca vira download: só serve para escolher entre o que o próprio catálogo já tem.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? LerEmotes(JsonObject msg)
    {
        try
        {
            if (msg["emotes"] is not JsonObject campo) return null;
            var emotes = new Dictionary<string, string>(StringComparer.Ordinal);
            string texto = LerReacao(msg);
            foreach (var (nome, valor) in campo)
            {
                if (emotes.Count >= RegrasDeEmotes.MaximoPorMensagem) break;
                if (RegrasDeEmotes.NomeValido(nome) && texto.Contains($":{nome}:", StringComparison.Ordinal) && valor is JsonValue v && v.TryGetValue(out string? id) && RegrasDeEmotes.IdValido(id)) emotes[nome] = id!;
            }
            return emotes.Count > 0 ? emotes : null;
        }
        catch (ArgumentException) { return null; } // chave repetida só estoura na leitura
    }

    /// <summary>O que vai no campo <c>emotes</c> de uma mensagem minha: nome e id dos emotes de grupo do texto. Nulo = só globais.</summary>
    public static IReadOnlyDictionary<string, string>? EmotesDoTexto(string texto, IResolvedorDeEmotes emotes)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in Partir(texto, emotes))
            if (ids.Count < RegrasDeEmotes.MaximoPorMensagem && p.Emote != null && emotes.Achar(p.Emote) is { DeGrupo: true } e) ids[p.Emote] = e.Id;
        return ids.Count > 0 ? ids : null;
    }

    /// <summary>O tipo, se a mensagem é das reações; nulo nas outras. Nunca lança: o conteúdo vem de outro PC.</summary>
    public static string? Tipo(JsonObject msg) => Texto(msg, "type") is Ola or Estado or Reacao or ReacaoDe ? Texto(msg, "type") : null;

    public static bool? LerEstado(JsonObject msg) => msg["pode"] is JsonValue v && v.TryGetValue(out bool pode) ? pode : null;

    /// <summary>O texto já limpo; vazio = não há o que mostrar.</summary>
    public static string LerReacao(JsonObject msg) => Limpar(Texto(msg, "texto"));

    public static (string De, string Nome, string Texto)? LerReacaoDe(JsonObject msg)
    {
        string texto = LerReacao(msg), nome = LimparNome(Texto(msg, "nome"));
        return Texto(msg, "de") is { Length: > 0 and <= MaximoDeId } de && texto.Length > 0 ? (de, nome.Length > 0 ? nome : "?", texto) : null;
    }

    static string? Texto(JsonObject msg, string chave) => msg[chave] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    public static string LimparNome(string? nome) => Limpar(nome, MaximoDeNome);

    /// <summary>
    /// Uma linha, sem o que estraga a tela dos outros: controles, marcas de direção (inverteriam o nome ao lado) e pilhas de acentos. Ficam as peças de emoji: ZWJ, variação e as tags das bandeiras.
    /// O corte respeita o caractere visível. Letra desconhecida passa: é o emoji mais novo que este Windows.
    /// </summary>
    public static string Limpar(string? texto, int maximo = MaximoDeTexto, IResolvedorDeEmotes? emotes = null)
    {
        if (string.IsNullOrEmpty(texto)) return "";
        var sb = new StringBuilder(Math.Min(texto.Length, maximo * 2));
        bool espaco = false, visivel = false;
        int marcas = 0;
        // o texto vem de fora e pode ser enorme: além de um múltiplo do limite nada mais caberia
        foreach (var r in texto.AsSpan(0, Math.Min(texto.Length, maximo * 8)).EnumerateRunes())
        {
            if (r.Value == 0xFFFD || EmBranco(r.Value)) continue;
            switch (Rune.GetUnicodeCategory(r))
            {
                case UnicodeCategory.Control or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator:
                    espaco = sb.Length > 0;
                    marcas = 0;
                    continue;
                case UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate:
                    continue;
                case UnicodeCategory.Format:
                    if (r.Value != 0x200D && r.Value is < 0xE0020 or > 0xE007F || !visivel) continue;
                    break;
                case UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark:
                    if (!visivel || espaco || ++marcas > 3) continue;
                    break;
                default:
                    marcas = 0;
                    visivel = true;
                    break;
            }
            if (espaco) { sb.Append(' '); espaco = false; }
            sb.Append(r.ToString());
        }
        return visivel ? Cortar(sb.ToString(), maximo, emotes).TrimEnd() : "";
    }

    // letras que ocupam lugar e não desenham nada: uma mensagem só delas seria um cartão vazio
    static bool EmBranco(int r) => r is 0x2800 or 0x3164 or 0x115F or 0x1160 or 0xFFA0 or 0x034F;

    static string Cortar(string s, int maximo, IResolvedorDeEmotes? emotes)
    {
        if (s.Length <= maximo) return s;
        int fim = 0;
        while (fim < s.Length && StringInfo.GetNextTextElementLength(s, fim) is var n && fim + n <= maximo) fim += n;
        // um código partido apareceria como ":smu": sai inteiro
        int inicio = 0;
        foreach (var p in Partir(s, emotes))
        {
            if (p.Emote != null && inicio < fim && inicio + p.Texto.Length > fim) return s[..inicio];
            inicio += p.Texto.Length;
        }
        return s[..fim];
    }

    /// <summary>Só emoji ou emote, e poucos: aparece grande.</summary>
    public static bool SoEmoji(string texto, IResolvedorDeEmotes? emotes = null, IReadOnlyDictionary<string, string>? ids = null)
    {
        int quantos = 0;
        foreach (var pedaco in Partir(texto, emotes, ids))
        {
            if (pedaco.Emote != null) { if (++quantos > EmojisGrandes) return false; continue; }
            for (int i = 0; i < pedaco.Texto.Length;)
            {
                int n = StringInfo.GetNextTextElementLength(pedaco.Texto, i);
                var letra = pedaco.Texto.AsSpan(i, n);
                i += n;
                if (letra is " ") continue;
                if (!EhEmoji(letra) || ++quantos > EmojisGrandes) return false;
            }
        }
        return quantos > 0;
    }

    static bool EhEmoji(ReadOnlySpan<char> letra)
    {
        if (Rune.DecodeFromUtf16(letra, out var r, out _) != System.Buffers.OperationStatus.Done) return false;
        if (r.Value is >= 0x1F000 and <= 0x1FBFF) return true;
        // os antigos são texto até virem com a marca de variação (❤️) ou de tecla (1️⃣), fora os que já nascem coloridos
        if (letra.Contains('\uFE0F') || letra.Contains('\u20E3')) return true;
        return r.Value is 0x231A or 0x231B or (>= 0x23E9 and <= 0x23EC) or 0x23F0 or 0x23F3 or 0x25FD or 0x25FE or 0x2614 or 0x2615 or (>= 0x2648 and <= 0x2653) or 0x267F or 0x2693 or 0x26A1
            or 0x26AA or 0x26AB or 0x26BD or 0x26BE or 0x26C4 or 0x26C5 or 0x26CE or 0x26D4 or 0x26EA or 0x26F2 or 0x26F3 or 0x26F5 or 0x26FA or 0x26FD or 0x2705 or 0x270A or 0x270B or 0x2728
            or 0x274C or 0x274E or (>= 0x2753 and <= 0x2755) or 0x2757 or 0x2764 or (>= 0x2795 and <= 0x2797) or 0x27B0 or 0x27BF or 0x2B1B or 0x2B1C or 0x2B50 or 0x2B55;
    }
}

/// <summary>Balde de fichas: <paramref name="rajada"/> seguidas e depois uma a cada <paramref name="intervaloMs"/>. O relógio é do chamador (ms que só crescem).</summary>
public sealed class BaldeDeReacoes(int rajada, int intervaloMs)
{
    double _fichas = rajada;
    long _antes = long.MinValue;

    public bool Tirar(long agora)
    {
        if (_antes != long.MinValue) _fichas = Math.Min(rajada, _fichas + Math.Max(0, agora - _antes) / (double)intervaloMs);
        _antes = agora;
        if (_fichas < 1) return false;
        _fichas--;
        return true;
    }

    /// <summary>O que o app deixa a pessoa mandar.</summary>
    public static BaldeDeReacoes DeQuemManda() => new(5, 1500);
    /// <summary>O que o host aceita de cada um: um pouco mais, porque o atraso da rede junta duas mensagens e o app de quem mandou já a mostrou como enviada.</summary>
    public static BaldeDeReacoes DeQuemRecebe() => new(8, 1200);
}

/// <summary>
/// Na thread de rede de uma ligação, antes de ocupar a da tela: um app adulterado que inunda o túnel não pode travar a janela de quem joga. Seguro entre threads.
/// </summary>
public sealed class PortaDeReacoes(bool souOHost)
{
    readonly Lock _trava = new();
    readonly BaldeDeReacoes _mensagens = souOHost ? BaldeDeReacoes.DeQuemRecebe() : new(24, 100), _controle = new(6, 2000);

    /// <summary>O tipo, se é das reações, no sentido certo e dentro do limite.</summary>
    public string? Deixar(JsonObject msg, long agora)
    {
        string? tipo = Reacoes.Tipo(msg);
        bool meu = souOHost ? tipo is Reacoes.Ola or Reacoes.Reacao : tipo is Reacoes.Estado or Reacoes.ReacaoDe;
        if (!meu) return null;
        lock (_trava) return (tipo is Reacoes.Ola or Reacoes.Estado ? _controle : _mensagens).Tirar(agora) ? tipo : null;
    }
}

/// <summary>As regras de quem transmite, por live: quem sabe receber, quem está silenciado e quanto cada um pode mandar. Uma thread só.</summary>
public sealed class HostDeReacoes
{
    // cada mensagem sai do upload do host uma vez por espectador (e três vezes no túnel): o teto protege a live, não a conversa
    readonly Dictionary<string, BaldeDeReacoes> _porPessoa = [];
    BaldeDeReacoes _daLive = NovoDaLive();
    readonly HashSet<string> _capazes = [], _silenciados = [];
    static BaldeDeReacoes NovoDaLive() => new(10, 200);

    public int Aceitas { get; private set; }
    public int Recusadas { get; private set; }

    /// <summary>As ligações cujo app conhece as reações.</summary>
    public IReadOnlyCollection<string> Capazes => _capazes;
    public IReadOnlyCollection<string> Silenciados => _silenciados;

    public void Chegou(string sessao) => _capazes.Add(sessao);
    public bool Saiu(string sessao) => _capazes.Remove(sessao);

    /// <summary>Descarta em silêncio: quem está silenciado ou acima do limite não é avisado.</summary>
    public bool Aceitar(string pessoa, string texto, long agora)
    {
        if (!_porPessoa.TryGetValue(pessoa, out var balde)) _porPessoa[pessoa] = balde = BaldeDeReacoes.DeQuemRecebe();
        bool aceita = texto.Length > 0 && !_silenciados.Contains(pessoa) && balde.Tirar(agora) && _daLive.Tirar(agora);
        if (aceita) Aceitas++; else Recusadas++;
        return aceita;
    }

    /// <summary>Para quem repassar: todos os capazes, menos a ligação de onde veio (a mesma conta em outro aparelho recebe).</summary>
    public IReadOnlyList<string> Destinos(string? menos) => _capazes.Where(s => s != menos).ToList();

    public void Silenciar(string pessoa) => _silenciados.Add(pessoa);
    public void Dessilenciar(string pessoa) => _silenciados.Remove(pessoa);
    public bool EstaSilenciado(string pessoa) => _silenciados.Contains(pessoa);

    /// <summary>Live nova: silêncio e contagem são da live; as ligações saem pelo <see cref="Saiu"/>.</summary>
    public void Zerar()
    {
        _porPessoa.Clear(); _silenciados.Clear();
        _daLive = NovoDaLive();
        Aceitas = Recusadas = 0;
    }
}
