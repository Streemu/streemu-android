using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using Streemu.Emotes;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>
/// "Emotes de &lt;grupo&gt;" (spec 061, plano 3.3): a grade com o nome de cada um, o que dá para fazer em cada um conforme o papel e, para o dono, quem está impedido e o
/// que ele tirou. As listas e as ações são da <see cref="Sessao"/>: sair daqui não perde o resultado de nada. O fluxo de adicionar está no outro arquivo.
/// </summary>
[Activity(Name = "streemu.proto.emotes.EmotesDoGrupoActivity", Label = "Emotes do grupo", Exported = false, Theme = "@android:style/Theme.DeviceDefault.NoActionBar",
          WindowSoftInputMode = SoftInput.AdjustResize,
          ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public partial class EmotesDoGrupoActivity : Activity
{
    const int LadoNaGrade = 56, LarguraDaCelula = 84;
    // o teto de memória da grade: 18 animados (a primeira tela) x 30 quadros x 112 px x 4 bytes = 26 MB no pior caso, dentro dos 32 MB das tiras
    const int AnimadosNaGrade = 18, QuadroNaGrade = 112;
    const string ExtraGrupo = "grupo", ExtraNome = "nome", ExtraAdicionar = "adicionar";

#if DEBUG && STREEMU_DEV
    internal const string ExtraDoSandbox = "sandbox_arquivo";
#endif

    enum Pagina { Grade, Adicionar, Denunciar }

    string _grupo = "", _nome = "";
    Pagina _pagina;
    LinearLayout _corpo = null!, _rodape = null!;
    ScrollView _rolagem = null!;
    TextView _titulo = null!, _total = null!, _anuncio = null!;
    ImageView _voltar = null!;
    readonly List<BotaoDeEmote> _celulas = [];
    string? _piscar;
    // o "visto" vai ao servidor logo ao abrir; o ponto do que era novo fica até sair da tela
    readonly HashSet<string> _novos = [];
    string? _retrato;   // o que a grade desenhada mostra: nada mudou, não se refaz (o leitor de tela perderia o lugar)
    bool _impedidosAbertos, _removidosAbertos, _ativa;
    IReadOnlyList<EmoteRemovido>? _removidos;
    Android.Window.IOnBackInvokedCallback? _retorno;

    /// <param name="adicionar">Abre já no fluxo de adicionar ("Criem os emotes de vocês").</param>
    public static void Abrir(Context c, string grupoId, string nome, bool adicionar = false) =>
        c.StartActivity(new Intent(c, typeof(EmotesDoGrupoActivity)).PutExtra(ExtraGrupo, grupoId).PutExtra(ExtraNome, nome).PutExtra(ExtraAdicionar, adicionar));

    ListaDoGrupo? Lista => Sessao.EmotesDoGrupo(_grupo)?.Lista;

    protected override void OnCreate(Bundle? estado)
    {
        Tema.Aplicar(this);
        SetTheme(Tema.EstiloDaTela);
        base.OnCreate(estado);
        Sessao.Iniciar(this);
        Sessao.ConferirEmotes();
        _grupo = Intent?.GetStringExtra(ExtraGrupo) ?? "";
        _nome = Intent?.GetStringExtra(ExtraNome) ?? "";
        Janela.BordaABorda(this);
        Montar();
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, _retorno = new Retorno(Voltar));
        if (estado == null && Intent?.GetBooleanExtra(ExtraAdicionar, false) == true) IrParaAdicionar();
        else Mostrar(Pagina.Grade);
#if DEBUG && STREEMU_DEV
        // o sandbox entrega a imagem no lugar do seletor (a tela não é exportada: só o próprio app manda isto)
        if (estado == null && Intent?.GetStringExtra(ExtraDoSandbox) is { } arquivo) _ = PrepararAsync(Android.Net.Uri.FromFile(new Java.IO.File(arquivo))!);
#endif
    }

    void Montar()
    {
        var raiz = new FrameLayout(this);
        raiz.SetBackgroundColor(Tema.Fundo);
        Janela.AplicarMargens(raiz);
        var coluna = Tema.Coluna(this);

        var topo = Tema.Linha(this);
        topo.SetPadding(Tema.Dp(this, 4), Tema.Dp(this, 6), Tema.Dp(this, 16), Tema.Dp(this, 6));
        _voltar = BotaoDeIcone(Resource.Drawable.ic_voltar, "Voltar", Voltar);
        topo.AddView(_voltar, Tema.Lp(Tema.Dp(this, 48), Tema.Dp(this, 48)));
        _titulo = Tema.Texto(this, "", 18, negrito: true);
        _titulo.SetMaxLines(1);
        _titulo.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _titulo.SetPadding(Tema.Dp(this, 6), 0, Tema.Dp(this, 8), 0);
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) _titulo.AccessibilityHeading = true;
        topo.AddView(_titulo, Tema.Lp(0, Tema.Ajusta, 1));
        _total = Tema.Texto(this, "", 14, Tema.TextoApagado);
        topo.AddView(_total);
        coluna.AddView(topo);

        _rolagem = new ScrollView(this) { FillViewport = true };
        _corpo = Tema.Coluna(this);
        _corpo.SetPadding(Tema.Dp(this, 16), Tema.Dp(this, 4), Tema.Dp(this, 16), Tema.Dp(this, 16));
        _rolagem.AddView(_corpo);
        coluna.AddView(_rolagem, Tema.Lp(Tema.Cheio, 0, 1));
        _rodape = Tema.Coluna(this);
        coluna.AddView(_rodape);
        raiz.AddView(coluna);

        // o que o leitor de tela anuncia ("adicionado", "removido"): à vista para ele, sem ocupar lugar
        _anuncio = new TextView(this) { AccessibilityLiveRegion = AccessibilityLiveRegion.Polite, Alpha = 0 };
        raiz.AddView(_anuncio, new FrameLayout.LayoutParams(1, 1));
        SetContentView(raiz);
        Janela.IconesDasBarras(this, Tema.Atual.Claro);
    }

    ImageView BotaoDeIcone(int icone, string rotulo, Action tocar)
    {
        var b = Tema.Icone(this, icone, Tema.CorTexto);
        b.SetPadding(Tema.Dp(this, 12), Tema.Dp(this, 12), Tema.Dp(this, 12), Tema.Dp(this, 12));
        b.Background = Tema.Tocavel(this, Color.Transparent, 24);
        b.ContentDescription = rotulo;
        b.Clickable = b.Focusable = true;
        b.Click += (_, _) => tocar();
        return b;
    }

    protected override void OnStart()
    {
        base.OnStart();
        _ativa = true;
        Sessao.EmotesDosGruposMudaram += AoMudarListas;
        ImagensDosEmotes.Mudaram += AoChegarImagem;
    }

    protected override void OnResume()
    {
        base.OnResume();
        Sessao.RelerEmotesDoGrupo(_grupo);
        if (Lista?.Dono == true) _ = Sessao.PedirNomesDoGrupoAsync(_grupo);
        AoMudarListas();
        AoChegarImagem();   // o que chegou com a tela fora de vista
    }

    protected override void OnStop()
    {
        _ativa = false;
        Sessao.EmotesDosGruposMudaram -= AoMudarListas;
        ImagensDosEmotes.Mudaram -= AoChegarImagem;
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && _retorno != null) OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_retorno);
        SoltarImagem();
        base.OnDestroy();
    }

#pragma warning disable CS0672, CA1422 // o caminho antigo do voltar, até o Android 12
    public override void OnBackPressed() => Voltar();
#pragma warning restore CS0672, CA1422

    sealed class Retorno(Action voltar) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => voltar();
    }

    public override void OnConfigurationChanged(Android.Content.Res.Configuration novo)
    {
        base.OnConfigurationChanged(novo);
        if (_pagina == Pagina.Grade) Desenhar();
        else if (_pagina == Pagina.Adicionar) DesenharAdicionar();
    }

    void Voltar()
    {
        if (_pagina == Pagina.Grade) { Finish(); return; }
        if (_pagina == Pagina.Adicionar) SoltarImagem();
        Mostrar(Pagina.Grade);
    }

    void Mostrar(Pagina p)
    {
        _pagina = p;
        EsconderTeclado();
        if (p == Pagina.Grade) { _retrato = null; Desenhar(); _rolagem.ScrollTo(0, 0); }
    }

    void EsconderTeclado()
    {
        if (CurrentFocus is { } foco && GetSystemService(InputMethodService) is Android.Views.InputMethods.InputMethodManager teclado)
        {
            teclado.HideSoftInputFromWindow(foco.WindowToken, 0);
            foco.ClearFocus();
        }
    }

    void Anunciar(string frase) { _anuncio.Text = ""; _anuncio.Text = frase; }

    void AoChegarImagem() { foreach (var c in _celulas) c.Refazer(); }

    void AoMudarListas()
    {
        if (!_ativa) return;
        var estado = Sessao.EmotesDoGrupo(_grupo);
        // recurso desligado ou saí do grupo (ou da conta): não há o que mostrar
        if (estado == null && Sessao.Iniciada && (!Sessao.Conta.TemConta || Sessao.Conta.Grupos.All(g => g.Id != _grupo))) { Finish(); return; }
        if (estado?.Situacao == SituacaoDosEmotes.SemRecurso) { Finish(); return; }
        GuardarNovos();
        if (_pagina == Pagina.Grade) Desenhar();
        else if (_pagina == Pagina.Adicionar) RevalidarNome();
        if (estado?.Lista is { Dono: true, Novos: > 0 }) Sessao.MarcarEmotesVistos(_grupo);
    }

    // ================================================================================================ a grade

    void GuardarNovos()
    {
        if (Lista is { Dono: true } lista)
            foreach (var e in lista.Emotes.Where(e => e.Novo)) _novos.Add(e.Id);
    }

    /// <summary>Tudo o que a grade mostra, numa linha: igual à desenhada, ela fica como está.</summary>
    string Retrato()
    {
        var estado = Sessao.EmotesDoGrupo(_grupo);
        var s = new System.Text.StringBuilder().Append(_nome).Append('|').Append(LarguraDoCorpoDp).Append('|').Append(estado?.Lista == null ? estado?.Situacao : null);
        if (estado?.Lista is not { } l) return s.ToString();
        s.Append(TelaDosEmotes.Total(l)).Append('|').Append(l.PodeAdicionar).Append(l.Dono).Append(l.Todos).Append(l.Cheio).Append(_impedidosAbertos).Append(_removidosAbertos);
        foreach (var e in l.Emotes) s.Append(';').Append(e.Id).Append(e.Nome).Append(e.Emote.Estado).Append(e.Emote.Quadros).Append(_novos.Contains(e.Id));
        foreach (var c in l.Impedidos) s.Append(';').Append(c).Append(Sessao.NomeNoGrupo(_grupo, c));
        if (_removidos == null) return s.ToString();
        foreach (var r in _removidos) s.Append(';').Append(r.Id).Append(r.Nome).Append(r.Conta == null ? null : Sessao.NomeNoGrupo(_grupo, r.Conta));
        return s.Append('.').ToString();
    }

    static IEnumerable<View> Arvore(View v)
    {
        yield return v;
        if (v is not ViewGroup grupo) yield break;
        for (int i = 0; i < grupo.ChildCount; i++)
            if (grupo.GetChildAt(i) is { } filho)
                foreach (var neto in Arvore(filho)) yield return neto;
    }

    IEnumerable<View> NaGrade => Arvore(_corpo).Concat(Arvore(_rodape));

    void Desenhar()
    {
        GuardarNovos();
        string retrato = Retrato();
        if (retrato == _retrato)
        {
            if (Lista?.Dono == true && _removidos == null) _ = BuscarRemovidosAsync();   // a busca que falhou tenta de novo
            return;
        }
        _retrato = retrato;
        string? focado = NaGrade.FirstOrDefault(v => v.Tag != null && v.IsAccessibilityFocused)?.Tag?.ToString();
        Redesenhar();
        // o leitor de tela volta para onde estava
        if (focado != null && NaGrade.FirstOrDefault(v => v.Tag?.ToString() == focado) is { } volta)
            volta.Post(() => volta.PerformAccessibilityAction(Android.Views.Accessibility.Action.AccessibilityFocus, null));
    }

    void Redesenhar()
    {
        int rolagem = _rolagem.ScrollY;
        _corpo.RemoveAllViews();
        _rodape.RemoveAllViews();
        _celulas.Clear();
        _titulo.Text = $"Emotes de {_nome}";
        var estado = Sessao.EmotesDoGrupo(_grupo);
        if (estado?.Lista is not { } lista)
        {
            _total.Text = "";
            if (estado?.Situacao == SituacaoDosEmotes.Falha) DesenharFalha();
            else DesenharEspera("Carregando os emotes…");
            return;
        }
        _total.Text = TelaDosEmotes.Total(lista);
        var nota = !lista.PodeAdicionar ? RegrasDoGrupoDeEmotes.DonoCuida : lista.Cheio ? "O grupo está cheio. Remova um para adicionar outro." : null;
        if (nota != null) _corpo.AddView(Nota(nota));
        if (lista.Emotes.Count == 0)
            _corpo.AddView(Centrado(lista.PodeAdicionar ? "Nenhum emote ainda. O primeiro é por sua conta." : "Nenhum emote ainda."), Tema.Lp(Tema.Cheio, Tema.Dp(this, 160)));
        else DesenharCelulas(lista);
        if (lista.Dono) { DesenharImpedidos(lista); DesenharRemovidos(); }
        DesenharRodape(lista);
        if (rolagem > 0) _rolagem.Post(() => _rolagem.ScrollTo(0, rolagem));
    }

    TextView Nota(string texto)
    {
        var t = Tema.Texto(this, texto, 14, Tema.TextoApagado);
        t.SetPadding(0, Tema.Dp(this, 4), 0, Tema.Dp(this, 10));
        return t;
    }

    TextView Centrado(string texto)
    {
        var t = Tema.Texto(this, texto, 15, Tema.TextoApagado);
        t.Gravity = GravityFlags.Center;
        return t;
    }

    void DesenharEspera(string frase)
    {
        _corpo.AddView(new ProgressBar(this) { IndeterminateTintList = Android.Content.Res.ColorStateList.ValueOf(Tema.DestaqueSuave) },
            new LinearLayout.LayoutParams(Tema.Dp(this, 40), Tema.Dp(this, 40)) { Gravity = GravityFlags.CenterHorizontal, TopMargin = Tema.Dp(this, 56) });
        var t = Centrado(frase);
        t.SetPadding(0, Tema.Dp(this, 12), 0, 0);
        _corpo.AddView(t);
    }

    void DesenharFalha()
    {
        var t = Centrado("Não deu para ler os emotes.");
        t.SetPadding(0, Tema.Dp(this, 56), 0, Tema.Dp(this, 16));
        _corpo.AddView(t);
        var tentar = Tema.Botao(this, "Tentar de novo", principal: false);
        tentar.Click += (_, _) => Sessao.RelerEmotesDoGrupo(_grupo);
        _corpo.AddView(tentar, new LinearLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta) { Gravity = GravityFlags.CenterHorizontal });
    }

    int LarguraDoCorpoDp => Math.Max(240, (int)Tema.LarguraDp(this) - 32);

    void DesenharCelulas(ListaDoGrupo lista)
    {
        int colunas = Math.Clamp(LarguraDoCorpoDp / LarguraDaCelula, 3, 10);
        LinearLayout linha = null!;
        int animados = 0;
        for (int i = 0; i < lista.Emotes.Count; i++)
        {
            if (i % colunas == 0) _corpo.AddView(linha = Tema.Linha(this, GravityFlags.Top));
            var emote = lista.Emotes[i].Emote;
            bool anima = emote.Animado && emote.Estado != EstadoDoEmote.Bloqueado && animados++ < AnimadosNaGrade;
            linha.AddView(Celula(lista.Emotes[i], anima), Tema.Lp(0, Tema.Ajusta, 1));
        }
        for (int i = lista.Emotes.Count % colunas; i > 0 && i < colunas; i++) linha.AddView(new View(this), Tema.Lp(0, 1, 1));
    }

    View Celula(EmoteDoGrupo e, bool anima)
    {
        bool bloqueado = e.Emote.Estado == EstadoDoEmote.Bloqueado;
        var cel = Tema.Coluna(this);
        cel.SetGravity(GravityFlags.CenterHorizontal);
        cel.SetPadding(Tema.Dp(this, 2), Tema.Dp(this, 8), Tema.Dp(this, 2), Tema.Dp(this, 6));
        cel.Background = Tema.Tocavel(this, e.Id == _piscar ? Tema.Selecionado : Color.Transparent, 14);
        var quadro = new FrameLayout(this);
        int lado = Tema.Dp(this, LadoNaGrade);
        if (bloqueado)
        {
            var oculto = Tema.Icone(this, Resource.Drawable.ic_olho_cortado, Tema.TextoApagado);
            quadro.Background = Tema.Forma(this, Tema.Neutro, 14);
            quadro.AddView(oculto, new FrameLayout.LayoutParams(Tema.Dp(this, 24), Tema.Dp(this, 24), GravityFlags.Center));
        }
        else
        {
            var imagem = new BotaoDeEmote(this, lado)
            {
                Clickable = false, Focusable = false, ImportantForAccessibility = ImportantForAccessibility.No, LadoDosQuadros = Math.Min(lado, QuadroNaGrade),
            };
            imagem.Definir(e.Emote);
            imagem.Anima = anima;
            _celulas.Add(imagem);
            quadro.AddView(imagem, new FrameLayout.LayoutParams(lado, lado, GravityFlags.Center));
        }
        bool novo = _novos.Contains(e.Id);
        if (novo)
        {
            var ponto = new View(this) { Background = Tema.Forma(this, Tema.DestaqueSuave, 5) };
            quadro.AddView(ponto, new FrameLayout.LayoutParams(Tema.Dp(this, 10), Tema.Dp(this, 10), GravityFlags.Top | GravityFlags.End));
        }
        cel.AddView(quadro, new LinearLayout.LayoutParams(lado + Tema.Dp(this, 6), lado + Tema.Dp(this, 4)));
        var nome = Tema.Texto(this, e.Nome, 12, bloqueado ? Tema.TextoApagado : Tema.CorTexto);
        nome.Gravity = GravityFlags.CenterHorizontal;
        nome.SetMaxLines(1);
        nome.Ellipsize = Android.Text.TextUtils.TruncateAt.Middle;
        cel.AddView(nome, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        cel.Clickable = cel.Focusable = true;
        cel.ContentDescription = $":{e.Nome}:" + (bloqueado ? ", bloqueado pela moderação" : "") + (novo ? ", novo" : "");
        cel.Tag = "emote:" + e.Id;
        cel.Click += (_, _) => Tocar(e.Id);
        if (e.Id == _piscar && Tema.AnimacoesLigadas(this))
        {
            // o que acabou de entrar pisca uma vez
            var pisca = new Android.Views.Animations.AlphaAnimation(0.2f, 1f) { Duration = 420, RepeatCount = 3, RepeatMode = Android.Views.Animations.RepeatMode.Reverse };
            cel.StartAnimation(pisca);
        }
        // o realce é só para achar o que entrou
        if (e.Id == _piscar) cel.PostDelayed(() => { _piscar = null; cel.Background = Tema.Tocavel(this, Color.Transparent, 14); }, 2500);
        return cel;
    }

    void Tocar(string id)
    {
        if (Lista is not { } lista || lista.PorId(id) is not { } e) return;
        var a = TelaDosEmotes.Acoes(lista, e, conta => Sessao.NomeNoGrupo(_grupo, conta));
        var acoes = new List<AcaoDaFolha>();
        if (a.Renomear) acoes.Add(new(Resource.Drawable.ic_editar, "Renomear", () => Renomear(e)));
        if (a.Remover) acoes.Add(new(Resource.Drawable.ic_apagar, "Remover", () => Remover(e), Perigosa: true));
        if (a.ImpedirRotulo is { } rotulo) acoes.Add(new(Resource.Drawable.ic_impedir, rotulo, () => _ = PermitirAsync(e.Conta!, pode: a.Impedido)));
        if (a.Denunciar) acoes.Add(new(Resource.Drawable.ic_bandeira, "Denunciar", () => IrParaDenunciar(e)));
        if (acoes.Count > 0) FolhaDeAcoes.Mostrar(this, $":{e.Nome}:", acoes, a.AdicionadoPor);
    }

    // ------------------------------------------------------------------------------------ ações

    /// <summary>Mostra o resultado de uma ação: aqui, se a tela ainda está à vista; senão num aviso curto.</summary>
    void Resultado(ResultadoEmote r, string feito)
    {
        if (r.Ok) { Anunciar(feito); if (!_ativa) Aviso(feito); return; }
        Aviso(r.Texto ?? RegrasDoGrupoDeEmotes.SemRede);
        Anunciar(r.Texto ?? RegrasDoGrupoDeEmotes.SemRede);
    }

    void Aviso(string texto) => Toast.MakeText(ApplicationContext, texto, ToastLength.Long)!.Show();

    void Renomear(EmoteDoGrupo e) =>
        CaixaDeTexto.Mostrar(this, $"Renomear :{e.Nome}:", "Letras minúsculas, números e _.", e.Nome, 20, async digitado =>
        {
            if (Lista is not { } lista) return RegrasDoGrupoDeEmotes.SemRede;
            string nome = digitado.Trim();
            if (nome == e.Nome) return null;
            if (TelaDosEmotes.ErroDoNome(nome, lista, Globais(), e.Id) is { } erro) return erro;
            var r = await Sessao.RenomearEmoteAsync(_grupo, e.Id, nome);
            if (!r.Ok) return r.Texto ?? RegrasDoGrupoDeEmotes.SemRede;
            Anunciar($":{e.Nome}: agora é :{nome}:");
            return null;
        }, () => { }, rotuloSalvar: "Renomear", rotuloOcupado: "Renomeando…", semSugestoes: true);

    static IEnumerable<string> Globais() => Sessao.ServicoDosEmotes.Conjunto.Globais.Emotes.Select(g => g.Nome);

    void Remover(EmoteDoGrupo e) => CaixaDoApp.Confirmar(this, $"Remover :{e.Nome}:?", "As mensagens antigas com ele passam a mostrar o código.", "Remover", async () =>
    {
        var r = await Sessao.RemoverEmoteAsync(_grupo, e.Id);
        _removidos = null;   // o que o dono tira entra nos removidos
        Resultado(r.Ok ? r : r with { Texto = $"Não deu para remover :{e.Nome}:. {r.Texto}" }, $":{e.Nome}: removido");
        if (_pagina == Pagina.Grade && _ativa) Desenhar();
    }, perigosa: true);

    async Task PermitirAsync(string conta, bool pode)
    {
        string quem = Sessao.NomeNoGrupo(_grupo, conta) ?? "Essa pessoa";
        var r = await Sessao.PermitirAdicionarAsync(_grupo, conta, pode);
        Resultado(r, pode ? $"{quem} voltou a poder adicionar." : $"{quem} não adiciona mais emotes.");
        if (r.Ok && _ativa) Aviso(pode ? $"{quem} voltou a poder adicionar." : $"{quem} não adiciona mais emotes.");
    }

    // ------------------------------------------------------------------------------------ o dono: impedidos, removidos e quem adiciona

    TextView Secao(string rotulo, bool aberta, Action trocar)
    {
        var t = Tema.Texto(this, $"{rotulo}  {(aberta ? "▾" : "▸")}", 14, Tema.DestaqueSuave, negrito: true);
        t.SetMinHeight(Tema.Dp(this, 48));
        t.Gravity = GravityFlags.CenterVertical;
        t.Clickable = t.Focusable = true;
        t.Background = Tema.Tocavel(this, Color.Transparent, 12);
        t.ContentDescription = $"{rotulo}, {(aberta ? "aberta" : "fechada")}";
        t.Click += (_, _) => trocar();
        t.Tag = "secao:" + rotulo.Split(' ')[0];
        return t;
    }

    View LinhaComBotao(View? antes, string texto, string botao, string rotulo, Func<Task> tocar)
    {
        var linha = Tema.Linha(this);
        linha.SetMinimumHeight(Tema.Dp(this, 56));
        if (antes != null) linha.AddView(antes, Tema.Lp(Tema.Dp(this, 40), Tema.Dp(this, 40)));
        var t = Tema.Texto(this, texto, 15);
        t.SetPadding(antes == null ? 0 : Tema.Dp(this, 12), 0, Tema.Dp(this, 8), 0);
        linha.AddView(t, Tema.Lp(0, Tema.Ajusta, 1));
        var b = Tema.Botao(this, botao, principal: false);
        b.SetMinHeight(Tema.Dp(this, 48));
        b.TextSize = 14;
        b.ContentDescription = rotulo;
        b.Tag = "botao:" + rotulo;
        b.Click += async (_, _) => { b.Enabled = false; try { await tocar(); } finally { b.Enabled = true; } };
        linha.AddView(b);
        return linha;
    }

    void DesenharImpedidos(ListaDoGrupo lista)
    {
        if (lista.Impedidos.Count == 0) return;
        _corpo.AddView(Secao($"Impedidos ({lista.Impedidos.Count})", _impedidosAbertos, () => { _impedidosAbertos = !_impedidosAbertos; Desenhar(); }));
        if (!_impedidosAbertos) return;
        foreach (var conta in lista.Impedidos)
        {
            var nome = Sessao.NomeNoGrupo(_grupo, conta) ?? "Alguém";
            _corpo.AddView(LinhaComBotao(null, nome, "Voltar a permitir", $"Voltar a deixar {nome} adicionar", () => PermitirAsync(conta, pode: true)));
        }
    }

    void DesenharRemovidos()
    {
        if (_removidos == null) { _ = BuscarRemovidosAsync(); return; }
        if (_removidos.Count == 0) return;
        _corpo.AddView(Secao($"Removidos ({_removidos.Count})", _removidosAbertos, () => { _removidosAbertos = !_removidosAbertos; Desenhar(); }));
        if (!_removidosAbertos) return;
        foreach (var r in _removidos)
        {
            var imagem = new ImageView(this) { Background = Tema.Forma(this, Tema.Neutro, 10), ImportantForAccessibility = ImportantForAccessibility.No };
            _ = MostrarRemovidoAsync(imagem, r.Id);
            var quem = r.Conta != null ? Sessao.NomeNoGrupo(_grupo, r.Conta) : null;
            _corpo.AddView(LinhaComBotao(imagem, quem == null ? $":{r.Nome}:" : $":{r.Nome}:\nde {quem}", "Liberar", $"Liberar :{r.Nome}:", () => LiberarAsync(r)));
        }
    }

    bool _buscandoRemovidos;

    async Task BuscarRemovidosAsync()
    {
        if (_buscandoRemovidos) return;
        _buscandoRemovidos = true;
        IReadOnlyList<EmoteRemovido>? lista;
        try { lista = await Sessao.EmotesRemovidosAsync(_grupo); }
        finally { _buscandoRemovidos = false; }
        if (lista == null) return;   // sem rede a seção não aparece: a próxima abertura tenta de novo
        _removidos = lista;
        if (_pagina == Pagina.Grade && _ativa && lista.Count > 0) Desenhar();
    }

    async Task MostrarRemovidoAsync(ImageView onde, string id)
    {
        if (await Sessao.ImagemRemovidaAsync(_grupo, id) is not { } png || BitmapFactory.DecodeByteArray(png, 0, png.Length) is not { } imagem) return;
        onde.SetImageBitmap(imagem);
    }

    async Task LiberarAsync(EmoteRemovido removido)
    {
        var r = await Sessao.LiberarEmoteAsync(_grupo, removido.Id);
        Resultado(r, $":{removido.Nome}: liberado. Já pode ser adicionado de novo.");
        if (!r.Ok) return;
        if (_ativa) Aviso($":{removido.Nome}: liberado. Já pode ser adicionado de novo.");
        _removidos = null;
        if (_pagina == Pagina.Grade && _ativa) Desenhar();
    }

    void DesenharRodape(ListaDoGrupo lista)
    {
        if (!lista.Dono && !lista.PodeAdicionar) return;
        var caixa = Tema.Coluna(this);
        caixa.SetPadding(Tema.Dp(this, 16), Tema.Dp(this, 4), Tema.Dp(this, 16), Tema.Dp(this, 12));
        if (lista.Dono)
        {
            var chave = new Switch(this) { Text = "Só eu adiciono emotes", Checked = !lista.Todos };
            chave.SetTextColor(Tema.CorTexto);
            chave.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
            chave.SetMinHeight(Tema.Dp(this, 48));
            chave.Tag = "chave";
            chave.CheckedChange += async (_, a) =>
            {
                bool soEu = a.IsChecked;
                if (soEu == !(Lista?.Todos ?? true)) return;   // é o app devolvendo a chave ao que vale
                chave.Enabled = false;
                var r = await Sessao.SoEuAdicionoAsync(_grupo, soEu);
                chave.Enabled = true;
                if (r.Ok) { Anunciar(soEu ? "Só você adiciona emotes." : "Todos do grupo podem adicionar."); return; }
                chave.Checked = !(Lista?.Todos ?? true);   // recusado ou sem rede: volta
                Resultado(r, "");
            };
            caixa.AddView(chave, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        }
        if (lista.PodeAdicionar)
        {
            var adicionar = Tema.Botao(this, "Adicionar emote");
            bool cheio = lista.Cheio;
            adicionar.Enabled = !cheio;
            adicionar.Alpha = cheio ? 0.45f : 1f;
            adicionar.Click += (_, _) => IrParaAdicionar();
            adicionar.Tag = "adicionar";
            caixa.AddView(adicionar, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        }
        _rodape.AddView(caixa);
    }

    // ------------------------------------------------------------------------------------ denunciar

    void IrParaDenunciar(EmoteDoGrupo e)
    {
        _pagina = Pagina.Denunciar;
        _corpo.RemoveAllViews();
        _rodape.RemoveAllViews();
        _celulas.Clear();
        _titulo.Text = $"Denunciar :{e.Nome}:";
        _total.Text = "";
        _corpo.AddView(Tema.Texto(this, "O que há de errado?", 15, negrito: true));
        var escolhas = new RadioGroup(this) { Orientation = Android.Widget.Orientation.Vertical };
        var codigos = new Dictionary<int, string>();
        foreach (var (_, rotulo, codigo) in Denuncia.Categorias)
        {
            var opcao = new RadioButton(this) { Text = rotulo, Id = View.GenerateViewId() };
            opcao.SetTextColor(Tema.CorTexto);
            opcao.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
            opcao.SetMinHeight(Tema.Dp(this, 48));
            codigos[opcao.Id] = codigo;
            escolhas.AddView(opcao, new RadioGroup.LayoutParams(Tema.Cheio, Tema.Ajusta));
        }
        _corpo.AddView(escolhas);
        var rotuloDetalhes = Tema.Texto(this, "Detalhes (opcional)", 14, Tema.TextoApagado);
        rotuloDetalhes.SetPadding(0, Tema.Dp(this, 8), 0, Tema.Dp(this, 6));
        _corpo.AddView(rotuloDetalhes);
        var detalhes = CaixaDeTexto.Campo(this, "", Denuncia.TextoMax, null, semSugestoes: false);
        detalhes.SetSingleLine(false);
        detalhes.SetMinLines(2);
        detalhes.ContentDescription = "Detalhes da denúncia, opcional";
        _corpo.AddView(detalhes);
        var erro = Tema.Texto(this, "", 14, Tema.Erro);
        erro.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        erro.Visibility = ViewStates.Gone;
        erro.SetPadding(0, Tema.Dp(this, 8), 0, 0);
        _corpo.AddView(erro);

        var cancelar = Tema.Botao(this, "Cancelar", principal: false);
        cancelar.Click += (_, _) => Voltar();
        var enviar = Tema.Botao(this, "Enviar denúncia");
        enviar.Enabled = false;
        enviar.Alpha = 0.45f;
        escolhas.CheckedChange += (_, _) => { enviar.Enabled = true; enviar.Alpha = 1f; };
        enviar.Click += async (_, _) =>
        {
            if (!codigos.TryGetValue(escolhas.CheckedRadioButtonId, out var categoria)) return;
            enviar.Enabled = false;
            enviar.Text = "Enviando…";
            erro.Visibility = ViewStates.Gone;
            var r = await Sessao.DenunciarEmoteAsync(_grupo, e.Id, categoria, detalhes.Text);
            const string recebida = "Recebemos sua denúncia. Quem enviou não fica sabendo que foi você.";
            if (r.Ok)
            {
                Aviso(recebida);
                if (_pagina == Pagina.Denunciar && _ativa) Mostrar(Pagina.Grade);
                return;
            }
            enviar.Enabled = true;
            enviar.Text = "Enviar denúncia";
            erro.Text = r.Texto ?? RegrasDoGrupoDeEmotes.SemRede;
            erro.Visibility = ViewStates.Visible;
            if (!_ativa || _pagina != Pagina.Denunciar) Aviso(erro.Text);
        };
        var botoes = CaixaDoApp.LinhaDeBotoes(this, new View[] { cancelar, enviar });
        botoes.SetPadding(Tema.Dp(this, 16), Tema.Dp(this, 8), Tema.Dp(this, 16), Tema.Dp(this, 12));
        _rodape.AddView(botoes);
        _rolagem.ScrollTo(0, 0);
    }
}
