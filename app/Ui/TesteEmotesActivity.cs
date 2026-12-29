#if DEBUG
using Android.App;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Ui.ReacoesNaTela;

namespace Streemu.Proto.Ui;

/// <summary>
/// Só Debug (spec 061, E4). O menu dos emotes e as mensagens sobre um "vídeo" de mentira, sem conta nem sala, com grupos inventados: serve para conferir o desenho no aparelho e tirar capturas.
/// adb shell am start -S -n br.com.streemu.proto.spike/streemu.proto.emotes.TesteEmotesActivity --ei grupos 3 [--ez fechado true] [--ez mensagens true] [--es busca ca]
/// [--es servidor http://127.0.0.1:8765] (catálogo de um servidor de teste, para ver baixar e desenhar) [--ei reler 20] (relê o catálogo depois de 20 s)
/// </summary>
[Activity(Name = "streemu.proto.emotes.TesteEmotesActivity", Label = "Teste emotes", Exported = true, Theme = "@android:style/Theme.DeviceDefault.NoActionBar",
          ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public class TesteEmotesActivity : Activity, IFixoEscuro
{
    System.Action _voltar = () => { };

    protected override void OnCreate(Bundle? b)
    {
        base.OnCreate(b);
        Window!.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateHidden);
        Sessao.Iniciar(this);   // o avatar das mensagens sai daqui; sem conta, nada conecta
        string? servidor = Intent!.GetStringExtra("servidor");
        Sessao.TrocarEmotesDeTeste(new ServicoDeEmotes(servidor, System.IO.Path.Combine(CacheDir!.AbsolutePath, "emotes-teste"),
            handler: servidor == null ? null : Sessao.NovoHandlerDeEmotes(), registro: Streemu.Util.Log.Info));
        _ = Sessao.ServicoDosEmotes.IniciarAsync();
        // para provar os prazos contra um servidor que para no meio: relê o catálogo depois de N segundos
        if (Intent.GetIntExtra("reler", 0) is > 0 and var s) new Handler(MainLooper!).PostDelayed(() => _ = Sessao.ServicoDosEmotes.AtualizarAsync(), s * 1000L);
        var grupos = Grupos(Intent.GetIntExtra("grupos", 0));
        Sessao.ServicoDosEmotes.DefinirGrupos(grupos);
        // com uma conta já aberta no aparelho, a sala poria os grupos dela no lugar dos inventados (e a busca sumiria)
        string[] ids = [.. grupos.Select(g => g.Id)];
        var servico = Sessao.ServicoDosEmotes;
        servico.Mudou += () => { if (!servico.Conjunto.Grupos.Select(g => g.Id).SequenceEqual(ids)) servico.DefinirGrupos(grupos); };

        var raiz = new FrameLayout(this);
        raiz.Background = new GradientDrawable(GradientDrawable.Orientation.TlBr, [Color.Rgb(30, 58, 74).ToArgb(), Color.Rgb(16, 24, 32).ToArgb()]);
        var camada = new CamadaDeReacoes(this);
        raiz.AddView(camada, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));

        var faixa = Tema.Linha(this, GravityFlags.Center);
        faixa.SetBackgroundColor(Color.Argb(225, 0x17, 0x15, 0x23));
        int folga = Tema.Dp(this, 8);
        faixa.SetPadding(folga, folga, folga, folga);
        CampoDeReagir campo = null!;
        campo = new CampoDeReagir(this, texto =>
        {
            camada.Acrescentar(new MensagemDeReacao("eu", "Você", texto, Eu: true, Ids: Reacoes.EmotesDoTexto(texto, Sessao.Emotes)));
            return null;
        });
        faixa.AddView(campo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        // o Voltar como no player: busca, menu e só então sai
        _voltar = () => { if (!campo.Voltar()) Finish(); };
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, new AoVoltar(_voltar));
        // em tela larga o campo fica no meio, como no player (vale também depois de girar)
        raiz.LayoutChange += (_, e) =>
        {
            int lado = Math.Max(0, (e.Right - e.Left - Tema.Dp(this, 680)) / 2) + folga;
            if (faixa.PaddingLeft != lado) faixa.Post(() => faixa.SetPadding(lado, folga, lado, folga));
        };
        raiz.AddView(faixa, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, GravityFlags.Bottom));
        faixa.LayoutChange += (_, e) =>
        {
            int subir = Math.Min(e.Bottom - e.Top, raiz.Height);   // como o player com o campo aberto
            if (camada.LayoutParameters is FrameLayout.LayoutParams lp && lp.BottomMargin != subir) { lp.BottomMargin = subir; camada.Post(() => camada.LayoutParameters = lp); }
        };
        SetContentView(raiz);
        // no Android 15+ o teclado não encolhe mais a tela sozinho
        if (OperatingSystem.IsAndroidVersionAtLeast(35)) Janela.AplicarMargens(raiz);

        bool fechado = Intent.GetBooleanExtra("fechado", false), mensagens = Intent.GetBooleanExtra("mensagens", false);
        string? busca = Intent.GetStringExtra("busca");
        raiz.PostDelayed(() =>
        {
            if (!fechado) campo.AbrirGrade();
            if (busca != null)
            {
                Achar<ImageView>(campo, x => x.ContentDescription == "Buscar emotes")?.PerformClick();
                Achar<EditText>(campo, x => x.Hint == "Buscar")?.Append(busca);
            }
            if (!mensagens) return;
            camada.Acrescentar(new MensagemDeReacao("a", "Ana", "boa jogada :jam: :yesyes:"));
            var nomes = new[] { "festa", "brinde" };
            var ids = grupos.SelectMany(g => g.Catalogo.Emotes).Where(e => nomes.Contains(e.Nome)).ToDictionary(e => e.Nome, e => e.Id);
            camada.Acrescentar(new MensagemDeReacao("b", "Bia", "partiu :festa: :brinde:", Ids: ids.Count == 0 ? null : ids));
            camada.Acrescentar(new MensagemDeReacao("c", "Caio", ":rave::neko::jam:"));
            if (servidor != null) camada.Acrescentar(new MensagemDeReacao("d", "Duda", "do servidor :nuvem: :bolinha:"));
        }, 600);
    }

    static T? Achar<T>(View v, Func<T, bool> serve) where T : View
    {
        if (v is T t && serve(t)) return t;
        if (v is not ViewGroup g) return null;
        for (int i = 0; i < g.ChildCount; i++) if (Achar(g.GetChildAt(i)!, serve) is { } achou) return achou;
        return null;
    }

    // o mesmo id de um da reserva usa a arte embutida; um id inventado nunca chega, e mostra o quadrado
#pragma warning disable CS0672, CA1422
    public override void OnBackPressed() => _voltar();
#pragma warning restore CS0672, CA1422

    sealed class AoVoltar(System.Action fazer) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => fazer();
    }

    static List<GrupoDeEmotes> Grupos(int quantos)
    {
        Emote Da(string nome, string arte, string grupo)
        {
            var e = EmotesDaReserva.Lista.First(x => x.Nome == arte);
            return e with { Nome = nome, Grupo = grupo };
        }
        Emote Sem(string nome, string grupo, int n) => new(nome, $"{n:x32}", Grupo: grupo);
        List<GrupoDeEmotes> todos =
        [
            Grupo("g1", "Boteco", [Da("festa", "jam", "g1"), Da("brinde", "rave", "g1"), Da("saideira", "feliz", "g1"), Da("conta", "grana", "g1"), Sem("garcom", "g1", 1), Sem("petisco", "g1", 2)]),
            Grupo("g2", "Família", [Da("vovo", "serio", "g2"), Da("churrasco", "danca", "g2"), Da("domingo", "notas", "g2"), Sem("primo", "g2", 3)]),
            Grupo("g3", "Pessoal do trabalho até tarde", [.. EmotesDaReserva.Lista.Take(14).Select(x => Da($"firma_{x.Nome}", x.Nome, "g3"))]),
        ];
        return [.. todos.Take(quantos)];
    }

    static GrupoDeEmotes Grupo(string id, string nome, Emote[] emotes) => new(id, nome, new CatalogoDeEmotes(1, emotes));
}
#endif
