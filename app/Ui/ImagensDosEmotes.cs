using Android.Content.Res;
using Android.Graphics;
using Android.OS;
using Streemu.Net;
using Streemu.Ui;

namespace Streemu.Proto.Ui;

/// <summary>
/// As imagens dos emotes (spec 041, 4.1; 060; 061). Quem veio dentro do app (o mesmo id da reserva) usa a arte embutida; os outros saem do <see cref="ServicoDeEmotes"/>, que baixa e guarda no cache.
/// Só na thread da tela; quem pede desenha na hora e não guarda o bitmap, por isso o que sai do cache pode ser solto. Nulo = ainda não há o que desenhar: a mensagem mostra o código, o menu um quadrado,
/// e <see cref="Mudaram"/> avisa quando chegar. Os do servidor são decodificados fora da thread da tela. A tira já sai fatiada no tamanho pedido: a maior tem 4992 px, acima do limite de textura de aparelho antigo.
/// </summary>
static class ImagensDosEmotes
{
    /// <summary>Até este lado (px) vai o arquivo "_pequeno" (96 px), de traços mais grossos: reduzido do grande, o contorno some.</summary>
    const int LadoDoPequeno = 96, LadoDoGrande = 192;
    const long TetoDosQuadros = 32 << 20, TetoDosBaixados = 8 << 20, EmUsoMs = 2_000, RepetirPedidoMs = 3_000;
    const int JuntarAvisosMs = 50, OlharDeNovoMs = 100, OlhadasPorParte = 20;

    // por tabela, e não pelo nome em texto: o corte do Release só mantém o recurso que o código cita. Os nomes são os da reserva (rede/Net/EmotesDaReserva.cs; testes/Rede confere)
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

    static readonly Dictionary<string, string> _reserva = EmotesDaReserva.Lista.ToDictionary(e => e.Id, e => e.Nome, StringComparer.Ordinal);

    sealed class Fatiada
    {
        public Bitmap[]? Quadros;
        public bool Carregando, DaPequena;   // fatiada da tira de 96 px num desenho maior que ela: troca quando a grande chegar
        public TentarDeNovo Falha;
        public long Usada;
    }

    sealed class Baixada
    {
        public Bitmap? Imagem;
        public bool Falhou, Carregando;
        public TentarDeNovo Falha;
        public long Usada;
    }

    static readonly Dictionary<int, Bitmap?> _parados = [];
    static readonly Dictionary<(string Id, int Lado), Fatiada> _tiras = [];
    static readonly Dictionary<(string Id, ParteDoEmote Parte), Baixada> _baixados = [];
    static readonly Dictionary<(string Id, ParteDoEmote Parte), (int Versao, long Quando)> _pedidos = [];
    // a grade pede muitas de uma vez: decodificar todas juntas somaria dezenas de MB de imagens inteiras
    static readonly SemaphoreSlim _poucasPorVez = new(2);
    // o que está no aparelho e ainda volta para a memória: o serviço não avisa disso, então quem pediu olha de novo
    static readonly Dictionary<(string Id, ParteDoEmote Parte), (Emote Emote, int Olhadas)> _voltando = [];
    static readonly Handler _tela = new(Looper.MainLooper!);
    static bool _avisoMarcado;
    static int _versao;

    /// <summary>O catálogo mudou ou uma imagem ficou pronta (na thread da tela): quem desenha emote se refaz.</summary>
    public static event Action? Mudaram;

    static ImagensDosEmotes() => Sessao.EmotesMudaram += Avisar;

    static void Avisar()
    {
        _versao++;
        // bloqueado sai da memória também daqui
        var conjunto = Sessao.Emotes;
        bool Bloqueado(string id) => conjunto.PorId(id)?.Estado == EstadoDoEmote.Bloqueado;
        foreach (var chave in _baixados.Keys.Where(k => Bloqueado(k.Id)).ToList()) _baixados.Remove(chave);
        foreach (var chave in _tiras.Keys.Where(k => Bloqueado(k.Id)).ToList()) _tiras.Remove(chave);
        Mudaram?.Invoke();
    }

    // cada aviso refaz o menu e as linhas da conversa: várias imagens prontas quase juntas viram um só
    static void AvisarLogo(int emMs = JuntarAvisosMs)
    {
        if (emMs != JuntarAvisosMs) { _tela.PostDelayed(() => AvisarLogo(), emMs); return; }
        if (_avisoMarcado) return;
        _avisoMarcado = true;
        _tela.PostDelayed(() => { _avisoMarcado = false; Avisar(); }, emMs);
    }

    /// <summary>O nome da arte embutida deste emote, se é um dos que vieram no app.</summary>
    static string? NoApp(Emote e) => _reserva.TryGetValue(e.Id, out var nome) && Parados.ContainsKey(nome) ? nome : null;

    /// <summary>O emote parado no lado pedido (px); nulo enquanto não chegou (e pede) ou se o aparelho não conseguiu abrir.</summary>
    public static Bitmap? Parado(Resources r, Emote e, int lado)
    {
        if (NoApp(e) is { } nome)
        {
            var (grande, pequeno) = Parados[nome];
            int recurso = lado <= LadoDoPequeno ? pequeno : grande;
            if (_parados.TryGetValue(recurso, out var imagem)) return imagem;
            try
            {
                imagem = Decodificar(r, recurso);
                imagem.HasMipMap = true;   // o mesmo arquivo serve a tamanhos menores sem serrilhar
            }
            catch (Exception erro) { Streemu.Util.Log.Info($"[reações] não consegui abrir um emote do app ({erro.GetType().Name})."); }
            return _parados[recurso] = imagem;
        }
        // a grande só sai da rede fora da live: até chegar, a pequena ampliada serve
        return lado > LadoDoPequeno && Baixado(e, ParteDoEmote.G) is { } g ? g : Baixado(e, ParteDoEmote.P);
    }

    static Bitmap? Baixado(Emote e, ParteDoEmote parte)
    {
        var chave = (e.Id, parte);
        long agora = SystemClock.UptimeMillis();
        if (_baixados.TryGetValue(chave, out var b))
        {
            b.Usada = agora;
            if (!b.Falhou || b.Carregando || b.Falha.Aguardando(agora)) return b.Imagem;
        }
        if (Bytes(e, parte) is not { } bytes) return null;
        if (b == null) _baixados[chave] = b = new Baixada { Usada = agora };
        b.Carregando = true;
        _ = DecodificarAsync(bytes, b);
        return null;
    }

    // cada desenho pergunta: o pedido que não deu em nada (na live, a parte que fica para depois) só se repete depois de um tempo ou de chegar algo novo
    static byte[]? Bytes(Emote e, ParteDoEmote parte)
    {
        var chave = (e.Id, parte);
        long agora = SystemClock.UptimeMillis();
        var servico = Sessao.ServicoDosEmotes;
        // o que já está no aparelho não espera o freio: ler do disco não custa rede (e o serviço junta os pedidos repetidos)
        if (_pedidos.TryGetValue(chave, out var p) && p.Versao == _versao && agora - p.Quando < RepetirPedidoMs && !servico.Pronto(e, parte)) return null;
        var bytes = servico.Bytes(e.Id, parte);
        if (bytes != null) { _pedidos.Remove(chave); return bytes; }
        _pedidos[chave] = (_versao, agora);
        if (servico.Pronto(e, parte) && _voltando.TryAdd(chave, (e, 0)) && _voltando.Count == 1) _tela.PostDelayed(OlharOsQueVoltam, OlharDeNovoMs);
        return null;
    }

    // até a parte voltar do disco para a memória; com teto, porque o arquivo pode ter sumido ou estar estragado
    static void OlharOsQueVoltam()
    {
        var servico = Sessao.ServicoDosEmotes;
        bool chegou = false;
        foreach (var (chave, (e, olhadas)) in _voltando.ToList())
        {
            if (servico.Bytes(chave.Id, chave.Parte) != null) { _voltando.Remove(chave); _pedidos.Remove(chave); chegou = true; }
            else if (olhadas + 1 >= OlhadasPorParte || !servico.Pronto(e, chave.Parte)) _voltando.Remove(chave);
            else _voltando[chave] = (e, olhadas + 1);
        }
        if (chegou) AvisarLogo();
        if (_voltando.Count > 0) _tela.PostDelayed(OlharOsQueVoltam, OlharDeNovoMs);
    }

    static async Task DecodificarAsync(byte[] bytes, Baixada b)
    {
        try
        {
            await _poucasPorVez.WaitAsync();
            try { b.Imagem = await Task.Run(() => { var i = DeBytes(bytes); i.HasMipMap = true; return i; }); }
            finally { _poucasPorVez.Release(); }
            b.Falhou = false;
            SoltarBaixadas();
            AvisarLogo();
        }
        catch (Exception e)   // o código continua à vista até a próxima tentativa
        {
            b.Falhou = true;
            if (b.Falha.Falhou(SystemClock.UptimeMillis()) is { } espera) AvisarLogo(espera);
            Streemu.Util.Log.Info($"[reações] uma imagem de emote não abriu ({e.GetType().Name}).");
        }
        finally { b.Carregando = false; }
    }

    static void SoltarBaixadas()
    {
        static long Peso(Baixada b) => b.Imagem!.ByteCount;
        long total = _baixados.Values.Where(b => b.Imagem != null).Sum(Peso), agora = SystemClock.UptimeMillis();
        foreach (var (chave, b) in _baixados.Where(b => b.Value.Imagem != null && agora - b.Value.Usada > EmUsoMs).OrderBy(b => b.Value.Usada).ToList())
        {
            if (total <= TetoDosBaixados) return;
            total -= Peso(b);
            _baixados.Remove(chave);
            b.Imagem!.Dispose();   // sem Recycle, como nos quadros
        }
    }

    /// <summary>Abre os parados embutidos fora da thread da tela antes de o menu aparecer: os 21 no mesmo desenho engasgariam um aparelho fraco.</summary>
    public static async Task AquecerAsync(Resources r, IReadOnlyList<Emote> emotes, int lado)
    {
        foreach (var e in emotes)
        {
            if (NoApp(e) is not { } nome) continue;
            int recurso = lado <= LadoDoPequeno ? Parados[nome].Pequeno : Parados[nome].Grande;
            if (_parados.ContainsKey(recurso)) continue;
            try
            {
                var imagem = await Task.Run(() => Decodificar(r, recurso));
                imagem.HasMipMap = true;
                _parados.TryAdd(recurso, imagem);
            }
            catch (Exception erro) { Streemu.Util.Log.Info($"[reações] não consegui preparar os emotes ({erro.GetType().Name})."); return; }   // quem desenhar tenta de novo
        }
    }

    /// <summary>O quadro <paramref name="n"/> já no tamanho pedido; nulo enquanto a tira carrega, se ela não veio ou se falhou (aí vai o parado).</summary>
    public static Bitmap? Quadro(Resources r, Emote e, int lado, int n)
    {
        if (!e.Animado) return null;
        var chave = (e.Id, Lado(lado));
        if (!_tiras.TryGetValue(chave, out var t)) _tiras[chave] = t = new Fatiada();
        t.Usada = SystemClock.UptimeMillis();
        // a grande pode chegar depois: enquanto isso a pequena segue mexendo
        bool troca = t.DaPequena && Sessao.ServicoDosEmotes.Pronto(e, ParteDoEmote.Ga);
        if ((t.Quadros == null || troca) && !t.Carregando && !t.Falha.Aguardando(t.Usada) && Abridor(r, e, chave.Item2) is { } abrir
            && (!troca || !abrir.DaPequena))
        {
            t.Carregando = true;
            _ = CarregarAsync(abrir.Abrir, abrir.DaPequena, chave.Item2, e.Quadros, t);
        }
        return t.Quadros is { } q && n < q.Length ? q[n] : null;
    }

    static (Func<Bitmap> Abrir, bool DaPequena)? Abridor(Resources r, Emote e, int lado)
    {
        if (NoApp(e) is { } nome)
        {
            if (!Tiras.TryGetValue(nome, out var arquivos)) return null;
            int recurso = lado <= LadoDoPequeno ? arquivos.Pequeno : arquivos.Grande;
            return (() => Decodificar(r, recurso), false);
        }
        // na live a animação não sai da rede: só se já estava no cache
        byte[]? grande = lado > LadoDoPequeno ? Bytes(e, ParteDoEmote.Ga) : null, bytes = grande ?? Bytes(e, ParteDoEmote.Pa);
        return bytes == null ? null : (() => DeBytes(bytes), grande == null && lado > LadoDoPequeno);
    }

    /// <summary>Não há quadro novo a esperar: a tira não carregou, ou o app não a tem (quando vier, <see cref="Mudaram"/> avisa). A que está só no disco está a caminho: quem desenha pede de novo.</summary>
    public static bool NaoVem(Emote e, int lado)
    {
        if (_tiras.TryGetValue((e.Id, Lado(lado)), out var t))
        {
            if (t.Quadros != null || t.Carregando) return false;
            if (t.Falha.Aguardando(SystemClock.UptimeMillis())) return true;
        }
        var servico = Sessao.ServicoDosEmotes;
        return !servico.Pronto(e, ParteDoEmote.Pa) && !(lado > LadoDoPequeno && servico.Pronto(e, ParteDoEmote.Ga));
    }

    // o quadro nunca é ampliado: o desenho estica, sem gastar memória
    static int Lado(int pedido) => Math.Clamp(pedido, 1, LadoDoGrande);

    static async Task CarregarAsync(Func<Bitmap> abrir, bool daPequena, int lado, int quadros, Fatiada t)
    {
        try
        {
            await _poucasPorVez.WaitAsync();
            try
            {
                var antigos = t.Quadros;
                t.Quadros = await Task.Run(() => Fatiar(abrir, lado, quadros));
                t.DaPequena = daPequena;
                if (antigos != null) foreach (var q in antigos) q.Dispose();   // sem Recycle, como em SoltarAsParadas
            }
            finally { _poucasPorVez.Release(); }
            SoltarAsParadas();
        }
        catch (Exception e)   // a falta de memória do Java também chega aqui
        {
            if (t.Falha.Falhou(SystemClock.UptimeMillis()) is { } espera) AvisarLogo(espera);
            Streemu.Util.Log.Info($"[reações] um emote fica parado: não consegui carregar os quadros ({e.GetType().Name}).");
        }
        finally { t.Carregando = false; }
    }

    static Bitmap Decodificar(Resources r, int recurso)
    {
        using var opcoes = new BitmapFactory.Options { InScaled = false };
        return BitmapFactory.DecodeResource(r, recurso, opcoes) ?? throw new InvalidOperationException("imagem ilegível");
    }

    // o serviço já conferiu tamanho, medida e formato (spec 061, 6.4)
    static Bitmap DeBytes(byte[] bytes) => BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length) ?? throw new InvalidOperationException("imagem ilegível");

    /// <summary>Os quadros de uma tira que ainda não entrou no serviço (a prévia de quem adiciona), com o lado de no máximo <paramref name="lado"/>. São de quem pediu.</summary>
    public static Bitmap[] Quadros(byte[] tira, int lado, int quadros) => quadros > 1 ? Fatiar(() => DeBytes(tira), lado, quadros) : [DeBytes(tira)];

    static Bitmap[] Fatiar(Func<Bitmap> abrir, int lado, int quadros)
    {
        var inteira = abrir();
        try
        {
            int alto = inteira.Height;
            if (inteira.Width != alto * quadros) throw new InvalidOperationException("tira com outro número de quadros");
            var saida = new Bitmap[quadros];
            for (int i = 0; i < quadros; i++)
            {
                // recorta antes de reduzir: a redução direta da tira pegaria a borda do quadro ao lado
                var corte = Bitmap.CreateBitmap(inteira, i * alto, 0, alto, alto)!;
                if (lado >= alto) { saida[i] = corte; continue; }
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
        static long Peso(Fatiada t) => t.Quadros!.Sum(q => (long)q.ByteCount);
        long total = _tiras.Values.Where(t => t.Quadros != null).Sum(Peso), agora = SystemClock.UptimeMillis();
        foreach (var (chave, t) in _tiras.Where(t => t.Value.Quadros != null && agora - t.Value.Usada > EmUsoMs).OrderBy(t => t.Value.Usada).ToList())
        {
            if (total <= TetoDosQuadros) return;
            total -= Peso(t);
            _tiras.Remove(chave);
            // sem Recycle: um desenho já gravado ainda pode citar o quadro; soltando a referência o Java libera quando ninguém mais usar
            foreach (var q in t.Quadros!) q.Dispose();
        }
    }
}
