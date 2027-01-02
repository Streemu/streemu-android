#if DEBUG && STREEMU_DEV
using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Android.Content;
using Streemu.Net;
using Streemu.Proto.Filme;
using Streemu.Proto.Transmissao;
using JsonSeguro = Streemu.Util.JsonSeguro;
using LogApp = Streemu.Util.Log;
using Logcat = Android.Util.Log;

namespace Streemu.Proto.Sandbox;

/// <summary>
/// Sandbox de DEV: deixa um agente de IA testar o app sem nenhum humano (sem login por navegador, sem código, sem tocar na tela).
/// Existe SÓ no build Debug do pacote DEV (<c>#if DEBUG &amp;&amp; STREEMU_DEV</c>: o Release e o pacote normal nem compilam isto, nem o receptor) e só responde ao shell do adb.
/// <para>
/// <b>Entrar</b> (<c>acao=entrar</c>, <c>--es contrato &lt;base64 de um JSON UTF-8&gt;</c>): o contrato é <c>{"v":1,"servidor","conta","apelido","dispositivo","segredo","grupo"}</c>
/// (o que o scripts/sandbox.ps1 do repositório do Windows gera). O servidor do sandbox vira o servidor do app (conta, sala, relay/TURN e telemetria vão para ele),
/// a sessão (dispositivo + segredo) é guardada como se o login tivesse terminado, a sala do grupo abre. As insígnias NÃO vão ao Worker de produção: no sandbox a arte vem do
/// servidor de teste (e fica só o que o cache tem se ele não a serve). Se o aparelho já tinha uma conta, o conta.json dela é guardado e volta no <c>sair</c>.
/// </para>
/// <para>
/// <b>Resultado</b>: uma linha <c>[sandbox] {json}</c> na tag <c>Sandbox</c> do logcat e o mesmo JSON em files/sandbox/ultimo.json (se passar de ~3,5 mil caracteres, o logcat leva só
/// <c>{"id","ok","grande":true}</c> e o arquivo tem o resto). Todo resultado tem <c>id</c> (o <c>--es id</c> do pedido), <c>acao</c>, <c>ok</c> e, se falhou, <c>erro</c> (código) e <c>texto</c> (português).
/// </para>
/// </summary>
static partial class SandboxDev
{
    public const string PacoteDev = "br.com.streemu.proto.spike";
    public const string AcaoDoBroadcast = "br.com.streemu.sandbox.ACAO";
    const string Tag = "Sandbox";

    static readonly JsonSerializerOptions Opcoes = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly SemaphoreSlim _umDeCadaVez = new(1, 1);   // entrar, sair e trocar de grupo mexem na conta e na sala: não se atropelam
    static string? _servidor;

    /// <summary>De onde vem a arte das insígnias no sandbox (o servidor de teste); nulo fora do sandbox (o padrão do app).</summary>
    public static string? BaseDasInsignias => _servidor;

    static ArquivosDoSandbox Arquivos(Context c) => new(c.FilesDir!.AbsolutePath);

    /// <summary>
    /// Chamado no começo da Sessao.Iniciar: se o sandbox estava ligado E o conta.json ainda é do servidor dele, o servidor do sandbox vale desde o primeiro pedido.
    /// Se a pessoa entrou de verdade por cima (outro servidor), o sandbox se desliga sozinho e a conta dela fica como está.
    /// </summary>
    public static void Retomar(Context c)
    {
        try
        {
            var arq = Arquivos(c);
            var s = arq.ServidorLigadoValido(out bool desligou);
            if (desligou) LogApp.Info("[sandbox] desligado sozinho: o login do aparelho passou a ser de outro servidor (a reserva velha ficou em conta.antes.descartada.json).");
            if (s == null) return;
            _servidor = s; RelayConfig.UrlSandbox = s;
            LogApp.Info("[sandbox] ligado: " + s);
        }
        catch (Exception e) { LogApp.Info("[sandbox] config ilegível: " + e.Message); }
    }

    // ---------------------------------------------------------------------------------------------------------------- entrada

    public static async Task ReceberAsync(Context c, Intent i)
    {
        string id = i.GetStringExtra("id") ?? "", acao = i.GetStringExtra("acao") ?? "";
        // o jeito curto de ligar e desligar: --es sandbox <base64>  ou  --es sandbox sair
        if (acao.Length == 0 && i.GetStringExtra("sandbox") is { Length: > 0 } s) acao = s == "sair" ? "sair" : "entrar";
        var relogio = Stopwatch.StartNew();
        JsonObject r;
        try { r = await ExecutarAsync(c, acao, i); }
        catch (Exception e) { r = Falha("excecao", e.GetType().Name + ": " + e.Message); LogApp.Info("[sandbox] " + acao + " falhou: " + e); }
        r["id"] = id; r["acao"] = acao; r["ms"] = relogio.ElapsedMilliseconds;
        Emitir(c, r);
    }

    static async Task<JsonObject> ExecutarAsync(Context c, string acao, Intent i)
    {
        Sessao.Iniciar(c);   // idempotente; a cold start por broadcast não passa pela MainActivity
        switch (acao)
        {
            case "ping": return Ok();
            case "entrar": return await Exclusivo(() => EntrarAsync(c, i.GetStringExtra("contrato") ?? i.GetStringExtra("sandbox")));
            case "atualizar":
                return Atualizacao.SandboxOferecer(i.GetStringExtra("arquivo") ?? "", i.GetStringExtra("notas") ?? "- Teste de atualização.") is { } recusa ? Falha("apk", recusa) : Ok();
            case "sair": return await Exclusivo(() => SairAsync(c));
            case "estado": return Estado();
            case "outras_versoes_ver" or "outras_versoes_fechar": return TocarNasOutrasVersoes(acao == "outras_versoes_ver");
            case "outras_versoes_adiantar": OutrasVersoesDoApp.Adiantado += TimeSpan.FromMinutes(i.GetIntExtra("min", 30)); return Ok();   // --ei min 31
            case "capacidade": return Capacidade(c);
            case "foto_definir": return await FotoDefinirAsync(i.GetStringExtra("arquivo"));
            case "foto_remover": return await FotoRemoverAsync();
            case "grupo": return await Exclusivo(() => TrocarGrupoAsync(i.GetStringExtra("grupo")));
            case "cinema_anfitriao": return await CinemaAnfitriaoAsync(c, i.GetStringExtra("arquivo"));
            case "cinema_assistir": return await CinemaAssistirAsync(c, i.GetStringExtra("anfitriao"));
            case "cinema_tocar" or "cinema_pausar" or "cinema_pular" or "cinema_sair": return ComandoDeCinema(acao, i.GetIntExtra("s", 0));
            case "live_assistir": return await LiveAssistirAsync(c, i.GetStringExtra("dono"));
            case "live_sair": PlayerActivity.FecharAberto(); return Ok();
            case "live_transmitir": return await LiveTransmitirAsync(c);
            case "live_parar": ServicoTransmissao.Parar(); return Ok();
            case "tom": return Tom(i.GetStringExtra("ligar") != "nao");
            case "live_controles": return PlayerActivity.SandboxControles(i.GetStringExtra("mostrar") != "nao") ? Estado() : Falha("sem_live", "Nenhuma live em foco tocando, ou o campo está aberto.");
            case "live_aproximar": return PlayerActivity.SandboxAproximar(i.GetStringExtra("valor") != "nao") ? Estado() : Falha("sem_live", "Nenhuma live em foco tocando, ou a imagem já preenche a altura.");
            case "live_perder_imagem": return PlayerActivity.SandboxPerderImagem(i.GetStringExtra("dono")) ? Estado() : Falha("sem_live", "Essa live não está tocando.");
            case "reagir": return Reagir(i.GetStringExtra("dono"), i.GetStringExtra("texto"));
            case "reagir_campo": return PlayerActivity.SandboxCampo(i.GetStringExtra("abrir") != "nao") ? Estado() : Falha("sem_campo", "A live da frente não aceita mensagens agora.");
            case "reagir_grade": return PlayerActivity.SandboxGrade(i.GetStringExtra("abrir") != "nao") ? Estado() : Falha("sem_campo", "A live da frente não aceita mensagens agora.");
            case "reagir_busca": return PlayerActivity.SandboxBusca(i.GetStringExtra("texto") ?? "") ? Estado() : Falha("sem_busca", "Não há busca: a live da frente não aceita mensagens ou o menu tem poucos emotes.");
            case "reacoes_responder": return Anfitriao.Ativo is { } a ? Resposta(a.Responder(i.GetStringExtra("texto") ?? "")) : Falha("sem_live", "Este aparelho não está transmitindo.");
            case "reacoes_permitir": Anfitriao.Permitir(i.GetStringExtra("valor") != "nao"); return Ok();
            case "reacoes_silenciar" or "reacoes_ouvir": return Silenciar(i.GetStringExtra("pessoa"), acao == "reacoes_silenciar");
            case "emotes": return EmotesDosGrupos();
            case "emotes_abrir": return EmotesAbrir(c, i.GetStringExtra("grupo") ?? Sessao.GrupoId ?? "", i.GetStringExtra("adicionar") == "sim", i.GetStringExtra("arquivo"));
            case "emotes_enviar": return await EmoteEnviarAsync(c, i.GetStringExtra("grupo") ?? Sessao.GrupoId ?? "", i.GetStringExtra("arquivo"), i.GetStringExtra("nome") ?? "", i.GetStringExtra("preencher") == "sim");
            case "emotes_renomear": return await EmoteMudarAsync(i.GetStringExtra("grupo") ?? Sessao.GrupoId ?? "", i.GetStringExtra("nome") ?? "", i.GetStringExtra("novo") ?? "");
            case "emotes_remover": return await EmoteMudarAsync(i.GetStringExtra("grupo") ?? Sessao.GrupoId ?? "", i.GetStringExtra("nome") ?? "", null);
            case "insignia_abrir" or "insignia_revelar" or "insignia_virar" or "insignia_proxima" or "insignia_todas":
                if (i.HasExtra("motor")) Ui.CartaDoMotor.ForcarNoSandbox = i.GetBooleanExtra("motor", false);   // --ez motor true: o motor mesmo na WebView antiga do emulador
                if (i.HasExtra("folga")) Ui.CartaDoMotor.Folga = i.GetIntExtra("folga", 6);   // --ei folga 1: sem a sobra que aumenta a cota da WebView
                if (i.HasExtra("quadros")) Ui.CartaDoMotor.QuadrosPorSegundo = i.GetIntExtra("quadros", 60);   // --ei quadros 0: na cadência da tela
                return await InsigniaAsync(acao, i.GetStringExtra("insignia"), i.GetStringExtra("ids"));
            case "fichario_abrir" or "fichario_estado" or "fichario_forcar":
                if (i.HasExtra("densidade")) Ui.FicharioWeb.DensidadeMaxima = i.GetFloatExtra("densidade", 2f);   // --ef densidade 3: compara a nitidez e a memória
                if (i.HasExtra("folga")) Ui.FicharioWeb.Folga = i.GetIntExtra("folga", 6);   // --ei folga 1: sem a sobra que aumenta a cota da WebView
                if (i.HasExtra("quadros")) Ui.FicharioWeb.QuadrosPorSegundo = i.GetIntExtra("quadros", 60);   // --ei quadros 0: na cadência da tela
                return await FicharioAsync(acao, i.GetStringExtra("conta"), i.GetBooleanExtra("ligado", false));
            case "fichario_ordem": return await OrdemDoFicharioAsync(c, i.GetStringExtra("ids"));
            case "": return Falha("sem_acao", "Faltou --es acao <nome>. Ações: fichario_abrir, fichario_estado, fichario_forcar, fichario_ordem, insignia_abrir, insignia_revelar, insignia_virar, insignia_proxima, insignia_todas, ping, entrar, sair, estado, capacidade, grupo, foto_definir, foto_remover, cinema_anfitriao, cinema_assistir, cinema_tocar, cinema_pausar, cinema_pular, cinema_sair, live_assistir, live_sair, live_transmitir, live_parar, live_controles, live_aproximar, live_perder_imagem, reagir, reagir_campo, reagir_grade, reagir_busca, reacoes_responder, reacoes_permitir, reacoes_silenciar, reacoes_ouvir, emotes, emotes_abrir, emotes_enviar, emotes_renomear, emotes_remover, outras_versoes_ver, outras_versoes_fechar, outras_versoes_adiantar.");
            default: return Falha("acao_desconhecida", "Não existe a ação '" + acao + "'.");
        }
    }

    static JsonObject TocarNasOutrasVersoes(bool ver) => MainActivity.NaTelaDoSandbox?.SandboxTocarNasOutrasVersoes(ver) == true
        ? Estado() : Falha("sem_cartao", "O cartão das outras versões não está na tela.");

    static async Task<JsonObject> Exclusivo(Func<Task<JsonObject>> f)
    {
        await _umDeCadaVez.WaitAsync();
        try { return await f(); }
        finally { _umDeCadaVez.Release(); }
    }

    static JsonObject Ok() => new() { ["ok"] = true };
    static JsonObject Falha(string erro, string texto) => new() { ["ok"] = false, ["erro"] = erro, ["texto"] = texto };

    static void Emitir(Context c, JsonObject r)
    {
        string texto = r.ToJsonString(Opcoes);
        try { File.WriteAllText(Path.Combine(Arquivos(c).Pasta, "ultimo.json"), texto); } catch (Exception) { }
        // o logcat corta em ~4 mil bytes: resposta grande leva só o aviso e o arquivo guarda o resto
        string linha = texto.Length <= 3500 ? texto : new JsonObject { ["id"] = r["id"]?.DeepClone(), ["acao"] = r["acao"]?.DeepClone(), ["ok"] = r["ok"]?.DeepClone(), ["grande"] = true, ["arquivo"] = "files/sandbox/ultimo.json" }.ToJsonString(Opcoes);
        Logcat.Info(Tag, "[sandbox] " + linha);
    }

    // ---------------------------------------------------------------------------------------------------------------- entrar e sair

    static async Task<JsonObject> EntrarAsync(Context c, string? contratoB64)
    {
        if (string.IsNullOrWhiteSpace(contratoB64)) return Falha("sem_contrato", "Faltou --es contrato <base64 do JSON>.");
        JsonObject? j;
        try { j = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(contratoB64.Trim()))) as JsonObject; }
        catch (Exception e) when (e is FormatException or JsonException) { return Falha("contrato_invalido", "O contrato não é base64 de um JSON UTF-8 (" + e.Message + ")."); }
        if (j == null || JsonSeguro.Inteiro(j["v"]) != 1) return Falha("contrato_invalido", "O contrato precisa ter \"v\":1.");
        string? servidor = JsonSeguro.Texto(j["servidor"])?.TrimEnd('/'), dispositivo = JsonSeguro.Texto(j["dispositivo"]), segredo = JsonSeguro.Texto(j["segredo"]);
        if (servidor == null || !(servidor.StartsWith("http://") || servidor.StartsWith("https://")) || dispositivo == null || segredo == null)
            return Falha("contrato_invalido", "O contrato precisa de servidor (http...), dispositivo e segredo.");
        string? conta = JsonSeguro.Texto(j["conta"]), apelido = JsonSeguro.Texto(j["apelido"]), grupo = JsonSeguro.Texto(j["grupo"]);

        // a conta que o aparelho já tinha fica guardada ANTES de qualquer troca (reserva com fsync, depois o marcador); ver ArquivosDoSandbox
        var arq = Arquivos(c);
        if (arq.ServidorLigadoValido(out bool desligou) == null)
        {
            _servidor = null; RelayConfig.UrlSandbox = null;
            if (desligou) LogApp.Info("[sandbox] estava desligado sozinho: o login do aparelho é de outro servidor; a conta dele fica como está.");
        }
        var preparo = arq.Preparar(new JsonObject { ["servidor"] = servidor, ["conta"] = conta, ["apelido"] = apelido, ["grupo"] = grupo });

        Sessao.SandboxFecharSala();
        string? servidorAntes = _servidor;
        _servidor = servidor; RelayConfig.UrlSandbox = servidor;
        var (ok, erro) = await Sessao.Conta.EntrarComSessaoDeTesteAsync(servidor, conta, dispositivo, segredo);
        if (!ok)
        {
            _servidor = servidorAntes; RelayConfig.UrlSandbox = servidorAntes;
            arq.Desfazer(preparo);
            if (Sessao.Conta.TemConta) Sessao.AbrirSala(null);
            return Falha("entrar_falhou", erro ?? "o servidor de teste não aceitou a sessão");
        }
        Sessao.SandboxLimparDaConta();
        Insignias.FicharioDoApp.SandboxTrocarArte();
        // conta sem nome: o apelido do contrato (o servidor de teste pode não ter dado nome ao criar a conta)
        if (Sessao.Conta.Nome == null && apelido is { Length: > 0 })
        {
            try { await Sessao.Conta.MudarNomeAsync(apelido); } catch (Exception e) { LogApp.Info("[sandbox] nome: " + e.Message); }
        }
        Sessao.NomeOferecido();   // o diálogo "Escolha seu nome" é interface: não pode atrapalhar o teste
        Sessao.AbrirSala(string.IsNullOrEmpty(grupo) ? null : grupo);
        Sessao.ConferirEmotes();
        Sessao.Avisar();
        bool conectou = await EsperarSalaAsync(10_000);
        var r = Estado();
        r["grupo_pedido"] = grupo;
        if (!conectou) { r["ok"] = false; r["erro"] = "sala_nao_conectou"; r["texto"] = "A sessão entrou, mas a sala do grupo não conectou em 10 s (veja sala.status)."; }
        return r;
    }

    static async Task<JsonObject> SairAsync(Context c)
    {
        var arq = Arquivos(c);
        // sem marcador o sandbox não estava ligado: não se toca na conta (é a de verdade)
        if (!arq.Ligado) { var n = Ok(); n["texto"] = "sandbox não estava ligado"; n["estava_ligado"] = false; n["tem_conta"] = Sessao.Conta.TemConta; return n; }
        Sessao.SandboxFecharSala();
        var saida = arq.Sair();
        _servidor = null; RelayConfig.UrlSandbox = null;
        await Sessao.Conta.RecarregarDoDiscoAsync();
        Sessao.SandboxLimparDaConta();
        Insignias.FicharioDoApp.SandboxTrocarArte();
        if (Sessao.Conta.TemConta) Sessao.AbrirSala(null);
        Sessao.ConferirEmotes();
        Sessao.Avisar();
        var r = Ok();
        r["estava_ligado"] = saida != ArquivosDoSandbox.Saida.NaoEstavaLigado;
        r["conta_anterior_restaurada"] = saida == ArquivosDoSandbox.Saida.Restaurou;
        if (saida == ArquivosDoSandbox.Saida.DesligouSozinho) r["texto"] = "o login do aparelho já era de outro servidor: o sandbox se desligou e a conta dele não foi tocada";
        r["tem_conta"] = Sessao.Conta.TemConta;
        return r;
    }

    static async Task<bool> EsperarSalaAsync(int ms)
    {
        var fim = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < fim)
        {
            if (Sessao.Sala is { Connected: true }) return true;
            await Task.Delay(150);
        }
        return Sessao.Sala is { Connected: true };
    }

    // ---------------------------------------------------------------------------------------------------------------- estado e grupo

    /// <summary>
    /// O que o aparelho diz tocar pela transmissão do Cinema (o mesmo JSON do <c>filme_stream_quero</c>) e, ao lado, todos os decodificadores H.264 do sistema com o que o filtro usa
    /// (hardware ou não). Serve para ver por que um aparelho recebe "não toca no seu aparelho"; só lê, não muda nada.
    /// </summary>
    static JsonObject Capacidade(Context c)
    {
        var h264 = new JsonArray();
        foreach (var info in new Android.Media.MediaCodecList(Android.Media.MediaCodecListKind.RegularCodecs).GetCodecInfos() ?? Array.Empty<Android.Media.MediaCodecInfo>())
        {
            if (info.IsEncoder || !(info.GetSupportedTypes() ?? Array.Empty<string>()).Any(t => t.Equals("video/avc", StringComparison.OrdinalIgnoreCase))) continue;
            var o = new JsonObject { ["nome"] = info.Name };
#pragma warning disable CA1416
            if (OperatingSystem.IsAndroidVersionAtLeast(29)) { o["hardware"] = info.IsHardwareAccelerated; o["so_software"] = info.IsSoftwareOnly; }
#pragma warning restore CA1416
            h264.Add(o);
        }
        return new JsonObject { ["ok"] = true, ["api"] = (int)Android.OS.Build.VERSION.SdkInt, ["capacidade"] = CapacidadeAparelho.Json(c), ["decodificadores_h264"] = h264 };
    }

    static JsonObject Estado()
    {
        var r = Ok();
        var conta = Sessao.Conta;
        r["sandbox"] = _servidor != null;
        r["servidor"] = conta.Servidor;
        r["conta"] = new JsonObject
        {
            ["tem"] = conta.TemConta, ["id"] = conta.ContaId, ["nome"] = conta.Nome,
            ["grupos"] = new JsonArray(conta.Grupos.Select(g => (JsonNode)new JsonObject { ["id"] = g.Id, ["nome"] = g.Nome }).ToArray()),
        };
        r["sala"] = Sessao.SandboxSala();
        r["lives"] = new JsonArray(Sessao.Lives.Select(l => (JsonNode)new JsonObject { ["nome"] = l.Pessoa.Nick, ["grupo"] = l.GrupoId, ["stream"] = l.Pessoa.Live!.StreamId }).ToArray());
        r["foto"] = new JsonObject { ["tem"] = Sessao.TemFoto, ["estado"] = Sessao.EstadoDaFoto };
        var filme = FilmeActivity.SandboxAtual();
        var cinema = new JsonObject { ["filme"] = filme?.SandboxEstado() ?? new JsonObject { ["aberto"] = false } };
        var anuncios = new JsonArray();
        foreach (var a in CinemaSala.Anuncios())
            anuncios.Add((JsonNode)new JsonObject
            {
                ["de"] = JsonSeguro.Texto(a["de"]), ["anfitriao"] = JsonSeguro.Texto(a["anfitriao"]), ["nome"] = JsonSeguro.Texto(a["nome"]),
                ["estado"] = JsonSeguro.Texto(a["estado"]), ["pos"] = JsonSeguro.Numero(a["pos"]) is double p && double.IsFinite(p) ? Math.Round(p, 2) : null,
                ["stream"] = a["stream"]?.DeepClone(), ["pessoas"] = a["pessoas"]?.DeepClone(),
            });
        cinema["anuncios"] = anuncios;
        r["cinema"] = cinema;
        r["live"] = EstadoDaLive();
        r["insignia"] = EstadoDaInsignia();
        r["outras_versoes"] = OutrasVersoesDoApp.EstadoParaSandbox();
        if (MainActivity.NaTelaDoSandbox?.SandboxFocoDosOutrosAparelhos is { } foco)
        {
            r["outras_versoes"]!["secao_na_tela"] = foco.NaTela;
            r["outras_versoes"]!["secao_com_foco"] = foco.ComFoco;
        }
        return r;
    }

    // ---------------------------------------------------------------------------------------------------------------- insígnia em tela cheia

    static JsonObject EstadoDaInsignia()
    {
        if (Ui.PalcoDaInsignia.DoSandbox is not { } aberta) return new JsonObject { ["tela"] = null };
        var (id, virada, posicao, total, naTela) = aberta.Estado();
        return new JsonObject
        {
            ["tela"] = aberta.Tela, ["id"] = id, ["virada"] = virada, ["posicao"] = posicao, ["total"] = total,
            ["na_tela"] = naTela == null ? null : new JsonArray([.. naTela.Select(v => (JsonNode)v)]),
            ["motor"] = aberta.Motor(),
        };
    }

    /// <summary><c>fichario_abrir [--es conta c-...]</c>, <c>fichario_estado</c> (web ou nativo, carregou, folha, ênfase e Ateliê) e <c>fichario_forcar --ez ligado true</c> (ignora a versão da WebView e a memória; <c>--ef densidade 3</c>, <c>--ei folga 1</c> e <c>--ei quadros 0</c> mudam o desenho da página).</summary>
    static async Task<JsonObject> FicharioAsync(string acao, string? conta, bool ligado)
    {
        if (MainActivity.NaTelaDoSandbox is not { } tela) return Falha("app_fechado", "O app não está aberto na tela: abra o Streemu DEV (o subcomando 'entrar' do script já abre) e repita.");
        if (acao == "fichario_forcar") tela.SandboxForcarFichario(ligado);
        else if (acao == "fichario_abrir")
        {
            if (tela.SandboxAbrirFichario(conta) is { } motivo) return Falha("nao_abriu", motivo);
            await Task.Delay(2500); // o tempo da página montar
        }
        var espera = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        tela.SandboxEstadoDoFichario(o => espera.TrySetResult(o));
        var estado = await Task.WhenAny(espera.Task, Task.Delay(4000)) == espera.Task ? espera.Task.Result : null;
        var saida = Ok();
        saida["fichario"] = estado;
        return saida;
    }

    /// <summary><c>fichario_ordem [--es ids a,b,c]</c>: com ids, arruma o próprio fichário pelo mesmo pedido da página (<c>fichario.ordem</c>) e espera o envio; sem ids, só lê. Devolve a ordem do aparelho, se está pendente e se a conta guarda (nulo = ainda não leu).</summary>
    static async Task<JsonObject> OrdemDoFicharioAsync(Context c, string? ids)
    {
        if (!Sessao.Conta.TemConta) return Falha("sem_conta", "Nenhuma conta: use entrar antes.");
        Insignias.FicharioDoApp.Garantir(c);
        var ordem = Insignias.FicharioDoApp.OrdemDaConta;
        static JsonArray Lista(IEnumerable<string> itens) => new(itens.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        JsonNode? naPagina = null;
        if (ids != null)
        {
            var ponte = new Insignias.PonteDoFichario(new Insignias.FonteDoFichario(c, null, new Ui.GavetaDePacotes()));
            var pedido = new JsonObject { ["v"] = 1, ["id"] = "sandbox", ["tipo"] = "fichario.ordem", ["dados"] = new JsonObject { ["ordem"] = Lista(ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) } };
            var resposta = JsonNode.Parse(await ponte.ResponderAsync(pedido.ToJsonString()) ?? "{}");
            if (resposta?["ok"]?.GetValue<bool>() != true) return Falha("recusado", JsonSeguro.Texto(resposta?["erro"]?["frase"]) ?? "O pedido não teve resposta.");
            naPagina = resposta["dados"]?["ordem"]?.DeepClone();
            for (int n = 0; n < 40 && ordem.Pendente && ordem.NaConta == true; n++) await Task.Delay(100);   // o primeiro envio sai na hora
        }
        var saida = Ok();
        saida["ordem"] = Lista(ordem.Local);
        saida["pendente"] = ordem.Pendente;
        saida["na_conta"] = ordem.NaConta;
        saida["na_pagina"] = naPagina;
        return saida;
    }

    /// <summary><c>insignia_abrir --es insignia X</c> (o "id" é do script), <c>insignia_revelar --es ids a,b,c</c>, e nas telas abertas <c>insignia_virar</c>, <c>insignia_proxima</c> e <c>insignia_todas</c>. Espera a animação antes de responder.</summary>
    static async Task<JsonObject> InsigniaAsync(string acao, string? id, string? ids)
    {
        if (MainActivity.NaTelaDoSandbox is not { } tela) return Falha("app_fechado", "O app não está aberto na tela: abra o Streemu DEV (o subcomando 'entrar' do script já abre) e repita.");
        if (acao == "insignia_abrir")
        {
            if (string.IsNullOrEmpty(id)) return Falha("sem_id", "Faltou --es insignia <id da insígnia>.");
            if (tela.SandboxAbrirInsignia(id) is { } motivo) return Falha("nao_abriu", motivo);
        }
        else if (acao == "insignia_revelar")
        {
            var lista = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lista.Length == 0) return Falha("sem_ids", "Faltou --es ids a,b,c.");
            if (tela.SandboxRevelar(lista) is { } motivo) return Falha("nao_abriu", motivo);
        }
        else
        {
            if (Ui.PalcoDaInsignia.DoSandbox is not { } aberta) return Falha("sem_insignia", "Nenhuma insígnia na tela (use insignia_revelar).");
            var feito = acao == "insignia_virar" ? aberta.Virar : acao == "insignia_proxima" ? aberta.Proxima : aberta.Todas;
            if (feito?.Invoke() != true) return Falha("agora_nao", "Não dá para fazer isso agora (veja insignia no estado: virar só de costas, próxima só de frente, todas com 2 ou mais de costas).");
        }
        await Task.Delay(900);   // a virada e a cascata acabam antes de dizer onde a insígnia está
        return Estado();
    }

    static async Task<JsonObject> TrocarGrupoAsync(string? grupo)
    {
        if (string.IsNullOrEmpty(grupo)) return Falha("sem_grupo", "Faltou --es grupo <id>.");
        if (!Sessao.Conta.TemConta) return Falha("sem_conta", "Nenhuma conta: use entrar antes.");
        if (Sessao.Conta.Grupos.All(g => g.Id != grupo))
            return Falha("grupo_desconhecido", "A conta não está no grupo " + grupo + ". Grupos dela: " + string.Join(", ", Sessao.Conta.Grupos.Select(g => g.Id)));
        Sessao.AbrirSala(grupo);
        bool conectou = await EsperarSalaAsync(10_000);
        var r = Estado();
        if (!conectou) { r["ok"] = false; r["erro"] = "sala_nao_conectou"; r["texto"] = "A sala do grupo não conectou em 10 s (veja sala.status)."; }
        return r;
    }

    // ---------------------------------------------------------------------------------------------------------------- foto da conta (spec 058)

    static async Task<JsonObject> FotoDefinirAsync(string? arquivo)
    {
        if (string.IsNullOrEmpty(arquivo)) return Falha("sem_arquivo", "Faltou --es arquivo <caminho dentro do aparelho> (subcomando 'arquivo' do script).");
        if (!Sessao.Conta.TemConta) return Falha("sem_conta", "Nenhuma conta: use entrar antes.");
        var r = await Sessao.EnviarFoto(Streemu.Proto.Avatares.PreparadorDeFoto.Preparar(File.ReadAllBytes(arquivo)));
        return r.Ok ? Resposta(r) : Falha("foto_nao_enviada", r.Texto ?? "");
    }

    static async Task<JsonObject> FotoRemoverAsync()
    {
        var r = await Sessao.RemoverFotoAsync();
        return r.Ok ? Resposta(r) : Falha("foto_nao_removida", r.Texto ?? "");
    }

    /// <summary>Só a situação: o id da foto é a permissão de abri-la e não vai para o logcat.</summary>
    static JsonObject Resposta(ResultadoFoto foto)
    {
        var r = Estado();
        r["situacao"] = foto.Situacao.ToString();
        return r;
    }

    // ---------------------------------------------------------------------------------------------------------------- cinema

    static async Task<JsonObject> CinemaAnfitriaoAsync(Context c, string? arquivo)
    {
        if (string.IsNullOrEmpty(arquivo)) return Falha("sem_arquivo", "Faltou --es arquivo <caminho dentro do aparelho>. O app só lê a própria pasta (use o subcomando 'arquivo' do script).");
        if (Sessao.Sala is not { Connected: true }) return Falha("sem_sala", "A sala do grupo não está conectada.");
        if (FilmeActivity.AnfitriaoAberto) return Falha("ja_anfitriao", "Já há uma sessão de Cinema como anfitrião neste aparelho (cinema_sair).");
        string id;
        try
        {
            using var fs = new FileStream(arquivo, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            id = Streemu.Filme.Identidade.De(fs);
        }
        catch (Exception e) { return Falha("arquivo_ilegivel", "Não consegui ler " + arquivo + ": " + e.Message); }
        string nome = Path.GetFileName(arquivo), titulo = Path.GetFileNameWithoutExtension(nome), ext = Path.GetExtension(nome);
        var uri = Android.Net.Uri.FromFile(new Java.IO.File(arquivo))!;
        try { if (!FilmeActivity.SandboxAbrirComoAnfitriao(c, uri, id, titulo.Length > 0 ? titulo : nome, ext)) return Falha("ja_anfitriao", "Já há uma sessão de Cinema como anfitrião."); }
        catch (Exception e) { return Falha("nao_abriu", "O Android não deixou abrir a tela do filme: " + e.Message); }
        return await EsperarFilmeAsync(20_000);
    }

    static async Task<JsonObject> CinemaAssistirAsync(Context c, string? anfitriao)
    {
        if (Sessao.Sala is not { Connected: true }) return Falha("sem_sala", "A sala do grupo não está conectada.");
        if (FilmeActivity.SandboxAtual() != null) return Falha("filme_aberto", "Já há uma tela de filme aberta (cinema_sair).");
        var anuncios = CinemaSala.Anuncios();
        var alvo = anuncios.FirstOrDefault(a => anfitriao == null || JsonSeguro.Texto(a["de"]) == anfitriao
            || string.Equals(JsonSeguro.Texto(a["anfitriao"]), anfitriao, StringComparison.OrdinalIgnoreCase));
        if (alvo == null) return Falha("sem_sessao", anuncios.Count == 0 ? "Nenhuma sessão de Cinema aberta no grupo." : "Nenhuma sessão desse anfitrião (veja cinema.anuncios no estado).");
        try { c.StartActivity(FilmeActivity.IntentDeTransmissao(c, alvo).AddFlags(ActivityFlags.NewTask)); }
        catch (Exception e) { return Falha("nao_abriu", "O Android não deixou abrir a tela do filme: " + e.Message); }
        return await EsperarFilmeAsync(25_000);
    }

    /// <summary>Espera a tela do filme abrir a sessão (ou dizer por que não abriu) e devolve o estado.</summary>
    static async Task<JsonObject> EsperarFilmeAsync(int ms)
    {
        var fim = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < fim)
        {
            if (FilmeActivity.SandboxAtual()?.SandboxEstado() is { } e && e["sessao"]?.GetValue<bool>() == true) break;
            await Task.Delay(200);
        }
        var r = Estado();
        bool sessao = r["cinema"]?["filme"]?["sessao"]?.GetValue<bool>() == true;
        if (!sessao) { r["ok"] = false; r["erro"] = "filme_sem_sessao"; r["texto"] = "A tela do filme abriu mas a sessão não começou em " + ms / 1000 + " s (veja cinema.filme.fase)."; }
        return r;
    }

    static JsonObject ComandoDeCinema(string acao, int segundos)
    {
        var tela = FilmeActivity.SandboxAtual();
        if (tela == null) return Falha("sem_filme", "Nenhuma tela de filme aberta.");
        if (acao == "cinema_sair") { tela.SandboxFechar(); return Ok(); }
        if (tela.SandboxComando(acao, segundos) is { } motivo) return Falha("comando_recusado", motivo);
        return Ok();
    }
}
#endif
