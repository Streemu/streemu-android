using Android.OS;
using Streemu.Emotes;
using Streemu.Net;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto;

/// <summary>
/// Os emotes dos meus grupos no celular (spec 061, E7): as listas do servidor (<see cref="EmotesDosGrupos"/>, o mesmo arquivo do Windows) guardadas no disco, ligadas
/// ao <see cref="ServicoDeEmotes"/>, ao aviso da sala e à conta. As ações (enviar, renomear, remover) moram aqui, e não na tela, para o resultado não se perder
/// quando a pessoa sai dela. Nome de emote nunca vai a log.
/// </summary>
static partial class Sessao
{
    static EmotesDosGrupos? _listas;
    static GuardaDosGrupos? _guarda;
    static string? _contaDasListas, _gruposDasListas;
    static readonly object _travaListas = new();
    static readonly VezDeGravar _vezDosEmotes = new();   // uma troca de conta larga o que a de antes ainda ia gravar
    static GroupRoom? _salaDaVolta;
    static VoltaDaSala _volta = new();
    static bool _salaLida;
    static readonly Dictionary<string, IReadOnlyDictionary<string, string>> _nomesDosGrupos = new(StringComparer.Ordinal);

    /// <summary>Uma lista chegou, mudou ou sumiu, ou os nomes de um grupo chegaram. Sempre na thread da tela.</summary>
    public static event Action? EmotesDosGruposMudaram;

    static string PastaDasListas => System.IO.Path.Combine(_app!.CacheDir!.AbsolutePath, "emotes-grupos");

    public static EmotesDeUmGrupo? EmotesDoGrupo(string grupoId) => _listas?.Achar(grupoId);

    public static IReadOnlyList<EmotesDeUmGrupo> EmotesDeTodosOsGrupos => _listas?.Estado ?? [];

    /// <summary>
    /// Depois do login, ao abrir e quando a lista de grupos muda: lê os grupos novos e esquece (também no disco) os de que saí. Sem conta, nada de grupo nenhum fica.
    /// </summary>
    public static void SincronizarEmotesDosGrupos()
    {
        if (!Iniciada) return;
        if (!Conta.TemConta || Conta.ContaId is not { } conta) { EsquecerEmotesDosGrupos(); return; }
        var meus = Conta.Grupos.Select(g => (g.Id, g.Nome)).ToList();
        string marca = string.Join('\n', meus.Select(g => g.Id + " " + g.Nome));
        EmotesDosGrupos listas;
        GuardaDosGrupos guarda;
        lock (_travaListas)
        {
            if (_listas == null || _contaDasListas != conta) Nascer(conta);
            else if (marca == _gruposDasListas) return;
            (listas, guarda, _gruposDasListas) = (_listas!, _guarda!, marca);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var saem = listas.Estado.Where(g => meus.All(m => m.Id != g.Grupo)).ToList();
                guarda.Manter(meus.Select(g => g.Id));
                await listas.DefinirAsync(meus);
                foreach (var g in saem) ApagarImagens(g.Lista);
                // o que saiu do disco é conferido no servidor logo em seguida
                await Task.WhenAll(meus.Where(g => guarda.VeioDoDisco(g.Id)).Select(g => listas.LerAsync(g.Id)));
            }
            catch (Exception e) { LogApp.Info("[emotes] as listas dos grupos: " + e.GetType().Name); }
        });
    }

    static void Nascer(string conta)
    {
        _listas?.Limpar();
        _nomesDosGrupos.Clear();
        var guarda = new GuardaDosGrupos(PastaDasListas, conta);
        var daConta = Conta;
        daConta.CriarHandlerDeEmotes = NovoHandlerDeEmotes;
        var listas = new EmotesDosGrupos(guarda.Leitor(daConta.LerEmotesAsync), LogApp.Info);
        int vez = _vezDosEmotes.Nova();
        bool Gravar() => _vezDosEmotes.Gravar(vez, () => ServicoDosEmotes.DefinirGrupos(listas.ParaOServico()));
        listas.Mudou += () => { if (Gravar()) NaTela(() => EmotesDosGruposMudaram?.Invoke()); };
        _ = Task.Run(Gravar);   // conta trocada: o que era da antiga sai, mesmo que a nova não tenha grupo nenhum
        (_listas, _guarda, _contaDasListas) = (listas, guarda, conta);
    }

    static void EsquecerEmotesDosGrupos()
    {
        bool tinha;
        lock (_travaListas)
        {
            tinha = _listas != null;
            (_listas, _guarda, _contaDasListas, _gruposDasListas) = (null, null, null, null);
            _nomesDosGrupos.Clear();
        }
        // a conta pode ter sido encerrada com o app fechado: o que ficou no disco sai mesmo sem lista na memória
        string listas = PastaDasListas;
        if (!tinha && !Directory.Exists(listas)) return;
        var servico = ServicoDosEmotes;
        string imagens = System.IO.Path.Combine(_app!.CacheDir!.AbsolutePath, "emotes");
        int vez = _vezDosEmotes.Nova();
        _ = Task.Run(() =>
        {
            _vezDosEmotes.Gravar(vez, () => servico.DefinirGrupos([]));
            GuardaDosGrupos.ApagarTudo(listas);
            GuardaDosGrupos.ApagarTudo(imagens);   // as imagens de grupo moram junto das globais; as globais voltam a ser baixadas
        });
        if (tinha) NaTela(() => EmotesDosGruposMudaram?.Invoke());
    }

    /// <summary>As imagens dos emotes de um grupo de que saí.</summary>
    static void ApagarImagens(ListaDoGrupo? lista)
    {
        if (lista == null || _app is not { } app) return;
        foreach (var e in lista.Emotes)
            foreach (ParteDoEmote parte in Enum.GetValues<ParteDoEmote>())
                try { File.Delete(System.IO.Path.Combine(app.CacheDir!.AbsolutePath, "emotes", $"{e.Id}.{RegrasDeEmotes.NomeDaParte(parte)}")); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    static void NaTela(Action a) => (_tela ??= new Handler(Looper.MainLooper!)).Post(a);

    /// <summary>A sala avisou, reconectou, ou a tela do grupo abriu: relê só aquele grupo.</summary>
    public static void RelerEmotesDoGrupo(string grupoId) => _ = _listas?.LerAsync(grupoId);

    /// <summary>O app voltou para a frente.</summary>
    public static void RelerEmotesDosGrupos() => _ = _listas?.LerTodosAsync();

    static void TiqueDosGrupos() => _listas?.Tique();

    /// <summary>
    /// Da mudança da sala: o que mudou enquanto ela estava fora chega agora. Relê quando volta de uma queda e também na primeira conexão de cada sala: no celular só o
    /// grupo aberto tem sala, então o aviso dos outros grupos não chegava.
    /// </summary>
    static void AoLigarASala(GroupRoom? sala)
    {
        if (sala == null) return;
        if (!ReferenceEquals(sala, _salaDaVolta)) (_salaDaVolta, _volta, _salaLida) = (sala, new VoltaDaSala(), false);
        bool ligada = sala.Connected, voltou = _volta.Voltou(ligada);
        if (!voltou && !(ligada && !_salaLida)) return;
        _salaLida = true;
        RelerEmotesDoGrupo(sala.GrupoId);
    }

    // ------------------------------------------------------------------ nomes de quem enviou

    /// <summary>conta → apelido, se os detalhes do grupo já chegaram (a sala aberta serve). Nulo = não se sabe.</summary>
    public static string? NomeNoGrupo(string grupoId, string conta)
    {
        if (Sala is { } sala && sala.GrupoId == grupoId)
        {
            if (sala.Members.FirstOrDefault(m => m.Id == conta) is { } m) return m.Nick;
            if (sala.Ausentes.FirstOrDefault(a => a.Id == conta) is { } a) return a.Nick;
        }
        lock (_travaListas) return _nomesDosGrupos.GetValueOrDefault(grupoId)?.GetValueOrDefault(conta);
    }

    /// <summary>Pede os nomes do grupo (só o dono precisa: é quem vê quem enviou).</summary>
    public static async Task PedirNomesDoGrupoAsync(string grupoId)
    {
        if (!Conta.TemConta) return;
        if (await Task.Run(() => Conta.NomesDoGrupoAsync(grupoId)) is not { } nomes) return;
        lock (_travaListas) _nomesDosGrupos[grupoId] = nomes;
        NaTela(() => EmotesDosGruposMudaram?.Invoke());
    }

    // ------------------------------------------------------------------ ações

    /// <summary>Envia as partes. Com sucesso o emote aparece já, sem esperar a releitura. Cada envio leva as suas próprias partes.</summary>
    public static async Task<ResultadoEmote> EnviarEmoteAsync(string grupoId, string nome, PartesDoEmote p)
    {
        var (listas, conta, servico) = (_listas, Conta, ServicoDosEmotes);
        if (RegrasDoGrupoDeEmotes.ConferirEnvio(nome, p.Quadros, p.Ms, p.G, p.P, p.Ga, p.Pa) is { } torto) return new(false, torto, RegrasDoGrupoDeEmotes.Frase(torto));
        var r = await Task.Run(() => conta.EnviarEmoteAsync(grupoId, nome, p.Ms, p.G, p.P, p.Ga, p.Pa));
        if (r.Ok && Streemu.Util.JsonSeguro.Texto(r.Corpo?["id"]) is { } id && RegrasDeEmotes.IdValido(id))
        {
            servico.Semear(id, ParteDoEmote.G, p.G, 0);
            servico.Semear(id, ParteDoEmote.P, p.P, 0);
            if (p.Ga != null && p.Pa != null) { servico.Semear(id, ParteDoEmote.Ga, p.Ga, p.Quadros); servico.Semear(id, ParteDoEmote.Pa, p.Pa, p.Quadros); }
            var novo = new EmoteDoGrupo(new Emote(nome, id, EstadoDoEmote.Ativo, p.Quadros > 1 ? p.Quadros : 0, p.Quadros > 1 ? p.Ms : 0, grupoId), Meu: true, conta.ContaId,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Novo: false);
            // o servidor já aceitou: entra na lista sem ficar pendente
            listas?.Trocar(grupoId, l => l with { Emotes = [.. l.Emotes.Where(e => e.Id != id), novo] })(true);
        }
        _ = listas?.LerAsync(grupoId);   // recusado por cheio ou por permissão: o que a tela sabe está velho
        return r;
    }

    public static async Task<ResultadoEmote> RenomearEmoteAsync(string grupoId, string id, string nome) =>
        await MudarAsync(grupoId, c => c.RenomearEmoteAsync(grupoId, id, nome),
            l => l with { Emotes = [.. l.Emotes.Select(e => e.Id == id ? e with { Emote = e.Emote with { Nome = nome } } : e)] });

    public static async Task<ResultadoEmote> RemoverEmoteAsync(string grupoId, string id) =>
        await MudarAsync(grupoId, c => c.RemoverEmoteAsync(grupoId, id), l => l with { Emotes = [.. l.Emotes.Where(e => e.Id != id)] });

    public static async Task<ResultadoEmote> SoEuAdicionoAsync(string grupoId, bool soEu) =>
        await MudarAsync(grupoId, c => c.PermissaoDosEmotesAsync(grupoId, !soEu), l => l with { Todos = !soEu });

    public static async Task<ResultadoEmote> PermitirAdicionarAsync(string grupoId, string conta, bool pode) =>
        await MudarAsync(grupoId, c => c.PermitirAdicionarAsync(grupoId, conta, pode),
            l => l with { Impedidos = pode ? [.. l.Impedidos.Where(i => i != conta)] : [.. l.Impedidos.Where(i => i != conta), conta] });

    public static async Task<ResultadoEmote> LiberarEmoteAsync(string grupoId, string id) => await MudarAsync(grupoId, c => c.LiberarEmoteAsync(grupoId, id), l => l);

    public static Task<ResultadoEmote> DenunciarEmoteAsync(string grupoId, string id, string categoria, string? texto)
    {
        var conta = Conta;
        conta.CriarHandlerDeEmotes ??= NovoHandlerDeEmotes;
        return Task.Run(() => conta.DenunciarEmoteAsync(grupoId, id, categoria, texto));
    }

    public static Task<IReadOnlyList<EmoteRemovido>?> EmotesRemovidosAsync(string grupoId) { var conta = Conta; return Task.Run(() => conta.EmotesRemovidosAsync(grupoId)); }

    public static Task<byte[]?> ImagemRemovidaAsync(string grupoId, string id) { var conta = Conta; return Task.Run(() => conta.ImagemRemovidaAsync(grupoId, id)); }

    /// <summary>O dono abriu os emotes: o ponto de novidade some aqui e no servidor.</summary>
    public static void MarcarEmotesVistos(string grupoId)
    {
        if (_listas is not { } listas || listas.Achar(grupoId)?.Lista is not { Dono: true, Novos: > 0 } lista) return;
        var conta = Conta;
        _ = Task.Run(async () =>
        {
            // só depois do "sim": sem rede, apagar e reacender o ponto pediria de novo sem parar
            if ((await conta.MarcarEmotesVistosAsync(grupoId, lista.Versao)).Ok)
                listas.Trocar(grupoId, l => l with { Emotes = [.. l.Emotes.Select(e => e with { Novo = false })] })(true);
        });
    }

    // a tela responde ao toque: a mudança aparece já e sai se o servidor recusar ou não responder (mesmo sem rede para reler)
    static async Task<ResultadoEmote> MudarAsync(string grupoId, Func<ContaLeve, Task<ResultadoEmote>> pedir, Func<ListaDoGrupo, ListaDoGrupo> como)
    {
        var (listas, conta) = (_listas, Conta);
        var encerrar = listas?.Trocar(grupoId, como);
        bool ok = false;
        try
        {
            var r = await Task.Run(() => pedir(conta));
            ok = r.Ok;
            return r;
        }
        finally
        {
            encerrar?.Invoke(ok);
            _ = listas?.LerAsync(grupoId);
        }
    }

    // ------------------------------------------------------------------ o que vale numa live

    static string? _grupoAssistido;
    static bool _assistindo;

    /// <summary>
    /// Assistindo, só valem os globais e os grupos em comum com quem transmite (spec 061, 4.1). No celular toda live vem da sala do grupo aberto, então o em comum que
    /// se conhece é ele. <paramref name="assistindo"/> falso = saiu do player.
    /// </summary>
    public static void AssistindoNoGrupo(bool assistindo, string? grupoId)
    {
        if (_assistindo == assistindo && _grupoAssistido == grupoId) return;
        (_assistindo, _grupoAssistido) = (assistindo, grupoId);
        NaTela(() => EmotesMudaram?.Invoke());
    }
}
