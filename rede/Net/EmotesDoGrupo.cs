using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Streemu.Net;

// Os emotes do grupo (spec 061, 4.2, 4.3, 6.5 e 6.6): a lista que o servidor manda, quem pode o quê, as frases de erro, o corpo do envio e o que vale numa live.
// C# puro, sem janela nem rede, para o Android usar o mesmo arquivo. Nome de emote de grupo nunca vai a log nem telemetria: só contagens.

/// <summary>Um emote do grupo como o servidor o descreve. <see cref="Conta"/>, <see cref="Quando"/> (ms) e <see cref="Novo"/> só chegam ao dono.</summary>
public sealed record EmoteDoGrupo(Emote Emote, bool Meu, string? Conta, long Quando, bool Novo)
{
    public string Id => Emote.Id;
    public string Nome => Emote.Nome;
}

/// <summary>A resposta de <c>GET /grupos/&lt;id&gt;/emotes</c>.</summary>
public sealed record ListaDoGrupo(string Grupo, int Versao, int Limite, bool PodeAdicionar, bool Dono, bool Todos, IReadOnlyList<string> Impedidos, IReadOnlyList<EmoteDoGrupo> Emotes)
{
    public const int LimitePadrao = 50;

    /// <summary>Os que ocupam vaga: o servidor não conta os bloqueados.</summary>
    public int Ativos => Emotes.Count(e => e.Emote.Estado == EstadoDoEmote.Ativo);
    public bool Cheio => Ativos >= Limite;
    /// <summary>O ponto de novidade é só do dono.</summary>
    public int Novos => Dono ? Emotes.Count(e => e.Novo) : 0;
    public CatalogoDeEmotes Catalogo => new(Versao, [.. Emotes.Select(e => e.Emote)]);

    /// <summary>Dono mexe em qualquer um; os outros, só nos que enviaram.</summary>
    public bool PodeMexer(EmoteDoGrupo e) => Dono || e.Meu;

    public EmoteDoGrupo? PorId(string id) => Emotes.FirstOrDefault(e => e.Id == id);

    /// <summary>Nulo = não serve (torto ou de formato novo): quem chama fica com a lista que tinha. Item torto é pulado.</summary>
    public static ListaDoGrupo? Ler(string? json, string grupo)
    {
        if (CatalogoDeEmotes.Ler(json, grupo) is not { } catalogo) return null;
        try
        {
            var raiz = (JsonObject)JsonNode.Parse(json!)!;
            var itens = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var item in (JsonArray)raiz["emotes"]!)
                if (item is JsonObject o && Texto(o, "id") is { } id) itens.TryAdd(id, o);
            var emotes = catalogo.Emotes.Select(e =>
            {
                var o = itens.GetValueOrDefault(e.Id);
                return new EmoteDoGrupo(e, o != null && Sim(o, "meu"), o == null ? null : Texto(o, "conta"), o == null ? 0 : Longo(o, "quando"), o != null && Sim(o, "novo"));
            }).ToList();
            var impedidos = raiz["impedidos"] is JsonArray l ? l.OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : null).OfType<string>().ToList() : [];
            int limite = (int)Longo(raiz, "limite");
            return new ListaDoGrupo(grupo, catalogo.Versao, limite is > 0 and <= RegrasDeEmotes.MaximoNoCatalogo ? limite : LimitePadrao,
                Sim(raiz, "pode_adicionar"), Sim(raiz, "dono"), raiz["todos"] == null || Sim(raiz, "todos"), impedidos, emotes);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    static string? Texto(JsonObject o, string chave) => o[chave] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static bool Sim(JsonObject o, string chave) => o[chave] is JsonValue v && v.TryGetValue(out bool b) && b;
    static long Longo(JsonObject o, string chave) => o[chave] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out long n) ? n : 0;
}

/// <summary>A linha "Fulano adicionou :festa:" da central de avisos do dono. <see cref="Hora"/> em ms; <see cref="Novo"/> até ele abrir os emotes do grupo.</summary>
public sealed record AvisoDeEmotes(string Texto, long Hora, string Grupo, bool Novo);

/// <summary>Um emote que o dono tirou e que não volta até ele liberar.</summary>
public sealed record EmoteRemovido(string Nome, string Id, string? Conta, long Quando)
{
    /// <summary>A resposta de <c>GET /grupos/&lt;id&gt;/emotes/removidos</c>; nulo = torta.</summary>
    public static IReadOnlyList<EmoteRemovido>? LerLista(string? json)
    {
        if (json == null) return null;
        try
        {
            if ((JsonNode.Parse(json) as JsonObject)?["emotes"] is not JsonArray itens) return null;
            var lista = new List<EmoteRemovido>();
            foreach (var item in itens.OfType<JsonObject>())
            {
                string? nome = item["nome"] is JsonValue vn && vn.TryGetValue(out string? n) ? n : null;
                string? id = item["id"] is JsonValue vi && vi.TryGetValue(out string? i) ? i : null;
                if (!RegrasDeEmotes.NomeValido(nome) || !RegrasDeEmotes.IdValido(id)) continue;
                lista.Add(new(nome!, id!, item["conta"] is JsonValue vc && vc.TryGetValue(out string? c) ? c : null,
                    item["quando"] is JsonValue vq && vq.TryGetValue(out long q) ? q : 0));
            }
            return lista;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }
}

public static partial class RegrasDoGrupoDeEmotes
{
    /// <summary>Por quanto tempo a entrada fica na central.</summary>
    public static readonly TimeSpan JanelaDosAvisos = TimeSpan.FromDays(7);

    /// <summary>
    /// O que os outros adicionaram nos grupos de que sou dono (só ele recebe quem e quando), uma linha por pessoa e grupo, o mais novo primeiro: várias de uma vez não viram chuva.
    /// </summary>
    /// <param name="nome">(grupo, conta) → como a pessoa aparece para mim; nulo = não está mais no grupo.</param>
    public static IReadOnlyList<AvisoDeEmotes> Avisos(IEnumerable<ListaDoGrupo> listas, Func<string, string, string?> nome, long agoraMs) =>
        [.. listas.Where(l => l.Dono).SelectMany(l => l.Emotes
                .Where(e => !e.Meu && e.Conta != null && e.Quando > 0 && agoraMs - e.Quando < JanelaDosAvisos.TotalMilliseconds)
                .GroupBy(e => e.Conta!)
                .Select(g =>
                {
                    string quem = nome(l.Grupo, g.Key) ?? "Alguém";
                    string texto = g.Count() == 1 ? $"{quem} adicionou :{g.First().Nome}:" : $"{quem} adicionou {g.Count()} emotes";
                    return new AvisoDeEmotes(texto, g.Max(e => e.Quando), l.Grupo, g.Any(e => e.Novo));
                }))
            .OrderByDescending(a => a.Hora)];

    public const string DonoCuida = "O dono do grupo cuida dos emotes por aqui.";
    public const string SemRede = "Não consegui falar com o servidor. Confira a internet e tente de novo.";
    /// <summary>Id que não é de emote nenhum: faz o código aparecer como texto (spec 061, 4.1).</summary>
    public const string NenhumId = "-";

    /// <summary>Código do servidor → frase com a próxima ação. O texto do servidor vale onde ele distingue casos (hora ou dia, conta sem envio, emote de outro).</summary>
    public static string Frase(string? erro, string? textoServidor = null) => erro switch
    {
        "emote_nome_invalido" => "Use de 2 a 20 letras minúsculas, números ou _, começando por letra.",
        "emote_nome_usado" => "Já existe um emote com esse nome. Escolha outro.",
        "emotes_cheio" => Ou(textoServidor, "O grupo está cheio. Remova um para adicionar outro."),
        "emotes_sem_permissao" => Ou(textoServidor, DonoCuida),
        "emote_removido_pelo_dono" => "O dono do grupo tirou este emote. Escolha outra imagem.",
        "emote_bloqueado" => "Essa imagem não é permitida. Escolha outra.",
        "muitos_emotes" => Ou(textoServidor, "Você enviou muitos emotes em pouco tempo. Tente de novo mais tarde."),
        "emote_formato" or "emote_grande_demais" or "requisicao_invalida" => "O servidor não aceitou a imagem. Escolha outra.",
        "emotes_indisponivel" => "Os emotes não estão disponíveis agora. Tente de novo mais tarde.",
        "emote_nao_encontrado" => "Esse emote não existe mais.",
        "nao_membro" or "nao_encontrado" => "Você não está mais neste grupo.",
        "so_dono" => "Só quem criou o grupo faz isso.",
        "token_recusado" or "conta_invalida" => "Sua sessão não vale mais. Entre de novo.",
        null or "" => SemRede,
        _ => Ou(textoServidor, "Não deu certo. Tente de novo em instantes."),
    };

    static string Ou(string? texto, string reserva) => string.IsNullOrWhiteSpace(texto) ? reserva : texto;

    /// <summary>O que vale numa live (spec 061, 4.1): os globais e os grupos em comum com quem transmite. Conflito entre dois deles tira os dois do menu.</summary>
    public static ConjuntoDeEmotes DaLive(ConjuntoDeEmotes meu, IReadOnlyCollection<string> gruposEmComum) =>
        new(meu.Globais, [.. meu.Grupos.Where(g => gruposEmComum.Contains(g.Id))]);

    [GeneratedRegex(@"(?=:([a-z][a-z0-9_]{1,19}):)")] private static partial Regex Codigos();

    /// <summary>Acende o ponto do sino: ainda é novo e a linha dele nunca foi mostrada. Não depende das outras atividades (uma live mais nova não apaga o aviso que ficou escondido).</summary>
    public static bool Pendente(AvisoDeEmotes aviso, IReadOnlyDictionary<string, long> mostrados) => aviso.Novo && aviso.Hora > mostrados.GetValueOrDefault(aviso.Grupo);

    /// <summary>Guarda, por grupo, até onde as linhas já foram mostradas. Verdadeiro se algo era novidade.</summary>
    public static bool Mostrar(IEnumerable<AvisoDeEmotes> avisos, IDictionary<string, long> mostrados)
    {
        bool mudou = false;
        foreach (var a in avisos)
        {
            if (mostrados.TryGetValue(a.Grupo, out long hora) && hora >= a.Hora) continue;
            mostrados[a.Grupo] = a.Hora;
            mudou = true;
        }
        return mudou;
    }

    /// <summary>
    /// Os ids com que uma mensagem recebida numa live é desenhada, por quem desenha só com os grupos em comum (<see cref="DaLive"/>). O emote que conheço e é de um grupo fora da live ganha
    /// <see cref="NenhumId"/> (vira o código). O que ainda não conheço (criado agora, a lista não chegou) mantém o id que veio: a imagem aparece quando a lista chegar, e só se o grupo for da live.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? IdsNaLive(string texto, IReadOnlyDictionary<string, string>? ids, ConjuntoDeEmotes meu, ConjuntoDeEmotes daLive)
    {
        Dictionary<string, string>? saida = null;
        foreach (Match m in Codigos().Matches(texto))
        {
            string nome = m.Groups[1].Value;
            if (meu.Globais.Emotes.Any(e => e.Nome == nome)) continue;
            string? veio = ids?.GetValueOrDefault(nome), fica;
            if (daLive.Achar(nome, veio) is { } certo) fica = certo.Id;
            else if (veio != null) fica = meu.PorId(veio) != null && daLive.PorId(veio) == null ? NenhumId : veio;
            else if (TemNoGrupo(meu, nome) && !TemNoGrupo(daLive, nome)) fica = NenhumId;
            else continue;
            (saida ??= new(StringComparer.Ordinal))[nome] = fica;
        }
        return saida;
    }

    static bool TemNoGrupo(ConjuntoDeEmotes conjunto, string nome) => conjunto.Grupos.Any(g => g.Catalogo.Emotes.Any(e => e.Nome == nome));

    /// <summary>
    /// O corpo do <c>POST /grupos/&lt;id&gt;/emotes</c>, como o navegador manda: <c>name</c> e <c>filename</c> entre aspas e o boundary sem. O padrão do .NET o Worker de verdade não lê (spec 058).
    /// </summary>
    public static MultipartFormDataContent Formulario(string nome, int ms, byte[] g, byte[] p, byte[]? ga, byte[]? pa)
    {
        var limite = "streemu" + Guid.NewGuid().ToString("N");
        var corpo = new MultipartFormDataContent(limite);
        corpo.Headers.Remove("Content-Type");
        corpo.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + limite);
        void Arquivo(string campo, byte[] bytes)
        {
            var parte = new ByteArrayContent(bytes);
            parte.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"{campo}\"; filename=\"{campo}.png\"");
            parte.Headers.TryAddWithoutValidation("Content-Type", "image/png");
            corpo.Add(parte);
        }
        void Texto(string campo, string valor)
        {
            var parte = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(valor));
            parte.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"{campo}\"");
            corpo.Add(parte);
        }
        Texto("nome", nome);
        Arquivo("g", g);
        Arquivo("p", p);
        if (ga != null && pa != null)
        {
            Arquivo("ga", ga);
            Arquivo("pa", pa);
            Texto("ms", ms.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        return corpo;
    }

    /// <summary>A conferência antes de enviar, a mesma do servidor: nome, medidas, teto e PNG inteiro. Nulo = pode ir; senão o código de erro.</summary>
    public static string? ConferirEnvio(string nome, int quadros, int ms, byte[] g, byte[] p, byte[]? ga, byte[]? pa)
    {
        if (!RegrasDeEmotes.NomeValido(nome)) return "emote_nome_invalido";
        bool anima = ga != null || pa != null;
        if (anima != quadros > 1 || anima && (ga == null || pa == null || ms < RegrasDeEmotes.MsMinimo || ms > RegrasDeEmotes.MsMaximo)) return "emote_formato";
        if (!RegrasDeEmotes.ConferirPng(g, ParteDoEmote.G, 0) || !RegrasDeEmotes.ConferirPng(p, ParteDoEmote.P, 0)) return "emote_formato";
        if (anima && (!RegrasDeEmotes.ConferirPng(ga, ParteDoEmote.Ga, quadros) || !RegrasDeEmotes.ConferirPng(pa, ParteDoEmote.Pa, quadros))) return "emote_formato";
        return null;
    }
}

/// <summary>
/// As partes de cada envio que a página mandou (a imagem não cabe numa mensagem só). Separadas pelo id do envio: fechar o painel e começar outro não limpa nem mistura o que ainda sobe.
/// Só na thread da tela.
/// </summary>
public sealed class PartesDoEnvio
{
    public const int Maximo = 4;
    readonly List<(string Envio, string Grupo, Dictionary<string, byte[]> Partes)> _envios = [];

    public void Guardar(string envio, string grupo, string parte, byte[] bytes)
    {
        int i = _envios.FindIndex(e => e.Envio == envio && e.Grupo == grupo);
        if (i < 0)
        {
            if (_envios.Count >= Maximo) _envios.RemoveAt(0); // envio largado no meio não fica ocupando memória
            _envios.Add((envio, grupo, new(StringComparer.Ordinal)));
            i = _envios.Count - 1;
        }
        _envios[i].Partes[parte] = bytes;
    }

    public IReadOnlyDictionary<string, byte[]>? Achar(string envio, string grupo) => _envios.Find(e => e.Envio == envio && e.Grupo == grupo).Partes;

    public void Esquecer(string envio) => _envios.RemoveAll(e => e.Envio == envio);
}
