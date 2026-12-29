using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;

namespace Streemu.Proto.Ui;

/// <summary>Onde a cor das barras fica atrás da tela: a navegação embaixo, a coluna à esquerda ou nenhuma (a entrada na conta).</summary>
enum FaixaDaNavegacao { Nenhuma, Embaixo, AEsquerda }

/// <summary>
/// O fundo da tela principal: o fundo liso, uma luz quente saindo de um canto (o de cima à esquerda da área do conteúdo) e, por trás da navegação e das
/// barras do sistema, a cor das barras. Fica no fundo da raiz, e assim o conteúdo e a barra de cima são transparentes (menos pintura repetida).
/// Lê as margens da própria raiz; quem monta chama <c>InvalidateSelf</c> quando o layout dela muda.
/// Uso: <c>raiz.Background = new FundoDaSala(raiz, FaixaDaNavegacao.Embaixo);</c>
/// </summary>
sealed class FundoDaSala : Drawable
{
    /// <summary>A largura (dp) da coluna de navegação em tela larga.</summary>
    public const int LarguraDaColuna = 88;
    const int RaioDaLuz = 320;

    readonly View _raiz;
    readonly FaixaDaNavegacao _faixa;
    readonly Paint _liso = new();
    readonly Paint _luz = new(PaintFlags.Dither);
    float _x = float.NaN, _y = float.NaN;   // o centro do degradê já criado

    public FundoDaSala(View raiz, FaixaDaNavegacao faixa) { _raiz = raiz; _faixa = faixa; }

    public override void Draw(Canvas canvas)
    {
        var c = _raiz.Context!;
        var area = Bounds;
        canvas.DrawColor(Tema.Fundo);

        float esquerda = _raiz.PaddingLeft + (_faixa == FaixaDaNavegacao.AEsquerda ? Tema.Dp(c, LarguraDaColuna) : 0);
        float topo = _raiz.PaddingTop, pe = area.Height() - _raiz.PaddingBottom;
        float raio = Tema.Dp(c, RaioDaLuz);
        if (esquerda != _x || topo != _y)
        {
            _x = esquerda; _y = topo;
            var cor = Tema.Atual.Luz;
            _luz.SetShader(new RadialGradient(esquerda, topo, raio, cor, Color.Argb(0, cor.R, cor.G, cor.B), Shader.TileMode.Clamp!));
        }
        // só o quadrado da luz é pintado; para cima ela segue por baixo da barra do sistema, sem degrau
        canvas.DrawRect(esquerda, 0, Math.Min(area.Width(), esquerda + raio), Math.Min(pe, topo + raio), _luz);

        _liso.Color = Tema.Barra;
        if (_faixa == FaixaDaNavegacao.AEsquerda) canvas.DrawRect(0, 0, esquerda, area.Height(), _liso);
        else if (_faixa == FaixaDaNavegacao.Embaixo) canvas.DrawRect(0, pe, area.Width(), area.Height(), _liso);
    }

    public override int Opacity => (int)Format.Opaque;
    public override void SetAlpha(int alpha) { }
    public override void SetColorFilter(ColorFilter? colorFilter) { }
}
