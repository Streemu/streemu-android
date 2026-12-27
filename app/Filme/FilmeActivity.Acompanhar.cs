using System.Text.Json.Nodes;
using Android.Content;
using Android.Widget;
using Streemu.Proto.Acompanhar;
using JsonSeguro = Streemu.Util.JsonSeguro;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto.Filme;

/// <summary>
/// "Continuar assistindo" na tela do filme (spec 038, seção 8, C5 e C6): a tela segue aberta no aviso "fechou o filme" ou "passou para outro filme". Se o
/// anfitrião marcado volta com um anúncio novo dentro do prazo, esta tela se fecha e abre outra pelo mesmo caminho do "Assistir agora". Não reaproveita a
/// sessão antiga: ela tem relógio e fila, e refazê-la no lugar é arriscado.
/// </summary>
public partial class FilmeActivity
{
    DateTime? _terminouEm;
    long _terminouTick;
    bool _voltando;

    /// <summary>Só a tela de quem assiste pela transmissão participa; o anfitrião e o filme baixado não.</summary>
    bool ParticipaDoAcompanhar => _stream && !_anf;

    void LigarAcompanhar()
    {
        if (!ParticipaDoAcompanhar) return;
        ServicoDeAcompanhar.FilmeAssistindoMudou(_anfitriao, true);   // o filme dele conta como "estou assistindo"
        Sessao.Mudou += AoMudarSalaParaVolta;
    }

    void DesligarAcompanhar()
    {
        if (!ParticipaDoAcompanhar) return;
        Sessao.Mudou -= AoMudarSalaParaVolta;
        ServicoDeAcompanhar.FilmeAssistindoMudou(_anfitriao, false);
    }

    /// <summary>O filme acabou nesta tela (fechou ou passou para outro): daqui conta o prazo, e só vale um anúncio que chegou depois disto.</summary>
    void MarcarFimParaAcompanhar()
    {
        if (!ParticipaDoAcompanhar) return;
        _terminouEm = DateTime.Now;
        _terminouTick = Environment.TickCount64;
    }

    void AoMudarSalaParaVolta() => RunOnUiThread(VoltarSeAcompanhado);

    void VoltarSeAcompanhado()
    {
        if (_terminouEm is not { } fim || _voltando || _fechando) return;
        if (!_naTela) return;   // o Android não deixa abrir tela em segundo plano: esta fecharia e a nova não abriria
        if (!ServicoDeAcompanhar.PrazoVale(_anfitriao, fim)) return;
        if (ServicoDeAcompanhar.FilmeTransmitido(_anfitriao) is not { } anuncio) return;
        // o anúncio do filme que acabou ainda pode estar na lista por até 20 s: só vale um que chegou depois do fim
        if (anuncio["recebido"] is not JsonValue r || !r.TryGetValue<long>(out long recebido) || recebido <= _terminouTick) return;
        _voltando = true;
        LogApp.Info($"[filme] Continuar assistindo: {_anfitriaoNome} voltou com um filme dentro do prazo; abrindo de novo.");
        Toast.MakeText(this, $"Voltei ao filme de {_anfitriaoNome} (continuar assistindo).", ToastLength.Long)?.Show();
        StartActivity(IntentDeTransmissao(this, anuncio));
        Finish();
    }

    /// <summary>A tela do filme pela transmissão, como o "Assistir agora" a abre. A mesma do cartão do Cinema e da volta do "continuar assistindo".</summary>
    internal static Intent IntentDeTransmissao(Context c, JsonObject anuncio) =>
        new Intent(c, typeof(FilmeActivity)).PutExtra("stream", true)
            .PutExtra("anfitriao", JsonSeguro.Texto(anuncio["de"]) ?? "").PutExtra("anfitriao_nome", JsonSeguro.Texto(anuncio["anfitriao"]) ?? "o anfitrião")
            .PutExtra("filme", JsonSeguro.Texto(anuncio["filme"]) ?? "").PutExtra("titulo", JsonSeguro.Texto(anuncio["nome"]) ?? "");
}
