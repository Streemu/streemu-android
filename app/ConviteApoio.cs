using Android.Content;

namespace Streemu.Proto;

/// <summary>
/// O convite único para a tela Apoiar: um cartão no topo do Início, depois da quinta live assistida (≥ 60 s cada). Só aparece na volta do player,
/// depois de uma sessão longa e sem live acontecendo no grupo (e, se o app fechar antes de ele ser visto, volta na próxima visita calma ao Início). Conta como visto quando ficou inteiro na tela por 3 s (ou foi tocado). Contador e
/// "visto" ficam em SharedPreferences "streemu". Quem já abriu a tela Apoiar por conta própria nunca vê o convite.
/// </summary>
static class ConviteApoio
{
    public const int LivesParaConvidar = 5;
    /// <summary>Menos que isso no player é abertura acidental e não conta como live assistida.</summary>
    public const long PermanenciaMinimaMs = 60_000;
    /// <summary>A sessão no player precisa ter sido longa para a volta ser uma boa hora.</summary>
    public const long SessaoLongaMs = 5 * 60_000;
    public const long VisivelParaVistoMs = 3_000;

    const string ChaveLives = "lives_assistidas", ChaveVisto = "convite_apoio_visto", ChaveArmado = "convite_apoio_armado";

    // ---------------------------------------------------------------- decisões puras (testáveis)

    public static bool ContaComoLive(long permanenciaMs) => permanenciaMs >= PermanenciaMinimaMs;

    /// <summary>Elegível: a quinta live já passou e o convite ainda não foi visto (nem a tela Apoiar aberta por conta própria, que também marca visto).</summary>
    public static bool DeveConvidar(int livesAssistidas, bool visto) => !visto && livesAssistidas >= LivesParaConvidar;

    /// <summary>Na volta do player: elegível, sessão de pelo menos 5 min, nenhuma live acontecendo no grupo e a pessoa não está transmitindo.</summary>
    public static bool DeveArmar(int livesAssistidas, bool visto, long sessaoMs, bool haLiveNoGrupo, bool transmitindo) =>
        DeveConvidar(livesAssistidas, visto) && sessaoMs >= SessaoLongaMs && !haLiveNoGrupo && !transmitindo;

    /// <summary>
    /// O convite já foi armado (a pessoa já teve a ocasião calma) mas o app fechou antes de ele ser visto: na próxima visita calma ao Início ele volta.
    /// Calma: o grupo conectado e com a lista já chegada, nenhuma live acontecendo, a pessoa não está transmitindo e não é a abertura logo após o login.
    /// </summary>
    public static bool DeveRearmar(bool armadoGuardado, bool visto, bool grupoCarregado, bool haLiveNoGrupo, bool transmitindo, bool logoAposLogin) =>
        armadoGuardado && !visto && grupoCarregado && !haLiveNoGrupo && !transmitindo && !logoAposLogin;

    /// <summary>
    /// Um passo da vigia do "visto": devolve o instante em que o cartão passou a ficar inteiro na tela (0 se não está) e diz se já deu 3 s seguidos.
    /// Sair da tela, trocar de aba ou rolar zera a contagem.
    /// </summary>
    public static long Vigia(long visivelDesde, long agoraMs, bool inteiroNaTela, out bool visto)
    {
        visto = false;
        if (!inteiroNaTela) return 0;
        if (visivelDesde == 0) return agoraMs;
        visto = agoraMs - visivelDesde >= VisivelParaVistoMs;
        return visivelDesde;
    }

    // ---------------------------------------------------------------- armazenamento

    static ISharedPreferences Prefs(Context c) => c.GetSharedPreferences("streemu", FileCreationMode.Private)!;

    public static bool Visto(Context c) => Prefs(c).GetBoolean(ChaveVisto, false);

    /// <summary>Visto (ou a tela Apoiar aberta por conta própria): nunca mais convida, e o "armado" guardado deixa de valer.</summary>
    public static void MarcarVisto(Context c)
    {
        if (!Visto(c) || Armado(c)) Prefs(c).Edit()!.PutBoolean(ChaveVisto, true)!.Remove(ChaveArmado)!.Apply();
    }

    /// <summary>Guardado quando a ocasião calma acontece: se o app fechar antes de o cartão ser visto, ele volta na próxima visita calma.</summary>
    public static bool Armado(Context c) => Prefs(c).GetBoolean(ChaveArmado, false);

    public static void Armar(Context c) { if (!Armado(c)) Prefs(c).Edit()!.PutBoolean(ChaveArmado, true)!.Apply(); }

    public static int LivesAssistidas(Context c) => Prefs(c).GetInt(ChaveLives, 0);

    public static void RegistrarLive(Context c)
    {
        if (Visto(c)) return;   // depois de visto não há mais o que contar
        Prefs(c).Edit()!.PutInt(ChaveLives, LivesAssistidas(c) + 1)!.Apply();
    }
}
