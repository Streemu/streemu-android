using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Android.Content;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto;

/// <summary>
/// A camada essencial da telemetria (spec 018, D12, D20, D38; o mesmo corpo do app Windows em app/Streemu/Telemetria/Envio.cs): o app abriu, a live que começou ou acabou, a
/// feature usada e a falha grave (só o tipo) viram contagem no servidor, por <c>POST /telemetria/essencial</c> (relay/telemetria.js, <c>validarEssencial</c>) com o Bearer da conta.
/// O corpo tem só <c>v, versao, canal, plataforma, eventos</c> (lista branca: um campo a mais e o servidor recusa tudo): sem IP, sem nome do aparelho, sem id de dispositivo ou de sessão,
/// sem hora, sem jogo nem nome de amigo, e o token só vai no cabeçalho.
/// <para>
/// Segue o mesmo botão do diagnóstico (<see cref="Telemetria.Ligado"/>): desligado, nada é anotado nem enviado (é o que o aviso do Mais promete). Leve: eventos raros, uma fila
/// pequena, UM timer de disparo único (20 s depois do primeiro evento, para juntar o que vier) e o envio assíncrono no pool; nada no laço de mídia. Falha nunca aparece para a
/// pessoa nem trava a tela: a fila fica guardada nas preferências e tenta de novo com espera crescente (30 s até 10 min); lote recusado pelo servidor (400/413) é descartado.
/// </para>
/// </summary>
static class TelemetriaEssencial
{
    const int FilaMax = 100, EventosPorPedido = 20, CorpoMax = 4096;
    static readonly TimeSpan Espera = TimeSpan.FromSeconds(20);
    const string ChavePrefs = "essencial_pendente";

    sealed record Item(string Evento, string? Detalhe, int? Valor);

    static readonly object _g = new();
    static readonly List<Item> _fila = new();
    static readonly SemaphoreSlim _voo = new(1, 1);
    static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    static ISharedPreferences? _prefs;
    static Func<bool, Task<string?>>? _token;
    static Func<string?>? _servidor;
    static Timer? _timer;
    static int _falhas;
    static bool _renovar;
    /// <summary>Início (TickCount64) de cada live em curso, pela chave "papel|ligação": o fim leva os segundos como <c>valor</c>.</summary>
    static readonly Dictionary<string, long> _lives = new();

    public static void Iniciar(ISharedPreferences prefs, Func<bool, Task<string?>> token, Func<string?> servidor)
    {
        _prefs = prefs; _token = token; _servidor = servidor;
        try
        {
            // o que ficou de antes (um crash, o app fechado sem rede): sobe agora
            if (JsonNode.Parse(prefs.GetString(ChavePrefs, null) ?? "[]") is JsonArray a)
                lock (_g)
                    foreach (var n in a)
                        if (n is JsonObject o && o["e"]?.GetValue<string>() is { } e && Valido(e, o["d"]?.GetValue<string>()))
                            _fila.Add(new(e, o["d"]?.GetValue<string>(), o["v"]?.GetValue<int?>()));
            if (_fila.Count > 0) Agendar(Espera);
        }
        catch { /* preferências estragadas: começa vazia */ }
    }

    /// <summary>A mesma lista fechada do Worker (<c>EVENTOS_ESSENCIAIS</c>) e do Windows (<c>Envio.EventoEssencialValido</c>).</summary>
    static bool Valido(string evento, string? detalhe) => evento switch
    {
        "app_abriu" or "app_fechou" or "feature_sala" or "feature_filme" or "feature_arquivo" => detalhe == null,
        "live_comecou" or "live_acabou" => detalhe is "transmite" or "assiste",
        "falha_grave" => detalhe != null && detalhe.Length is >= 1 and <= 32 && detalhe.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'),
        _ => false,
    };

    /// <summary>Anota um evento; sobe sozinho em ~20 s. Nunca lança.</summary>
    public static void Anotar(string evento, string? detalhe = null, int? valor = null, bool sincrono = false)
    {
        try
        {
            if (_prefs == null || !Telemetria.Ligado || !Valido(evento, detalhe)) return;
            lock (_g)
            {
                if (_fila.Count >= FilaMax) _fila.RemoveAt(0);   // sem conta por muito tempo: o mais velho sai
                _fila.Add(new(evento, detalhe, valor is < 0 ? 0 : valor is > 10_000_000 ? 10_000_000 : valor));
                Guardar(sincrono);
            }
            if (_falhas == 0) Agendar(Espera);   // em espera de falha, o timer já tem a hora certa
        }
        catch { }
    }

    /// <summary>
    /// Os eventos <c>live</c> e <c>live_fim</c> que o app já grava no diagnóstico viram <c>live_comecou</c> e <c>live_acabou</c>: quem assiste conta uma por peça (multistream); quem transmite,
    /// uma por live (o <c>live_fim</c> de cada espectador, com <c>ligacao</c> própria, não conta: o do fim da live é o de <c>ligacao</c> "propria"). Só o papel entra; nada do resto.
    /// </summary>
    public static void DaLive(string tipo, JsonObject? campos)
    {
        try
        {
            string? papel = campos?["papel"]?.GetValue<string>(), ligacao = campos?["ligacao"]?.GetValue<string>();
            if (tipo == "live")
            {
                if (papel is not ("assiste" or "transmite")) return;
                lock (_g) _lives[papel + "|" + (papel == "transmite" ? "" : ligacao)] = Environment.TickCount64;
                Anotar("live_comecou", papel);
                return;
            }
            if (papel == null && ligacao == "propria") papel = "transmite";   // o fim da minha live (Anfitriao.Parar)
            else if (papel != "assiste") return;
            string chave = papel + "|" + (papel == "transmite" ? "" : ligacao);
            long ini;
            lock (_g) { if (!_lives.Remove(chave, out ini)) return; }   // não contou o começo: não conta o fim
            Anotar("live_acabou", papel, (int)Math.Min(10_000_000, (Environment.TickCount64 - ini) / 1000));
        }
        catch { }
    }

    /// <summary>Tenta subir já (o app está saindo): sem esperar os 20 s.</summary>
    public static void EnviarJa() => Agendar(TimeSpan.Zero);

    static void Guardar(bool sincrono = false)
    {
        var a = new JsonArray(_fila.Select(i => (JsonNode)new JsonObject { ["e"] = i.Evento, ["d"] = i.Detalhe, ["v"] = i.Valor }).ToArray());
        var ed = _prefs?.Edit()!.PutString(ChavePrefs, a.ToJsonString())!;
        if (sincrono) ed.Commit(); else ed.Apply();   // no crash o processo morre já: Apply (assíncrono) perderia a fila
    }

    static void Agendar(TimeSpan quando)
    {
        lock (_g)
        {
            if (_fila.Count == 0) return;
            if (_timer == null) _timer = new Timer(_ => _ = Task.Run(Rodada), null, quando, Timeout.InfiniteTimeSpan);
            else _timer.Change(quando, Timeout.InfiniteTimeSpan);
        }
    }

    static async Task Rodada()
    {
        if (!await _voo.WaitAsync(0)) return;
        try
        {
            if (!Telemetria.Ligado) { lock (_g) { _fila.Clear(); Guardar(); } return; }   // desligado depois de anotar: nada sobe
            for (int volta = 0; volta < 5; volta++)
            {
                List<Item> usados = new();
                var itens = new List<(Item Primeiro, int N)>();
                lock (_g)
                {
                    if (_fila.Count == 0) return;
                    foreach (var e in _fila)
                    {
                        int i = e.Valor == null ? itens.FindIndex(x => x.Primeiro.Valor == null && x.Primeiro.Evento == e.Evento && x.Primeiro.Detalhe == e.Detalhe && x.N < 100) : -1;
                        if (i >= 0) itens[i] = (itens[i].Primeiro, itens[i].N + 1);
                        else if (itens.Count < EventosPorPedido) itens.Add((e, 1));
                        else continue;   // fica para o próximo pedido
                        usados.Add(e);
                    }
                }
                string? servidor = _servidor?.Invoke();
                string? token = null;
                try { token = servidor == null || _token == null ? null : await _token(_renovar); } catch { }
                _renovar = false;
                if (token == null || servidor == null) { Falhou(); return; }   // sem conta ou sem token: guarda para depois do login
                var corpo = new JsonObject
                {
                    ["v"] = 1, ["versao"] = Telemetria.Versao, ["canal"] = Telemetria.Canal, ["plataforma"] = "android",
                    ["eventos"] = new JsonArray(itens.Select(x =>
                    {
                        var o = new JsonObject { ["evento"] = x.Primeiro.Evento };
                        if (x.Primeiro.Detalhe != null) o["detalhe"] = x.Primeiro.Detalhe;
                        if (x.Primeiro.Valor != null) o["valor"] = x.Primeiro.Valor;
                        if (x.N > 1) o["n"] = x.N;
                        return (JsonNode)o;
                    }).ToArray()),
                };
                string json = corpo.ToJsonString();
                if (Encoding.UTF8.GetByteCount(json) > CorpoMax) { Descartar(usados); continue; }   // não acontece com 20 eventos curtos; se acontecer, não trava a fila
                using var req = new HttpRequestMessage(HttpMethod.Post, servidor.TrimEnd('/') + "/telemetria/essencial") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                HttpStatusCode status;
                // o Android não tem o Send síncrono (PlatformNotSupported): SendAsync
                try { using var resp = await _http.SendAsync(req); status = resp.StatusCode; }
                catch { Falhou(); return; }
                if ((int)status is >= 200 and < 300) { Descartar(usados); _falhas = 0; continue; }
                if (status is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge)
                {
                    Descartar(usados);   // o servidor não vai aceitar nunca esse lote
                    LogApp.Info($"[telemetria] o servidor não aceitou {usados.Count} contagem(ns) de uso ({(int)status}); descartei esse lote.");
                    continue;
                }
                if (status == HttpStatusCode.Unauthorized) _renovar = true;
                Falhou();
                return;
            }
            Agendar(TimeSpan.FromSeconds(1));   // sobrou fila além de 5 pedidos
        }
        catch { }
        finally { _voo.Release(); }
    }

    static void Descartar(List<Item> usados)
    {
        lock (_g) { foreach (var e in usados) _fila.Remove(e); Guardar(); }
    }

    /// <summary>Espera crescente (30 s, 1, 2, 4... até 10 min); a fila fica no celular.</summary>
    static void Falhou()
    {
        _falhas = Math.Min(_falhas + 1, 6);
        Agendar(TimeSpan.FromSeconds(Math.Min(600, 30 * Math.Pow(2, _falhas - 1))));
    }
}
