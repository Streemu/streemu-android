using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Provider;
using LogApp = Streemu.Util.Log;

[assembly: UsesPermission(Android.Manifest.Permission.SystemAlertWindow)]

namespace Streemu.Proto;

/// <summary>
/// Abre o app de novo depois que uma atualização pedida nele termina (o Android fecha o app para instalar). Até o Android 9 basta abrir a tela. Do 10
/// em diante o sistema bloqueia abrir tela sem o app à vista, e a exceção que cabe aqui é a permissão "Aparecer sobre outros apps", que a pessoa liga
/// nas configurações; o app não desenha nada por cima de ninguém. Sem ela (ou se o fabricante bloquear mesmo assim), sai uma notificação que abre com um toque.
/// Uso: <c>ReabrirDepoisDeAtualizar.Abrir(contexto)</c>, no processo da versão nova.
/// </summary>
static class ReabrirDepoisDeAtualizar
{
    const string Canal = "atualizacao-pronta", Pediu = "pediu_reabrir";
    const int IdDoAviso = 4402;

    static ISharedPreferences Prefs(Context c) => c.GetSharedPreferences(VersaoDisponivel.NomeDasPreferencias, FileCreationMode.Private)!;

    /// <summary>Falta a permissão, e este aparelho a oferece (os de pouca memória com Android 10 ou mais novo não têm essa opção).</summary>
    public static bool FaltaPermissao(Context c) => OperatingSystem.IsAndroidVersionAtLeast(29) && !Settings.CanDrawOverlays(c)
        && (c.GetSystemService(Context.ActivityService) as ActivityManager)?.IsLowRamDevice != true;

    /// <summary>Falta a permissão e a pessoa ainda não respondeu neste aparelho. Depois da resposta (<see cref="Respondeu"/>), a opção fica em Mais.</summary>
    public static bool PerguntarAgora(Context c) => FaltaPermissao(c) && !Prefs(c).GetBoolean(Pediu, false);

    /// <summary>A pessoa tocou num dos botões. Fechar a caixa sem escolher (toque fora, voltar, girar a tela) não conta: a pergunta volta.</summary>
    public static void Respondeu(Context c) => Prefs(c).Edit()!.PutBoolean(Pediu, true)!.Apply();

    /// <summary>Abre a tela do Android em que se liga a permissão. Falso se o aparelho não tem essa tela.</summary>
    public static bool AbrirConfiguracoes(Activity tela)
    {
        try
        {
            tela.StartActivity(new Intent(Settings.ActionManageOverlayPermission, Android.Net.Uri.Parse("package:" + tela.PackageName)));
            return true;
        }
        catch (ActivityNotFoundException) { return false; }
    }

    public static void Abrir(Context c)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29) && !Settings.CanDrawOverlays(c)) return;   // o sistema recusaria calado: fica para a notificação
        try { c.StartActivity(Intencao(c)); }
        catch (Exception e) { LogApp.Info("[atualização] não deu para reabrir: " + e.GetType().Name); }
    }

    public static void Avisar(Context c, string versao)
    {
        var gerente = (NotificationManager)c.GetSystemService(Context.NotificationService)!;
        gerente.CreateNotificationChannel(new NotificationChannel(Canal, "Atualização pronta", NotificationImportance.High) { Description = "Para abrir o Streemu depois de atualizar." });
        var abrir = PendingIntent.GetActivity(c, IdDoAviso, Intencao(c), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        gerente.Notify(IdDoAviso, new Notification.Builder(c, Canal)
            .SetSmallIcon(Icon.CreateWithResource(c, Resource.Drawable.ic_ao_vivo)!)!
            .SetContentTitle("Streemu atualizado")!.SetContentText($"Versão {versao} pronta. Toque para abrir.")!
            .SetAutoCancel(true)!.SetContentIntent(abrir)!.Build()!);
    }

    public static void TirarAviso(Context c) => ((NotificationManager)c.GetSystemService(Context.NotificationService)!).Cancel(IdDoAviso);

    static Intent Intencao(Context c) => new Intent(c, typeof(MainActivity)).SetAction(Intent.ActionMain)!.AddCategory(Intent.CategoryLauncher)!
        .AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
}
