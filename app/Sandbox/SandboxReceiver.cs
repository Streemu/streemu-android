#if DEBUG && STREEMU_DEV
using Android.App;
using Android.Content;

namespace Streemu.Proto.Sandbox;

/// <summary>
/// Só no build DEV (pacote br.com.streemu.proto.spike): a porta de entrada do sandbox por adb. Uma ação por broadcast, o resultado vai para o logcat
/// (tag Sandbox, linha "[sandbox] {json}") e para files/sandbox/ultimo.json. Quem pode mandar: só quem tem a permissão DUMP (o shell do adb), então
/// outro app do aparelho não aciona nada. Exemplo:
/// <c>adb shell am broadcast -f 0x20 -p br.com.streemu.proto.spike -a br.com.streemu.sandbox.ACAO --es acao estado --es id 1</c>
/// (<c>-f 0x20</c> acorda o app mesmo parado). Veja scripts/sandbox-android.sh.
/// </summary>
[BroadcastReceiver(Name = "streemu.proto.sandbox.SandboxReceiver", Exported = true, Permission = "android.permission.DUMP")]
[IntentFilter(new[] { SandboxDev.AcaoDoBroadcast })]
public sealed class SandboxReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null || context.PackageName != SandboxDev.PacoteDev) return;
        var pendente = GoAsync();
        var tarefa = SandboxDev.ReceberAsync(context.ApplicationContext!, intent);
        // o Android dá ~10 s ao receptor: depois disso solta o aviso, e a ação (que pode demorar mais, como entrar num filme) segue e escreve o resultado quando acabar
        _ = Task.WhenAny(tarefa, Task.Delay(8000)).ContinueWith(_ => { try { pendente?.Finish(); } catch (Exception) { } });
    }
}
#endif
