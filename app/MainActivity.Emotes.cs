using Android.Content;
using Android.Views;
using Android.Widget;
using Streemu.Emotes;
using Streemu.Net;
using Streemu.Proto.Filme;
using Streemu.Proto.Player;
using Streemu.Proto.Transmissao;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

/// <summary>
/// "Fulano adicionou :festa:" para o dono do grupo (spec 061, plano 3.4): um aviso curto no pé da tela, que leva aos emotes daquele grupo. Nunca por cima do jogo:
/// espera a live acabar, transmitindo ou assistindo. Com o app fechado não há aviso; o ponto no cartão do grupo conta a novidade.
/// </summary>
public partial class MainActivity
{
    const string ChaveAvisosDeEmotes = "emotes_avisos";
    const int AvisoDeEmotesMs = 8000;
    View? _avisoDeEmotes;
    readonly HashSet<string> _nomesPedidos = new(StringComparer.Ordinal);

    static bool EmLive() => Anfitriao.NoAr || PlayerActivity.Aberto || PecaDoPlayer.TemPecas() || FilmeActivity.TemTela();

    void AvisarEmotesNovos()
    {
        if (!_visivel || _raiz == null || !_mostrandoInicio || _avisoDeEmotes != null || EmLive()) return;
        var grupos = Sessao.EmotesDeTodosOsGrupos;
        var avisos = RegrasDoGrupoDeEmotes.Avisos(grupos.Select(g => g.Lista).OfType<ListaDoGrupo>(), Sessao.NomeNoGrupo, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var prefs = GetSharedPreferences("streemu", FileCreationMode.Private)!;
        var mostrados = prefs.GetStringSet(ChaveAvisosDeEmotes, null)?.ToHashSet(StringComparer.Ordinal) ?? [];
        var novos = TelaDosEmotes.AvisosNovos(avisos, mostrados);
        if (novos.Count == 0) return;
        var (aviso, chave) = novos[0];
        // os nomes de quem não está na sala aberta chegam dos detalhes do grupo: pede uma vez e mostra quando responderem
        if (_nomesPedidos.Add(aviso.Grupo)) { _ = NomesEAvisarAsync(aviso.Grupo); return; }
        // só os últimos ficam anotados
        prefs.Edit()!.PutStringSet(ChaveAvisosDeEmotes, mostrados.Append(chave).TakeLast(40).ToList())!.Apply();
        MostrarAvisoDeEmotes(aviso, grupos.FirstOrDefault(g => g.Grupo == aviso.Grupo)?.Nome ?? "");
    }

    async Task NomesEAvisarAsync(string grupo)
    {
        await Sessao.PedirNomesDoGrupoAsync(grupo);
        RunOnUiThread(AvisarEmotesNovos);
    }

    void MostrarAvisoDeEmotes(AvisoDeEmotes aviso, string grupo)
    {
        var faixa = Tema.Linha(this);
        faixa.Background = Tema.Tocavel(this, Tema.Cartao, 16, Tema.DestaqueSuave);
        faixa.SetPadding(Tema.Dp(this, 16), Tema.Dp(this, 8), Tema.Dp(this, 16), Tema.Dp(this, 8));
        faixa.SetMinimumHeight(Tema.Dp(this, 56));
        faixa.Elevation = Tema.Dp(this, 6);
        var textos = Tema.Coluna(this);
        textos.AddView(Tema.Texto(this, aviso.Texto, 15, negrito: true));
        if (grupo.Length > 0) textos.AddView(Tema.Texto(this, grupo, 13, Tema.TextoApagado));
        faixa.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        faixa.Clickable = faixa.Focusable = true;
        faixa.ContentDescription = $"{aviso.Texto} no grupo {grupo}. Toque para ver os emotes.";
        faixa.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        faixa.Click += (_, _) => { FecharAvisoDeEmotes(); EmotesDoGrupoActivity.Abrir(this, aviso.Grupo, grupo); };
        var lugar = new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, GravityFlags.Bottom);
        lugar.SetMargins(Tema.Dp(this, 12), 0, Tema.Dp(this, 12), Tema.Dp(this, 84));   // acima das abas
        _raiz.AddView(faixa, lugar);
        _avisoDeEmotes = faixa;
        faixa.PostDelayed(FecharAvisoDeEmotes, AvisoDeEmotesMs);
    }

    // a live acabou (transmissão ou player): espera um instante para as peças soltarem, e aí avisa
    void AvisarEmotesDepois()
    {
        if (_raiz == null) return;
        _raiz.RemoveCallbacks(AvisarEmotesNovos);
        _raiz.PostDelayed(AvisarEmotesNovos, 1500);
    }

    void FecharAvisoDeEmotes()
    {
        if (_avisoDeEmotes == null) return;
        _raiz.RemoveView(_avisoDeEmotes);
        _avisoDeEmotes = null;
    }

    void AoMudarEmotesDosGrupos()
    {
        MarcarRedesenho();   // a linha dos emotes no cartão do grupo
        AvisarEmotesNovos();
    }
}
