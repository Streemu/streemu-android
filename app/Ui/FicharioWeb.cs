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
/// O fichário do Windows (o mesmo código, app/Insignias/fichario/, gerado por scripts/sincronizar-fichario.ps1) numa WebView, dentro da subtela Fichário.
/// A ponte é a <see cref="PonteDoFichario"/>; a página só conversa com o app pela porta de mensagens. A WebView vive enquanto o fichário da mesma pessoa está aberto
/// (<see cref="Soltar"/> a destrói). Com qualquer falha chama <see cref="Falhou"/> e a tela mostra o fichário nativo (TelaFichario.cs).
/// O que a protege (como o <see cref="CartaDoMotor"/>): tudo sai da memória do app ou do que o app já baixa; nenhum pedido da página vai à rede (o resto recebe 404), sem arquivo, sem navegação.
/// </summary>
sealed class FicharioWeb : FrameLayout
{
    /// <summary>A mesma versão mínima do motor das insígnias (<see cref="CartaDoMotor"/>: foil com <c>mask-mode</c>).</summary>
    const int VersaoMinima = 120;
    const long MemoriaMinima = 3L * 1024 * 1024 * 1024;
    const string Origem = "https://fichario.streemu.invalid";
    const int EsperaMs = 8000, EsperaDoVoltarMs = 2000 /* página ocupada demora; com pouco, o voltar saía do fichário inteiro com a insígnia grande aberta */, EsperaDaArteMs = 20000, TetoDaMensagem = 64 * 1024;

#if DEBUG && STREEMU_DEV
    /// <summary>Só no build DEV (sandbox): ignora a versão da WebView e a memória (o emulador tem a 113).</summary>
    public static bool Forcado;
    /// <summary>Ajustáveis só no DEV, para comparar.</summary>
    public static float DensidadeMaxima = 2f;
    public static int Folga = 6;
    public static float QuadrosPorSegundo = 60;
#else
    const bool Forcado = false;
    const float DensidadeMaxima = 2f;
    const int Folga = 6;
    const float QuadrosPorSegundo = 60;
#endif

    /// <summary>O fichário web roda neste aparelho agora? WebView nova, memória de sobra, tela que comporta e nenhuma live, transmissão, filme ou minitela tocando.</summary>
    public static bool Disponivel(Context c)
    {
        if (FicharioDoApp.EmLive || Filme.FilmeActivity.TemTela() || Transmissao.Anfitriao.NoAr) return false;
        try
        {
            var cfg = c.Resources!.Configuration!;
            if (Math.Min(cfg.ScreenWidthDp, cfg.ScreenHeightDp) < 320) return false;
            if (WebView.CurrentWebViewPackage?.VersionName?.Split('.')[0] is not { } maior || !int.TryParse(maior, out var v)) return false;
            if (Forcado) return true;
            if (v < VersaoMinima) return false;
            if (c.GetSystemService(Context.ActivityService) is not ActivityManager am) return false;
            var m = new ActivityManager.MemoryInfo();
            am.GetMemoryInfo(m);
            return !am.IsLowRamDevice && m.TotalMem >= MemoriaMinima;
        }
        catch (Exception) { return false; }
    }

    public Action? Falhou;
    public string? Alvo { get; }
    /// <summary>A página montou o fichário e responde.</summary>
    public bool Pronta { get; private set; }

    readonly Activity _tela;
    readonly GavetaDePacotes _gaveta = new();
    readonly PonteDoFichario _ponte;
    readonly Handler _relogio = new(Looper.MainLooper!);
    readonly Dictionary<int, Action<JsonObject?>> _esperas = new();
    readonly long _nasceu = SystemClock.ElapsedRealtime();
    readonly float _ampliacao, _densidade;
    volatile int _largura;
    WebView? _web;
    WebMessagePort? _porta;
    int _pergunta, _prazo;
    bool _acabou;

    public FicharioWeb(Activity tela, string? contaDoAmigo) : base(tela)
    {
        _tela = tela; Alvo = contaDoAmigo; _ampliacao = Ampliacao(tela);
        _densidade = tela.Resources!.DisplayMetrics!.Density;
        _ponte = new PonteDoFichario(new FonteDoFichario(tela.ApplicationContext!, contaDoAmigo, _gaveta));
    }

    /// <summary>Quanto a página é desenhada menor e ampliada pelo Android. A insígnia grande tem mais de cem camadas do tamanho dela: em tela 3x
    /// o app passava de 850 MB num celular de verdade. Desenhar a 2x corta a conta a menos da metade.
    /// Isso sozinho não basta: a WebView tem uma cota de memória proporcional ao tamanho DELA, e com a cota estourada pedaços da arte somem
    /// ("tile memory limits exceeded" no logcat). Por isso ela também é <see cref="Folga"/> vezes mais alta que a tela: a sobra fica vazia e recortada
    /// (celular.css), só para a cota comportar a insígnia inclinando (com 3 ainda faltavam pedaços, com 5 não). A cota é um teto: a sobra vazia não gasta memória.</summary>
    static float Ampliacao(Context c) => Math.Max(1f, (c.Resources?.DisplayMetrics?.Density ?? 1f) / DensidadeMaxima);

    protected override void OnMeasure(int larguraSpec, int alturaSpec)
    {
        base.OnMeasure(larguraSpec, alturaSpec);
        if (_web is { } web) web.Measure(MeasureSpec.MakeMeasureSpec(Reduzido(MeasuredWidth), MeasureSpecMode.Exactly), MeasureSpec.MakeMeasureSpec(Reduzido(MeasuredHeight) * Folga, MeasureSpecMode.Exactly));
    }

    protected override void OnLayout(bool mudou, int e, int t, int d, int b) => _web?.Layout(0, 0, Reduzido(d - e), Reduzido(b - t) * Folga);

    int Reduzido(int px) => (int)Math.Ceiling(px / _ampliacao);

    /// <summary>O viewport que devolve à página a largura normal em CSS, apesar da WebView menor. Sem a largura escrita ela se monta com 980 px.</summary>
    string Escala(int larguraPx)
    {
        var escala = (1 / _ampliacao).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        return $"width={(int)Math.Round(larguraPx / _densidade)}, initial-scale={escala}, minimum-scale={escala}, maximum-scale={escala}";
    }

    Stream ComEscala(Stream pagina)
    {
        using var le = new StreamReader(pagina);
        return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(le.ReadToEnd().Replace("width=device-width, initial-scale=1, maximum-scale=1", Escala(_largura))));
    }

    /// <summary>A página só carrega com a largura conhecida, porque ela vai escrita no viewport. Pelo mesmo motivo a página precisa ser avisada na tela dividida e no dobrável.</summary>
    protected override void OnSizeChanged(int l, int a, int lAntes, int aAntes)
    {
        base.OnSizeChanged(l, a, lAntes, aAntes);
        if (l <= 0 || l == _largura) return;
        var primeira = _largura == 0; _largura = l;
        if (primeira) _web?.LoadUrl($"{Origem}/?folga={Folga}");
        else if (_ampliacao > 1) _web?.EvaluateJavascript($"document.querySelector('meta[name=viewport]').content='{Escala(l)}, user-scalable=no, viewport-fit=cover'", null);
    }

    /// <summary>Cria a WebView e carrega a página. Não lança: falha vira <see cref="Falhou"/>.</summary>
    public void Iniciar()
    {
        try
        {
            var web = _web = new WebView(_tela);
            web.SetBackgroundColor(Color.Transparent);   // o fundo é o do app, em degradê: sem emenda debaixo do título
            web.VerticalScrollBarEnabled = web.HorizontalScrollBarEnabled = false;
            web.OverScrollMode = OverScrollMode.Never;
            web.LongClickable = false;
            web.SetOnLongClickListener(new SemToqueLongo()); // o menu de copiar imagem não existe aqui
            web.HapticFeedbackEnabled = false;
            var s = web.Settings!;
            s.JavaScriptEnabled = true;
            s.DomStorageEnabled = true;       // o fichário lembra o que já abriu e o motor o nível de qualidade que mediu
            s.AllowFileAccess = s.AllowContentAccess = false;
            s.SetGeolocationEnabled(false);
            s.SetSupportZoom(false);
            s.MediaPlaybackRequiresUserGesture = true;
            s.MinimumFontSize = s.MinimumLogicalFontSize = 1;   // o mínimo da WebView é 8 px: a etiqueta da insígnia no bolso pede menos e o nome saía cortado
            s.TextZoom = Math.Clamp((int)Math.Round((Resources!.Configuration!.FontScale) * 100), 100, 130); // fonte grande do sistema, até onde a folha aguenta
            web.SetWebViewClient(new Cliente(this));
            s.OffscreenPreRaster = true;      // a cota passa a contar a WebView inteira, e não só a parte que aparece (ver Ampliacao)
            s.UseWideViewPort = true;         // sem isto a WebView ignora a escala do viewport (ver Ampliacao)
            web.PivotX = web.PivotY = 0; web.ScaleX = web.ScaleY = _ampliacao;
            AddView(web, new LayoutParams(Tema.Cheio, Tema.Cheio));
            if (HasWindowFocus) ContarPrazo();
        }
        catch (Exception e) { Falhar(e.GetType().Name); }
    }

    /// <summary>Algo mudou no app: manda à página os avisos que valem (só o que mudou). Começou live ou transmissão: troca pelo nativo.</summary>
    public void Avisar()
    {
        if (_acabou || !Pronta) return;
        foreach (var aviso in _ponte.Avisos()) Mandar(aviso);
    }

    /// <summary>O voltar: a página fecha o que tiver por cima (zoom, insígnia em ênfase, Ateliê, guia) e responde; sem resposta a tempo, falso.</summary>
    public void Voltar(Action<bool> fechou) =>
        Perguntar("voltar", r => fechou(r?["fechou"] is JsonValue v && v.TryGetValue<bool>(out var f) && f), EsperaDoVoltarMs);

#if DEBUG && STREEMU_DEV
    /// <summary>O estado da página (sandbox).</summary>
    public void Estado(Action<JsonObject?> resposta) => Perguntar("estado", resposta, 3000);
#endif

    void Perguntar(string o, Action<JsonObject?> resposta, int esperaMs)
    {
        if (_acabou || !Pronta || _porta == null) { resposta(null); return; }
        int n = ++_pergunta;
        _esperas[n] = resposta;
        Mandar(new JsonObject { ["casca"] = o, ["n"] = n }.ToJsonString());
        _relogio.PostDelayed(() => { if (_esperas.Remove(n, out var r)) r(null); }, esperaMs);
    }

    void Mandar(string texto)
    {
        try { _porta?.PostMessage(new WebMessage(texto)); }
        catch (Exception e) { LogApp.Info("[fichario] mandar: " + e.GetType().Name); }
    }

    public override void OnWindowFocusChanged(bool temFoco)
    {
        base.OnWindowFocusChanged(temFoco);
        _prazo++;
        if (temFoco) { _web?.OnResume(); ContarPrazo(); } else _web?.OnPause();
    }

    /// <summary>O prazo para a página responder só corre com ela à vista: sem o foco (outro app, a revelação por cima) ela está pausada, e contar ali trocava o fichário pelo nativo à toa.</summary>
    void ContarPrazo()
    {
        if (_acabou || Pronta) return;
        int este = ++_prazo;
        _relogio.PostDelayed(() => { if (este == _prazo && !Pronta) Falhar("a página não respondeu"); }, EsperaMs);
    }

    protected override void OnAttachedToWindow() { base.OnAttachedToWindow(); if (!_acabou) Cadencia(QuadrosPorSegundo); }
    protected override void OnDetachedFromWindow() { base.OnDetachedFromWindow(); Soltar(); }

    /// <summary>Pede à tela esta cadência enquanto o fichário está aberto (0 = a normal do aparelho). A página anima no ritmo da tela: a 120 Hz a insígnia inclinando
    /// esquentava o celular até o Android reduzir a velocidade, e aí engasgava (visto num Galaxy de 120 Hz). A 60 o trabalho cai pela metade.</summary>
    void Cadencia(float quadros)
    {
        if (_tela.IsDestroyed || _tela.Window is not { Attributes: { } a } janela || a.PreferredRefreshRate == quadros) return;
        a.PreferredRefreshRate = quadros;
        janela.Attributes = a;
    }

    /// <summary>Destrói a WebView; depois disto nada volta.</summary>
    public void Soltar()
    {
        if (_acabou) return;
        _acabou = true;
        Cadencia(0);
        Pronta = false;
        _relogio.RemoveCallbacksAndMessages(null);
        Falhou = null;
        _esperas.Clear();   // sem responder: um "voltar" à espera leria "nada por cima" e sairia do fichário em vez de cair no nativo
        _gaveta.Fechar();
        var web = _web; _web = null;
        try { _porta?.Close(); } catch (Exception) { }
        _porta = null;
        if (web == null) return;
        try { web.StopLoading(); RemoveView(web); web.Destroy(); } catch (Exception e) { LogApp.Info("[fichario] ao fechar: " + e.GetType().Name); }
    }

    void Falhar(string motivo)
    {
        if (_acabou) return;
        LogApp.Info("[fichario] " + motivo + "; fica o fichário do app");
        var aviso = Falhou;
        Soltar();
        aviso?.Invoke();
    }

    void AbrirPorta()
    {
        if (_web == null || _porta != null) return;
        var portas = _web.CreateWebMessageChannel()!;
        _porta = portas[0];
        _porta!.SetWebMessageCallback(new Ouvinte(this));
        _web.PostWebMessage(new WebMessage("porta", new[] { portas[1] }), Android.Net.Uri.Parse(Origem)!);
    }

    async void Recebeu(string? texto)
    {
        try
        {
            if (_acabou || texto == null || texto.Length > TetoDaMensagem) return;
            if (texto.StartsWith("{\"casca\"", StringComparison.Ordinal)) { DaCasca(JsonNode.Parse(texto) as JsonObject); return; }
            var resposta = await _ponte.ResponderAsync(texto);
            if (resposta != null && !_acabou) Mandar(resposta);
        }
        catch (Exception e) { LogApp.Info("[fichario] mensagem: " + e.GetType().Name); }
    }

    void DaCasca(JsonObject? m)
    {
        switch (JsonSeguro.Texto(m?["casca"]))
        {
            case "pronta":
                if (Pronta) break;
                Pronta = true;
                LogApp.Info($"[fichario] pronto em {SystemClock.ElapsedRealtime() - _nasceu} ms");
                break;
            case "falhou": Falhar("a página não montou"); break;
            case "voltou" or "estado" when JsonSeguro.Inteiro(m!["n"]) is { } n:
                if (_esperas.Remove((int)n, out var r)) r(m);
                break;
        }
    }

    /// <summary>O que a página pode pedir: os arquivos dela e do motor (embutidos no app) e a arte das insígnias que ela pode ver. Roda numa thread da WebView.</summary>
    WebResourceResponse Atender(string? url)
    {
        try
        {
            if (url != null && url.StartsWith(Origem + "/", StringComparison.Ordinal))
            {
                var caminho = url[Origem.Length..].Split('?', '#')[0];
                if (PonteDoFichario.ArquivoDaPagina(caminho) is { } fixo && typeof(FicharioWeb).Assembly.GetManifestResourceStream(fixo.Recurso) is { } recurso)
                    return new WebResourceResponse(fixo.Mime, "utf-8", caminho == "/" && _ampliacao > 1 ? ComEscala(recurso) : recurso);
                if (!_acabou && _ponte.ArtePedida(caminho) is { } arte && Arte(arte.Id, arte.Arquivo) is { } resposta) return resposta;
            }
        }
        catch (Exception e) { LogApp.Info("[fichario] pedido: " + e.GetType().Name); }
        return new WebResourceResponse("text/plain", "utf-8", 404, "Nada aqui", new Dictionary<string, string>(), new MemoryStream());
    }

    /// <summary>A miniatura do catálogo ou um arquivo do pacote da insígnia, esperando o download com prazo. Nulo = 404.</summary>
    WebResourceResponse? Arte(string id, string arquivo)
    {
        if (arquivo == PonteDoFichario.ArquivoDaMiniatura)
        {
            var miniatura = _gaveta.MiniaturaAsync(id, Alvo);
            return miniatura.Wait(EsperaDaArteMs) && miniatura.Result is { } bytes ? new WebResourceResponse("image/webp", "utf-8", new MemoryStream(bytes, writable: false)) : null;
        }
        var pedido = _gaveta.ObterAsync(id, Alvo);
        if (!pedido.Wait(EsperaDaArteMs) || pedido.Result is not { } pacote || pacote.Posicao(arquivo) is not { } p) return null;
        var mime = System.IO.Path.GetExtension(arquivo) switch { ".webp" => "image/webp", ".png" => "image/png", ".jpg" => "image/jpeg", ".json" => "application/json", _ => "application/octet-stream" };
        return new WebResourceResponse(mime, "utf-8", new MemoryStream(pacote.Bytes, p.Pos, p.Tam, writable: false));
    }

    sealed class Cliente : WebViewClient
    {
        readonly FicharioWeb _dono;
        public Cliente(FicharioWeb dono) { _dono = dono; }
        public override WebResourceResponse? ShouldInterceptRequest(WebView? view, IWebResourceRequest? request) => _dono.Atender(request?.Url?.ToString());
        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request) => true; // a página não navega
        public override void OnPageFinished(WebView? view, string? url) { if (!_dono._acabou) try { _dono.AbrirPorta(); } catch (Exception e) { _dono.Falhar(e.GetType().Name); } }
        // sem isto o Android encerra o app junto quando mata o processo da página por falta de memória
        public override bool OnRenderProcessGone(WebView? view, RenderProcessGoneDetail? detail) { _dono.Falhar("o processo da página caiu"); return true; }
    }

    sealed class Ouvinte : WebMessagePort.WebMessageCallback
    {
        readonly FicharioWeb _dono;
        public Ouvinte(FicharioWeb dono) { _dono = dono; }
        public override void OnMessage(WebMessagePort? port, WebMessage? message) { var t = message?.Data; _dono.Post(() => _dono.Recebeu(t)); }
    }

    sealed class SemToqueLongo : Java.Lang.Object, IOnLongClickListener
    {
        public bool OnLongClick(View? v) => true;
    }
}

/// <summary>
/// Os pacotes e miniaturas que a página pede, em memória, com teto: cada arquivo de uma insígnia é um pedido, e ler e conferir o pacote do disco a cada um travaria a folha.
/// Poucos downloads ao mesmo tempo. Vive com a WebView.
/// </summary>
sealed class GavetaDePacotes
{
    const int TetoDosPacotes = 24 * 1024 * 1024, TetoDasMiniaturas = 8 * 1024 * 1024, AoMesmoTempo = 3;

    readonly object _trava = new();
    readonly SemaphoreSlim _vez = new(AoMesmoTempo, AoMesmoTempo);
    readonly CancellationTokenSource _fim = new();
    readonly List<(string Id, PacoteDeInsignia Pacote)> _pacotes = new(); // do menos para o mais recente
    readonly Dictionary<string, Task<PacoteDeInsignia?>> _emCurso = new(StringComparer.Ordinal);
    readonly Dictionary<string, byte[]> _miniaturas = new(StringComparer.Ordinal);
    int _bytesDasMiniaturas;

    public Task<PacoteDeInsignia?> ObterAsync(string id, string? conta)
    {
        lock (_trava)
        {
            int i = _pacotes.FindIndex(p => p.Id == id);
            if (i >= 0) { var achado = _pacotes[i]; _pacotes.RemoveAt(i); _pacotes.Add(achado); return Task.FromResult<PacoteDeInsignia?>(achado.Pacote); }
            if (_emCurso.TryGetValue(id, out var t)) return t;
            return _emCurso[id] = Task.Run(async () =>
            {
                PacoteDeInsignia? pacote = null;
                try
                {
                    await _vez.WaitAsync(_fim.Token);
                    try { pacote = await FicharioDoApp.PacoteAsync(id, conta, _fim.Token); }
                    finally { _vez.Release(); }
                }
                catch (System.OperationCanceledException) { }
                catch (Exception e) { LogApp.Info("[fichario] pacote: " + e.GetType().Name); }
                lock (_trava)
                {
                    _emCurso.Remove(id);
                    if (pacote != null && !_fim.IsCancellationRequested)
                    {
                        _pacotes.Add((id, pacote));
                        while (_pacotes.Count > 1 && _pacotes.Sum(p => (long)p.Pacote.Bytes.Length) > TetoDosPacotes) _pacotes.RemoveAt(0);
                    }
                }
                return pacote;
            });
        }
    }

    public async Task<byte[]?> MiniaturaAsync(string id, string? conta)
    {
        lock (_trava) if (_miniaturas.TryGetValue(id, out var b)) return b;
        try
        {
            await _vez.WaitAsync(_fim.Token).ConfigureAwait(false);
            try
            {
                var bytes = await FicharioDoApp.MiniaturaAsync(id, conta).ConfigureAwait(false);
                if (bytes != null)
                    lock (_trava)
                    {
                        if (_bytesDasMiniaturas + bytes.Length <= TetoDasMiniaturas && _miniaturas.TryAdd(id, bytes)) _bytesDasMiniaturas += bytes.Length;
                    }
                return bytes;
            }
            finally { _vez.Release(); }
        }
        catch (System.OperationCanceledException) { return null; }
    }

    public void Fechar()
    {
        _fim.Cancel();
        lock (_trava) { _pacotes.Clear(); _miniaturas.Clear(); _bytesDasMiniaturas = 0; }
    }
}

static partial class Telas
{
    /// <summary>A subtela do fichário web: o título com voltar do app e a página ocupando o resto (o título da página fica escondido no celular.css).</summary>
    public static View FicharioNaWeb(Context c, string titulo, Action voltar, View pagina)
    {
        var col = Tema.Coluna(c);
        var topo = TituloComVoltar(c, titulo, voltar);
        topo.SetPadding(Margem(c), Tema.Dp(c, 4), Margem(c), 0);
        col.AddView(topo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        col.AddView(pagina, Tema.Lp(Tema.Cheio, 0, 1));
        return col;
    }
}
