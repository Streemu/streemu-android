using Android.Content;
using Android.Views;
using Android.Widget;

namespace Streemu.Proto.Ui;

/// <summary>
/// A insígnia grande sem o motor (live ou minitela tocando, WebView antiga, pacote que não chegou): a arte parada, com os mesmos gestos da <see cref="CartaDoMotor"/>. Um dedo inclina e ela volta suave,
/// dois dedos dão zoom de 1 a 3x, com zoom um dedo arrasta, toque duplo (ou <see cref="Normal"/>) volta. Toque fora da insígnia fecha. Só transforma a View: nada roda parado.
/// </summary>
sealed class CartaParada : FrameLayout
{
    const float ZoomMaximo = 3f, Graus = 13f;
    readonly View _arte;
    readonly float _folga;
    float _zoom = 1, _xIni, _yIni, _txIni, _tyIni, _vaoIni, _zoomIni, _focoX, _focoY;
    long _tocou, _ultimoToque;
    bool _pinca, _andou, _dentro, _avisado;

    public Action? PedeFechar;
    public Action<bool>? Zoom;

    /// <param name="arte">A moldura da arte (já com tamanho); fica no centro do que sobra acima de <paramref name="rodape"/> px.</param>
    public CartaParada(Context c, View arte, int largura, int rodape) : base(c)
    {
        _arte = arte;
        _folga = ViewConfiguration.Get(c)!.ScaledTouchSlop;
        SetClipChildren(false);
        arte.SetCameraDistance(c.Resources!.DisplayMetrics!.Density * 4000);
        // centralizado, o FrameLayout desloca a margem inteira (não a metade): metade do rodapé põe a arte no meio do que sobra
        AddView(arte, new LayoutParams(largura, largura * 7 / 5, GravityFlags.Center) { BottomMargin = rodape / 2 });
    }

    public void Normal()
    {
        _zoom = 1; Avisar();
        _arte.Animate()!.ScaleX(1).ScaleY(1).TranslationX(0).TranslationY(0).RotationX(0).RotationY(0).SetDuration(220)!.Start();
    }

    void Avisar() { bool com = _zoom > 1.02f; if (com != _avisado) { _avisado = com; Zoom?.Invoke(com); } }

    void Aplicar(float tx, float ty)
    {
        float mx = Math.Max(0, (_arte.Width * _zoom - Width) / 2 + _folga * 3), my = Math.Max(0, (_arte.Height * _zoom - Height) / 2 + _folga * 3);
        _arte.ScaleX = _arte.ScaleY = _zoom;
        _arte.TranslationX = Math.Clamp(tx, -mx, mx); _arte.TranslationY = Math.Clamp(ty, -my, my);
        Avisar();
    }

    float MeioX => _arte.Left + _arte.Width / 2f;
    float MeioY => _arte.Top + _arte.Height / 2f;

    void Inclinar(MotionEvent e)
    {
        float x = Math.Clamp((e.GetX() - MeioX) / (_arte.Width / 2f), -1, 1), y = Math.Clamp((e.GetY() - MeioY) / (_arte.Height / 2f), -1, 1);
        _arte.Animate()!.RotationY(x * Graus).RotationX(-y * Graus).SetDuration(90)!.Start(); // 90 ms: segue o dedo sem tremer
    }

    void ComecarArrasto(float x, float y) { _xIni = x; _yIni = y; _txIni = _arte.TranslationX; _tyIni = _arte.TranslationY; }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return false;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _arte.Animate()!.Cancel();
                _pinca = _andou = false; _tocou = e.EventTime;
                ComecarArrasto(e.GetX(), e.GetY());
                _dentro = Math.Abs(e.GetX() - MeioX) <= _arte.Width / 2f && Math.Abs(e.GetY() - MeioY) <= _arte.Height / 2f;
                if (_dentro && _zoom <= 1.02f) Inclinar(e);
                return true;
            case MotionEventActions.PointerDown when e.PointerCount == 2:
                _pinca = _andou = true;
                _arte.Animate()!.Cancel(); _arte.RotationX = _arte.RotationY = 0;
                _vaoIni = Math.Max(1, Vao(e)); _zoomIni = _zoom;
                _focoX = ((e.GetX(0) + e.GetX(1)) / 2 - MeioX - _arte.TranslationX) / _zoom; _focoY = ((e.GetY(0) + e.GetY(1)) / 2 - MeioY - _arte.TranslationY) / _zoom;
                return true;
            case MotionEventActions.Move:
                if (_pinca)
                {
                    if (e.PointerCount < 2) return true;
                    _zoom = Math.Clamp(_zoomIni * Vao(e) / _vaoIni, 1f, ZoomMaximo);
                    Aplicar((e.GetX(0) + e.GetX(1)) / 2 - MeioX - _focoX * _zoom, (e.GetY(0) + e.GetY(1)) / 2 - MeioY - _focoY * _zoom);
                    return true;
                }
                if (Math.Abs(e.GetX() - _xIni) > _folga || Math.Abs(e.GetY() - _yIni) > _folga) _andou = true;
                if (_zoom > 1.02f) Aplicar(_txIni + e.GetX() - _xIni, _tyIni + e.GetY() - _yIni);
                else if (_dentro) Inclinar(e);
                return true;
            case MotionEventActions.PointerUp when _pinca && e.PointerCount == 2:
                _pinca = false;
                int fica = e.ActionIndex == 0 ? 1 : 0;
                ComecarArrasto(e.GetX(fica), e.GetY(fica)); // sobrou um dedo: continua arrastando, sem salto
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                bool curto = e.ActionMasked == MotionEventActions.Up && !_andou && e.EventTime - _tocou < 260;
                if (_zoom < 1.08f) Normal();
                if (curto && _zoom > 1.02f) { if (e.EventTime - _ultimoToque < 300) Normal(); _ultimoToque = e.EventTime; }
                else if (curto && !_dentro) PedeFechar?.Invoke();
                return true;
        }
        return true;
    }

    static float Vao(MotionEvent e) => (float)Math.Sqrt(Math.Pow(e.GetX(0) - e.GetX(1), 2) + Math.Pow(e.GetY(0) - e.GetY(1), 2));
}
