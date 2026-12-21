using Android.Content;
using Android.Graphics;
using Android.Hardware;
using Android.Views;
using Android.Widget;

namespace Streemu.Proto.Ui;

/// <summary>
/// Mimo só do celular: a carta grande e a da revelação respondem de leve ao inclinar o aparelho. A arte desliza uns poucos dp (parallax) e um brilho suave, de baixa intensidade, anda ao contrário por cima.
/// O acelerômetro é lido em <c>SENSOR_DELAY_UI</c>, filtrado (passa-baixa) e medido contra a posição em que a pessoa já segurava o celular, que se reajusta devagar; parado, nada muda e nada é redesenhado.
/// O sensor só fica registrado com a carta na tela e a janela em foco (sair do app, fechar a caixa ou trocar a carta o desregistra). Sem sensor, ou com "remover animações" ligado no Android (escala 0), a carta fica parada.
/// Nada pisca nem alterna brilho: a luz é um gradiente fixo que só muda de posição. Local: não vai a servidor nem aos amigos.
/// Ex.: <c>InclinarCarta.Ligar(tela, moldura)</c> logo depois de montar a moldura da arte.
/// </summary>
sealed class InclinarCarta : Java.Lang.Object, ISensorEventListener
{
    const float DeslocamentoDp = 3f;      // quanto a arte desliza, no máximo
    const float LuzDp = 70f;              // quanto o brilho anda, no máximo
    const float Suavizar = 0.10f;         // quanto cada leitura puxa o valor filtrado (baixo = lento)
    const float Reajuste = 0.01f;         // a "posição de repouso" acompanha a mão devagar
    const float ZonaMorta = 0.004f;       // abaixo disso (fração de -1..1) não mexe nem redesenha
    const float Alcance = 3.5f;           // m/s² de inclinação lateral que levam ao deslocamento máximo

    readonly View _moldura;
    readonly View? _arte;
    readonly Luz? _luz;
    readonly Action<float, float>? _mover;
    readonly SensorManager _gerente;
    readonly Sensor _sensor;
    readonly float _dx, _luzPx;
    bool _anexada, _foco, _registrado, _temBase;
    float _ax, _ay, _baseX, _baseY, _fx, _fy;     // filtrado, repouso e posição aplicada (-1..1)
    ViewTreeObserver? _observador;
    EventHandler<ViewTreeObserver.WindowFocusChangeEventArgs>? _aoMudarFoco;

    InclinarCarta(FrameLayout moldura, View arte, SensorManager gerente, Sensor sensor)
    {
        _moldura = moldura; _arte = arte; _gerente = gerente; _sensor = sensor;
        float d = moldura.Resources!.DisplayMetrics!.Density;
        _dx = DeslocamentoDp * d; _luzPx = LuzDp * d;
        _luz = new Luz(moldura.Context!);
        moldura.AddView(_luz, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        _arte.ScaleX = _arte.ScaleY = 1.04f;   // sobra de borda para o deslize não mostrar o fundo da moldura (a moldura recorta)
    }

    InclinarCarta(View palco, Action<float, float> mover, SensorManager gerente, Sensor sensor) { _moldura = palco; _mover = mover; _gerente = gerente; _sensor = sensor; }

    /// <summary>A mesma leitura, entregue a quem desenha por conta própria (o motor da insígnia grande): <paramref name="mover"/> recebe x e y de -1 a 1, só quando o celular se mexeu.</summary>
    public static void Ligar(Activity tela, View palco, Action<float, float> mover) => Ligar(tela, palco, (g, s) => new InclinarCarta(palco, mover, g, s));

    /// <summary>Liga a resposta à inclinação à moldura da arte (primeiro filho = a imagem). Sem sensor ou com as animações do sistema desligadas, não faz nada.</summary>
    public static void Ligar(Activity tela, FrameLayout moldura) { if (moldura.ChildCount > 0) Ligar(tela, moldura, (g, s) => new InclinarCarta(moldura, moldura.GetChildAt(0)!, g, s)); }

    static void Ligar(Activity tela, View moldura, Func<SensorManager, Sensor, InclinarCarta> criar)
    {
        try
        {
            if (!Tema.AnimacoesLigadas(tela)) return;
            if (tela.GetSystemService(Context.SensorService) is not SensorManager gerente) return;
            var sensor = gerente.GetDefaultSensor(SensorType.Accelerometer);
            if (sensor == null) return;
            var m = criar(gerente, sensor);
            moldura.ViewAttachedToWindow += (_, _) => m.Anexou(true);
            moldura.ViewDetachedFromWindow += (_, _) => m.Anexou(false);
            if (moldura.IsAttachedToWindow) m.Anexou(true);
        }
        catch (Exception) { /* mimo: nunca derruba a tela */ }
    }

    void Anexou(bool sim)
    {
        _anexada = sim;
        if (sim)
        {
            _observador = _moldura.ViewTreeObserver;
            _aoMudarFoco = (_, e) => { _foco = e.HasFocus; Atualizar(); };
            if (_observador is { IsAlive: true }) _observador.WindowFocusChange += _aoMudarFoco;
            _foco = _moldura.HasWindowFocus;
        }
        else
        {
            if (_observador is { IsAlive: true } && _aoMudarFoco != null) _observador.WindowFocusChange -= _aoMudarFoco;
            _observador = null; _aoMudarFoco = null; _foco = false;
        }
        Atualizar();
    }

    void Atualizar()
    {
        bool quer = _anexada && _foco;
        if (quer == _registrado) return;
        try
        {
            if (quer) { _temBase = false; _registrado = _gerente.RegisterListener(this, _sensor, SensorDelay.Ui); }
            else { _gerente.UnregisterListener(this); _registrado = false; }
        }
        catch (Exception) { _registrado = false; }
    }

    public void OnAccuracyChanged(Sensor? sensor, SensorStatus accuracy) { }

    public void OnSensorChanged(SensorEvent? e)
    {
        var v = e?.Values;
        if (v == null || v.Count < 2) return;
        float x = v[0], y = v[1];
        if (!_temBase) { _ax = _baseX = x; _ay = _baseY = y; _temBase = true; return; }
        _ax += (x - _ax) * Suavizar; _ay += (y - _ay) * Suavizar;
        _baseX += (_ax - _baseX) * Reajuste; _baseY += (_ay - _baseY) * Reajuste;
        // x: inclinar para os lados; y: inclinar para frente e para trás (em pé, y vale ~9,8 e muda pouco: o repouso absorve o resto)
        float alvoX = Math.Clamp((_ax - _baseX) / Alcance, -1f, 1f);
        float alvoY = Math.Clamp((_ay - _baseY) / Alcance, -1f, 1f);
        if (Math.Abs(alvoX - _fx) < ZonaMorta && Math.Abs(alvoY - _fy) < ZonaMorta) return;   // celular parado: não redesenha
        _fx += (alvoX - _fx) * 0.5f; _fy += (alvoY - _fy) * 0.5f;
        // a tela espelha o eixo x do aparelho: inclinar para a direita faz a arte ir um pouco para a esquerda
        if (_mover != null) { _mover(_fx, -_fy); return; }
        _arte!.TranslationX = -_fx * _dx;
        _arte.TranslationY = _fy * _dx;
        _luz!.Mover(_fx * _luzPx, -_fy * _luzPx);
    }

    /// <summary>O brilho: um gradiente radial branco bem fraco que só muda de lugar (o shader é criado uma vez; mover é só deslocar o canvas).</summary>
    sealed class Luz : View
    {
        readonly Paint _tinta = new(PaintFlags.AntiAlias);
        float _x, _y, _raio;
        int _largura, _altura;

        public Luz(Context c) : base(c) { Clickable = false; ImportantForAccessibility = ImportantForAccessibility.No; }

        public void Mover(float x, float y) { _x = x; _y = y; Invalidate(); }

        protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
        {
            base.OnSizeChanged(w, h, oldw, oldh);
            _largura = w; _altura = h;
            _raio = Math.Max(w, h) * 0.75f;
            _tinta.SetShader(new RadialGradient(0, 0, _raio, Color.Argb(46, 255, 244, 232), Color.Argb(0, 255, 244, 232), Shader.TileMode.Clamp!));
        }

        protected override void OnDraw(Canvas canvas)
        {
            if (_raio <= 0) return;
            canvas.Save();
            canvas.Translate(_largura / 2f + _x, _altura * 0.35f + _y);
            canvas.DrawCircle(0, 0, _raio, _tinta);
            canvas.Restore();
        }
    }
}
