using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;

namespace Streemu.Proto.Ui;

/// <summary>
/// Mimo só do celular: texturas de fundo para a tela do fichário (veludo, papel kraft, céu estrelado, xadrez), desenhadas em código sobre a cor do tema com pouca força, para o texto continuar legível no claro e no escuro.
/// A escolha fica nas preferências do aparelho, por conta (nada vai ao servidor nem aos amigos, que não a veem). Tudo é estático: nenhuma animação, nenhum brilho que alterne, e o Android desenha o fundo uma vez.
/// Ex.: <c>FundoDoFichario.Gravar(this, "ceu"); scroll.Background = FundoDoFichario.Criar(this, FundoDoFichario.Ler(this));</c>
/// </summary>
static class FundoDoFichario
{
    public static readonly (string Id, string Nome)[] Opcoes = { ("veludo", "Veludo"), ("kraft", "Papel"), ("ceu", "Estrelas"), ("xadrez", "Xadrez") };

    static string Chave(Context c) => "fichario_fundo_" + (Streemu.Proto.Sessao.Conta.ContaId ?? "eu");

    /// <summary>O id escolhido nesta conta, ou nulo (sem textura: o fundo liso do tema).</summary>
    public static string? Ler(Context c)
    {
        var id = c.GetSharedPreferences("streemu", FileCreationMode.Private)!.GetString(Chave(c), null);
        return Opcoes.Any(o => o.Id == id) ? id : null;
    }

    public static void Gravar(Context c, string? id)
    {
        var e = c.GetSharedPreferences("streemu", FileCreationMode.Private)!.Edit()!;
        if (id == null) e.Remove(Chave(c)); else e.PutString(Chave(c), id);
        e.Apply();
    }

    /// <summary>O fundo pronto para a tela, ou nulo quando não há escolha ou o id é desconhecido.</summary>
    public static Drawable? Criar(Context c, string? id) => id == null || !Opcoes.Any(o => o.Id == id) ? null : new Textura(id, Tema.Atual.Claro, Tema.Fundo, Tema.Dp(c, 1));

    sealed class Textura : Drawable
    {
        readonly string _id;
        readonly bool _claro;
        readonly Color _base;
        readonly float _dp;
        readonly Paint _p = new(PaintFlags.AntiAlias);
        readonly float[] _pontos;   // posições fixas (0..1) das estrelas e das fibras, sorteadas uma vez com semente fixa: a textura é sempre a mesma

        public Textura(string id, bool claro, Color fundo, int dp)
        {
            _id = id; _claro = claro; _base = fundo; _dp = dp;
            var r = new Random(7);
            _pontos = new float[id == "ceu" ? 240 : id == "kraft" ? 520 : 0];
            for (int i = 0; i < _pontos.Length; i++) _pontos[i] = (float)r.NextDouble();
        }

        public override int Opacity => (int)Format.Opaque;
        public override void SetAlpha(int alpha) { }
        public override void SetColorFilter(ColorFilter? colorFilter) { }

        public override void Draw(Canvas canvas)
        {
            var b = Bounds;
            float w = b.Width(), h = b.Height();
            if (w <= 0 || h <= 0) return;
            canvas.DrawColor(_base);
            _p.Color = Color.Black;   // a transparência da última estrela (ou fibra) do desenho anterior apagaria o degradê deste
            _p.SetShader(null);
            _p.SetStyle(Paint.Style.Fill);
            switch (_id)
            {
                case "veludo": Veludo(canvas, w, h); break;
                case "kraft": Kraft(canvas, w, h); break;
                case "ceu": Ceu(canvas, w, h); break;
                case "xadrez": Xadrez(canvas, w, h); break;
            }
            _p.SetShader(null);
        }

        // ameixa da paleta da Mumu, mais forte no alto e sumindo para baixo, com um clarão baixo no canto: parece pelúcia, não padrão
        void Veludo(Canvas canvas, float w, float h)
        {
            var topo = _claro ? Color.Argb(60, 125, 74, 120) : Color.Argb(120, 74, 31, 69);
            var fim = _claro ? Color.Argb(14, 125, 74, 120) : Color.Argb(30, 74, 31, 69);
            _p.SetShader(new LinearGradient(0, 0, 0, h, topo, fim, Shader.TileMode.Clamp!));
            canvas.DrawRect(0, 0, w, h, _p);
            _p.SetShader(new RadialGradient(w * 0.8f, h * 0.15f, Math.Max(w, h) * 0.7f, Color.Argb(_claro ? 26 : 36, 154, 138, 208), Color.Argb(0, 154, 138, 208), Shader.TileMode.Clamp!));
            canvas.DrawRect(0, 0, w, h, _p);
        }

        // areia quente com fibras curtas e quase invisíveis, na diagonal
        void Kraft(Canvas canvas, float w, float h)
        {
            _p.Color = _claro ? Color.Argb(52, 176, 141, 95) : Color.Argb(46, 168, 132, 88);
            canvas.DrawRect(0, 0, w, h, _p);
            _p.SetStyle(Paint.Style.Stroke);
            _p.StrokeWidth = _dp;
            _p.Color = _claro ? Color.Argb(22, 110, 80, 45) : Color.Argb(18, 230, 200, 150);
            for (int i = 0; i + 2 < _pontos.Length; i += 3)
            {
                float x = _pontos[i] * w, y = _pontos[i + 1] * h, len = (6 + _pontos[i + 2] * 14) * _dp;
                canvas.DrawLine(x, y, x + len, y + len * 0.35f, _p);
            }
        }

        // azul-noite da paleta com estrelas pequenas e paradas; nenhuma muda de brilho
        void Ceu(Canvas canvas, float w, float h)
        {
            var topo = _claro ? Color.Argb(70, 79, 95, 154) : Color.Argb(150, 31, 39, 71);
            var fim = _claro ? Color.Argb(16, 79, 95, 154) : Color.Argb(40, 31, 39, 71);
            _p.SetShader(new LinearGradient(0, 0, 0, h, topo, fim, Shader.TileMode.Clamp!));
            canvas.DrawRect(0, 0, w, h, _p);
            _p.SetShader(null);
            for (int i = 0; i + 2 < _pontos.Length; i += 3)
            {
                float peso = _pontos[i + 2];
                _p.Color = _claro ? Color.Argb((int)(50 + 50 * peso), 91, 75, 138) : Color.Argb((int)(70 + 70 * peso), 255, 244, 224);
                canvas.DrawCircle(_pontos[i] * w, _pontos[i + 1] * h, (0.5f + 0.9f * peso) * _dp, _p);
            }
        }

        // quadrados largos de pêssego, só em metade deles e bem fracos
        void Xadrez(Canvas canvas, float w, float h)
        {
            float lado = 32 * _dp;
            _p.Color = _claro ? Color.Argb(44, 232, 169, 143) : Color.Argb(26, 232, 169, 143);
            int linhas = (int)Math.Ceiling(h / lado), colunas = (int)Math.Ceiling(w / lado);
            for (int y = 0; y < linhas; y++)
                for (int x = (y & 1); x < colunas; x += 2)
                    canvas.DrawRect(x * lado, y * lado, (x + 1) * lado, (y + 1) * lado, _p);
        }
    }
}
