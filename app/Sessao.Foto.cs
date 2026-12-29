using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Avatares;

namespace Streemu.Proto;

/// <summary>
/// A foto da conta no celular (spec 058): a minha (escolher, remover e acompanhar a troca feita em outro aparelho) e a dos amigos que chegam com
/// <c>vis.foto</c>. A miniatura do aparelho (<see cref="MeuAvatar"/>) continua indo pela sala, para quem ainda não atualizou.
/// </summary>
static partial class Sessao
{
    sealed class FotoDoAparelho : IFotoLocal
    {
        public (byte[] Grande, byte[] Mini)? ParaPrimeiroEnvio() => MeuAvatar.ParaPrimeiroEnvio();
        public void Apagar() => MeuAvatar.Remover();
        public bool Adotar(byte[] grande)
        {
            try { MeuAvatar.Definir(PreparadorDeAvatar.PrepararBytes(grande)); return true; }
            catch (Exception e) { Streemu.Util.Log.Info("[foto] adotar: " + e.GetType().Name); return false; }
        }
    }

    const int LadoNaTela = 512, LadoDaAnimacao = 128, MaxMiniaturasNaMemoria = 128, MaxGrandesNaMemoria = 4, MaxAnimacoesNaMemoria = 12;

    static SincroniaDaFoto _minhaFoto = null!;
    static FotosEmDisco _fotos = null!;
    static readonly Dictionary<string, string> _fotosDosAmigos = new();       // conta -> id da foto no servidor
    static readonly Dictionary<string, Bitmap> _bitmapsDeFoto = new();        // id + "-g" ou "-m"
    static readonly Dictionary<string, Animacao?> _animacoesDeFoto = new();   // id -> quadros; null = parada
    static readonly HashSet<string> _fotosACaminho = new();
    static string? _minhaFotoNaSala;
    static DateTime _fotoPerguntada;
    static FotoPronta? _fotoPendente;
    static bool _enviandoFoto;
    static int _envioDaFoto;                 // cada escolha ou remoção é uma: só a última mexe no estado
    static string? _estado, _contaDoEnvio;   // o estado e o "tentar de novo" são da conta que escolheu, não de quem entrar depois

    /// <summary>"Enviando a foto..." ou por que não foi; null quando está tudo certo. Aparece no cartão "Você".</summary>
    public static string? EstadoDaFoto => _contaDoEnvio == Conta.ContaId ? _estado : null;
    public static bool FotoParaTentarDeNovo => _fotoPendente != null && !_enviandoFoto && _contaDoEnvio == Conta.ContaId;
    public static bool TemFoto => MeuAvatar.Atual != null || _minhaFoto.MinhaFoto != null;

    static void IniciarFoto(Context c)
    {
        _minhaFoto = new SincroniaDaFoto(Conta, System.IO.Path.Combine(c.FilesDir!.AbsolutePath, "foto.json"), new FotoDoAparelho());
        _fotos = new FotosEmDisco(System.IO.Path.Combine(c.CacheDir!.AbsolutePath, "fotos"), (id, grande, ct) => Conta.BaixarFotoAsync(id, grande, ct));
        _minhaFoto.ConferirDono();
    }

    /// <summary>Pergunta ao servidor pela minha foto, no máximo uma vez por minuto (<paramref name="agora"/>: a sala mostrou que mudou).</summary>
    public static void SincronizarFoto(bool agora = false)
    {
        if (!Iniciada || !Conta.TemConta) return;
        _minhaFoto.ConferirDono();
        lock (_gate)
        {
            if (!agora && DateTime.UtcNow - _fotoPerguntada < TimeSpan.FromMinutes(1)) return;
            _fotoPerguntada = DateTime.UtcNow;
        }
        _ = Task.Run(async () => { if (await _minhaFoto.SincronizarAsync()) Avisar(); });
    }

    /// <summary>A foto que o servidor tem para a conta, se há. Durante um envio a minha é a recém-escolhida, do aparelho.</summary>
    static string? FotoDe(string conta)
    {
        if (conta == Conta.ContaId) return _enviandoFoto ? null : _minhaFoto.MinhaFoto;
        lock (_gate) return _fotosDosAmigos.GetValueOrDefault(conta);
    }

    /// <summary>A sala trouxe o <c>vis.foto</c> de cada um: troca e remoção valem na hora.</summary>
    static void AcompanharFotos(SalaUnida todas)
    {
        // uma visão só, com o grupo aberto na frente: salas diferentes por um instante não ficam trocando a foto
        var vistos = todas.Fotos(GrupoId);
        if (vistos.TryGetValue(todas.MyId, out var minha) && minha != _minhaFotoNaSala)
        {
            _minhaFotoNaSala = minha;
            SincronizarFoto(agora: true);
        }
        foreach (var (id, foto) in vistos)
        {
            if (id == todas.MyId) continue;
            lock (_gate)
            {
                var antes = _fotosDosAmigos.GetValueOrDefault(id);
                if (antes == foto) continue;
                if (foto != null) _fotosDosAmigos[id] = foto;
                else
                {
                    // removeu a foto: a que veio antes pela sala pode ser a mesma, então sai e é pedida de novo
                    _fotosDosAmigos.Remove(id);
                    _avatares.Remove(id);
                    _animacoes.Remove(id);
                    _avataresPedidos.Remove(id);
                }
            }
            RelogioDeAvatar.Parar(id);
        }
    }

    static Bitmap? BitmapDaFoto(string id, bool grande)
    {
        string chave = id + (grande ? "-g" : "-m");
        lock (_gate)
        {
            if (_bitmapsDeFoto.TryGetValue(chave, out var pronto)) return pronto;
            // enquanto a grande não chega, a miniatura que já temos serve
            var reserva = grande ? _bitmapsDeFoto.GetValueOrDefault(id + "-m") : null;
            if (_fotosACaminho.Add(chave)) _ = Task.Run(() => CarregarBitmapAsync(id, grande, chave));
            return reserva;
        }
    }

    static async Task CarregarBitmapAsync(string id, bool grande, string chave)
    {
        try
        {
            var bytes = await _fotos.ObterAsync(id, grande);
            if (bytes == null) return;
            // o que vem do servidor também é conferido antes de decodificar
            var o = new BitmapFactory.Options { InJustDecodeBounds = true };
            BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, o);
            int teto = grande ? FotoDaConta.LadoGif : FotoDaConta.LadoMini;
            if (o.OutWidth <= 0 || o.OutHeight <= 0 || o.OutWidth > teto || o.OutHeight > teto) return;
            var lidas = new BitmapFactory.Options { InSampleSize = Math.Max(o.OutWidth, o.OutHeight) > LadoNaTela ? 2 : 1 };
            if (BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, lidas) is not { } bmp) return;
            if (bmp.Width != bmp.Height) bmp = PreparadorDeAvatar.Quadrado(bmp, Math.Min(bmp.Width, bmp.Height));
            lock (_gate)
            {
                var doTipo = _bitmapsDeFoto.Keys.Where(k => k.EndsWith(grande ? "-g" : "-m", StringComparison.Ordinal)).ToList();
                if (doTipo.Count >= (grande ? MaxGrandesNaMemoria : MaxMiniaturasNaMemoria)) _bitmapsDeFoto.Remove(doTipo[0]);
                _bitmapsDeFoto[chave] = bmp;
            }
            Avisar();
        }
        catch (Exception e) { Streemu.Util.Log.Info("[foto] abrir: " + e.GetType().Name); }
        finally { lock (_gate) _fotosACaminho.Remove(chave); }
    }

    /// <summary>Só quem anima chama (o cartão "Você", amigos online e a lista de envio): a grande só é baixada se for um GIF.</summary>
    static Animacao? AnimacaoDaFoto(string id)
    {
        lock (_gate)
        {
            if (_animacoesDeFoto.TryGetValue(id, out var pronta)) return pronta;
            // cheio: não troca, senão a tela ficaria recarregando em ciclo
            if (_animacoesDeFoto.Count(a => a.Value != null) >= MaxAnimacoesNaMemoria) return null;
            if (_fotosACaminho.Add(id)) _ = Task.Run(() => CarregarAnimacaoAsync(id));
            return null;
        }
    }

    static async Task CarregarAnimacaoAsync(string id)
    {
        bool tentarDepois = false;
        try
        {
            var gif = await Conta.FotoAnimadaAsync(id);
            if (gif == false) { lock (_gate) _animacoesDeFoto[id] = null; return; }
            var bytes = gif == true ? await _fotos.ObterAsync(id, grande: true) : null;
            if (bytes == null) { tentarDepois = true; return; }
            var animacao = FotoDaConta.GifQueCabe(bytes) is { } bom ? PreparadorDeAvatar.Animar(bom, LadoDaAnimacao) : null;
            lock (_gate) _animacoesDeFoto[id] = animacao;
            if (animacao != null) Avisar();
        }
        catch (Exception e) { Streemu.Util.Log.Info("[foto] animar: " + e.GetType().Name); tentarDepois = true; }
        finally
        {
            if (tentarDepois) await Task.Delay(TimeSpan.FromMinutes(1));   // a tela pede a cada redesenho: não repete a falha em seguida
            lock (_gate) _fotosACaminho.Remove(id);
        }
    }

    public static void CancelarFotos() { if (Iniciada) _fotos.Cancelar(); }

    static void EsquecerFotos()
    {
        _fotos.Cancelar();
        lock (_gate)
        {
            _fotosDosAmigos.Clear();
            _animacoesDeFoto.Clear();
            _minhaFotoNaSala = null;
            _fotoPerguntada = default;
        }
    }

    /// <summary>A escolha aparece na hora; se o servidor recusar, a anterior volta.</summary>
    public static async Task<ResultadoFoto> EnviarFoto(FotoPronta nova)
    {
        int este = ++_envioDaFoto;
        _fotoPendente = null;
        _enviandoFoto = true;
        _contaDoEnvio = Conta.ContaId;
        _estado = "Enviando a foto...";
        var r = await _minhaFoto.EnviarAsync(nova.Grande, nova.Mini, () =>
        {
            var antes = MeuAvatar.Atual;
            var arquivos = MeuAvatar.ArquivosDaConta();
            MeuAvatar.Definir(nova.Miniatura);
            MeuAvatar.GuardarArquivosDaConta(nova.Grande, nova.Mini);
            return () =>
            {
                if (antes == null) { MeuAvatar.Remover(); return; }
                MeuAvatar.Definir(antes);
                if (arquivos is { } a) MeuAvatar.GuardarArquivosDaConta(a.Grande, a.Mini);
            };
        });
        if (este != _envioDaFoto) { Avisar(); return r; } // a pessoa já escolheu outra: o estado e o "tentar de novo" são dela
        _enviandoFoto = false;
        if (r.Ok)
        {
            _estado = null;
            MostrarAviso(nova.Aviso ?? "Foto atualizada. Seus amigos já podem ver.");
        }
        else
        {
            _fotoPendente = nova;
            _estado = "A foto não foi enviada. Toque nela para tentar de novo.";
            MostrarAviso(r.Texto ?? FotoDaConta.Frase(null));
        }
        Avisar();
        return r;
    }

    public static void TentarFotoDeNovo() { if (_fotoPendente is { } f) _ = EnviarFoto(f); }

    public static void RemoverFoto() => _ = RemoverFotoAsync();

    public static async Task<ResultadoFoto> RemoverFotoAsync()
    {
        int esta = ++_envioDaFoto;
        _fotoPendente = null;
        _enviandoFoto = false;
        _contaDoEnvio = Conta.ContaId;
        _estado = "Removendo a foto...";
        Avisar();
        var r = await _minhaFoto.RemoverAsync();
        if (esta == _envioDaFoto) _estado = null;
        if (!r.Ok) MostrarAviso("Não removi a foto. " + (r.Texto ?? "Tente de novo."));
        Avisar();
        return r;
    }

    static void MostrarAviso(string texto)
    {
        if (_app is { } c) new Handler(Looper.MainLooper!).Post(() => Toast.MakeText(c, texto, ToastLength.Long)?.Show());
    }
}
