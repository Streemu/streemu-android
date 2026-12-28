using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>Os emotes da Mumu para escolher (spec 060, 5.1), dentro do próprio campo: colunas pela largura, alvos de 48 dp ou mais e rolagem quando a tela é baixa (deitado).</summary>
sealed class GradeDeEmotes : ScrollView
{
    // 7 × 3 em pé, como no PC; com largura para onze colunas viram duas fileiras, porque deitado o que falta é altura
    const int Alvo = 48, AlturaDaCelula = 52, Colunas = 7, ColunasDeitado = 11;
    public const int LadoDoEmote = 40;

    public GradeDeEmotes(Context c, Action<string> escolher) : base(c)
    {
        // a borda esmaecida diz que há mais para rolar
        VerticalFadingEdgeEnabled = true;
        SetFadingEdgeLength(Tema.Dp(c, 20));
        var celulas = new Celulas(c);
        foreach (string id in Reacoes.Emotes)
        {
            var b = new BotaoDeEmote(c, id, Tema.Dp(c, LadoDoEmote), mexe: true) { ContentDescription = $"Mandar :{id}:" };
            b.Background = Tema.Tocavel(c, Color.Transparent, 12);
            b.Click += (_, _) => escolher(id);
            celulas.AddView(b);
        }
        AddView(celulas);
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        // nunca mais que quatro fileiras nem que 40% da tela: o vídeo (ou a conversa) continua à vista
        int maximo = Math.Min(Tema.Dp(Context!, 4 * AlturaDaCelula), (int)(Resources!.DisplayMetrics!.HeightPixels * 0.4));
        if (MeasureSpec.GetMode(heightMeasureSpec) != MeasureSpecMode.Unspecified) maximo = Math.Min(maximo, MeasureSpec.GetSize(heightMeasureSpec));
        base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec(maximo, MeasureSpecMode.AtMost));
    }

    sealed class Celulas(Context c) : ViewGroup(c)
    {
        int _colunas = 1;

        int Largura => MeasuredWidth / _colunas;
        int Altura => Tema.Dp(Context!, AlturaDaCelula);

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            int total = MeasureSpec.GetSize(widthMeasureSpec);
            int cabem = total / Tema.Dp(Context!, Alvo);
            _colunas = cabem >= ColunasDeitado ? ColunasDeitado : Math.Clamp(cabem, 1, Colunas);
            for (int i = 0; i < ChildCount; i++)
                GetChildAt(i)!.Measure(MeasureSpec.MakeMeasureSpec(total / _colunas, MeasureSpecMode.Exactly), MeasureSpec.MakeMeasureSpec(Altura, MeasureSpecMode.Exactly));
            SetMeasuredDimension(total, (ChildCount + _colunas - 1) / _colunas * Altura);
        }

        protected override void OnLayout(bool changed, int l, int t, int r, int b)
        {
            for (int i = 0; i < ChildCount; i++)
            {
                int x = i % _colunas * Largura, y = i / _colunas * Altura;
                GetChildAt(i)!.Layout(x, y, x + Largura, y + Altura);
            }
        }
    }
}
