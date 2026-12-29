using Android.OS;
using Streemu.Net;
using Streemu.Proto.Filme;
using Streemu.Proto.Player;
using Streemu.Proto.Transmissao;
using Xamarin.Android.Net;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto;

/// <summary>
/// Os emotes do catálogo (spec 061, E4): o <see cref="ServicoDeEmotes"/> (o mesmo arquivo do Windows) ligado ao servidor da conta, à pasta de cache do app e ao ciclo das lives.
/// Sem conta, sem servidor ou com o catálogo em erro valem os embutidos, sem mensagem para a pessoa. O desenho e a decodificação ficam em Ui/ImagensDosEmotes.cs.
/// Dados móveis: a mesma regra das fotos (spec 058), que baixam quando precisam, seja qual for a rede.
/// </summary>
static partial class Sessao
{
    static readonly object _travaEmotes = new();
    static ServicoDeEmotes _emotes = new(null, null);
    static string? _servidorDosEmotes;
    static Handler? _tela;
    static int _avisoDeEmotesMarcado;
    // no celular, menos que no PC: os quadros já abertos ficam em outra memória (Ui/ImagensDosEmotes), e o disco devolve rápido o que sair daqui
    const long TetoDasGrandes = 8 << 20;

    public static ServicoDeEmotes ServicoDosEmotes => _emotes;
    /// <summary>Os globais e os dos grupos que valem agora: transmitindo ou fora de live, os meus; assistindo, o grupo em comum.</summary>
    public static ConjuntoDeEmotes Emotes => _assistindo && !Anfitriao.NoAr
        ? RegrasDoGrupoDeEmotes.DaLive(_emotes.Conjunto, _grupoAssistido is { } g ? [g] : [])
        : _emotes.Conjunto;
    /// <summary>O catálogo mudou ou uma imagem chegou. Sempre na thread da tela.</summary>
    public static event Action? EmotesMudaram;

    /// <summary>Ao abrir o app, ao voltar para a tela e a cada hora de uso (spec 061, 6.4). O primeiro pedido de um servidor novo lê o disco antes.</summary>
    public static void ConferirEmotes()
    {
        bool trocou = ServicoNovo();
        SincronizarEmotesDosGrupos();
        if (trocou) return;
        _emotes.Tique();
        TiqueDosGrupos();
    }

    /// <summary>Entrando numa live (assistindo ou transmitindo): relê o catálogo e, da rede, passa a sair só a parada pequena do que aparece.</summary>
    public static void EntrarEmLive()
    {
        _emotes.AoVivo = true;
        if (!ServicoNovo()) _ = _emotes.AtualizarAsync();
    }

    /// <summary>Do tique de uso (1 ou 5 s): se ainda há live, mantém o freio; sem live, o que ficou para depois é baixado. Em uso, relê de hora em hora.</summary>
    public static void PassoDosEmotes(bool emUso)
    {
        if (!Iniciada) return;
        _emotes.AoVivo = Anfitriao.NoAr || PlayerActivity.Aberto || PecaDoPlayer.TemPecas() || FilmeActivity.TemTela();
        if (emUso) { _emotes.Tique(); TiqueDosGrupos(); }
    }

    /// <summary>Troca o serviço quando o servidor muda (login, sandbox). Verdadeiro se trocou: aí a leitura já está a caminho.</summary>
    static bool ServicoNovo()
    {
        if (!Iniciada || _app is not { } app) return false;
        string? servidor = Conta.TemConta ? Conta.Servidor : null;
        ServicoDeEmotes velho, novo;
        lock (_travaEmotes)
        {
            if (servidor == _servidorDosEmotes) return false;
            velho = _emotes;
            _servidorDosEmotes = servidor;
            _emotes = novo = new ServicoDeEmotes(servidor, System.IO.Path.Combine(app.CacheDir!.AbsolutePath, "emotes"),
                handler: servidor == null ? null : NovoHandlerDeEmotes(), registro: LogApp.Info) { TetoDasGrandes = TetoDasGrandes };
            novo.AoVivo = velho.AoVivo;
            if (servidor != null && _listas is { } listas) novo.DefinirGrupos(listas.ParaOServico());
        }
        velho.Mudou -= AoMudarEmotes;
        velho.Dispose();
        novo.Mudou += AoMudarEmotes;
        _ = novo.IniciarAsync();
        AoMudarEmotes();
        return true;
    }

    /// <summary>
    /// O handler do próprio Android (confiança do sistema, proxy, a regra de http do build DEV), com prazo de socket: o dele é de 24 h e o cancelamento não interrompe a leitura
    /// do corpo, então um download parado prenderia a fila de imagens (e o catálogo, por onde o bloqueio chega).
    /// </summary>
    internal static HttpMessageHandler NovoHandlerDeEmotes() => new AndroidMessageHandler { ConnectTimeout = TimeSpan.FromSeconds(10), ReadTimeout = TimeSpan.FromSeconds(15) };

    // várias imagens chegam em rajada: a tela redesenha uma vez
    static void AoMudarEmotes()
    {
        if (Interlocked.Exchange(ref _avisoDeEmotesMarcado, 1) == 1) return;
        (_tela ??= new Handler(Looper.MainLooper!)).PostDelayed(() =>
        {
            Volatile.Write(ref _avisoDeEmotesMarcado, 0);
            EmotesMudaram?.Invoke();
        }, 50);
    }

#if DEBUG
    /// <summary>Só Debug (tela de demonstração): o serviço passa a ser o de um servidor de teste, ou fica só com os embutidos.</summary>
    internal static void TrocarEmotesDeTeste(ServicoDeEmotes novo)
    {
        ServicoDeEmotes velho;
        lock (_travaEmotes) { velho = _emotes; _emotes = novo; _servidorDosEmotes = Conta?.TemConta == true ? Conta.Servidor : null; }
        velho.Mudou -= AoMudarEmotes;
        velho.Dispose();
        novo.Mudou += AoMudarEmotes;
        AoMudarEmotes();
    }
#endif
}
