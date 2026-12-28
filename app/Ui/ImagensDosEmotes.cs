using Android.Content.Res;
using Android.Graphics;
using Android.OS;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>
/// As imagens dos emotes da Mumu (spec 041, 4.1 e 060). Só na thread da tela; quem pede desenha na hora e não guarda o bitmap, por isso o que sai do cache pode ser solto.
/// Os parados ficam (são poucos e pequenos). A tira é decodificada fora da thread da tela e já fatiada no tamanho pedido: a maior tem 4992 px, acima do limite de textura de aparelho antigo.
/// </summary>
static class ImagensDosEmotes
{
    /// <summary>Até este lado (px) vai o arquivo "_pequeno" (96 px), de traços mais grossos: reduzido do grande, o contorno some.</summary>
    const int LadoDoPequeno = 96, LadoDoGrande = 192;
    const long TetoDosQuadros = 32 << 20, EmUsoMs = 2_000;

    // por tabela, e não pelo nome em texto: o corte do Release só mantém o recurso que o código cita
    static readonly Dictionary<string, (int Grande, int Pequeno)> Parados = new()
    {
        ["smug"] = (Resource.Drawable.emote_smug, Resource.Drawable.emote_smug_pequeno),
        ["yesyes"] = (Resource.Drawable.emote_yesyes, Resource.Drawable.emote_yesyes_pequeno),
        ["clueless"] = (Resource.Drawable.emote_clueless, Resource.Drawable.emote_clueless_pequeno),
        ["sussy"] = (Resource.Drawable.emote_sussy, Resource.Drawable.emote_sussy_pequeno),
        ["ragey"] = (Resource.Drawable.emote_ragey, Resource.Drawable.emote_ragey_pequeno),
        ["giggles"] = (Resource.Drawable.emote_giggles, Resource.Drawable.emote_giggles_pequeno),
        ["gigachad"] = (Resource.Drawable.emote_gigachad, Resource.Drawable.emote_gigachad_pequeno),
        ["jam"] = (Resource.Drawable.emote_jam, Resource.Drawable.emote_jam_pequeno),
        ["nerd"] = (Resource.Drawable.emote_nerd, Resource.Drawable.emote_nerd_pequeno),
        ["donowall"] = (Resource.Drawable.emote_donowall, Resource.Drawable.emote_donowall_pequeno),
        ["wajaja"] = (Resource.Drawable.emote_wajaja, Resource.Drawable.emote_wajaja_pequeno),
        ["neko"] = (Resource.Drawable.emote_neko, Resource.Drawable.emote_neko_pequeno),
        ["sadge"] = (Resource.Drawable.emote_sadge, Resource.Drawable.emote_sadge_pequeno),
        ["surto"] = (Resource.Drawable.emote_surto, Resource.Drawable.emote_surto_pequeno),
        ["nono"] = (Resource.Drawable.emote_nono, Resource.Drawable.emote_nono_pequeno),
        ["notas"] = (Resource.Drawable.emote_notas, Resource.Drawable.emote_notas_pequeno),
        ["grana"] = (Resource.Drawable.emote_grana, Resource.Drawable.emote_grana_pequeno),
        ["serio"] = (Resource.Drawable.emote_serio, Resource.Drawable.emote_serio_pequeno),
        ["danca"] = (Resource.Drawable.emote_danca, Resource.Drawable.emote_danca_pequeno),
        ["feliz"] = (Resource.Drawable.emote_feliz, Resource.Drawable.emote_feliz_pequeno),
        ["rave"] = (Resource.Drawable.emote_rave, Resource.Drawable.emote_rave_pequeno),
    };

    static readonly Dictionary<string, (int Grande, int Pequeno)> Tiras = new()
    {
        ["smug"] = (Resource.Drawable.emote_smug_anim, Resource.Drawable.emote_smug_anim_pequeno),
        ["yesyes"] = (Resource.Drawable.emote_yesyes_anim, Resource.Drawable.emote_yesyes_anim_pequeno),
        ["ragey"] = (Resource.Drawable.emote_ragey_anim, Resource.Drawable.emote_ragey_anim_pequeno),
        ["giggles"] = (Resource.Drawable.emote_giggles_anim, Resource.Drawable.emote_giggles_anim_pequeno),
        ["jam"] = (Resource.Drawable.emote_jam_anim, Resource.Drawable.emote_jam_anim_pequeno),
        ["donowall"] = (Resource.Drawable.emote_donowall_anim, Resource.Drawable.emote_donowall_anim_pequeno),
        ["wajaja"] = (Resource.Drawable.emote_wajaja_anim, Resource.Drawable.emote_wajaja_anim_pequeno),
        ["neko"] = (Resource.Drawable.emote_neko_anim, Resource.Drawable.emote_neko_anim_pequeno),
        ["sadge"] = (Resource.Drawable.emote_sadge_anim, Resource.Drawable.emote_sadge_anim_pequeno),
        ["surto"] = (Resource.Drawable.emote_surto_anim, Resource.Drawable.emote_surto_anim_pequeno),
        ["nono"] = (Resource.Drawable.emote_nono_anim, Resource.Drawable.emote_nono_anim_pequeno),
        ["notas"] = (Resource.Drawable.emote_notas_anim, Resource.Drawable.emote_notas_anim_pequeno),
        ["grana"] = (Resource.Drawable.emote_grana_anim, Resource.Drawable.emote_grana_anim_pequeno),
        ["serio"] = (Resource.Drawable.emote_serio_anim, Resource.Drawable.emote_serio_anim_pequeno),
        ["danca"] = (Resource.Drawable.emote_danca_anim, Resource.Drawable.emote_danca_anim_pequeno),
        ["feliz"] = (Resource.Drawable.emote_feliz_anim, Resource.Drawable.emote_feliz_anim_pequeno),
        ["rave"] = (Resource.Drawable.emote_rave_anim, Resource.Drawable.emote_rave_anim_pequeno),
    };

    sealed class Fatiada
    {
        public Bitmap[]? Quadros;
        public bool Falhou;
        public long Usada;
    }

    static readonly Dictionary<int, Bitmap?> _parados = [];
    static readonly Dictionary<(string Id, int Lado), Fatiada> _tiras = [];
    // a grade pede dezessete tiras de uma vez: decodificar todas juntas somaria dezenas de MB de imagens inteiras
    static readonly SemaphoreSlim _poucasPorVez = new(2);

    /// <summary>O emote parado; nulo se o aparelho não conseguiu abrir a imagem.</summary>
    public static Bitmap? Parado(Resources r, string id, int lado)
    {
        // a lista vem do Windows: um emote novo que ainda não tem arte aqui não pode derrubar o player no meio do desenho
        if (!Parados.TryGetValue(id, out var arquivos)) return null;
        int recurso = lado <= LadoDoPequeno ? arquivos.Pequeno : arquivos.Grande;
        if (_parados.TryGetValue(recurso, out var imagem)) return imagem;
        try
        {
            imagem = Decodificar(r, recurso);
            imagem.HasMipMap = true;   // o mesmo arquivo serve a tamanhos menores sem serrilhar
        }
        catch (Exception e) { Streemu.Util.Log.Info($"[reações] não consegui abrir o emote '{id}' ({e.GetType().Name})."); }
        return _parados[recurso] = imagem;
    }

    /// <summary>Abre os parados fora da thread da tela antes de a grade aparecer: os 21 no mesmo desenho engasgariam um aparelho fraco.</summary>
    public static async Task AquecerAsync(Resources r, int lado)
    {
        foreach (var (grande, pequeno) in Parados.Values)
        {
            int recurso = lado <= LadoDoPequeno ? pequeno : grande;
            if (_parados.ContainsKey(recurso)) continue;
            try
            {
                var imagem = await Task.Run(() => Decodificar(r, recurso));
                imagem.HasMipMap = true;
                _parados.TryAdd(recurso, imagem);
            }
            catch (Exception e) { Streemu.Util.Log.Info($"[reações] não consegui preparar os emotes ({e.GetType().Name})."); return; }   // quem desenhar tenta de novo
        }
    }

    /// <summary>O quadro <paramref name="n"/> já no tamanho pedido; nulo enquanto a tira carrega ou se ela falhou (aí vai o parado).</summary>
    public static Bitmap? Quadro(Resources r, string id, int lado, int n)
    {
        var chave = (id, Lado(lado));
        if (!_tiras.TryGetValue(chave, out var t))
        {
            _tiras[chave] = t = new Fatiada();
            _ = CarregarAsync(r, id, chave.Item2, t);
        }
        t.Usada = SystemClock.UptimeMillis();
        return t.Quadros?[n];
    }

    /// <summary>A tira não carregou: o emote fica parado e não há quadro novo a esperar.</summary>
    public static bool NaoVem(string id, int lado) => _tiras.TryGetValue((id, Lado(lado)), out var t) && t.Falhou;

    // o quadro nunca é ampliado: o desenho estica, sem gastar memória
    static int Lado(int pedido) => Math.Clamp(pedido, 1, LadoDoGrande);

    static async Task CarregarAsync(Resources r, string id, int lado, Fatiada t)
    {
        try
        {
            var (grande, pequeno) = Tiras[id];
            int recurso = lado <= LadoDoPequeno ? pequeno : grande, quadros = Reacoes.Animados[id].Quadros;
            await _poucasPorVez.WaitAsync();
            try { t.Quadros = await Task.Run(() => Fatiar(r, recurso, lado, quadros)); }
            finally { _poucasPorVez.Release(); }
            SoltarAsParadas();
        }
        catch (Exception e)   // a falta de memória do Java também chega aqui
        {
            t.Falhou = true;
            Streemu.Util.Log.Info($"[reações] o emote '{id}' fica parado: não consegui carregar os quadros ({e.GetType().Name}).");
        }
    }

    static Bitmap Decodificar(Resources r, int recurso)
    {
        using var opcoes = new BitmapFactory.Options { InScaled = false };
        return BitmapFactory.DecodeResource(r, recurso, opcoes) ?? throw new InvalidOperationException("imagem ilegível");
    }

    static Bitmap[] Fatiar(Resources r, int recurso, int lado, int quadros)
    {
        var inteira = Decodificar(r, recurso);
        try
        {
            int alto = inteira.Height;
            if (inteira.Width != alto * quadros) throw new InvalidOperationException("tira com outro número de quadros");
            var saida = new Bitmap[quadros];
            for (int i = 0; i < quadros; i++)
            {
                // recorta antes de reduzir: a redução direta da tira pegaria a borda do quadro ao lado
                var corte = Bitmap.CreateBitmap(inteira, i * alto, 0, alto, alto)!;
                if (lado == alto) { saida[i] = corte; continue; }
                saida[i] = Bitmap.CreateScaledBitmap(corte, lado, lado, true)!;
                corte.Recycle();   // nunca foi mostrado
            }
            return saida;
        }
        finally { inteira.Recycle(); }
    }

    // cada tamanho de vídeo, conversa e grade pede um lado diferente: sem teto, as tiras se acumulariam. Só sai o que ninguém desenha há um tempo
    static void SoltarAsParadas()
    {
        static long Peso(Fatiada t, int lado) => 4L * lado * lado * t.Quadros!.Length;
        long total = _tiras.Where(t => t.Value.Quadros != null).Sum(t => Peso(t.Value, t.Key.Lado)), agora = SystemClock.UptimeMillis();
        foreach (var (chave, t) in _tiras.Where(t => t.Value.Quadros != null && agora - t.Value.Usada > EmUsoMs).OrderBy(t => t.Value.Usada).ToList())
        {
            if (total <= TetoDosQuadros) return;
            total -= Peso(t, chave.Lado);
            _tiras.Remove(chave);
            // sem Recycle: um desenho já gravado ainda pode citar o quadro; soltando a referência o Java libera quando ninguém mais usar
            foreach (var q in t.Quadros!) q.Dispose();
        }
    }
}
