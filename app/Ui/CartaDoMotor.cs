using System.Text.Json.Nodes;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;
using Streemu.Util;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto.Ui;

/// <summary>
/// A insígnia grande com o motor do Windows (app/Insignias/motor/, cópia exata) numa WebView: camadas, efeito por raridade, abertura, inclinação pelo toque e zoom com pinça (app/Insignias/pagina/carta.js).
/// Existe só enquanto a caixa está aberta (<see cref="Soltar"/> destrói a WebView) e nunca com live, transmissão ou minitela tocando. Sem WebView, com uma antiga (<see cref="VersaoMinima"/>) ou com qualquer
/// falha, chama <see cref="Falhou"/> e a caixa fica com a arte parada (<see cref="CartaParada"/>).
/// O que a protege: a página, o motor e as camadas saem da memória do app; nenhum pedido sai para a rede (tudo que não é da insígnia recebe 404), sem arquivo, sem navegação, sem janela nova.
/// Ex.: <c>var c = new CartaDoMotor(tela, pacote, larguraPx, rodapePx) { PedeFechar = d.Dismiss }; c.Iniciar();</c>
/// </summary>
sealed class CartaDoMotor : FrameLayout
{
    /// <summary>O foil usa <c>mask-mode: luminance</c> (Chrome 120); antes disso a máscara não vale e o foil cobre a arte inteira (visto na 113). <c>cqw</c> (105) e <c>color-mix</c> (111) também são precisos.</summary>
    const int VersaoMinima = 120;
    const string Origem = "https://insignia.streemu.invalid"; // .invalid nunca resolve: se a interceptação falhasse, nada sairia do aparelho
    const int EsperaMs = 8000;
    /// <summary>
    /// A página desenha a insígnia neste tamanho e a view amplia de volta. A WebView dá às camadas uma cota proporcional ao tamanho dela; inclinada, a insígnia usa até 80 camadas
    /// (218 MB em tamanho cheio, medido) e o que não cabe some da tela. A 0,72 o custo cai pela metade com o mesmo limite, e com zoom a página redesenha na resolução maior.
    /// </summary>
    const float Escala = 0.72f;
    /// <summary>
    /// A WebView é tantas vezes mais alta que a tela, com a sobra vazia e recortada: a cota acima é proporcional ao tamanho dela, e a Mumu Maga inclinando passava mesmo a 0,72
    /// (num celular 3x a própria Mumu sumia; "tile memory limits exceeded" no logcat). É só um teto: a sobra não gasta memória.
    /// </summary>
#if DEBUG && STREEMU_DEV
    internal static int Folga = 6; // ajustável só no DEV, para comparar
    internal static float QuadrosPorSegundo = 60;
#else
    const int Folga = 6;
    /// <summary>A cadência que a janela da insígnia pede à tela (<see cref="PalcoDaInsignia.Exibir"/>).</summary>
    internal const float QuadrosPorSegundo = 60;
#endif

    public Action? PedeFechar, Falhou, Pronta;
    public Action<bool>? Zoom;
    /// <summary>A insígnia já está à vista (a revelação): não repete a abertura da raridade, e <see cref="Pronta"/> só avisa com ela montada por inteiro.</summary>
    public bool SemAbertura;

    readonly Activity _tela;
    readonly PacoteDeInsignia _pacote;
    readonly int _largura, _rodape;
    readonly long _nasceu = SystemClock.ElapsedRealtime();
    readonly Handler _relogio = new(Looper.MainLooper!);
    WebView? _web;
    WebMessagePort? _porta;
    bool _iniciada, _pronta, _aberta, _acabou;
    int _acabamento;

    public CartaDoMotor(Activity tela, PacoteDeInsignia pacote, int larguraPx, int rodapePx, int acabamento = 0) : base(tela) { _tela = tela; _pacote = pacote; _largura = larguraPx; _rodape = rodapePx; _acabamento = acabamento; }

    /// <summary>Troca o acabamento (0 a 3, spec 057): a página remonta a insígnia.</summary>
    public void Acabamento(int grau)
    {
        if (grau == _acabamento) return;
        _acabamento = grau;
        _aberta = false; // a página desfaz a insígnia antes de montar a nova: se esta falhar, a caixa volta à arte parada
        if (_iniciada && !_acabou) Montar();
    }

#if DEBUG && STREEMU_DEV
    /// <summary>Só no sandbox: liga o motor numa WebView antiga (a do emulador). Serve para conferir posição, toque e ciclo de vida; o foil sai errado abaixo da <see cref="VersaoMinima"/>.</summary>
    internal static bool ForcarNoSandbox;
#endif

    /// <summary>
    /// Este aparelho roda o motor? Sem WebView, desligada ou antiga: não. Com menos de 3 GB de memória também não (o mesmo corte do fichário do PC): a <see cref="Folga"/> deixa todas as
    /// camadas na memória (mais de 800 MB com a Mumu Maga num celular de verdade), e ali o Android encerraria o app em vez de só faltar um pedaço da arte.
    /// </summary>
    public static bool Disponivel(Context c)
    {
#if DEBUG && STREEMU_DEV
        if (ForcarNoSandbox) return true;
#endif
        try { return int.TryParse(WebView.CurrentWebViewPackage?.VersionName?.Split('.')[0], out var v) && v >= VersaoMinima && !AparelhoFraco(c); }
        catch (Exception) { return false; }
    }

    static bool AparelhoFraco(Context c)
    {
        if (c.GetSystemService(Context.ActivityService) is not ActivityManager am) return false;
        var m = new ActivityManager.MemoryInfo();
        am.GetMemoryInfo(m);
        return am.IsLowRamDevice || m.TotalMem < 3L * 1024 * 1024 * 1024;
    }

    /// <summary>Cria a WebView e carrega a página. Não lança: falha vira <see cref="Falhou"/>.</summary>
    public void Iniciar()
    {
        try
        {
            if (_pacote.Manifesto() == null) { Falhar("manifesto"); return; }
            var web = _web = new WebView(_tela);
            web.SetBackgroundColor(Color.Transparent);
            web.VerticalScrollBarEnabled = web.HorizontalScrollBarEnabled = false;
            web.OverScrollMode = OverScrollMode.Never;
            web.ImportantForAccessibility = ImportantForAccessibility.NoHideDescendants; // o nome, a raridade e o nível estão no painel do app
            var s = web.Settings!;
            s.JavaScriptEnabled = true;
            s.DomStorageEnabled = true;       // o motor guarda por 7 dias o nível de qualidade que mediu
            s.AllowFileAccess = s.AllowContentAccess = false;
            s.SetGeolocationEnabled(false);
            s.SetSupportZoom(false);
            s.TextZoom = 100;                 // a fonte grande do sistema estouraria a etiqueta da insígnia
            web.SetWebViewClient(new Cliente(this));
            AddView(web, new LayoutParams(Tema.Cheio, Tema.Cheio));
            s.OffscreenPreRaster = true;      // a cota conta a WebView inteira, e não só a parte que aparece (ver Folga)
            web.LayoutChange += (_, _) => { web.PivotX = Width / 2f; web.PivotY = (Height - _rodape) / 2f; }; // o centro da insígnia, na parte que aparece
            web.ScaleX = web.ScaleY = 1 / Escala;
            if (!HasWindowFocus) web.OnPause(); // chegou com o app em segundo plano: espera o foco
            web.LoadUrl(Origem + "/pagina/carta.html?folga=" + Folga);
            _relogio.PostDelayed(() => { if (!_pronta) Falhar("a página não respondeu"); }, EsperaMs);
        }
        catch (Exception e) { Falhar(e.GetType().Name); }
    }

    protected override void OnMeasure(int larguraSpec, int alturaSpec)
    {
        base.OnMeasure(larguraSpec, alturaSpec);
        _web?.Measure(MeasureSpec.MakeMeasureSpec(MeasuredWidth, MeasureSpecMode.Exactly), MeasureSpec.MakeMeasureSpec(MeasuredHeight * Folga, MeasureSpecMode.Exactly));
    }

    protected override void OnLayout(bool mudou, int e, int t, int d, int b) => _web?.Layout(0, 0, d - e, (b - t) * Folga);

    /// <summary>Volta do zoom ao tamanho normal (o botão e o voltar do sistema).</summary>
    public void Normal() => Rodar("Carta.normal()");
    /// <summary>Sem o foco (outro app, aviso por cima, tela apagada) a página para inteira.</summary>
    public override void OnWindowFocusChanged(bool temFoco) { base.OnWindowFocusChanged(temFoco); if (temFoco) _web?.OnResume(); else _web?.OnPause(); }
    protected override void OnDetachedFromWindow() { base.OnDetachedFromWindow(); Soltar(); }
#if DEBUG
    /// <summary>Só medição: balança a insígnia por 6 s; a página responde com os quadros por segundo (linha "[insignias] motor medida" no log).</summary>
    public void Medir() => Rodar("Carta.medir(6000)");
#endif

    /// <summary>Destrói a WebView. Chamar ao fechar a caixa; depois disto nada volta.</summary>
    public void Soltar()
    {
        if (_acabou) return;
        _acabou = true;
        _relogio.RemoveCallbacksAndMessages(null);
        PedeFechar = Falhou = Pronta = null; Zoom = null;
        var web = _web; _web = null;
        try { _porta?.Close(); } catch (Exception) { }
        _porta = null;
        if (web == null) return;
        try { web.StopLoading(); RemoveView(web); web.Destroy(); } catch (Exception e) { LogApp.Info("[insignias] motor ao fechar: " + e.GetType().Name); }
    }

    void Falhar(string motivo)
    {
        if (_acabou) return;
        LogApp.Info("[insignias] motor: " + motivo + "; fica a arte parada");
        var aviso = Falhou;
        Soltar();
        aviso?.Invoke();
    }

    void Rodar(string js) { if (!_acabou) _web?.EvaluateJavascript(js, null); }

    void AbrirPorta()
    {
        if (_web == null || _porta != null) return;
        var portas = _web.CreateWebMessageChannel()!;
        _porta = portas[0];
        _porta!.SetWebMessageCallback(new Ouvinte(this));
        _web.PostWebMessage(new WebMessage("porta", new[] { portas[1] }), Android.Net.Uri.Parse(Origem)!);
    }

    void Recebeu(string? texto)
    {
        if (_acabou || texto == null || texto.Length > 2000) return;
        JsonObject? m;
        try { m = JsonNode.Parse(texto) as JsonObject; } catch (System.Text.Json.JsonException) { return; }
        switch (JsonSeguro.Texto(m?["tipo"]))
        {
            case "iniciada": _iniciada = true; Montar(); break;
            case "pronta":
                if (_pronta) break; // remontada com outro acabamento: o sensor e a troca da arte parada já aconteceram
                _pronta = true;
                LogApp.Info($"[insignias] motor pronto em {SystemClock.ElapsedRealtime() - _nasceu} ms (página {JsonSeguro.Inteiro(m!["pagina"])}, montagem {JsonSeguro.Inteiro(m["ms"])})");
                if (!SemAbertura) Pronta?.Invoke();
                InclinarCarta.Ligar(_tela, this, (x, y) => Rodar(FormattableString.Invariant($"Carta.sensor({x * 0.6f:0.###},{y * 0.6f:0.###})")));
                break;
            case "aberta":
                bool primeira = !_aberta;
                _aberta = true;
                if (SemAbertura && primeira) Pronta?.Invoke(); // sem a abertura, "aberta" chega com o relevo já posto
                break;
            case "zoom": Zoom?.Invoke(m!["ligado"] is JsonValue v && v.TryGetValue<bool>(out var z) && z); break;
            case "fechar": PedeFechar?.Invoke(); break;
            case "medida": LogApp.Info("[insignias] motor medida " + texto); break;
            case "erro":
                var erro = JsonSeguro.Texto(m!["texto"]) ?? "";
                LogApp.Info("[insignias] motor: erro na página (" + (erro.Length > 160 ? erro[..160] : erro) + ")");
                if (!_aberta) Falhar("não montou");
                break;
        }
    }

    void Montar()
    {
        float d = Resources!.DisplayMetrics!.Density;
        var dados = new JsonObject
        {
            ["manifest"] = _pacote.Manifesto(), ["base"] = Origem + "/arte/", ["larg"] = Math.Round(_largura / d * Escala, 1), ["rodape"] = Math.Round(_rodape / d, 1),
            ["escala"] = Escala, ["acabamento"] = _acabamento,
        };
        if (SemAbertura) Rodar(PularAbertura);
        Rodar("Carta.montar(" + dados.ToJsonString() + ")");
    }

    /// <summary>Envolve o <c>montar</c> do motor para o <c>abrir</c> não tocar a entrada (nas rara para cima ela recomeça de costas). No motor Costura é o "pular" dele; no antigo, nada a abrir: já nasce de frente.</summary>
    const string PularAbertura = "(function(){var M=window.MotorInsignia;if(!M||M.semAbertura)return;M.semAbertura=true;var montar=M.montar;M.montar=function(casa,manifesto){var c=montar.apply(this,arguments),abrir=c.abrir;" +
        "c.abrir=manifesto&&manifesto.motor==='costura'?function(){return abrir.call(c,{pular:true})}:function(){return Promise.resolve()};return c}})()";

    /// <summary>O que a página pode pedir: o motor e a página (embutidos no app) e os arquivos deste pacote. Roda numa thread da WebView.</summary>
    WebResourceResponse Atender(string? url)
    {
        try
        {
            if (url != null && url.StartsWith(Origem + "/", StringComparison.Ordinal))
            {
                var caminho = url[(Origem.Length + 1)..].Split('?')[0];
                if (caminho.StartsWith("arte/", StringComparison.Ordinal) && _pacote.Posicao(caminho[5..]) is { } p)
                    return Resposta(caminho, new MemoryStream(_pacote.Bytes, p.Pos, p.Tam, writable: false));
                if ((caminho.StartsWith("motor/", StringComparison.Ordinal) || caminho.StartsWith("pagina/", StringComparison.Ordinal))
                    && typeof(CartaDoMotor).Assembly.GetManifestResourceStream("insignia/" + caminho) is { } recurso) return Resposta(caminho, recurso);
            }
        }
        catch (Exception e) { LogApp.Info("[insignias] motor pedido: " + e.GetType().Name); }
        return new WebResourceResponse("text/plain", "utf-8", 404, "Nada aqui", new Dictionary<string, string>(), new MemoryStream());
    }

    static WebResourceResponse Resposta(string caminho, System.IO.Stream corpo) => new(System.IO.Path.GetExtension(caminho) switch
    {
        ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", ".webp" => "image/webp", ".png" => "image/png", ".jpg" => "image/jpeg", ".json" => "application/json", _ => "application/octet-stream",
    }, "utf-8", corpo);

    sealed class Cliente : WebViewClient
    {
        readonly CartaDoMotor _dono;
        public Cliente(CartaDoMotor dono) { _dono = dono; }
        public override WebResourceResponse? ShouldInterceptRequest(WebView? view, IWebResourceRequest? request) => _dono.Atender(request?.Url?.ToString());
        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request) => true; // a página não navega
        public override void OnPageFinished(WebView? view, string? url) { if (!_dono._acabou) try { _dono.AbrirPorta(); } catch (Exception e) { _dono.Falhar(e.GetType().Name); } }
        // sem isto o Android encerra o app junto quando mata o processo da página por falta de memória
        public override bool OnRenderProcessGone(WebView? view, RenderProcessGoneDetail? detail) { _dono.Falhar("o processo da página caiu"); return true; }
    }

    sealed class Ouvinte : WebMessagePort.WebMessageCallback
    {
        readonly CartaDoMotor _dono;
        public Ouvinte(CartaDoMotor dono) { _dono = dono; }
        public override void OnMessage(WebMessagePort? port, WebMessage? message) { var t = message?.Data; _dono.Post(() => _dono.Recebeu(t)); }
    }
}
