using Android.Content;

namespace Streemu.Proto;

/// <summary>As escolhas da pessoa sobre as mensagens da live (spec 041), guardadas no aparelho. Ex.: <c>if (PreferenciasDeReacoes.Permitidas) ...</c></summary>
static class PreferenciasDeReacoes
{
    static ISharedPreferences Prefs => Android.App.Application.Context.GetSharedPreferences("streemu", FileCreationMode.Private)!;

    /// <summary>Quem me assiste pode mandar mensagens.</summary>
    public static bool Permitidas
    {
        get => Prefs.GetBoolean("reacoes_permitidas", true);
        set => Prefs.Edit()!.PutBoolean("reacoes_permitidas", value)!.Apply();
    }

    /// <summary>As mensagens aparecem sobre os vídeos que assisto.</summary>
    public static bool SobreOVideo
    {
        get => Prefs.GetBoolean("reacoes_sobre_o_video", true);
        set => Prefs.Edit()!.PutBoolean("reacoes_sobre_o_video", value)!.Apply();
    }
}
