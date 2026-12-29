using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>
/// Os emotes para escolher (spec 060, 5.1; spec 061, plano 3.2), dentro do próprio campo: colunas pela largura, alvos de 48 dp ou mais e rolagem quando a tela é baixa (deitado).
/// Sem emote de grupo são só as fileiras da Mumu. Com grupo entram abas que rolam até a seção e um título em cada uma; com mais de 30, a lupa
/// no começo da linha das abas, que abre a busca no lugar delas (uma linha a mais comeria a altura).
/// </summary>
sealed class GradeDeEmotes : LinearLayout
{
    // 7 × 3 em pé, como no PC; com largura para onze colunas viram duas fileiras, porque deitado o que falta é altura
    const int Alvo = 48, AlturaDaCelula = 52, Colunas = 7, ColunasDeitado = 11, AlturaDoTitulo = 28;
    const int ComBusca = 30, Andando = 21;
    public const int LadoDoEmote = 40;

    sealed record Secao(string? Grupo, string Nome, IReadOnlyList<Emote> Emotes);

    readonly Action<string> _escolher;
    readonly Func<int> _acima;
    readonly ImageView _lupa, _voltar;
    readonly LinearLayout _topo, _abas;
    readonly HorizontalScrollView _faixaDasAbas;
    readonly EditText _busca;
    readonly Rolagem _rolagem;
    readonly Celulas _celulas;
    readonly TextView _nada;
    List<Secao> _secoes = [], _mostradas = [];
    string _forma = "";
    bool _temBusca, _baixa;
    int _marcada, _tocada = -1;

    /// <summary>A busca ganhou ou perdeu o foco: quem hospeda abre espaço para o teclado.</summary>
    public event Action<bool>? Buscando;

    /// <param name="acima">A altura que o resto do campo já toma acima da grade, para os dois juntos não passarem de metade da tela em pé.</param>
    public GradeDeEmotes(Context c, Action<string> escolher, Func<int> acima) : base(c)
    {
        _escolher = escolher;
        _acima = acima;
        var p = Paleta.De(c);
        Orientation = Android.Widget.Orientation.Vertical;

        _busca = new EditText(c) { Hint = "Buscar" };
        _busca.SetSingleLine(true);
        _busca.InputType = InputTypes.ClassText | InputTypes.TextFlagNoSuggestions;
        _busca.ImeOptions = (ImeAction)((int)ImeAction.Search | (int)ImeFlags.NoExtractUi | (int)ImeFlags.NoFullscreen);
        _busca.SetTextColor(p.CorTexto);
        _busca.SetHintTextColor(p.TextoApagado);
        _busca.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        _busca.SetMinHeight(Tema.Dp(c, Alvo));
        _busca.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 4), Tema.Dp(c, 16), Tema.Dp(c, 4));
        _busca.Background = Tema.Forma(c, Color.Transparent, 24, p.Borda);   // mais leve que o campo de mensagem, logo acima
        _busca.Visibility = ViewStates.Gone;
        _busca.AfterTextChanged += (_, _) => Filtrar(doTopo: true);
        _busca.FocusChange += (_, e) => Buscando?.Invoke(e.HasFocus);
        _busca.EditorAction += (_, e) =>
        {
            bool enter = e.Event is { KeyCode: Keycode.Enter };
            e.Handled = e.ActionId == ImeAction.Search || enter;
            bool agora = e.ActionId == ImeAction.Search || (enter && e.Event!.Action == KeyEventActions.Down);
            if (agora && Procurado.Length > 0 && _mostradas.Count > 0) _escolher(_mostradas[0].Emotes[0].Nome);
        };

        _abas = Tema.Linha(c);
        _faixaDasAbas = new HorizontalScrollView(c) { HorizontalScrollBarEnabled = false };
        _faixaDasAbas.AddView(_abas);
        _lupa = BotaoDeIcone(c, Resource.Drawable.ic_busca, p.TextoApagado, "Buscar emotes");
        _lupa.Click += (_, _) => AbrirBusca(teclado: true);
        _voltar = BotaoDeIcone(c, Resource.Drawable.ic_voltar, p.CorTexto, "Fechar a busca");
        _voltar.Visibility = ViewStates.Gone;
        _voltar.Click += (_, _) => FecharBusca();
        _topo = Tema.Linha(c);
        _topo.SetPadding(0, Tema.Dp(c, 4), 0, Tema.Dp(c, 4));
        _topo.AddView(_lupa, Tema.Lp(Tema.Dp(c, Alvo), Tema.Dp(c, Alvo)));
        _topo.AddView(_voltar, Tema.Lp(Tema.Dp(c, Alvo), Tema.Dp(c, Alvo)));
        _topo.AddView(_busca, Tema.Lp(0, Tema.Ajusta, 1));
        _topo.AddView(_faixaDasAbas, Tema.Lp(0, Tema.Ajusta, 1));
        AddView(_topo, new LayoutParams(Tema.Cheio, Tema.Ajusta));
        // com teclado físico o foco fica na grade, e a primeira letra abre a busca
        Focusable = FocusableInTouchMode = true;
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) DefaultFocusHighlightEnabled = false;

        _celulas = new Celulas(this);
        _rolagem = new Rolagem(this);
        _rolagem.AddView(_celulas);
        var meio = new FrameLayout(c);
        meio.AddView(_rolagem, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta));
        _nada = Tema.Texto(c, "Nenhum emote com esse nome.", 14, p.TextoApagado);
        _nada.Gravity = GravityFlags.Center;
        _nada.Visibility = ViewStates.Gone;
        _nada.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        meio.AddView(_nada, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, GravityFlags.Center));
        AddView(meio, new LayoutParams(Tema.Cheio, Tema.Ajusta));
    }

    static ImageView BotaoDeIcone(Context c, int icone, Color cor, string descricao)
    {
        var b = Tema.Icone(c, icone, cor, Alvo);
        int folga = Tema.Dp(c, 13);
        b.SetPadding(folga, folga, folga, folga);
        b.Background = Tema.Tocavel(c, Color.Transparent, 24);
        b.Clickable = b.Focusable = true;
        b.ContentDescription = descricao;
        return b;
    }

    string Procurado => (_busca.Text ?? "").Trim().Replace(":", "").ToLowerInvariant();
    bool ComSecoes => _temBusca || _secoes.Count > 1;
    bool ComTitulos => _secoes.Count > 1 && !_baixa;

    /// <summary>Busca com o teclado em celular deitado: os títulos das seções saem, senão a fileira de resultados fica atrás do teclado.</summary>
    public bool Baixa
    {
        set
        {
            if (_baixa == value) return;
            _baixa = value;
            _celulas.Definir();
        }
    }

    /// <summary>A busca está com o foco (e, num aparelho sem teclado físico, com o teclado aberto).</summary>
    public bool NaBusca => _busca.IsFocused;

    bool BuscaAberta => _busca.Visibility == ViewStates.Visible;
    bool ComTecladoFisico => Resources!.Configuration is { Keyboard: not Android.Content.Res.KeyboardType.Nokeys, HardKeyboardHidden: HardKeyboardHidden.No };
    InputMethodManager? Teclado => (InputMethodManager?)Context!.GetSystemService(Context.InputMethodService);

    void AbrirBusca(bool teclado)
    {
        MostrarBusca(true);
        _busca.RequestFocus();
        if (teclado) _busca.Post(() => { if (BuscaAberta && IsShown) Teclado?.ShowSoftInput(_busca, ShowFlags.Implicit); });
    }

#if DEBUG && STREEMU_DEV
    public bool SandboxBuscaAberta => BuscaAberta;

    /// <summary>Sandbox: abre a busca como o toque na lupa e escreve. Falso se o menu não tem busca.</summary>
    public bool SandboxBuscar(string texto)
    {
        if (!_temBusca) return false;
        AbrirBusca(teclado: true);
        _busca.Text = texto;
        _busca.SetSelection(texto.Length);
        return true;
    }
#endif

    /// <summary>Volta às abas e limpa. Falso se a busca não estava aberta: é o que o Voltar consome antes de fechar o menu.</summary>
    public bool FecharBusca()
    {
        if (!BuscaAberta) return false;
        if (_busca.IsFocused) Teclado?.HideSoftInputFromWindow(WindowToken, HideSoftInputFlags.None);
        _busca.Text = "";
        _busca.ClearFocus();
        MostrarBusca(false);
        _lupa.RequestFocus();   // o TalkBack e o teclado continuam de onde a busca começou
        return true;
    }

    void MostrarBusca(bool aberta)
    {
        _busca.Visibility = _voltar.Visibility = aberta ? ViewStates.Visible : ViewStates.Gone;
        _lupa.Visibility = !aberta && _temBusca ? ViewStates.Visible : ViewStates.Gone;
        // com busca e uma seção só, a linha leva a aba dela: a lupa não fica sozinha
        _faixaDasAbas.Visibility = !aberta && _abas.ChildCount > 0 ? ViewStates.Visible : ViewStates.Gone;
    }

    /// <summary>A grade vai aparecer: começa do alto e sem busca, e pede as imagens que faltam.</summary>
    public void Abrir()
    {
        _busca.Text = "";
        MostrarBusca(false);
        _tocada = -1;
        Atualizar();
        _rolagem.ScrollTo(0, 0);
        Marcar(0);
        // na live só a célula desenhada pede a imagem dela; fora dela o menu inteiro já vai chegando
        if (!Sessao.ServicoDosEmotes.AoVivo) Sessao.ServicoDosEmotes.QuererDoMenu(Sessao.Emotes);
        if (_temBusca && ComTecladoFisico) RequestFocus();
    }

    /// <summary>O catálogo mudou ou uma imagem chegou. Só remonta se o que se escolhe mudou; a rolagem e a busca ficam.</summary>
    public void Atualizar()
    {
        var conjunto = Sessao.Emotes;
        List<Secao> secoes = [new(null, "Mumu", conjunto.MenuDosGlobais), .. conjunto.MenuDosGrupos.Select(g => new Secao(g.Grupo.Id, g.Grupo.Nome, g.Emotes))];
        bool temBusca = secoes.Sum(s => s.Emotes.Count) > ComBusca;
        string forma = temBusca + string.Concat(secoes.Select(s => $"|{s.Grupo}/{s.Nome}:{string.Join(',', s.Emotes.Select(e => $"{e.Nome}={e.Id}"))}"));
        if (forma == _forma) { _celulas.Refazer(); return; }
        _forma = forma;
        _secoes = secoes;
        _temBusca = temBusca;
        if (!temBusca && _busca.Length() > 0) _busca.Text = "";
        MontarAbas();
        MostrarBusca(temBusca && BuscaAberta);
        _topo.Visibility = ComSecoes ? ViewStates.Visible : ViewStates.Gone;
        Filtrar(doTopo: false);
    }

    void Filtrar(bool doTopo)
    {
        string q = Procurado;
        _mostradas = q.Length == 0
            ? [.. _secoes.Where(s => s.Emotes.Count > 0)]
            : [.. _secoes.Select(s => s with { Emotes = [.. s.Emotes.Where(e => e.Nome.Contains(q, StringComparison.Ordinal))] }).Where(s => s.Emotes.Count > 0)];
        _nada.Visibility = q.Length > 0 && _mostradas.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        if (doTopo)
        {
            _rolagem.ScrollTo(0, 0);
            _tocada = -1;
            // a aba marcada é a do que ficou no alto
            if (_mostradas.Count > 0) Marcar(Math.Max(0, _secoes.FindIndex(s => s.Grupo == _mostradas[0].Grupo)));
        }
        _celulas.Definir();
    }

    void MontarAbas()
    {
        var c = Context!;
        _abas.RemoveAllViews();
        if (!ComSecoes) return;
        for (int i = 0; i < _secoes.Count; i++)
        {
            int qual = i;
            var aba = Tema.Texto(c, _secoes[i].Nome, 14, negrito: true);
            aba.Gravity = GravityFlags.Center;
            aba.SetSingleLine(true);
            aba.Ellipsize = TextUtils.TruncateAt.End;
            aba.SetMaxWidth(Tema.Dp(c, 180));
            aba.SetMinWidth(Tema.Dp(c, 64));
            aba.SetPadding(Tema.Dp(c, 16), 0, Tema.Dp(c, 16), 0);
            aba.Clickable = aba.Focusable = true;
            aba.Click += (_, _) => IrPara(qual);
            _abas.AddView(aba, Tema.Lp(Tema.Ajusta, Tema.Dp(c, Alvo)));
        }
        _marcada = -1;
        Marcar(0);
    }

    // a aba rola até a seção; não troca de página
    void IrPara(int secao)
    {
        _tocada = secao;
        Marcar(secao);
        string? grupo = _secoes[secao].Grupo;
        int onde = _mostradas.FindIndex(s => s.Grupo == grupo);
        if (onde < 0) return;
        int y = _celulas.Topo(onde);
        if (Tema.AnimacoesLigadas(Context!)) _rolagem.SmoothScrollTo(0, y); else _rolagem.ScrollTo(0, y);
    }

    void Marcar(int secao)
    {
        if (secao == _marcada || secao >= _abas.ChildCount) return;
        _marcada = secao;
        var c = Context!;
        var p = Paleta.De(c);
        for (int i = 0; i < _abas.ChildCount; i++)
        {
            var aba = (TextView)_abas.GetChildAt(i)!;
            aba.Selected = i == secao;
            aba.SetTextColor(i == secao ? p.CorTexto : p.TextoApagado);
            aba.Background = Tema.Tocavel(c, i == secao ? p.Campo : Color.Transparent, 24);
        }
        var marcada = _abas.GetChildAt(secao)!;
        _faixaDasAbas.SmoothScrollTo(Math.Max(0, marcada.Left - Tema.Dp(c, 24)), 0);
    }

    // a seção à vista fica marcada; a que foi tocada continua, mesmo que a lista não role até ela ficar no alto
    void MarcarPelaRolagem()
    {
        if (_tocada >= 0 || _abas.ChildCount == 0 || _mostradas.Count == 0) return;
        int y = _rolagem.ScrollY + Tema.Dp(Context!, AlturaDaCelula / 2), atual = 0;
        for (int i = 0; i < _mostradas.Count; i++) if (_celulas.Topo(i) <= y) atual = i;
        Marcar(Math.Max(0, _secoes.FindIndex(s => s.Grupo == _mostradas[atual].Grupo)));
    }

    /// <summary>
    /// Sem grupo, nunca mais que quatro fileiras; com seções, cinco (e pelo menos duas com o título). A grade fica em até 40% da tela, contando a linha das abas,
    /// e em pé o campo inteiro não passa de metade: o que sobra em cima é das mensagens.
    /// </summary>
    int AlturaMaxima()
    {
        var c = Context!;
        var medidas = Resources!.DisplayMetrics!;
        int tela = (int)(medidas.HeightPixels * 0.4);
        if (medidas.HeightPixels > medidas.WidthPixels) tela = Math.Min(tela, Math.Max(0, medidas.HeightPixels / 2 - _acima() - Tema.Dp(c, 16)));
        if (!ComSecoes) return Math.Min(Tema.Dp(c, 4 * AlturaDaCelula), tela);
        int titulo = ComTitulos ? AlturaDoTitulo : 0;
        return Math.Min(Tema.Dp(c, 5 * AlturaDaCelula), Math.Max(tela - _topo.MeasuredHeight, Tema.Dp(c, 2 * AlturaDaCelula + titulo)));
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        // digitar com o foco num emote ou numa aba: a busca abre e a letra entra nela
        if (_temBusca && !_busca.IsFocused && e is { Action: KeyEventActions.Down, UnicodeChar: > ' ' } && !e.IsCtrlPressed)
        {
            AbrirBusca(teclado: false);
            if (_busca.IsFocused) return _busca.DispatchKeyEvent(e);
        }
        return base.DispatchKeyEvent(e);
    }

    sealed class Rolagem : ScrollView
    {
        readonly GradeDeEmotes _dona;

        public Rolagem(GradeDeEmotes dona) : base(dona.Context)
        {
            _dona = dona;
            // a borda esmaecida diz que há mais para rolar
            VerticalFadingEdgeEnabled = true;
            SetFadingEdgeLength(Tema.Dp(dona.Context!, 20));
        }

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            int maximo = _dona.AlturaMaxima();
            if (MeasureSpec.GetMode(heightMeasureSpec) != MeasureSpecMode.Unspecified) maximo = Math.Min(maximo, MeasureSpec.GetSize(heightMeasureSpec));
            // com busca a altura não muda enquanto se filtra
            var modo = MeasureSpecMode.AtMost;
            if (_dona._temBusca) (maximo, modo) = (Math.Min(maximo, _dona._celulas.AlturaDeTudo(MeasureSpec.GetSize(widthMeasureSpec))), MeasureSpecMode.Exactly);
            base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec(maximo, modo));
        }

        protected override void OnLayout(bool changed, int l, int t, int r, int b)
        {
            base.OnLayout(changed, l, t, r, b);
            _dona._celulas.Posicionar();
        }

        protected override void OnScrollChanged(int l, int t, int oldl, int oldt)
        {
            base.OnScrollChanged(l, t, oldl, oldt);
            _dona._celulas.Posicionar();
            _dona.MarcarPelaRolagem();
        }

        public override bool OnInterceptTouchEvent(MotionEvent? ev)
        {
            if (ev?.Action == MotionEventActions.Down) _dona._tocada = -1;
            return base.OnInterceptTouchEvent(ev);
        }
    }

    /// <summary>
    /// As fileiras. Só existem botões para o que cabe na altura da rolagem, mais uma folga: um catálogo de centenas de emotes não vira centenas de views.
    /// O botão de um lugar é sempre o mesmo resto da divisão, para o foco (teclado, TalkBack) continuar no emote em que estava enquanto ele está à vista.
    /// </summary>
    sealed class Celulas(GradeDeEmotes dona) : ViewGroup(dona.Context)
    {
        readonly record struct Lugar(Emote Emote, string? Grupo, string NomeDoGrupo, int Coluna, int Y);

        readonly List<Lugar> _lugares = [];
        readonly List<TextView> _titulos = [];
        readonly List<int> _topos = [];
        readonly List<BotaoDeEmote> _botoes = [];
        readonly List<int> _lugarDoBotao = [];
        int _colunas = 1;

        int Largura => MeasuredWidth / _colunas;
        int Altura => Tema.Dp(Context!, AlturaDaCelula);

        public int Topo(int secao) => secao < _topos.Count ? _topos[secao] : 0;

        public void Definir()
        {
            for (int i = 0; i < _lugarDoBotao.Count; i++) _lugarDoBotao[i] = -1;
            RequestLayout();
        }

        public void Refazer() { foreach (var b in _botoes) b.Refazer(); }

        static int ColunasEm(Context c, int largura)
        {
            int cabem = largura / Tema.Dp(c, Alvo);
            return cabem >= ColunasDeitado ? ColunasDeitado : Math.Clamp(cabem, 1, Colunas);
        }

        /// <summary>A altura sem filtro nenhum, para a busca não encolher o menu.</summary>
        public int AlturaDeTudo(int largura)
        {
            int colunas = ColunasEm(Context!, largura), titulo = dona.ComTitulos ? Tema.Dp(Context!, AlturaDoTitulo) : 0;
            return dona._secoes.Sum(s => s.Emotes.Count == 0 ? 0 : titulo + (s.Emotes.Count + colunas - 1) / colunas * Altura);
        }

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            var c = Context!;
            int largura = MeasureSpec.GetSize(widthMeasureSpec);
            _colunas = ColunasEm(c, largura);
            bool comTitulos = dona.ComTitulos;
            int titulos = comTitulos ? dona._mostradas.Count : 0, y = 0;
            while (_titulos.Count < titulos)
            {
                var t = Tema.Texto(c, "", 13, Paleta.De(c).TextoApagado, negrito: true);
                t.Gravity = GravityFlags.CenterVertical;
                t.SetPadding(Tema.Dp(c, 8), 0, Tema.Dp(c, 8), 0);
                t.SetSingleLine(true);
                t.Ellipsize = TextUtils.TruncateAt.End;
                if (OperatingSystem.IsAndroidVersionAtLeast(28)) t.AccessibilityHeading = true;
                _titulos.Add(t);
                AddViewInLayout(t, -1, new LayoutParams(Tema.Cheio, Tema.Ajusta), true);
            }
            for (int i = 0; i < _titulos.Count; i++) _titulos[i].Visibility = i < titulos ? ViewStates.Visible : ViewStates.Gone;
            _lugares.Clear();
            _topos.Clear();
            for (int s = 0; s < dona._mostradas.Count; s++)
            {
                var secao = dona._mostradas[s];
                _topos.Add(y);
                if (comTitulos)
                {
                    _titulos[s].Text = secao.Nome;
                    _titulos[s].Measure(MeasureSpec.MakeMeasureSpec(largura, MeasureSpecMode.Exactly), MeasureSpec.MakeMeasureSpec(Tema.Dp(c, AlturaDoTitulo), MeasureSpecMode.Exactly));
                    y += Tema.Dp(c, AlturaDoTitulo);
                }
                for (int i = 0; i < secao.Emotes.Count; i++) _lugares.Add(new Lugar(secao.Emotes[i], secao.Grupo, secao.Nome, i % _colunas, y + i / _colunas * Altura));
                y += (secao.Emotes.Count + _colunas - 1) / _colunas * Altura;
            }
            // as fileiras que a rolagem mostra, mais a cortada e uma de folga de cada lado
            int quantos = Math.Min(_lugares.Count, (dona.AlturaMaxima() / Altura + 4) * _colunas);
            while (_botoes.Count < quantos)
            {
                var b = new BotaoDeEmote(c, Tema.Dp(c, LadoDoEmote)) { Visibility = ViewStates.Invisible };
                b.Background = Tema.Tocavel(c, Color.Transparent, 12);
                b.Click += (_, _) => { if (b.Emote is { } e) dona._escolher(e.Nome); };
                _botoes.Add(b);
                _lugarDoBotao.Add(-1);
                AddViewInLayout(b, -1, new LayoutParams(Tema.Cheio, Tema.Ajusta), true);
            }
            foreach (var b in _botoes) b.Measure(MeasureSpec.MakeMeasureSpec(largura / _colunas, MeasureSpecMode.Exactly), MeasureSpec.MakeMeasureSpec(Altura, MeasureSpecMode.Exactly));
            for (int i = 0; i < _lugarDoBotao.Count; i++) _lugarDoBotao[i] = -1;
            SetMeasuredDimension(largura, y);
        }

        protected override void OnLayout(bool changed, int l, int t, int r, int b)
        {
            if (dona.ComTitulos)
                for (int i = 0; i < dona._mostradas.Count && i < _titulos.Count; i++)
                    _titulos[i].Layout(0, _topos[i], MeasuredWidth, _topos[i] + _titulos[i].MeasuredHeight);
            Posicionar();
        }

        /// <summary>Leva os botões para o que está à vista e escolhe quais se mexem (os primeiros 21; o resto, sob o dedo ou o foco).</summary>
        public void Posicionar()
        {
            if (_botoes.Count == 0 || dona._rolagem.Height <= 0) return;
            int alto = dona._rolagem.Height, de = dona._rolagem.ScrollY, ate = de + alto, andando = 0;
            int usados = 0;
            var emUso = new bool[_botoes.Count];
            for (int i = 0; i < _lugares.Count && usados < _botoes.Count; i++)
            {
                var lugar = _lugares[i];
                if (lugar.Y + Altura <= de - Altura || lugar.Y >= ate + Altura) continue;
                int qual = i % _botoes.Count;
                var b = _botoes[qual];
                emUso[qual] = true;
                usados++;
                if (_lugarDoBotao[qual] != i)
                {
                    _lugarDoBotao[qual] = i;
                    b.Definir(lugar.Emote);
                    b.ContentDescription = lugar.Grupo == null ? $"Mandar :{lugar.Emote.Nome}:" : $"emote {lugar.Emote.Nome}, do grupo {lugar.NomeDoGrupo}";
                    int x = lugar.Coluna * Largura;
                    b.Layout(x, lugar.Y, x + Largura, lugar.Y + Altura);
                    b.Visibility = ViewStates.Visible;
                }
                b.Anima = lugar.Y + Altura > de && lugar.Y < ate && lugar.Emote.Animado && andando++ < Andando;
            }
            for (int i = 0; i < _botoes.Count; i++)
            {
                if (emUso[i]) continue;
                _lugarDoBotao[i] = -1;
                _botoes[i].Anima = false;
                _botoes[i].Visibility = ViewStates.Invisible;
            }
        }
    }
}
