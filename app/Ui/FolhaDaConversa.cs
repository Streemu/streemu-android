using Android.App;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Streemu.Proto.Transmissao;
using Streemu.Ui.ReacoesNaTela;

namespace Streemu.Proto.Ui;

/// <summary>
/// A conversa da minha live (spec 041): uma folha que sobe de baixo, com as mensagens, o campo e "Permitir mensagens". Tocar na mensagem de alguém silencia essa pessoa até a live acabar.
/// Muda no lugar enquanto está aberta e fecha com a live. Uso: <c>FolhaDaConversa.Mostrar(this);</c>
/// </summary>
sealed class FolhaDaConversa
{
    const int MexerAoChegarMs = 5_000;

    readonly Activity _tela;
    readonly Dialog _dialogo;
    readonly LinearLayout _lista;
    readonly ScrollView _rolagem;
    readonly CampoDeReagir _campo;
    readonly TextView _permitir, _vazio;
    readonly Dictionary<int, (ConversaDeReacoes.Linha Linha, bool Calada, TextoComEmotes Vista, int Emotes)> _linhas = [];
    int _emotes;   // sobe quando chega imagem ou catálogo: as linhas com código são reescritas
    VoltarDaGrade? _voltar;
    bool _fechada;
    bool _vaiRolar;

    public static void Mostrar(Activity tela) { if (Anfitriao.NoAr) new FolhaDaConversa(tela).Abrir(); }

    FolhaDaConversa(Activity tela)
    {
        _tela = tela;
        _dialogo = new Dialog(tela);
        _dialogo.RequestWindowFeature((int)WindowFeatures.NoTitle);
        var folha = Tema.Coluna(tela);
        float r = Tema.Dp(tela, 24);
        var fundo = new GradientDrawable();
        fundo.SetColor(Tema.Cartao);
        fundo.SetCornerRadii([r, r, r, r, 0f, 0f, 0f, 0f]);
        folha.Background = fundo;
        int m = Tema.Dp(tela, 16);
        folha.SetPadding(m, m, m, m);

        var topo = Tema.Linha(tela);
        topo.AddView(Tema.Texto(tela, "Mensagens da live", 18, negrito: true), Tema.Lp(0, Tema.Ajusta, 1));
        _permitir = Tema.Texto(tela, "", 14, Tema.DestaqueSuave, negrito: true);
        _permitir.Gravity = GravityFlags.Center;
        _permitir.SetMinHeight(Tema.Dp(tela, 48));
        _permitir.SetPadding(Tema.Dp(tela, 12), 0, Tema.Dp(tela, 12), 0);
        _permitir.Background = Tema.Tocavel(tela, Color.Transparent, 12);
        _permitir.Clickable = _permitir.Focusable = true;
        _permitir.Click += (_, _) => Anfitriao.Permitir(!PreferenciasDeReacoes.Permitidas);
        topo.AddView(_permitir);
        folha.AddView(topo);

        _lista = Tema.Coluna(tela);
        _vazio = Tema.Texto(tela, "", 15, Tema.TextoApagado);
        _lista.AddView(_vazio);
        _rolagem = new ScrollView(tela);
        _rolagem.AddView(_lista);
        // a mensagem que não cabe some esmaecendo, em vez de sair cortada na borda
        _rolagem.VerticalFadingEdgeEnabled = true;
        _rolagem.SetFadingEdgeLength(Tema.Dp(tela, 16));
        // o teclado encolhe a lista por baixo: quem estava no fim continua no fim, senão a próxima mensagem não apareceria
        _rolagem.LayoutChange += (_, e) =>
        {
            int antes = e.OldBottom - e.OldTop, agora = e.Bottom - e.Top;
            _rolagem.Alpha = agora < Tema.Dp(tela, 40) ? 0f : 1f;   // deitado, o que sobra pode ser só uma fresta
            if (antes > 0 && antes != agora && NoFim(antes)) RolarAoFim();
        };
        // o peso faz a lista ceder espaço ao teclado, e não o campo
        folha.AddView(_rolagem, Tema.Lp(Tema.Cheio, 0, 1));
        _campo = new CampoDeReagir(tela, texto => Anfitriao.Ativo?.Responder(texto) ?? (Anfitriao.NoAr ? null : "A live acabou."));
        folha.AddView(_campo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        // o Voltar fecha a busca e a grade dos emotes antes da folha; no Android 16 ele não chega como tecla
        _campo.GradeMudou += aberta => { LigarVoltarDaGrade(aberta); Medir(comEmotes: aberta); };
        var margens = new Margens(m);
        // deitado, o título e quase toda a folga também saem: com eles, os resultados da busca ficavam cortados em cima do teclado
        _campo.SemAltura += sem =>
        {
            topo.Visibility = sem ? ViewStates.Gone : ViewStates.Visible;
            margens.Folga(folha, sem ? Tema.Dp(tela, 4) : m);
        };
        _dialogo.KeyPress += (_, e) => e.Handled = e.KeyCode == Keycode.Back && e.Event?.Action == KeyEventActions.Up && _campo.Voltar();
        folha.SetOnApplyWindowInsetsListener(margens);
        folha.ViewTreeObserver!.GlobalLayout += (_, _) => margens.MedirCoberto(folha);
        // girar o celular recria a tela, e o Android tira a janela da folha sem DismissEvent
        folha.ViewDetachedFromWindow += (_, _) => Soltar();
        _dialogo.SetContentView(folha);
    }

    void LigarVoltarDaGrade(bool aberta)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        if (aberta) _dialogo.OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, _voltar ??= new VoltarDaGrade(() => _campo.Voltar()));
        else if (_voltar != null) _dialogo.OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_voltar);
    }

    void Abrir()
    {
        var janela = _dialogo.Window!;
        janela.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
        janela.SetGravity(GravityFlags.Bottom);
        janela.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateHidden);
        Medir(comEmotes: false);
        AvisoDeReacoes.ConversaAberta = true;
        AvisoDeReacoes.Esconder(_tela);
        Anfitriao.ReacoesMudaram += AoMudar;
        ImagensDosEmotes.Mudaram += AoMudarEmotes;
        _dialogo.DismissEvent += (_, _) => Soltar();
        Redesenhar(rolar: true, abrindo: true);
        _dialogo.Show();
    }

    // com os emotes abertos a folha cresce: senão sobra uma fresta de lista, e a última mensagem fica cortada em cima deles
    void Medir(bool comEmotes)
    {
        var medidas = _tela.Resources!.DisplayMetrics!;
        double parte = medidas.HeightPixels <= medidas.WidthPixels ? 0.9 : comEmotes ? 0.78 : 0.6;
        _dialogo.Window!.SetLayout(Math.Min(Tema.Dp(_tela, 560), medidas.WidthPixels), (int)(medidas.HeightPixels * parte));
    }

    void Soltar()
    {
        if (_fechada) return;
        _fechada = true;
        Anfitriao.ReacoesMudaram -= AoMudar;
        ImagensDosEmotes.Mudaram -= AoMudarEmotes;
        AvisoDeReacoes.ConversaAberta = false;
    }

    void AoMudarEmotes() { _emotes++; AoMudar(); }

    void AoMudar() => _tela.RunOnUiThread(() =>
    {
        if (_fechada || _tela.IsDestroyed) return;   // com a tela destruída, o Dismiss mexeria numa janela que já saiu
        if (!Anfitriao.NoAr) { _dialogo.Dismiss(); return; }
        // só acompanha a última quem já estava no fim: quem subiu para reler fica onde está
        Redesenhar(rolar: _vaiRolar || NoFim(_rolagem.Height));
    });

    bool NoFim(int alturaDaRolagem) => _lista.Height - _rolagem.ScrollY - alturaDaRolagem <= Tema.Dp(_tela, 24);

    // a mensagem que chega entre o teclado encolher a lista e a rolagem marcada ainda conta como "no fim"
    void RolarAoFim()
    {
        _vaiRolar = true;
        _rolagem.Post(() => { _vaiRolar = false; _rolagem.ScrollTo(0, _lista.Height); });
    }

    /// <param name="abrindo">As que já estavam ali ficam com os emotes parados; só as que chegam se mexem.</param>
    void Redesenhar(bool rolar, bool abrindo = false)
    {
        if (Anfitriao.Ativo is not { } live) return;
        bool permitidas = PreferenciasDeReacoes.Permitidas;
        _permitir.Text = permitidas ? "Desligar" : "Ligar";
        _permitir.ContentDescription = permitidas ? "Desligar as mensagens da live" : "Ligar as mensagens da live";
        _campo.Visibility = permitidas ? ViewStates.Visible : ViewStates.Gone;
        if (!permitidas) _campo.FecharGrade();
        var linhas = live.Conversa;
        // a imagem que chega aumenta a linha: quem subiu para reler continua vendo a mesma mensagem no mesmo lugar
        View? ancora = rolar ? null : _linhas.Values.Select(x => (View)x.Vista).Where(v => v.Bottom > _rolagem.ScrollY).MinBy(v => v.Top);
        int topo = ancora?.Top ?? 0;
        _vazio.Text = !permitidas ? "Quem assiste não pode mandar mensagens." : live.PodemReagir == 0 ? "Ninguém assistindo pode mandar mensagem agora." : "Ninguém mandou nada ainda.";
        _vazio.Visibility = linhas.Count == 0 || !permitidas ? ViewStates.Visible : ViewStates.Gone;
        // muda no lugar: recriar a linha sob o dedo cancelaria o toque, e o leitor de tela perderia onde estava
        foreach (int n in _linhas.Keys.Except(linhas.Select(l => l.N)).ToList()) { _lista.RemoveView(_linhas[n].Vista); _linhas.Remove(n); }
        foreach (var l in linhas)
        {
            bool calada = !l.Mensagem.Eu && live.EstaSilenciado(l.Mensagem.De);
            if (_linhas.TryGetValue(l.N, out var antes) && antes.Linha == l && antes.Calada == calada && (antes.Emotes == _emotes || !l.Mensagem.Texto.Contains(':'))) continue;
            var vista = antes.Vista;
            if (vista == null) _lista.AddView(vista = NovaLinha(live, l.Mensagem));
            CartaoDeReacao.Escrever(vista, l.Mensagem, l.Vezes, l.Mensagem.Eu ? Tema.DestaqueSuave : CartaoDeReacao.CorDaPessoa(l.Mensagem.De, Tema.Atual.Claro));
            // o leitor de tela não lê a imagem: a linha com emote leva o código na descrição
            vista.Descricao = vista.Emotes == 0 ? null : $"{l.Mensagem.Nome}: {l.Mensagem.Texto}" + (l.Vezes > 1 ? $", {l.Vezes} vezes" : "");
            if (!abrindo && (antes.Linha == null || antes.Linha.Vezes != l.Vezes)) vista.Mexer(MexerAoChegarMs);
            vista.Alpha = calada ? 0.5f : 1f;
            _linhas[l.N] = (l, calada, vista, _emotes);
        }
        if (rolar) RolarAoFim();
        else if (ancora != null) _rolagem.Post(() => { if (ancora.Parent != null && ancora.Top != topo) _rolagem.ScrollBy(0, ancora.Top - topo); });
    }

    TextoComEmotes NovaLinha(Anfitriao live, MensagemDeReacao m)
    {
        var t = new TextoComEmotes(_tela, Tema.CorTexto);
        t.Gravity = GravityFlags.CenterVertical;
        t.SetPadding(Tema.Dp(_tela, 8), Tema.Dp(_tela, 6), Tema.Dp(_tela, 8), Tema.Dp(_tela, 6));
        if (m.Eu) return t;
        t.SetMinHeight(Tema.Dp(_tela, 48));
        t.Background = Tema.Tocavel(_tela, Color.Transparent, 12);
        t.Clickable = t.Focusable = true;
        t.Click += (_, _) =>
        {
            bool calada = live.EstaSilenciado(m.De);
            FolhaDeAcoes.Mostrar(_tela, m.Nome,
                [new AcaoDaFolha(calada ? Resource.Drawable.ic_som : Resource.Drawable.ic_sem_som, calada ? "Voltar a ouvir" : "Silenciar até a live acabar", () => live.Silenciar(m.De, !calada))]);
        };
        return t;
    }

    sealed class VoltarDaGrade(Action fechar) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => fechar();
    }

    /// <summary>A barra de gestos e o teclado embaixo da folha.</summary>
    sealed class Margens(int minimo) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        int _margens, _coberto, _minimo = minimo;

        /// <summary>A folga em cima e embaixo do conteúdo.</summary>
        public void Folga(View v, int nova)
        {
            _minimo = nova;
            v.SetPadding(v.PaddingLeft, nova, v.PaddingRight, v.PaddingBottom);
            Aplicar(v);
        }

        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            _margens = OperatingSystem.IsAndroidVersionAtLeast(30)
                ? insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.Ime()).Bottom
#pragma warning disable CA1422
                : insets.SystemWindowInsetBottom;
#pragma warning restore CA1422
            Aplicar(v);
            return insets;
        }

        /// <summary>A folha mais alta que o espaço acima do teclado passa por baixo dele, e as margens do sistema não contam isso (zeradas no Android 9, curtas no 16): o campo ficava cortado.</summary>
        public void MedirCoberto(View v)
        {
            var visivel = new Rect();
            v.GetWindowVisibleDisplayFrame(visivel);
            var local = new int[2];
            v.GetLocationOnScreen(local);
            int coberto = Math.Max(0, local[1] + v.Height - visivel.Bottom);
            if (coberto == _coberto) return;
            _coberto = coberto;
            v.Post(() => Aplicar(v));   // fora do layout em curso: mudar margens dentro dele se perde
        }

        void Aplicar(View v)
        {
            int baixo = Math.Max(_minimo, Math.Max(_margens, _coberto > 0 ? _coberto + _minimo : 0));
            if (v.PaddingBottom != baixo) v.SetPadding(v.PaddingLeft, v.PaddingTop, v.PaddingRight, baixo);
        }
    }
}
