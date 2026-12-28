using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Views.Accessibility;
using Android.Views.InputMethods;
using Android.Widget;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>
/// Onde se escreve para a live (spec 041): a carinha da Mumu, até seis emojis de um toque (os que cabem), o campo e o enviar. O mesmo no player e na conversa de quem transmite; as cores são as da tela (<see cref="Paleta.De"/>).
/// Os emojis mandam sem abrir o teclado; o teclado só abre quando a pessoa toca no campo. Com largura de sobra (deitado, tablet) vira uma linha só, porque ali a altura é o que falta.
/// A carinha abre a grade dos emotes dentro do próprio campo, no lugar do teclado; quem usa esta peça liga o Voltar a <see cref="FecharGrade"/>.
/// Uso: <c>var campo = new CampoDeReagir(this, texto =&gt; peca.Reagir(texto));</c>
/// </summary>
sealed class CampoDeReagir : LinearLayout
{
    static readonly string[] Emojis = ["👍", "😂", "😮", "❤️", "🔥", "👏"];
    const int Alvo = 48, LarguraDeUmaLinha = 600;

    readonly Func<string, string?> _enviar;
    readonly LinearLayout _fila, _escrita, _linhas;
    readonly TextView _recusa;
    readonly EditText _campo;
    readonly List<View> _emojis = [];
    readonly ImageView? _olho;
    readonly BotaoDeEmote _mumu;
    GradeDeEmotes? _grade;   // só nasce quando abrem: são 21 imagens

    public event Action<bool>? GradeMudou;
    public bool GradeAberta => _grade?.Visibility == ViewStates.Visible;

    /// <param name="enviar">Nulo = foi; senão a frase da recusa, e o texto continua no campo.</param>
    /// <param name="mostrarMensagens">Se dado, a fila ganha o olho que esconde ou mostra as mensagens sobre o vídeo.</param>
    public CampoDeReagir(Context c, Func<string, string?> enviar, Action<bool>? mostrarMensagens = null) : base(c)
    {
        _enviar = enviar;
        var p = Paleta.De(c);
        Orientation = Android.Widget.Orientation.Vertical;
        _recusa = Tema.Texto(c, "", 13, p.Aviso);
        _recusa.SetPadding(Tema.Dp(c, 12), 0, Tema.Dp(c, 12), Tema.Dp(c, 4));
        _recusa.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        _recusa.Visibility = ViewStates.Gone;
        AddView(_recusa);
        _linhas = new LinearLayout(c);
        AddView(_linhas, new LayoutParams(Tema.Cheio, Tema.Ajusta));

        _fila = Tema.Linha(c);
        _mumu = new BotaoDeEmote(c, "smug", Tema.Dp(c, 32), mexe: false);
        _mumu.Click += (_, _) => { if (!FecharGrade()) AbrirGrade(); };
        MarcarMumu(false);
        _fila.AddView(_mumu, Tema.Lp(0, Tema.Dp(c, Alvo), 1));
        using var pinta = new Paint();
        // aparelho antigo sem o desenho mostraria um quadrado: o emoji não é oferecido
        foreach (string e in Emojis.Where(e => pinta.HasGlyph(e)))
        {
            var b = Tema.Texto(c, e, 24);
            b.SetTextSize(Android.Util.ComplexUnitType.Dip, 24);   // o alvo é fixo: a letra grande do sistema cortaria o emoji
            b.Gravity = GravityFlags.Center;
            b.SetIncludeFontPadding(false);
            b.Background = Tema.Tocavel(c, Color.Transparent, 24);
            b.Clickable = b.Focusable = true;
            b.ContentDescription = "Mandar " + e;
            string emoji = e;
            b.Click += (_, _) => Mandar(emoji);
            _emojis.Add(b);
            _fila.AddView(b, Tema.Lp(0, Tema.Dp(c, Alvo), 1));
        }
        if (mostrarMensagens != null)
        {
            _olho = Botao(c, Resource.Drawable.ic_olho, p.CorTexto, Color.Transparent);
            _olho.Click += (_, _) => { bool ligar = !PreferenciasDeReacoes.SobreOVideo; mostrarMensagens(ligar); MostrarOlho(ligar); };
            MostrarOlho(PreferenciasDeReacoes.SobreOVideo);
            _fila.AddView(_olho, Tema.Lp(Tema.Dp(c, Alvo), Tema.Dp(c, Alvo)));
        }

        _escrita = Tema.Linha(c);
        _campo = new EditText(c) { Hint = "Mande uma mensagem" };
        _campo.SetFilters([new InputFilterLengthFilter(Reacoes.MaximoDeTexto)]);
        _campo.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences | InputTypes.TextFlagAutoCorrect;
        // deitado, o teclado do Android abre um editor em tela cheia e esconderia a live
        _campo.ImeOptions = (ImeAction)((int)ImeAction.Send | (int)ImeFlags.NoExtractUi | (int)ImeFlags.NoFullscreen);
        _campo.SetTextColor(p.CorTexto);
        _campo.SetHintTextColor(p.TextoApagado);
        _campo.SetTextSize(Android.Util.ComplexUnitType.Sp, 16);
        _campo.SetMinHeight(Tema.Dp(c, Alvo));
        _campo.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 6), Tema.Dp(c, 16), Tema.Dp(c, 6));
        _campo.Background = Tema.Forma(c, p.Campo, 24, p.Borda);
        _campo.EditorAction += (_, e) =>
        {
            bool enter = e.Event is { KeyCode: Keycode.Enter } t;   // teclado físico
            e.Handled = e.ActionId == ImeAction.Send || enter;
            if (e.ActionId == ImeAction.Send || (enter && e.Event!.Action == KeyEventActions.Down)) MandarDoCampo();
        };
        _campo.AfterTextChanged += (_, _) => Recusar(null);
        // tocar no campo troca a grade pelo teclado (o primeiro toque só dá o foco, os seguintes são cliques)
        _campo.FocusChange += (_, e) => { if (e.HasFocus) FecharGrade(); };
        _campo.Click += (_, _) => FecharGrade();
        _escrita.AddView(_campo, Tema.Lp(0, Tema.Ajusta, 1));
        var enviarBt = Botao(c, Resource.Drawable.ic_aviao, Color.White, p.Destaque);
        enviarBt.ContentDescription = "Enviar";
        enviarBt.Click += (_, _) => MandarDoCampo();
        var lpE = Tema.Lp(Tema.Dp(c, Alvo), Tema.Dp(c, Alvo));
        lpE.LeftMargin = Tema.Dp(c, 8);
        _escrita.AddView(enviarBt, lpE);

        _linhas.AddView(_fila);
        _linhas.AddView(_escrita);
        Arranjar();
    }

    static ImageView Botao(Context c, int icone, Color cor, Color fundo)
    {
        var b = Tema.Icone(c, icone, cor, Alvo);
        int folga = Tema.Dp(c, 12);
        b.SetPadding(folga, folga, folga, folga);
        b.Background = Tema.Tocavel(c, fundo, 24);
        b.Clickable = b.Focusable = true;
        return b;
    }

    void MostrarOlho(bool ligado)
    {
        _olho!.SetImageResource(ligado ? Resource.Drawable.ic_olho : Resource.Drawable.ic_olho_cortado);
        _olho.ContentDescription = ligado ? "Esconder as mensagens dos vídeos" : "Mostrar as mensagens dos vídeos";
    }

    /// <summary>O texto do campo vazio, para dizer a quem vai a mensagem quando há mais de uma live.</summary>
    public string Dica { set => _campo.Hint = value; }

    void MandarDoCampo()
    {
        string escrito = _campo.Text ?? "";
        if (Reacoes.Limpar(escrito).Length == 0) return;
        if (Mandar(escrito)) _campo.Text = "";
    }

    bool Mandar(string texto)
    {
        string? recusa = _enviar(texto);
        Recusar(recusa);
        return recusa == null;
    }

    void Recusar(string? frase)
    {
        _recusa.Text = frase ?? "";
        _recusa.Visibility = frase == null ? ViewStates.Gone : ViewStates.Visible;
    }

    /// <summary>Fecha o teclado e a grade e solta o foco. <paramref name="limpar"/>: o campo passou a ser de outra live.</summary>
    public void Soltar(bool limpar)
    {
        FecharGrade();
        EsconderTeclado();
        Recusar(null);
        if (limpar) _campo.Text = "";
    }

    void EsconderTeclado()
    {
        ((InputMethodManager?)Context!.GetSystemService(Context.InputMethodService))?.HideSoftInputFromWindow(WindowToken, HideSoftInputFlags.None);
        _campo.ClearFocus();
    }

    public void AbrirGrade()
    {
        if (GradeAberta) return;
        EsconderTeclado();   // antes de a grade aparecer: se o foco voltar ao campo, ela ainda não é fechada por isso
        if (_grade == null) AddView(_grade = new GradeDeEmotes(Context!, Escolher), new LayoutParams(Tema.Cheio, Tema.Ajusta));
        _grade.Visibility = ViewStates.Visible;
        MarcarMumu(true);
        GradeMudou?.Invoke(true);
    }

    /// <returns>Se havia grade aberta: é o que o Voltar consome antes de fechar o campo.</returns>
    public bool FecharGrade()
    {
        if (!GradeAberta) return false;
        _grade!.Visibility = ViewStates.Gone;
        MarcarMumu(false);
        GradeMudou?.Invoke(false);
        return true;
    }

    protected override void OnVisibilityChanged(View changedView, ViewStates visibility)
    {
        base.OnVisibilityChanged(changedView, visibility);
        if (visibility == ViewStates.Visible && IsAttachedToWindow && IsShown) _ = ImagensDosEmotes.AquecerAsync(Resources!, Tema.Dp(Context!, GradeDeEmotes.LadoDoEmote));
    }

    void MarcarMumu(bool aberta)
    {
        _mumu.Background = Tema.Tocavel(Context!, aberta ? Paleta.De(Context!).Campo : Color.Transparent, 24);
        _mumu.ContentDescription = aberta ? "Fechar os emotes da Mumu" : "Abrir os emotes da Mumu";
    }

    // com o campo vazio manda na hora, como os emojis; com texto, o código entra onde está o cursor. A recusa fica à vista com a grade fechada
    void Escolher(string id)
    {
        string codigo = $":{id}:", escrito = _campo.Text ?? "";
        if (Reacoes.Limpar(escrito).Length == 0)
        {
            FecharGrade();
            Mandar(codigo);
            return;
        }
        int a = _campo.SelectionStart, b = _campo.SelectionEnd;
        int de = a < 0 ? escrito.Length : Math.Min(a, b), ate = a < 0 ? escrito.Length : Math.Max(a, b);
        string novo = (de > 0 && !char.IsWhiteSpace(escrito[de - 1]) ? " " : "") + codigo + (ate < escrito.Length && !char.IsWhiteSpace(escrito[ate]) ? " " : "");
        FecharGrade();
        // o filtro do campo cortaria o código ao meio: ou cabe inteiro, ou não entra
        if (escrito.Length - (ate - de) + novo.Length > Reacoes.MaximoDeTexto) { Recusar($"O emote não cabe: a mensagem vai até {Reacoes.MaximoDeTexto} caracteres."); return; }
        _campo.EditableText!.Replace(de, ate, new Java.Lang.String(novo));
        _campo.SetSelection(de + novo.Length);
    }

    protected override void OnConfigurationChanged(Configuration? newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        Arranjar();
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        // tela muito estreita: menos emojis, nunca alvos menores; a carinha da Mumu fica
        // pela largura nova desta view: aqui os filhos ainda têm a antiga (zero, na primeira abertura)
        int cabem = Math.Max(0, w / Tema.Dp(Context!, Alvo) - (_olho != null ? 2 : 1));
        if (w != oldw) Post(() => { for (int i = 0; i < _emojis.Count; i++) _emojis[i].Visibility = i < cabem || _linhas.Orientation == Android.Widget.Orientation.Horizontal ? ViewStates.Visible : ViewStates.Gone; });
    }

    void Arranjar()
    {
        var c = Context!;
        bool umaLinha = c.Resources!.Configuration!.ScreenWidthDp >= LarguraDeUmaLinha;
        _linhas.Orientation = umaLinha ? Android.Widget.Orientation.Horizontal : Android.Widget.Orientation.Vertical;
        _linhas.SetGravity(GravityFlags.CenterVertical);
        int quantos = _emojis.Count + (_olho != null ? 2 : 1);   // a Mumu, os emojis e o olho
        _fila.LayoutParameters = umaLinha ? Tema.Lp(Tema.Dp(c, Alvo) * quantos, Tema.Ajusta) : Tema.Lp(Tema.Cheio, Tema.Ajusta);
        var lp = umaLinha ? Tema.Lp(0, Tema.Ajusta, 1) : Tema.Lp(Tema.Cheio, Tema.Ajusta);
        if (umaLinha) lp.LeftMargin = Tema.Dp(c, 8); else lp.TopMargin = Tema.Dp(c, 4);
        _escrita.LayoutParameters = lp;
    }
}
