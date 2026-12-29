using Android.App;
using Android.Content.Res;
using Android.Util;
using Android.Views;

namespace Streemu.Proto;

/// <summary>
/// A minitela (Picture-in-Picture, Android 8+): com uma live tocando, sair do app (início, outro app) deixa a live numa janelinha, como o YouTube Premium.
/// Não decodifica nada a mais: é a mesma Surface, só numa janela menor. Fechar a janelinha para a activity (<see cref="OnStop"/> já a encerra), então
/// não sobra rede escondida. Sem a permissão de minitela do sistema (alguns aparelhos a desligam), o pedido falha e o app segue como antes.
/// </summary>
public partial class PlayerActivity
{
    // o Android aceita de 1:2,39 a 2,39:1 e recusa o resto com exceção; a folga cobre o arredondamento da fração (0,41841 virava 418/1000, já fora do limite)
    const double ProporcaoMin = 0.42, ProporcaoMax = 2.38;
    bool _emMinitela;

    /// <summary>Há imagem de live na tela (e não só a espera ou um erro): só então vale ir para a minitela.</summary>
    bool PodeMinitela => OperatingSystem.IsAndroidVersionAtLeast(26) && !_fechando && _molduras.Any(m => m.Peca.EstaTocando) && PackageManager!.HasSystemFeature(Android.Content.PM.PackageManager.FeaturePictureInPicture);

    PictureInPictureParams.Builder? _pipBuilder;

    PictureInPictureParams? ParametrosDaMinitela()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return null;
        int w = 16, h = 9;
        // uma live só: o aspecto dela; grade de várias: 16:9
        if (_molduras.Count == 1 && _molduras[0].Peca is { VideoW: > 0, VideoH: > 0 } p) (w, h) = (p.VideoW, p.VideoH);
        double r = Math.Clamp((double)w / h, ProporcaoMin, ProporcaoMax);
        _pipBuilder ??= new PictureInPictureParams.Builder();
        _pipBuilder.SetAspectRatio(new Rational((int)Math.Round(r * 1000), 1000));
        // no 12+ sai sozinho ao ir para o início, sem esperar o OnUserLeaveHint (que cobre o 8 a 11); desligado enquanto não há imagem
        if (OperatingSystem.IsAndroidVersionAtLeast(31)) _pipBuilder.SetAutoEnterEnabled(PodeMinitela);
        return _pipBuilder.Build();
    }

    /// <summary>Atualiza o aspecto e o "entrar sozinho" conforme o que está tocando; chamado quando uma peça muda.</summary>
    void AtualizarMinitela()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26) || _fechando || !PackageManager!.HasSystemFeature(Android.Content.PM.PackageManager.FeaturePictureInPicture)) return;
        try { if (ParametrosDaMinitela() is { } p) SetPictureInPictureParams(p); } catch (Exception e) { Streemu.Util.Log.Info("Minitela: " + e.Message); }
    }

    protected override void OnUserLeaveHint()
    {
        base.OnUserLeaveHint();
        if (!PodeMinitela || _emMinitela) return;
        try { if (ParametrosDaMinitela() is { } p) EnterPictureInPictureMode(p); }
        catch (Exception e) { Streemu.Util.Log.Info("Minitela indisponível: " + e.Message); }   // desligada no sistema: segue como antes (OnStop encerra)
    }

    public override void OnPictureInPictureModeChanged(bool isInPictureInPictureMode, Configuration newConfig)
    {
        base.OnPictureInPictureModeChanged(isInPictureInPictureMode, newConfig);
        _emMinitela = isInPictureInPictureMode;
        if (isInPictureInPictureMode)
        {
            _editorProporcao?.Dismiss();
            _caixa?.Dismiss();
            FecharCampo();
            _teclado = 0;
            Controles(false);
            MostrarOuEsconderCamadas();
            _barra.Visibility = _baixo.Visibility = _motivo.Visibility = _avisoVideo.Visibility = ViewStates.Gone;
            _numeros.Visibility = ViewStates.Gone;
            foreach (var m in _molduras) m.Multi(false);   // sem nome nem "×" por cima do vídeo
            Organizar();   // sem a aproximação
            Arrumar();   // sem o campo, já no primeiro desenho da janelinha
        }
        else
        {
            foreach (var m in _molduras) m.Multi(_molduras.Count > 1);
            _numeros.Visibility = _mostrarNumeros ? ViewStates.Visible : ViewStates.Gone;
            TelaCheia();
            MostrarOuEsconderCamadas();
            Controles(true);
            Organizar();   // a aproximação e o lugar das miniaturas voltam mesmo que o tamanho tenha mudado antes deste aviso
        }
    }
}
