using Android.App;
using Android.Content;
using Android.OS;
using Streemu.Acompanhar;
using System.Text.Json.Nodes;
using Streemu.Net;
using Streemu.Proto.Filme;

namespace Streemu.Proto.Acompanhar;

/// <summary>
/// "Continuar assistindo" no celular (spec 038, seção 7): liga a regra de <see cref="AcompanharAmigos"/> à sala. Só age com o app aberto na frente,
/// a tela ligada e destravada, e sem chamada (A1 e A7); em segundo plano o celular não mantém a sala aberta (spec 030, D3). Vale amigo de qualquer grupo. A regra decide; quem
/// abre o player é a <c>MainActivity</c>, que recebe a ação por <see cref="Acao"/>.
/// Ex.: <c>ServicoDeAcompanhar.Olhar(Sessao.Todas, Sessao.TelaVisivel)</c> a cada mudança de uma sala e a cada segundo com a tela na frente.
/// </summary>
static class ServicoDeAcompanhar
{
    static AcompanharAmigos? _regra;
    static Context? _app;
    static readonly object _gate = new();
    /// <summary>A regra não tem trava própria, e quem a chama é a tela (a cada segundo) e as salas de todos os grupos.</summary>
    static readonly object _travaDaRegra = new();
    static readonly HashSet<string> _assistindo = new();
    /// <summary>Anfitrião → quantas telas de filme dele estão abertas. Conta, e não só marca: na volta a tela nova abre antes de a velha fechar.</summary>
    static readonly Dictionary<string, int> _assistindoFilme = new();
    static readonly HashSet<string> _esperasAnunciadas = new();

    /// <summary>A regra quis fazer algo: entrar na live, avisar que há live aberta, ou parar de esperar. Vem da thread de quem chamou <see cref="Olhar"/>.</summary>
    public static event Action<AcaoAcompanhar>? Acao;
    /// <summary>Uma espera começou (o amigo fechou a live que eu assistia): o texto é o aviso para a pessoa.</summary>
    public static event Action<string>? EsperaComecou;

    public static void Iniciar(Context c)
    {
        _app = c.ApplicationContext;
        EstadoDeAcompanhar.Carregar(c);
        _regra = new AcompanharAmigos(() => DateTime.Now, EstadoDeAcompanhar.Amigos, () => EstadoDeAcompanhar.PrazoPadraoMinutos);
    }

    /// <summary>O player abriu (ou fechou) a live deste amigo: a regra só começa a esperar um amigo que eu estava assistindo.</summary>
    public static void AssistindoMudou(string amigoId, bool assistindo)
    {
        lock (_gate) { if (assistindo) _assistindo.Add(amigoId); else _assistindo.Remove(amigoId); }
    }

    /// <summary>A live deste amigo acabou em <paramref name="desde"/>: voltar sozinho ainda vale (ele está marcado e o prazo não passou)?</summary>
    public static bool PrazoVale(string amigoId, DateTime desde)
    {
        if (!EstadoDeAcompanhar.Amigos.TryGetValue(amigoId, out int minutos)) return false;
        if (minutos < 0) minutos = EstadoDeAcompanhar.PrazoPadraoMinutos;
        return minutos == 0 || DateTime.Now - desde <= TimeSpan.FromMinutes(minutos);
    }

    /// <summary>A frase sob o aviso "a live terminou", se o amigo está marcado; vazio se não.</summary>
    public static string TextoDaVolta(string amigoId)
    {
        if (!EstadoDeAcompanhar.Amigos.TryGetValue(amigoId, out int minutos)) return "";
        if (minutos < 0) minutos = EstadoDeAcompanhar.PrazoPadraoMinutos;
        return minutos == 0 ? "Continuar assistindo: volto sozinho quando ele abrir outra live." : $"Continuar assistindo: volto sozinho se ele abrir outra live em até {minutos} min.";
    }

    /// <summary>A tela do filme deste anfitrião abriu (ou fechou) em modo transmissão: conta como "estou assistindo" para a regra (spec 038, seção 8).</summary>
    public static void FilmeAssistindoMudou(string anfitriaoId, bool assistindo)
    {
        lock (_gate)
        {
            int n = _assistindoFilme.GetValueOrDefault(anfitriaoId) + (assistindo ? 1 : -1);
            if (n > 0) _assistindoFilme[anfitriaoId] = n; else _assistindoFilme.Remove(anfitriaoId);
        }
    }

    /// <summary>O anúncio do filme que este amigo abriu e TRANSMITE (C1: só esse entra sozinho; o anúncio expira em 20 s), ou nulo.</summary>
    public static JsonObject? FilmeTransmitido(string amigoId) =>
        CinemaSala.De(amigoId) is { } anuncio && anuncio["stream"] is JsonValue v && v.TryGetValue<bool>(out var transmite) && transmite ? anuncio : null;

    public static EsperaDoAmigo? EsperaDe(string amigoId) { lock (_travaDaRegra) return _regra?.EsperaDe(amigoId); }

    /// <summary>Botão "Parar de esperar", ou eu mesmo fechei a live dele: a marca continua, a espera acaba.</summary>
    public static void Parar(string amigoId) { lock (_travaDaRegra) _regra?.Parar(amigoId); }

    /// <summary>Marca (minutos) ou desmarca (nulo) um amigo. A regra lê a mesma lista do estado, então vale na hora; desmarcar também encerra a espera.</summary>
    public static void AmigoMarcado(string amigoId, int? minutos)
    {
        lock (_travaDaRegra)
        {
            EstadoDeAcompanhar.Definir(amigoId, minutos);
            if (minutos is null) _regra?.Parar(amigoId);
        }
    }

    public static void Olhar(ISala? sala, bool telaNaFrente)
    {
        if (_regra == null || sala is not { Connected: true } || EstadoDeAcompanhar.Amigos.Count == 0) return;
        HashSet<string> assistindo, filmes;
        lock (_gate) { assistindo = new HashSet<string>(_assistindo); filmes = new HashSet<string>(_assistindoFilme.Keys); }
        var vistos = sala.Friends.Select(m => VistaDoAmigo.De(m.Id, m.Live != null, FilmeTransmitido(m.Id) != null, assistindo.Contains(m.Id), filmes.Contains(m.Id))).ToList();
        bool posso = PossoEntrarSozinho(telaNaFrente, assistindo.Count + filmes.Count);
        IReadOnlyList<AcaoAcompanhar> acoes;
        lock (_travaDaRegra) acoes = _regra.Atualizar(vistos, posso, sala is SalaUnida todas ? todas.Incerto : null);
        foreach (var acao in acoes) Acao?.Invoke(acao);
        AnunciarEsperasNovas(sala);
    }

    /// <summary>App na frente, tela ligada e destravada, sem chamada e sem outra live aberta: só então entrar sozinho não toma o lugar de nada (A7).</summary>
    static bool PossoEntrarSozinho(bool telaNaFrente, int livesAbertas)
    {
        if (!telaNaFrente || livesAbertas > 0 || _app == null) return false;
        var energia = (PowerManager?)_app.GetSystemService(Context.PowerService);
        var tranca = (KeyguardManager?)_app.GetSystemService(Context.KeyguardService);
        var som = (Android.Media.AudioManager?)_app.GetSystemService(Context.AudioService);
        bool ligada = energia?.IsInteractive ?? false;
        bool destravada = !(tranca?.IsKeyguardLocked ?? true);
        bool semChamada = som == null || (som.Mode != Android.Media.Mode.InCall && som.Mode != Android.Media.Mode.InCommunication && som.Mode != Android.Media.Mode.Ringtone);
        return ligada && destravada && semChamada;
    }

    static void AnunciarEsperasNovas(ISala sala)
    {
        List<(string Id, EsperaDoAmigo Espera)> novas = new();
        lock (_travaDaRegra)
            foreach (var id in EstadoDeAcompanhar.Amigos.Keys.ToList())
            {
                if (_regra!.EsperaDe(id) is not { } e) _esperasAnunciadas.Remove(id);
                else if (_esperasAnunciadas.Add(id)) novas.Add((id, e));
            }
        foreach (var (id, espera) in novas)
        {
            string nome = sala.Find(id)?.Nick ?? "o amigo";
            string ate = espera.Ate is { } fim ? $"até {(int)Math.Round((fim - espera.Desde).TotalMinutes)} min" : "até ele voltar";
            EsperaComecou?.Invoke($"Esperando {nome} voltar ({ate}).");
        }
    }
}
