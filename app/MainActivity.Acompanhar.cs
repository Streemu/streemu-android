using Android.OS;
using Android.Widget;
using Streemu.Acompanhar;
using Streemu.Proto.Acompanhar;

namespace Streemu.Proto;

/// <summary>
/// "Continuar assistindo" na tela principal (spec 038, seção 7): com a tela na frente, olha a sala a cada segundo (o prazo da espera acaba sem a sala mudar)
/// e executa o que a regra decide. Fora da tela (OnPause) nada roda: o celular não mantém a sala aberta em segundo plano (A1).
/// </summary>
public partial class MainActivity
{
    Handler? _tiqueAcompanhar;
    Java.Lang.Runnable? _olharAcompanhar;

    void LigarAcompanhar()
    {
        ServicoDeAcompanhar.Acao += AoAcaoDeAcompanhar;
        ServicoDeAcompanhar.EsperaComecou += AoComecarEspera;
        _tiqueAcompanhar ??= new Handler(Looper.MainLooper!);
        _olharAcompanhar ??= new Java.Lang.Runnable(() =>
        {
            ServicoDeAcompanhar.Olhar(Sessao.Sala, Sessao.TelaVisivel);
            _tiqueAcompanhar!.PostDelayed(_olharAcompanhar, 1000);
        });
        _tiqueAcompanhar.RemoveCallbacks(_olharAcompanhar);
        _tiqueAcompanhar.Post(_olharAcompanhar);
    }

    void DesligarAcompanhar()
    {
        ServicoDeAcompanhar.Acao -= AoAcaoDeAcompanhar;
        ServicoDeAcompanhar.EsperaComecou -= AoComecarEspera;
        if (_olharAcompanhar != null) _tiqueAcompanhar?.RemoveCallbacks(_olharAcompanhar);
    }

    void AoComecarEspera(string texto) => RunOnUiThread(() => Toast.MakeText(this, texto + " Para parar: segure a foto dele > Parar de esperar.", ToastLength.Long)?.Show());

    /// <summary>Entra no que o amigo tem aberto: a live ganha do filme (C3); o filme é o que ele transmite, pelo mesmo caminho do "Assistir agora" (C4).</summary>
    void EntrarSozinho(string amigoId, Streemu.Net.Member? amigo, string nome)
    {
        var filme = ServicoDeAcompanhar.FilmeTransmitido(amigoId);
        switch (VistaDoAmigo.Alvo(amigo?.Live != null, filme != null))
        {
            case AlvoDeEntrada.Live:
                Toast.MakeText(this, $"Entrei na live de {nome} (continuar assistindo).", ToastLength.Long)?.Show();
                Assistir(amigo!);
                break;
            case AlvoDeEntrada.Filme:
                Toast.MakeText(this, $"Entrei no filme de {nome} (continuar assistindo).", ToastLength.Long)?.Show();
                AssistirPelaTransmissao(filme!);
                break;
        }
    }

    void AoAcaoDeAcompanhar(AcaoAcompanhar acao) => RunOnUiThread(() =>
    {
        var amigo = Sessao.Sala?.Find(acao.AmigoId);
        string nome = amigo?.Nick ?? "o amigo";
        switch (acao.Tipo)
        {
            case TipoAcaoAcompanhar.Entrar:
                EntrarSozinho(acao.AmigoId, amigo, nome);
                break;
            case TipoAcaoAcompanhar.AvisarLiveAberta:
                Toast.MakeText(this, $"{nome} abriu uma live ou um filme. Toque nele para entrar.", ToastLength.Long)?.Show();
                break;
            case TipoAcaoAcompanhar.DesistiuDeEsperar:
                Toast.MakeText(this, $"Parei de esperar {nome}.", ToastLength.Long)?.Show();
                break;
        }
    });
}
