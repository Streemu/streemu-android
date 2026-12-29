using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Provider;
using Android.Views;
using Android.Widget;
using Streemu.Emotes;
using Streemu.Net;
using Streemu.Proto.Transmissao;

namespace Streemu.Proto.Ui;

/// <summary>
/// Adicionar um emote (spec 061, plano 3.4): escolher a imagem no seletor do sistema, conferir como fica na conversa (fundo escuro e claro), dar um nome e enviar.
/// A conversão roda fora da thread da tela. O erro não apaga nada do que está preenchido. A imagem de origem e os quadros são soltos ao trocar, voltar ou sair.
/// </summary>
public partial class EmotesDoGrupoActivity
{
    const int CodigoEscolher = 61;

    enum Passo { Escolher, Preparando, Conferir }

    Passo _passo;
    FonteDeImagem? _fonte;
    PartesDoEmote? _partes;
    bool _quadrada, _preencher, _enviando;
    string _nomeDigitado = "", _nomeSugerido = "";
    string? _erroDaImagem, _erroDoEnvio;
    CancellationTokenSource? _preparo;
    int _tentativa;   // cada imagem ou envio novo: o que volta de um anterior não mexe na tela
    EditText? _campoDoNome;
    TextView? _erroDoCampo, _codigoDoNome, _enviar;

    void SoltarImagem()
    {
        _preparo?.Cancel();
        _preparo = null;
        _tentativa++;
        _fonte = null;
        _partes = null;
        _campoDoNome = null;
        _erroDoCampo = _codigoDoNome = _enviar = null;
        _enviando = false;
        _nomeDigitado = _nomeSugerido = "";
        _erroDaImagem = _erroDoEnvio = null;
        _preencher = false;
    }

    void IrParaAdicionar()
    {
        SoltarImagem();
        _pagina = Pagina.Adicionar;
        _passo = Passo.Escolher;
        DesenharAdicionar();
    }

    void Escolher()
    {
        // o seletor do sistema entrega só a imagem escolhida: nenhuma permissão de armazenamento
        Intent i;
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) i = new Intent(MediaStore.ActionPickImages).SetType("image/*");
        else
        {
            i = new Intent(Intent.ActionOpenDocument).SetType("image/*").AddCategory(Intent.CategoryOpenable);
            i.PutExtra(Intent.ExtraMimeTypes, new[] { "image/png", "image/jpeg", "image/gif", "image/webp" });
        }
        try { StartActivityForResult(i, CodigoEscolher); }
        catch (ActivityNotFoundException) { Aviso("Não encontrei um seletor de imagens neste celular."); }
    }

    protected override void OnActivityResult(int codigo, Result resultado, Intent? dados)
    {
        base.OnActivityResult(codigo, resultado, dados);
        if (codigo != CodigoEscolher || resultado != Result.Ok || dados?.Data is not { } uri) return;
        _pagina = Pagina.Adicionar;   // o Android pode ter recriado a tela enquanto o seletor estava aberto
        _ = PrepararAsync(uri);
    }

    /// <summary>Lê e converte a imagem fora da thread da tela. A que já estava pronta só sai quando a nova converte.</summary>
    internal async Task PrepararAsync(Android.Net.Uri uri)
    {
        _preparo?.Cancel();
        int esta = ++_tentativa;
        var cancelar = _preparo = new CancellationTokenSource();
        _enviando = false;
        _erroDaImagem = _erroDoEnvio = null;
        _passo = Passo.Preparando;
        DesenharAdicionar();
        var contexto = ApplicationContext!;
        try
        {
            var (fonte, partes, quadrada, nome) = await Task.Run(() =>
            {
                var (dados, arquivo) = LeitorDeImagem.Ler(contexto, uri);
                var f = LeitorDeImagem.Abrir(dados, cancelar.Token);
                bool q = ConversorDeEmotes.CaixaVisivel(f.Quadros, f.Largura, f.Altura) is { } c && ConversorDeEmotes.Recortar(c, f.Largura, f.Altura) is var r && r.Largura == r.Altura;
                return (f, ConversorDeEmotes.Converter(f, preencher: false, cancelar.Token), q, NomeDeEmote.Sugerir(arquivo));
            }, cancelar.Token);
            if (esta != _tentativa) return;
            // o nome que a pessoa digitou fica; o que só foi sugerido dá lugar ao da imagem nova
            if (_nomeDigitado.Length == 0 || _nomeDigitado == _nomeSugerido) _nomeDigitado = nome;
            _nomeSugerido = nome;
            (_fonte, _partes, _quadrada, _preencher, _passo) = (fonte, partes, quadrada, false, Passo.Conferir);
        }
        catch (System.OperationCanceledException) { return; }
        catch (Exception e)
        {
            if (esta != _tentativa) return;
            // recusada: volta para a conferência da anterior, se havia uma
            (_passo, _erroDaImagem) = (_fonte != null ? Passo.Conferir : Passo.Escolher, e is ErroDeImagem ? e.Message : LimitesDeImagem.NaoAbre);
            if (_fonte != null && _partes == null) _ = ConverterAsync(_fonte);   // a troca do "preencher" tinha ficado pelo meio
        }
        if (_pagina == Pagina.Adicionar) DesenharAdicionar();
    }

    async Task PreencherAsync(bool preencher)
    {
        if (_fonte is not { } fonte || preencher == _preencher) return;
        _preencher = preencher;
        _erroDaImagem = null;
        await ConverterAsync(fonte);
    }

    /// <summary>Converte de novo a imagem já aberta, com o "preencher" que está valendo.</summary>
    async Task ConverterAsync(FonteDeImagem fonte)
    {
        bool preencher = _preencher;
        _preparo?.Cancel();
        var cancelar = _preparo = new CancellationTokenSource();
        int esta = ++_tentativa;
        _partes = null;
        Validar();
        try
        {
            var partes = await Task.Run(() => ConversorDeEmotes.Converter(fonte, preencher, cancelar.Token), cancelar.Token);
            if (esta != _tentativa) return;
            _partes = partes;
        }
        catch (System.OperationCanceledException) { return; }
        catch (Exception e)
        {
            if (esta != _tentativa) return;
            _erroDoEnvio = e is ErroDeImagem ? e.Message : LimitesDeImagem.NaoAbre;
        }
        if (_pagina == Pagina.Adicionar) DesenharAdicionar();
    }

    void DesenharAdicionar()
    {
        int rolagem = _passo == Passo.Conferir ? _rolagem.ScrollY : 0;
        _corpo.RemoveAllViews();
        _rodape.RemoveAllViews();
        _celulas.Clear();
        _titulo.Text = "Adicionar emote";
        _total.Text = "";
        _campoDoNome = null;
        _erroDoCampo = _codigoDoNome = _enviar = null;
        switch (_passo)
        {
            case Passo.Escolher: DesenharEscolha(); break;
            case Passo.Preparando: DesenharEspera("Preparando a imagem…"); break;
            default: DesenharConferencia(); break;
        }
        _rolagem.Post(() => _rolagem.ScrollTo(0, rolagem));
    }

    void DesenharEscolha()
    {
        var area = Tema.Coluna(this);
        area.SetGravity(GravityFlags.Center);
        area.Background = Tema.Tocavel(this, Tema.Cartao, 20, Tema.Borda);
        area.SetPadding(Tema.Dp(this, 16), Tema.Dp(this, 28), Tema.Dp(this, 16), Tema.Dp(this, 28));
        area.AddView(Tema.Icone(this, Resource.Drawable.ic_somar, Tema.DestaqueSuave, 32),
            new LinearLayout.LayoutParams(Tema.Dp(this, 32), Tema.Dp(this, 32)) { Gravity = GravityFlags.CenterHorizontal });
        var t = Tema.Texto(this, "Escolher imagem", 16, negrito: true);
        t.Gravity = GravityFlags.Center;
        t.SetPadding(0, Tema.Dp(this, 8), 0, Tema.Dp(this, 4));
        area.AddView(t);
        area.AddView(Centrado("PNG, JPEG, GIF ou WebP"));
        area.Clickable = area.Focusable = true;
        area.ContentDescription = "Escolher imagem: PNG, JPEG, GIF ou WebP";
        area.Click += (_, _) => Escolher();
        _corpo.AddView(area, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        if (_erroDaImagem != null)
        {
            var erro = Tema.Texto(this, _erroDaImagem, 14, Tema.Erro);
            erro.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
            erro.SetPadding(0, Tema.Dp(this, 12), 0, 0);
            _corpo.AddView(erro);
        }
        if (Anfitriao.NoAr) _corpo.AddView(Nota("Você está ao vivo. Preparar a imagem pode pesar um instante."));
    }

    void DesenharConferencia()
    {
        var destaque = new FrameLayout(this) { Background = Tema.Forma(this, Tema.Cartao, 20, Tema.Borda) };
        if (_partes is { } p)
        {
            var grande = new TiraAnimada(this);
            grande.Definir(p.Ga ?? p.G, p.Quadros, p.Ms, Tema.Dp(this, 112));
            destaque.AddView(grande, new FrameLayout.LayoutParams(Tema.Dp(this, 112), Tema.Dp(this, 112), GravityFlags.Center));
        }
        else destaque.AddView(new ProgressBar(this), new FrameLayout.LayoutParams(Tema.Dp(this, 36), Tema.Dp(this, 36), GravityFlags.Center));
        _corpo.AddView(destaque, new LinearLayout.LayoutParams(Tema.Dp(this, 144), Tema.Dp(this, 132)) { Gravity = GravityFlags.CenterHorizontal });
        if (_erroDaImagem != null)   // a imagem nova foi recusada e a anterior continua aqui
        {
            var recusada = Centrado(_erroDaImagem);
            recusada.SetTextColor(Tema.Erro);
            recusada.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
            recusada.SetPadding(0, Tema.Dp(this, 10), 0, 0);
            _corpo.AddView(recusada, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        }

        if (!_quadrada)
        {
            var corte = new Switch(this) { Text = "Preencher o quadrado (corta as bordas)", Checked = _preencher, Enabled = !_enviando };
            corte.SetTextColor(Tema.CorTexto);
            corte.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
            corte.SetMinHeight(Tema.Dp(this, 48));
            corte.CheckedChange += (_, a) => _ = PreencherAsync(a.IsChecked);
            _corpo.AddView(corte, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        }

        var rotulo = Tema.Texto(this, "Nome", 14, Tema.TextoApagado);
        rotulo.SetPadding(0, Tema.Dp(this, 10), 0, Tema.Dp(this, 6));
        _corpo.AddView(rotulo);
        var campo = _campoDoNome = CaixaDeTexto.Campo(this, _nomeDigitado, 20, null, semSugestoes: true);
        campo.SetSelectAllOnFocus(false);
        campo.ContentDescription = "Nome do emote";
        campo.Enabled = !_enviando;
        campo.TextChanged += (_, _) => { _nomeDigitado = campo.Text ?? ""; _erroDoEnvio = null; Validar(); };
        campo.EditorAction += (_, a) => { if (a.ActionId == Android.Views.InputMethods.ImeAction.Done) _enviar?.PerformClick(); };
        campo.FocusChange += (_, a) => { if (a.HasFocus) _rolagem.PostDelayed(() => _rolagem.SmoothScrollTo(0, rotulo.Top), 300); };
        _corpo.AddView(campo);
        _erroDoCampo = Tema.Texto(this, "", 14, Tema.Erro);
        _erroDoCampo.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        _erroDoCampo.SetPadding(0, Tema.Dp(this, 6), 0, 0);
        _corpo.AddView(_erroDoCampo);
        _codigoDoNome = Tema.Texto(this, "", 13, Tema.TextoApagado);
        _codigoDoNome.SetPadding(0, Tema.Dp(this, 6), 0, 0);
        _corpo.AddView(_codigoDoNome);

        if (_partes is { } partes)
        {
            var na = Tema.Texto(this, "Na conversa", 14, Tema.TextoApagado);
            na.SetPadding(0, Tema.Dp(this, 12), 0, Tema.Dp(this, 6));
            _corpo.AddView(na);
            var conversas = Tema.Linha(this, GravityFlags.Top);
            conversas.AddView(Conversa(partes, Color.Rgb(0x2A, 0x26, 0x40), Color.White), Tema.Lp(0, Tema.Ajusta, 1));
            conversas.AddView(new View(this), Tema.Lp(Tema.Dp(this, 10), 1));
            conversas.AddView(Conversa(partes, Color.Rgb(0xF4, 0xF2, 0xF8), Color.Rgb(0x2A, 0x26, 0x40)), Tema.Lp(0, Tema.Ajusta, 1));
            _corpo.AddView(conversas);
        }
        if (_fonte?.SemAnimacao == true) _corpo.AddView(Nota(LimitesDeImagem.SemAnimacao));
        var quem = Nota(TelaDosEmotes.QuemVe);
        quem.SetPadding(0, Tema.Dp(this, 12), 0, 0);
        _corpo.AddView(quem);

        var trocar = Tema.Botao(this, "Trocar imagem", principal: false);
        trocar.Enabled = !_enviando;
        trocar.Click += (_, _) => { EsconderTeclado(); Escolher(); };
        _enviar = Tema.Botao(this, _enviando ? "Adicionando…" : "Adicionar");
        _enviar.Click += (_, _) => _ = EnviarAsync();
        var botoes = CaixaDoApp.LinhaDeBotoes(this, new View[] { trocar, _enviar });
        botoes.SetPadding(Tema.Dp(this, 16), Tema.Dp(this, 8), Tema.Dp(this, 16), Tema.Dp(this, 12));
        if (_enviando) _rodape.AddView(new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal) { Indeterminate = true },
            new LinearLayout.LayoutParams(Tema.Cheio, Tema.Ajusta) { LeftMargin = Tema.Dp(this, 16), RightMargin = Tema.Dp(this, 16) });
        _rodape.AddView(botoes);
        Validar();
    }

    /// <summary>A mensagem de mentira com o emote no tamanho da conversa e sozinho (grande).</summary>
    View Conversa(PartesDoEmote p, Color fundo, Color texto)
    {
        var caixa = Tema.Coluna(this);
        caixa.Background = Tema.Forma(this, fundo, 14, Tema.Borda);
        caixa.SetPadding(Tema.Dp(this, 12), Tema.Dp(this, 10), Tema.Dp(this, 12), Tema.Dp(this, 10));
        caixa.ImportantForAccessibility = ImportantForAccessibility.No;
        var linha = Tema.Linha(this);
        linha.AddView(Tema.Texto(this, "Você  bora ", 14, texto, negrito: true));
        TiraAnimada Emote(int lado)
        {
            var t = new TiraAnimada(this);
            t.Definir(p.Pa ?? p.P, p.Quadros, p.Ms, Tema.Dp(this, lado));
            t.LayoutParameters = new LinearLayout.LayoutParams(Tema.Dp(this, lado), Tema.Dp(this, lado));
            return t;
        }
        linha.AddView(Emote(28));
        caixa.AddView(linha);
        caixa.AddView(Emote(56));
        return caixa;
    }

    void RevalidarNome()
    {
        if (_passo == Passo.Conferir) Validar();
    }

    /// <summary>A frase do nome enquanto se digita e o que o botão pode fazer.</summary>
    void Validar()
    {
        if (_campoDoNome == null || _erroDoCampo == null || _codigoDoNome == null || _enviar == null) return;
        var lista = Lista;
        string? doNome = lista == null ? null : TelaDosEmotes.ErroDoNome(_nomeDigitado, lista, Globais());
        string frase = doNome ?? _erroDoEnvio ?? "";
        if (_erroDoCampo.Text != frase) _erroDoCampo.Text = frase;
        _erroDoCampo.Visibility = frase.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        _codigoDoNome.Text = doNome == null ? TelaDosEmotes.Codigo(_nomeDigitado, _grupo, Sessao.ServicoDosEmotes.Conjunto.Grupos) : "";
        bool pode = !_enviando && doNome == null && _partes != null && lista != null;
        _enviar.Enabled = pode;
        _enviar.Alpha = pode || _enviando ? 1f : 0.45f;
    }

    async Task EnviarAsync()
    {
        if (_enviando || _partes is not { } partes) return;
        string nome = _nomeDigitado, grupo = _grupo;
        int esta = ++_tentativa;
        _enviando = true;
        _erroDaImagem = _erroDoEnvio = null;
        EsconderTeclado();
        DesenharAdicionar();
        ResultadoEmote r;
        try { r = await Sessao.EnviarEmoteAsync(grupo, nome, partes); }
        catch (Exception e)   // disparado sem espera: o que escapasse deixaria a página em "Adicionando…"
        {
            Streemu.Util.Log.Info($"[emotes] o envio falhou ({e.GetType().Name}).");
            r = new(false, null, RegrasDoGrupoDeEmotes.SemRede);
        }
        // a pessoa já saiu da página (ou a tela foi desfeita): o resultado só vai no aviso
        bool naPagina = !IsDestroyed && esta == _tentativa && _pagina == Pagina.Adicionar;
        // com a tela fora de vista (outro app, tela apagada) o aviso conta, e a página fica pronta para a volta
        if (!naPagina || !_ativa) Aviso(r.Ok ? $":{nome}: adicionado" : $"Não deu para adicionar :{nome}:. {r.Texto}");
        if (!naPagina) return;
        _enviando = false;
        if (r.Ok)
        {
            _piscar = Streemu.Util.JsonSeguro.Texto(r.Corpo?["id"]);
            SoltarImagem();
            Mostrar(Pagina.Grade);
            _rolagem.Post(() => _rolagem.FullScroll(FocusSearchDirection.Down));
            Anunciar($":{nome}: adicionado");
            return;
        }
        _erroDoEnvio = r.Texto ?? RegrasDoGrupoDeEmotes.SemRede;
        DesenharAdicionar();
    }
}

/// <summary>A prévia: os quadros da tira, fatiados (a tira inteira passa do limite de textura de aparelho antigo), um por vez (parada com "Remover animações").</summary>
sealed class TiraAnimada(Context c) : View(c)
{
    static readonly Paint Pinta = new(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
    Bitmap[] _imagens = [];   // só deste desenho: soltas quando ele sai da tela
    int _ms;
    long _desde;

    protected override void OnDetachedFromWindow()
    {
        base.OnDetachedFromWindow();
        foreach (var i in _imagens) i.Recycle();
        _imagens = [];
    }

    public void Definir(byte[] tira, int quadros, int ms, int lado)
    {
        try { _imagens = ImagensDosEmotes.Quadros(tira, lado, quadros); }
        catch (Exception e) { Streemu.Util.Log.Info($"[emotes] a prévia não abriu ({e.GetType().Name})."); _imagens = []; }
        (_ms, _desde) = (ms, Android.OS.SystemClock.UptimeMillis());
        Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (_imagens.Length == 0) return;
        int n = 0;
        if (_imagens.Length > 1 && _ms > 0 && Tema.AnimacoesLigadas(Context!))
        {
            n = (int)((Android.OS.SystemClock.UptimeMillis() - _desde) / _ms % _imagens.Length);
            PostInvalidateDelayed(_ms);
        }
        int tamanho = Math.Min(Width, Height);
        using var para = new Rect((Width - tamanho) / 2, (Height - tamanho) / 2, (Width + tamanho) / 2, (Height + tamanho) / 2);
        canvas.DrawBitmap(_imagens[n], null, para, Pinta);
    }
}
