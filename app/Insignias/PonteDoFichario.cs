using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Streemu.Net;

namespace Streemu.Proto.Insignias;

// A ponte do fichário web (o do Windows, numa WebView) com o app: C# puro, sem Android, para testar em testes/Rede.
// Os métodos, as formas e as regras de privacidade são as do app Windows (Ui/Web/Ponte.Perfil.cs e PerfilDaCasca.cs).

/// <summary>Uma pessoa da sala (fora a própria), com o visual que o servidor difunde.</summary>
public sealed record PessoaDaSala(string Id, string Apelido, VisualPublico? Visual, bool Online, bool AoVivo = false, bool Assistindo = false);

/// <summary>O fichário de um amigo como o app o tem agora.</summary>
public sealed record FichaDoAmigo(FicharioDaConta? Ficha, bool Carregando, string? Erro);

/// <summary>O modo leve e o som de agora (os mesmos campos que o app Windows manda à página).</summary>
public sealed record ModoDoApp(bool Leve, bool Som, bool Transmitindo, bool Foco);

/// <summary>Um pedido do Ateliê já conferido.</summary>
public sealed record PedidoDoAtelie(string Acao, string? Item = null, string? Insignia = null, int? Valor = null,
    string? Fonte = null, string? Efeito = null, string? Placa = null, IReadOnlyList<string>? Itens = null);

/// <summary>O que a ponte precisa do app. No aparelho: <c>FonteDoFichario</c>; no teste: dados fabricados.</summary>
public interface IAppDoFichario
{
    string? ContaId { get; }
    string Apelido { get; }
    string Versao { get; }
    bool TemaClaro { get; }
    /// <summary>A conta do amigo cujo fichário a tela mostra; nulo = o próprio.</summary>
    string? Alvo { get; }
    bool Carregando { get; }
    FicharioDaConta? Meu { get; }
    FichaDoAmigo Amigo(string conta);
    /// <summary>O catálogo na ordem do fichário (vazio enquanto não chegou).</summary>
    IReadOnlyList<InsigniaDoCatalogo> Catalogo { get; }
    /// <summary>O rosto da insígnia em <c>data:image/png</c>, ou nulo se ainda não há.</summary>
    string? Rosto(string insignia);
    /// <summary>O avatar em <c>data:</c> (nulo = o próprio), ou nulo.</summary>
    string? Avatar(string? conta);
    IReadOnlyList<PessoaDaSala> Sala { get; }
    ModoDoApp Modo { get; }
    /// <summary>A escolha da pessoa no botão "leve" (o sistema pode forçar o modo leve mesmo desligada).</summary>
    void EscolherLeve(bool leve);
    /// <summary>A ordem do fichário da conta, como está neste aparelho.</summary>
    IReadOnlyList<string> Ordem { get; }
    /// <summary>A pessoa arrumou: as insígnias que a página mostra, na ordem nova (vazia limpa). Vale na hora e segue para a conta.</summary>
    void Arrumar(IReadOnlyList<string> ids);
    /// <summary>A página pediu o próprio fichário: se a leitura da conta está velha, pede outra.</summary>
    void AbriuOMeu();
    IReadOnlyList<string> DicasVistas { get; }
    void MarcarDicas(IReadOnlyList<string> ids);
    JsonObject Molduras();
    Task<JsonNode?> ManifestoAsync(string insignia, string? conta);
    void ErroDaPagina(string codigo, string? onde);

    // ações: nulo = deu certo; senão a frase para mostrar
    Task<string?> EscolherAsync(string? insignia);
    Task<string?> DefinirMolduraAsync(string insignia, int? moldura);
    Task<string?> DefinirDestaqueAsync(IReadOnlyList<string> ids);
    /// <summary>Grava do <paramref name="visual"/> só o que difere do <paramref name="mostrado"/>, o que a página mostrava.</summary>
    Task<string?> DefinirVisualAsync(VisualDoFichario visual, VisualDoFichario? mostrado);
    Task<string?> NoAtelieAsync(PedidoDoAtelie pedido);
}

/// <summary>
/// Recebe o envelope <c>{v:1,id,tipo,dados}</c> da página e devolve a resposta. Nunca lança; o que não entende vira erro com frase.
/// Chame numa thread só (a da tela): os dados do app são lidos sem trava.
/// </summary>
public sealed partial class PonteDoFichario
{
    public const int TetoDoPedido = 64 * 1024, TetoDaResposta = 900_000, TetoDePessoas = 100, TetoDeInsignias = 200, TetoDaOrdem = 500, DestaqueMaximo = 3, MolduraMaxima = 17;
    /// <summary>A "camada" que a página pede para a miniatura: o app a responde com a miniatura do catálogo, já pronta (não baixa o pacote só para a lista).</summary>
    public const string ArquivoDaMiniatura = "mini-catalogo.webp";

    public static readonly IReadOnlyList<string> CoresDoFichario = ["ameixa", "lavanda", "menta", "pessego", "areia", "noite", "rosa", "musgo"];

    public static readonly IReadOnlyList<string> DicasConhecidas =
    [
        "fechado-girar", "fechado-zoom", "fechado-abrir", "aberto-tirar", "aberto-girar", "enfase-inclinar", "enfase-virar", "enfase-lupa", "enfase-guardar",
        "guia-atelie", "atelie-novidade",
    ];

    const string FraseForma = "O pedido do fichário veio fora do formato. Feche o fichário e abra de novo.";
    const string FraseNaoTem = "Essa insígnia não está na sua conta. Escolha outra.";
    const string FraseMoldura = "Essa moldura ainda não foi alcançada nessa insígnia. Escolha uma já alcançada.";
    const string FraseLendo = "Ainda estou lendo a sua conta. Tente de novo em um instante.";
    const string FraseSemConta = "Entre na sua conta para escolher a insígnia e a moldura.";
    const string FraseSalvo = "Salvo. Seus amigos já veem assim.";
    const string FraseDoAtelie = "Esse item não está no seu Ateliê. Abra o fichário de novo.";
    const string FraseDemorou = "O servidor demorou para responder. Confira em instantes se salvou.";

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant)] private static partial Regex IdDeInsignia();
    [GeneratedRegex(@"\Ac-[a-z0-9]{12}\z", RegexOptions.CultureInvariant)] private static partial Regex IdDeConta();
    [GeneratedRegex(@"\A/insignia/([a-z0-9][a-z0-9._-]{0,47})/([a-z0-9][a-z0-9._-]{0,63})\z", RegexOptions.CultureInvariant)] private static partial Regex CaminhoDeArte();
    [GeneratedRegex(@"(?<![0-9])(?:[0-9]{1,3}\.){3}[0-9]{1,3}(?![0-9])", RegexOptions.CultureInvariant)] private static partial Regex ComCaraDeIp();

    readonly IAppDoFichario _app;
    readonly TimeSpan _prazo, _prazoDoAtelie;
    readonly Dictionary<string, string> _idsOpacos = new(StringComparer.Ordinal);
    // o último retrato que a página recebeu de cada parte: só há aviso quando muda
    string? _retratoEu, _retratoFicha, _retratoSala, _retratoModo;
    bool? _temaEnviado;

    public PonteDoFichario(IAppDoFichario app, TimeSpan? prazo = null, TimeSpan? prazoDoAtelie = null)
    {
        _app = app;
        _prazo = prazo ?? TimeSpan.FromSeconds(8);
        _prazoDoAtelie = prazoDoAtelie ?? TimeSpan.FromSeconds(35);
    }

    // ------------------------------------------------------------------ envelope

    sealed class Recusa(string codigo, string frase) : Exception(frase) { public string Codigo { get; } = codigo; }

    static Recusa Forma() => new("requisicao_invalida", FraseForma);
    static Recusa Invalido(string frase) => new("valor_invalido", frase);

    static string Ok(string re, JsonObject dados) => new JsonObject { ["v"] = 1, ["re"] = re, ["ok"] = true, ["dados"] = dados }.ToJsonString();
    static string Erro(string re, string codigo, string frase) => new JsonObject { ["v"] = 1, ["re"] = re, ["ok"] = false, ["erro"] = new JsonObject { ["codigo"] = codigo, ["frase"] = frase } }.ToJsonString();
    static string Evento(string tipo, JsonObject dados) => new JsonObject { ["v"] = 1, ["tipo"] = tipo, ["dados"] = dados }.ToJsonString();

    static string? Texto(JsonNode? no, int max = 200) => no is JsonValue v && v.TryGetValue<string>(out var s) && s.Length <= max ? s : null;

    static int? Inteiro(JsonNode? no) => no is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var n) ? n : null;

    static bool TemCampo(JsonObject o, string campo, out JsonNode? no) => o.TryGetPropertyValue(campo, out no);

    /// <summary>A resposta para a mensagem da página; nulo se não há a quem responder (ilegível, grande demais ou sem id).</summary>
    public async Task<string?> ResponderAsync(string? mensagem)
    {
        if (mensagem == null || mensagem.Length > TetoDoPedido) return null;
        string? id = null;
        try
        {
            if (JsonNode.Parse(mensagem, documentOptions: new JsonDocumentOptions { MaxDepth = 8 }) is not JsonObject o) return null;
            id = Texto(o["id"], 64);
            if (id is not { Length: > 0 }) return null;
            if (Inteiro(o["v"]) != 1 || Texto(o["tipo"], 64) is not { } tipo || o["dados"] is not (null or JsonObject)) throw Forma();
            var dados = o["dados"] as JsonObject ?? new JsonObject();
            return Ok(id, await AtenderAsync(tipo, dados));
        }
        catch (Recusa r) { return Erro(id!, r.Codigo, r.Message); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (id == null) return null;
            Streemu.Util.Log.Info("[fichario] pedido: " + e.GetType().Name);
            return Erro(id, "falhou", "Não deu certo agora. Feche o fichário e abra de novo.");
        }
    }

    async Task<JsonObject> AtenderAsync(string tipo, JsonObject dados)
    {
        switch (tipo)
        {
            case "app.iniciar":
                _temaEnviado = _app.TemaClaro;
                return new JsonObject
                {
                    ["versaoApp"] = _app.Versao, ["versaoContrato"] = 1, ["capacidades"] = new JsonArray(), ["bloqueadas"] = new JsonObject(),
                    ["tema"] = _app.TemaClaro ? "claro" : "escuro", ["dicasVistas"] = Lista(_app.DicasVistas.Where(DicasConhecidas.Contains)),
                    ["tela"] = "fichario", ["telaId"] = _app.Alvo,
                };
            case "app.erroDaPagina":
                _app.ErroDaPagina(Texto(dados["codigo"], 40) ?? "?", Texto(dados["onde"], 120));
                return new JsonObject();
            case "conta.visual.obter": return Perfil();
            case "conta.visual.escolher": return await EscolherAsync(dados);
            case "conta.destaque.definir": return await DestaqueAsync(dados);
            case "conta.insignia.vista": return new JsonObject { ["novas"] = new JsonArray() }; // a revelação é a nativa: a página nunca recebe insígnia nova
            case "perfil.fichario": return PerfilFichario(dados);
            case "fichario.ordem": return Ordenar(dados);
            case "fichario.visual.definir": return await VisualAsync(dados);
            case "fichario.dicas.vistas": return Dicas(dados);
            case "sala.membros": return SalaMembros(true);
            case "perfil.molduras": return new JsonObject { ["molduras"] = _app.Molduras() };
            case "atelie.acao": return await AtelieAcaoAsync(dados);
            case "insignia.carta": return await CartaAsync(dados);
            case "config.definir": return ConfigDefinir(dados);
            default: throw new Recusa("comando_desconhecido", "O fichário pediu algo que este app ainda não faz. Atualize o Streemu.");
        }
    }

    static JsonArray Lista(IEnumerable<string> itens) => new(itens.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());

    // ------------------------------------------------------------------ o que a página vê

    Dictionary<string, InsigniaDoCatalogo> PorId() => _app.Catalogo.ToDictionary(i => i.Id, StringComparer.Ordinal);

    static string Raridade(string r) => r is "incomum" or "rara" or "ultrarara" or "unica" ? r : "comum";

    /// <summary>As insígnias da própria conta que a página mostra: conhecidas no catálogo e já vistas (a nova chega pela revelação nativa).</summary>
    List<string> Minhas(Dictionary<string, InsigniaDoCatalogo> cat) =>
        _app.Meu is { } m ? m.Insignias.Where(i => cat.ContainsKey(i) && !m.Novas.Contains(i)).Take(TetoDeInsignias).ToList() : new();

    JsonObject DaInsignia(string id, InsigniaDoCatalogo c, FicharioDaConta ficha, bool propria, string? dica)
    {
        var o = new JsonObject
        {
            ["id"] = id, ["nome"] = c.Nome, ["raridade"] = Raridade(c.Raridade), ["arte"] = _app.Rosto(id),
            ["nivel"] = Math.Clamp(ficha.Niveis.GetValueOrDefault(id), 0, 99),
            ["moldura"] = ficha.Molduras.TryGetValue(id, out var m) ? Math.Clamp(m, 0, MolduraMaxima) : null,
        };
        if (propria)
        {
            if (ficha.Copias.TryGetValue(id, out var copias)) o["copias"] = Math.Clamp(copias, 0, 99999);
            o["desde"] = ficha.Desde.TryGetValue(id, out var d) ? d.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) : null;
        }
        if (dica is { Length: > 0 and <= 200 }) o["dica"] = dica;
        if (c.MiniaturaSha != null) o["carta"] = new JsonObject { ["camadas"] = new JsonArray(ArquivoDaMiniatura), ["solo"] = false };
        return o;
    }

    int NivelDaInsigniaEmUso(FicharioDaConta f, string? emUso) =>
        emUso == null ? 0 : f.Molduras.TryGetValue(emUso, out var m) ? m : f.Niveis.GetValueOrDefault(emUso);

    static string? EmUsoDe(FicharioDaConta f, IReadOnlyCollection<string> minhas) => f.Esconder || f.EmUso == null || !minhas.Contains(f.EmUso) ? null : f.EmUso;

    JsonObject Eu(Dictionary<string, InsigniaDoCatalogo> cat, List<string> minhas)
    {
        var m = _app.Meu;
        string? emUso = m == null ? null : EmUsoDe(m, minhas);
        int nivel = m == null ? 0 : NivelDaInsigniaEmUso(m, emUso);
        int? nivelConta = m?.Xp?.Nivel ?? (m is { NivelConta: > 0 } ? m.NivelConta : null);
        return Pessoa(cat, _app.ContaId ?? "", _app.Apelido, _app.Avatar(null), emUso, m?.Cor, nivel > 0 ? nivel : null, nivelConta, true, true, false, false, m?.Atelie?.Nome);
    }

    JsonObject Pessoa(Dictionary<string, InsigniaDoCatalogo> cat, string id, string apelido, string? avatar, string? insignia, string? cor, int? nivel, int? nivelConta,
        bool online, bool eu, bool aoVivo, bool assistindo, EstiloDoNome? estilo)
    {
        var o = new JsonObject
        {
            ["id"] = id, ["apelido"] = apelido, ["avatar"] = avatar, ["insignia"] = insignia, ["cor"] = cor,
            ["nivel"] = nivel is { } n ? Math.Clamp(n, 0, 99) : null, ["nivelConta"] = nivelConta is { } c ? Math.Clamp(c, 0, 9999) : null,
            ["online"] = online, ["eu"] = eu, ["aoVivo"] = aoVivo, ["assistindo"] = assistindo,
        };
        if (estilo != null) o["estilo"] = Estilo(estilo);
        if (insignia != null && cat.TryGetValue(insignia, out var info)) o["insigniaNome"] = info.Nome.Length <= 60 ? info.Nome : info.Nome[..60];
        return o;
    }

    static JsonObject Estilo(EstiloDoNome e)
    {
        var o = new JsonObject();
        if (EnfeitesConhecidos.Conhece("fonte", e.Fonte)) o["fonte"] = e.Fonte;
        if (EnfeitesConhecidos.Conhece("efeito", e.Efeito)) o["efeito"] = e.Efeito;
        if (EnfeitesConhecidos.Conhece("placa", e.Placa)) o["placa"] = e.Placa;
        return o;
    }

    /// <summary>O nome do fichário pode ser mostrado? Sem controle, sem direção de texto, até 24 e sem cara de endereço IP.</summary>
    public static bool NomeDeFicharioValido(string? texto, out string? nome)
    {
        nome = null;
        if (texto == null) return true;
        foreach (var r in texto.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(r);
            int p = r.Value;
            if (cat is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                || p is 0x00AD or 0x061C or 0x180E or 0x200B or 0x200C or 0x200E or 0x200F or 0xFEFF or (>= 0x202A and <= 0x202E) or (>= 0x2060 and <= 0x2064) or (>= 0x2066 and <= 0x2069)) return false;
        }
        if (texto.All(c => c == ' ')) return true;
        var n = Regex.Replace(texto, @"\s+", " ").Trim();
        if (n.Length == 0 || n.EnumerateRunes().Count() > 24 || ComCaraDeIp().IsMatch(n)) return false;
        nome = n;
        return true;
    }

    static JsonObject Visual(VisualDoFichario v)
    {
        var o = new JsonObject();
        if (EnfeitesConhecidos.Conhece("capa", v.Tipo)) o["tipo"] = v.Tipo;
        if (EnfeitesConhecidos.Conhece("bolso", v.Bolso)) o["bolso"] = v.Bolso;
        if (EnfeitesConhecidos.Conhece("pingente", v.Pingente)) o["pingente"] = v.Pingente;
        if (EnfeitesConhecidos.Conhece("fonte", v.Fonte)) o["fonte"] = v.Fonte;
        if (v.Cor != null && CoresDoFichario.Contains(v.Cor)) o["cor"] = v.Cor;
        if (v.Nome != null && NomeDeFicharioValido(v.Nome, out var nome) && nome != null) o["nome"] = nome;
        return o;
    }

    static JsonObject Atelie(AtelieDaConta a)
    {
        var cartas = new JsonObject();
        foreach (var (insignia, c) in a.Cartas.Take(TetoDeInsignias))
            if (IdDeInsignia().IsMatch(insignia)) cartas[insignia] = new JsonObject { ["passo"] = c.Passo, ["liberado"] = c.Liberado, ["emUso"] = c.EmUso, ["proximo"] = c.Proximo, ["reforco"] = c.Reforco };
        return new JsonObject
        {
            ["retalhos"] = a.Retalhos,
            ["catalogo"] = new JsonArray(a.Catalogo.Where(i => EnfeitesConhecidos.ConheceId(i.Id)).Take(256)
                .Select(i => (JsonNode?)new JsonObject { ["id"] = i.Id, ["raridade"] = i.Raridade, ["ganho"] = i.Ganho, ["preco"] = i.Preco, ["tem"] = i.Tem }).ToArray()),
            ["novos"] = Lista(a.Novos.Where(EnfeitesConhecidos.ConheceId).Take(64)),
            ["cartas"] = cartas,
            ["nome"] = a.Nome is { } n ? Estilo(n) : new JsonObject(),
        };
    }

    void AcrescentarModo(JsonObject o)
    {
        var m = _app.Modo;
        o["leve"] = m.Leve; o["som"] = m.Som; o["transmitindo"] = m.Transmitindo; o["foco"] = m.Foco;
    }

    /// <summary><c>conta.visual.obter</c>.</summary>
    JsonObject Perfil(string? nota = null, bool notaDeErro = false)
    {
        var (o, retrato) = MontarPerfil();
        _retratoEu = retrato;
        if (nota != null) { o["nota"] = nota; o["notaDeErro"] = notaDeErro; }
        AcrescentarModo(o);
        return o;
    }

    (JsonObject, string) MontarPerfil()
    {
        var cat = PorId();
        var m = _app.Meu;
        var minhas = Minhas(cat);
        bool comConta = _app.ContaId != null;
        var o = new JsonObject
        {
            ["comConta"] = comConta, ["carregando"] = comConta && (m == null || cat.Count == 0) && _app.Carregando,
            ["eu"] = Eu(cat, minhas),
            ["fracaoConta"] = Math.Clamp(m is { } f && double.IsFinite(f.FracaoConta) ? f.FracaoConta : 0, 0, 1),
            ["total"] = minhas.Count,
            ["insignias"] = new JsonArray(minhas.Select(i => (JsonNode?)DaInsignia(i, cat[i], m!, true, cat[i].Dica)).ToArray()),
        };
        if (comConta && m == null && !_app.Carregando) { o["nota"] = "Não deu para ler a sua conta agora. Confira a internet e abra o fichário de novo."; o["notaDeErro"] = true; }
        if (m != null)
        {
            var destaque = m.Destaque.Where(minhas.Contains).Take(DestaqueMaximo).ToList();
            if (destaque.Count > 0) o["destaque"] = Lista(destaque);
            if (m.Visual is { } v && Visual(v) is { Count: > 0 } visual) o["visual"] = visual;
            if (m.Atelie is { } atelie) o["atelie"] = Atelie(atelie);
            if (m.Xp is { } xp)
                o["xp"] = new JsonObject
                {
                    ["nivel"] = Math.Clamp(xp.Nivel, 0, 9999), ["atual"] = Math.Clamp(xp.Atual, 0, 99999), ["proximo"] = Math.Clamp(xp.Proximo, 1, 99999),
                    ["total"] = Math.Clamp(xp.Total, 0, 99999999), ["fracao"] = Math.Round(xp.Fracao, 4), ["texto"] = xp.Texto,
                };
        }
        Caber(o, (JsonArray)o["insignias"]!);
        return (o, o.ToJsonString());
    }

    /// <summary>Passou do teto, as artes saem do fim para o começo (a página desenha o ícone).</summary>
    static void Caber(JsonObject resposta, JsonArray itens)
    {
        int tamanho = resposta.ToJsonString().Length;
        for (int i = itens.Count - 1; i >= 0 && tamanho > TetoDaResposta; i--)
            if (itens[i] is JsonObject o && Texto(o["arte"], int.MaxValue) is { } arte) { o["arte"] = null; tamanho -= arte.Length; }
    }

    /// <summary><c>perfil.fichario</c>: <c>{id}</c> ("eu" = a própria).</summary>
    JsonObject PerfilFichario(JsonObject dados)
    {
        var alvo = Texto(dados["id"], 20);
        if (alvo == null || (alvo != "eu" && !IdDeConta().IsMatch(alvo))) throw Forma();
        if (alvo == "eu" || alvo == _app.ContaId) { _visualDaPagina = (_app.ContaId, _app.Meu?.Visual); _app.AbriuOMeu(); }
        return Fichario(alvo);
    }

    // o visual do meu fichário que a página tem agora: o último que ela leu ou que gravou. Ela ignora a resposta da gravação até reler, então o do app pode já ser outro (trocado no PC)
    (string? Conta, VisualDoFichario? Visual)? _visualDaPagina;

    JsonObject Fichario(string alvo)
    {
        var (o, retrato) = MontarFichario(alvo);
        if (alvo == "eu" || alvo == _app.ContaId) { if (_app.Alvo == null) _retratoFicha = retrato; }
        else if (alvo == _app.Alvo) _retratoFicha = retrato;
        AcrescentarModo(o);
        return o;
    }

    (JsonObject, string) MontarFichario(string alvo)
    {
        var cat = PorId();
        JsonObject o;
        if (alvo == "eu" || alvo == _app.ContaId)
        {
            var m = _app.Meu;
            var minhas = Minhas(cat);
            string? emUso = m == null ? null : EmUsoDe(m, minhas);
            o = new JsonObject
            {
                ["id"] = _app.ContaId ?? alvo, ["carregando"] = _app.ContaId != null && (m == null || cat.Count == 0) && _app.Carregando,
                ["insignias"] = new JsonArray(minhas.Select(i => (JsonNode?)DaInsignia(i, cat[i], m!, true, cat[i].Dica)).ToArray()),
                ["emUso"] = emUso, ["nivelConta"] = m?.Xp?.Nivel ?? (m is { NivelConta: > 0 } ? m.NivelConta : null), ["eu"] = true,
            };
            if (_app.ContaId == null) o["erro"] = FraseSemConta;
            else if (m == null && !_app.Carregando) o["erro"] = "Não deu para ler o fichário agora. Confira a internet e abra de novo.";
            if (m != null)
            {
                var tem = m.Insignias.ToHashSet(StringComparer.Ordinal); // tudo o que a conta tem, mesmo o que ainda não virou: a nova não aparece nem como "falta"
                o["faltando"] = new JsonArray(_app.Catalogo.Where(c => !tem.Contains(c.Id) && !c.Secreta).Take(TetoDeInsignias).Select(c => (JsonNode?)Falta(c)).ToArray());
                o["ordem"] = Lista(_app.Ordem.Where(minhas.Contains).Distinct().Take(TetoDaOrdem));
                var destaque = m.Destaque.Where(minhas.Contains).Take(DestaqueMaximo).ToList();
                if (destaque.Count > 0) o["destaque"] = Lista(destaque);
                if (m.Visual is { } v && Visual(v) is { Count: > 0 } visual) o["visual"] = visual;
                if (m.Atelie is { } atelie) o["atelie"] = Atelie(atelie);
                Acabamentos(o, minhas.Select(i => (i, m.AcabamentoDe(i))));
            }
        }
        else
        {
            var amigo = _app.Amigo(alvo);
            var f = amigo.Ficha;
            var meu = _app.Meu?.Insignias.ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
            var dele = f?.Insignias.Where(cat.ContainsKey).Take(TetoDeInsignias).ToList() ?? new List<string>();
            var daSala = _app.Sala.FirstOrDefault(p => p.Id == alvo)?.Visual?.NivelConta;
            o = new JsonObject
            {
                ["id"] = alvo, ["carregando"] = amigo.Carregando,
                // o amigo não leva cópias, data, o que falta nem o Ateliê; a dica de uma secreta só vai a quem também a tem
                ["insignias"] = new JsonArray(dele.Select(i => (JsonNode?)DaInsignia(i, cat[i], f!, false, cat[i].Secreta && !meu.Contains(i) ? null : cat[i].Dica)).ToArray()),
                ["emUso"] = f?.EmUso is { } e && dele.Contains(e) ? e : null,
                ["nivelConta"] = f is { NivelConta: > 0 } ? f.NivelConta : daSala, ["eu"] = false,
            };
            if (amigo.Erro is { Length: > 0 and <= 200 } erro) o["erro"] = erro;
            if (f != null)
            {
                var destaque = f.Destaque.Where(dele.Contains).Take(DestaqueMaximo).ToList();
                if (destaque.Count > 0) o["destaque"] = Lista(destaque);
                if (f.Visual is { } v && Visual(v) is { Count: > 0 } visual) o["visual"] = visual;
                Acabamentos(o, dele.Select(i => (i, f.Acabamentos.GetValueOrDefault(i))));
            }
        }
        Caber(o, (JsonArray)o["insignias"]!);
        return (o, o.ToJsonString());
    }

    static void Acabamentos(JsonObject o, IEnumerable<(string Id, int Grau)> graus)
    {
        var a = new JsonObject();
        foreach (var (id, grau) in graus) if (grau is >= 1 and <= 3) a[id] = grau;
        if (a.Count > 0) o["acabamentos"] = a;
    }

    /// <summary>A que falta: a especial vai sem nome, sem raridade e com um id opaco (a regra do fichário do PC).</summary>
    JsonObject Falta(InsigniaDoCatalogo c)
    {
        var o = new JsonObject();
        if (c.Especial)
        {
            if (!_idsOpacos.TryGetValue(c.Id, out var opaco)) _idsOpacos[c.Id] = opaco = "especial-" + (_idsOpacos.Count + 1).ToString(CultureInfo.InvariantCulture);
            o["id"] = opaco;
        }
        else { o["id"] = c.Id; o["nome"] = c.Nome; o["raridade"] = Raridade(c.Raridade); }
        o["dica"] = c.Dica is { Length: > 0 and <= 200 } d ? d : null;
        return o;
    }

    /// <summary><c>sala.membros</c>: a própria primeiro, depois quem está online e quem não está, por nome.</summary>
    JsonObject SalaMembros(bool registrar)
    {
        var cat = PorId();
        var pessoas = new JsonArray((JsonNode)Eu(cat, Minhas(cat)));
        var artes = new JsonObject();
        foreach (var p in _app.Sala.OrderByDescending(p => p.Online).ThenBy(p => p.Apelido, StringComparer.CurrentCultureIgnoreCase).Take(TetoDePessoas - 1))
        {
            var v = p.Visual;
            string? ins = v?.Insignia;
            pessoas.Add((JsonNode)Pessoa(cat, p.Id, p.Apelido, _app.Avatar(p.Id), ins, v?.Cor, ins == null || v!.NivelDaMoldura <= 0 ? null : v.NivelDaMoldura, v?.NivelConta, p.Online, false, p.AoVivo, p.Assistindo, v?.Estilo));
        }
        foreach (var no in pessoas.OfType<JsonObject>())
            if (Texto(no["insignia"]) is { } ins && cat.ContainsKey(ins) && !artes.ContainsKey(ins) && _app.Rosto(ins) is { } arte) artes[ins] = arte;
        var saida = new JsonObject { ["membros"] = pessoas };
        if (artes.Count > 0) saida["insigniaArtes"] = artes;
        if (saida.ToJsonString().Length > TetoDaResposta) saida.Remove("insigniaArtes");
        for (int i = pessoas.Count - 1; i >= 0 && saida.ToJsonString().Length > TetoDaResposta; i--) if (pessoas[i] is JsonObject o) o["avatar"] = null;
        if (registrar) _retratoSala = saida.ToJsonString();
        return saida;
    }

    // ------------------------------------------------------------------ o que a pessoa muda

    /// <summary>Espera a ação até o prazo da ponte (a página desiste em 10 s): se o servidor demora, responde com o motivo e o aviso de mudança traz o resultado depois.</summary>
    static async Task<string?> ComPrazo(Task<string?> acao, TimeSpan prazo)
    {
        if (await Task.WhenAny(acao, Task.Delay(prazo)) == acao) return await acao;
        _ = acao.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return FraseDemorou;
    }

    void ExigirConta()
    {
        if (_app.ContaId == null) throw Invalido(FraseSemConta);
        if (_app.Meu == null) throw Invalido(FraseLendo);
    }

    async Task<JsonObject> EscolherAsync(JsonObject dados)
    {
        bool temInsignia = TemCampo(dados, "insignia", out var ins), temDe = TemCampo(dados, "molduraDe", out var de), temMoldura = TemCampo(dados, "moldura", out var mol);
        string? insignia = null, molduraDe = null;
        int? moldura = null;
        if (temInsignia && ins != null && ((insignia = Texto(ins)) == null || !IdDeInsignia().IsMatch(insignia))) throw Forma();
        if (temDe)
        {
            if (!temMoldura || (molduraDe = Texto(de)) == null || !IdDeInsignia().IsMatch(molduraDe)) throw Forma(); // o servidor exige a chave moldura sempre que há moldura_de
            if (mol != null && ((moldura = Inteiro(mol)) is not { } n || n < 0 || n > MolduraMaxima)) throw Forma();
        }
        else if (temMoldura) throw Forma();
        if (!temInsignia && !temDe) throw Forma();
        ExigirConta();
        var minhas = Minhas(PorId());
        if ((insignia != null && !minhas.Contains(insignia)) || (molduraDe != null && !minhas.Contains(molduraDe))) throw Invalido(FraseNaoTem);
        if (moldura is > 0 && moldura > _app.Meu!.Niveis.GetValueOrDefault(molduraDe!)) throw Invalido(FraseMoldura);
        var desde = System.Diagnostics.Stopwatch.StartNew(); // um prazo só para os dois: somados, passariam do prazo da página
        if (temInsignia && await ComPrazo(_app.EscolherAsync(insignia), _prazo) is { Length: > 0 } erro) throw Invalido(erro);
        var resta = _prazo - desde.Elapsed;
        if (temDe && await ComPrazo(_app.DefinirMolduraAsync(molduraDe!, moldura), resta > TimeSpan.Zero ? resta : TimeSpan.Zero) is { Length: > 0 } erroDaMoldura) throw Invalido(erroDaMoldura);
        return Perfil(FraseSalvo);
    }

    static List<string> IdsDaLista(JsonNode? no, int teto)
    {
        if (no is not JsonArray lista || lista.Count > teto) throw Forma();
        var ids = new List<string>();
        var vistos = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in lista)
        {
            if (Texto(item, 64) is not { } s || !IdDeInsignia().IsMatch(s) || !vistos.Add(s)) throw Forma();
            ids.Add(s);
        }
        return ids;
    }

    async Task<JsonObject> DestaqueAsync(JsonObject dados)
    {
        var ids = IdsDaLista(dados["insignias"], DestaqueMaximo);
        ExigirConta();
        var minhas = Minhas(PorId());
        if (ids.Any(i => !minhas.Contains(i))) throw Invalido(FraseNaoTem);
        if (await ComPrazo(_app.DefinirDestaqueAsync(ids), _prazo) is { Length: > 0 } erro) throw Invalido(erro);
        return Fichario("eu");
    }

    JsonObject Ordenar(JsonObject dados)
    {
        var ids = IdsDaLista(dados["ordem"], TetoDaOrdem);
        ExigirConta();
        var minhas = Minhas(PorId());
        var pedida = ids.Where(minhas.Contains).ToList();
        if (ids.Count == 0 || pedida.Count > 0) _app.Arrumar(pedida);   // só a lista vazia de propósito limpa: a que ficou vazia pelo filtro não apaga nada
        return Fichario("eu");
    }

    async Task<JsonObject> VisualAsync(JsonObject dados)
    {
        string? Campo(string nome) => !TemCampo(dados, nome, out var c) || c == null ? null : Texto(c, 100) ?? throw Forma();
        string? tipo = Campo("tipo"), cor = Campo("cor"), texto = Campo("nome"), bolso = Campo("bolso"), pingente = Campo("pingente"), fonte = Campo("fonte");
        if ((tipo != null && !EnfeitesConhecidos.Conhece("capa", tipo)) || (cor != null && !CoresDoFichario.Contains(cor))
            || (bolso != null && !EnfeitesConhecidos.Conhece("bolso", bolso)) || (pingente != null && !EnfeitesConhecidos.Conhece("pingente", pingente))
            || (fonte != null && !EnfeitesConhecidos.Conhece("fonte", fonte))) throw Forma();
        if (texto != null && ComCaraDeIp().IsMatch(texto)) throw Invalido("O nome do fichário não pode parecer um endereço IP. Escolha outro nome.");
        if (!NomeDeFicharioValido(texto, out var nome)) throw Forma();
        ExigirConta();
        // a página não vê o que este app não conhece (Visual) e devolve nulo, que para o servidor é "volta ao padrão": sem isto, trocar a cor aqui apagava o bolso novo escolhido no PC
        var guardado = _visualDaPagina is { } p && p.Conta == _app.ContaId ? p.Visual : _app.Meu!.Visual;
        string? Manter(string lugar, string? pedido, string? atual) => pedido == null && atual != null && !EnfeitesConhecidos.Conhece(lugar, atual) ? atual : pedido;
        tipo = Manter("capa", tipo, guardado?.Tipo); bolso = Manter("bolso", bolso, guardado?.Bolso); pingente = Manter("pingente", pingente, guardado?.Pingente); fonte = Manter("fonte", fonte, guardado?.Fonte);
        if (cor == null && guardado?.Cor is { } corAtual && !CoresDoFichario.Contains(corAtual)) cor = corAtual;
        var pedido = new VisualDoFichario(tipo, cor, nome, bolso, pingente, fonte);
        var conta = _app.ContaId;
        if (await ComPrazo(_app.DefinirVisualAsync(pedido, guardado), _prazo) is { Length: > 0 } erro) throw Invalido(erro);
        _visualDaPagina = (conta, pedido);
        return Fichario("eu");
    }

    JsonObject Dicas(JsonObject dados)
    {
        if (dados["ids"] is not JsonArray lista || lista.Count < 1 || lista.Count > DicasConhecidas.Count) throw Forma();
        var ids = new List<string>();
        foreach (var item in lista)
        {
            if (Texto(item, 40) is not { } s || !DicasConhecidas.Contains(s) || ids.Contains(s)) throw Forma();
            ids.Add(s);
        }
        _app.MarcarDicas(ids);
        return new JsonObject { ["vistas"] = Lista(_app.DicasVistas.Where(DicasConhecidas.Contains)) };
    }

    async Task<JsonObject> AtelieAcaoAsync(JsonObject dados)
    {
        var acao = Texto(dados["acao"], 20) ?? throw Forma();
        string Campo(string nome) => Texto(dados[nome], 64) is { Length: > 0 } s ? s : throw Forma();
        string? Opcional(string lugar) => !TemCampo(dados, lugar, out var c) || c == null ? null : Texto(c, 64) is { } s && EnfeitesConhecidos.Conhece(lugar, s) ? s : throw Forma();
        PedidoDoAtelie pedido;
        switch (acao)
        {
            case "costurar":
                pedido = new("costurar", Item: Campo("item"));
                if (!EnfeitesConhecidos.ConheceId(pedido.Item)) throw Forma();
                break;
            case "reforcar":
                pedido = new("reforcar", Insignia: Campo("insignia"));
                if (!IdDeInsignia().IsMatch(pedido.Insignia!)) throw Forma();
                break;
            case "acabamento":
                pedido = new("acabamento", Insignia: Campo("insignia"), Valor: Inteiro(dados["valor"]) is { } n && n is >= 0 and <= 3 ? n : throw Forma());
                if (!IdDeInsignia().IsMatch(pedido.Insignia!)) throw Forma();
                break;
            case "nome":
                pedido = new("nome", Fonte: Opcional("fonte"), Efeito: Opcional("efeito"), Placa: Opcional("placa"));
                break;
            case "vistos":
                if (dados["itens"] is not JsonArray lista || lista.Count is < 1 or > 64) throw Forma();
                var itens = lista.Select(x => Texto(x, 64)).ToList();
                if (itens.Any(i => i == null || !EnfeitesConhecidos.ConheceId(i)) || itens.Distinct().Count() != itens.Count) throw Forma();
                pedido = new("vistos", Itens: itens!);
                break;
            default: throw Forma();
        }
        ExigirConta();
        var atelie = _app.Meu!.Atelie ?? throw Invalido("O Ateliê ainda não está disponível para esta conta.");
        ItemDoAtelie? Item(string? id) => atelie.Catalogo.FirstOrDefault(i => i.Id == id);
        bool ok = pedido.Acao switch
        {
            "costurar" => Item(pedido.Item) is { Preco: not null, Tem: false },
            "reforcar" => atelie.Cartas.TryGetValue(pedido.Insignia!, out var c) && c.Reforco != null,
            "acabamento" => atelie.Cartas.TryGetValue(pedido.Insignia!, out var e) && pedido.Valor <= e.Liberado,
            "nome" => new[] { ("fonte", pedido.Fonte), ("efeito", pedido.Efeito), ("placa", pedido.Placa) }
                .All(x => x.Item2 == null || EnfeitesConhecidos.EhPadrao(x.Item1, x.Item2) || Item($"{x.Item1}-{x.Item2}") is { Tem: true }),
            _ => pedido.Itens!.All(i => atelie.Novos.Contains(i)),
        };
        if (!ok) throw Invalido(FraseDoAtelie);
        if (await ComPrazo(_app.NoAtelieAsync(pedido), _prazoDoAtelie) is { Length: > 0 } erro) throw Invalido(erro);
        var agora = _app.Meu?.Atelie ?? throw Invalido("Abra o fichário de novo para ver o Ateliê.");
        _retratoEu = MontarPerfil().Item2;
        return new JsonObject { ["atelie"] = Atelie(agora) };
    }

    async Task<JsonObject> CartaAsync(JsonObject dados)
    {
        if (Texto(dados["id"], 48) is not { } id || !IdDeInsignia().IsMatch(id)) throw Forma();
        var dono = Texto(dados["dono"], 20) is { } d && IdDeConta().IsMatch(d) ? d : null;
        var resposta = new JsonObject { ["carta"] = null };
        if (PorId().TryGetValue(id, out var c) && PodeVer(id, c) && await _app.ManifestoAsync(id, dono) is { } manifesto)
            resposta["carta"] = new JsonObject
            {
                ["id"] = id, ["nome"] = c.Nome, ["frase"] = c.Frase, ["raridade"] = Raridade(c.Raridade), ["base"] = $"/insignia/{id}/", ["manifest"] = manifesto.DeepClone(),
            };
        AcrescentarModo(resposta);
        return resposta;
    }

    JsonObject ConfigDefinir(JsonObject dados)
    {
        if (Texto(dados["chave"], 40) != "animacoesLeves" || dados["valor"] is not JsonValue v || !v.TryGetValue<bool>(out var leve)) throw Forma();
        _app.EscolherLeve(leve);
        return new JsonObject { ["valor"] = _app.Modo.Leve };
    }

    // ------------------------------------------------------------------ arte

    /// <summary>Não mostra o que a pessoa ainda não virou, nem secreta que nem ela nem o dono do fichário à vista têm.</summary>
    bool PodeVer(string id, InsigniaDoCatalogo c)
    {
        var meu = _app.Meu;
        if (meu?.Novas.Contains(id) == true) return false;
        if (!c.Secreta || meu?.Insignias.Contains(id) == true) return true;
        return _app.Alvo is { } alvo && _app.Amigo(alvo).Ficha?.Insignias.Contains(id) == true;
    }

    /// <summary>O pedido <c>/insignia/&lt;id&gt;/&lt;arquivo&gt;</c> da página, se o id é de uma insígnia que ela pode ver e o nome é aceitável; nulo = 404. Pode vir da thread da WebView: só lê retratos imutáveis (catálogo e fichários), trocados inteiros.</summary>
    public (string Id, string Arquivo)? ArtePedida(string caminho)
    {
        var m = CaminhoDeArte().Match(caminho);
        if (!m.Success || m.Groups[2].Value.Contains("..")) return null;
        var id = m.Groups[1].Value;
        return PorId().TryGetValue(id, out var c) && PodeVer(id, c) ? (id, m.Groups[2].Value) : null;
    }

    /// <summary>Os arquivos fixos da página (lista fechada), pelo nome do recurso embutido e o tipo. Nulo = não é um deles.</summary>
    public static (string Recurso, string Mime)? ArquivoDaPagina(string caminho)
    {
        switch (caminho)
        {
            case "/": return ("insignia/fichario/index.html", "text/html");
            case "/pagina.js": return ("insignia/fichario/pagina.js", "application/javascript");
            case "/pagina.css": return ("insignia/fichario/pagina.css", "text/css");
            // o motor das cartas é o mesmo da insígnia grande
            case "/motor/motor-insignia.js" or "/motor/motor-costura.js": return ("insignia" + caminho, "application/javascript");
            case "/motor/motor-insignia.css" or "/motor/motor-costura.css": return ("insignia" + caminho, "text/css");
            case "/motor/revelacao-insignia.js" or "/motor/revelacao-som.js": return ("insignia/fichario" + caminho, "application/javascript");
            case "/motor/revelacao-insignia.css": return ("insignia/fichario" + caminho, "text/css");
            case "/motor/verso-mumu.png": return ("insignia/fichario" + caminho, "image/png");
        }
        const string prefixo = "/enfeites/capa-", fim = ".webp";
        if (caminho.StartsWith(prefixo, StringComparison.Ordinal) && caminho.EndsWith(fim, StringComparison.Ordinal) && caminho.Length > prefixo.Length + fim.Length
            && EnfeitesConhecidos.Conhece("capa", caminho[prefixo.Length..^fim.Length])) return ("insignia/fichario" + caminho, "image/webp");
        return null;
    }

    // ------------------------------------------------------------------ avisos

    /// <summary>Os avisos para a página desde o que ela recebeu por último (<c>perfil.mudou</c> e <c>app.tema</c>). Chamar na thread da tela.</summary>
    public IReadOnlyList<string> Avisos()
    {
        var avisos = new List<string>();
        try
        {
            if (_temaEnviado is { } claro && claro != _app.TemaClaro)
            {
                _temaEnviado = _app.TemaClaro;
                avisos.Add(Evento("app.tema", new JsonObject { ["nome"] = _app.TemaClaro ? "claro" : "escuro" }));
            }
            var modo = _app.Modo;
            var retratoModo = modo.ToString();
            if (_retratoModo != null && _retratoModo != retratoModo)
                avisos.Add(Evento("perfil.mudou", new JsonObject { ["quem"] = "leve", ["leve"] = modo.Leve, ["som"] = modo.Som, ["transmitindo"] = modo.Transmitindo, ["foco"] = modo.Foco }));
            _retratoModo = retratoModo;
            if (_retratoEu != null && MontarPerfil().Item2 is var eu && eu != _retratoEu) { _retratoEu = eu; avisos.Add(Evento("perfil.mudou", new JsonObject { ["quem"] = "eu" })); }
            if (_retratoFicha != null)
            {
                var alvo = _app.Alvo ?? "eu";
                if (MontarFichario(alvo).Item2 is var ficha && ficha != _retratoFicha)
                {
                    _retratoFicha = ficha;
                    var dados = new JsonObject { ["quem"] = "fichario" };
                    if ((_app.Alvo ?? _app.ContaId) is { } id && IdDeConta().IsMatch(id)) dados["id"] = id;
                    avisos.Add(Evento("perfil.mudou", dados));
                }
            }
            if (_retratoSala != null)
            {
                var antes = _retratoSala;
                var sala = SalaMembros(false).ToJsonString();
                if (sala != antes) { _retratoSala = sala; avisos.Add(Evento("perfil.mudou", new JsonObject { ["quem"] = "sala" })); }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Streemu.Util.Log.Info("[fichario] aviso: " + e.GetType().Name); }
        return avisos;
    }
}
