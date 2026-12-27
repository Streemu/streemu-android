using Android.Views;
using Streemu.Filme;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto.Filme;

/// <summary>O anfitrião sumiu sem avisar (app morto, celular sem rede): aviso na hora e, depois de 30 s, a tela diz que acabou e deixa voltar. A regra do tempo é da <see cref="SinalDoAnfitriao"/>.</summary>
public partial class FilmeActivity
{
    readonly SinalDoAnfitriao _sinal = new();
    /// <summary>O aviso que fica enquanto o motivo dura; um <see cref="Avisar"/> passageiro o cobre e ele volta depois.</summary>
    string? _avisoFixo;

    /// <summary>A tela está visível. Escondida, ela não conta o tempo sem sinal (o Android pode cortar a rede do app em segundo plano, e isso não diz nada do anfitrião) nem abre outra tela.</summary>
    bool _naTela;

    protected override void OnStart() { base.OnStart(); _naTela = true; VoltarSeAcompanhado(); }   // o anúncio pode ter chegado com a tela escondida
    protected override void OnStop() { _naTela = false; base.OnStop(); }

    /// <summary>A cada passo do <see cref="Painel"/>, na thread da tela.</summary>
    void OlharSinal()
    {
        if (_anf || _sessao == null || _link is not { } link || !_sinal.Passo(link.Connected, Environment.TickCount64, contar: _naTela)) return;
        switch (_sinal.Fase)
        {
            case FaseDoSinal.SemSinal:
                LogApp.Info("[filme] sem sinal do anfitrião (8 s sem pacotes): o filme continua; se passar de 30 s, encerro a ligação.");
                AvisoFixo($"Sem sinal de {_anfitriaoNome}. O filme segue enquanto tento de novo.");
                break;
            case FaseDoSinal.Normal:
                LogApp.Info($"[filme] o sinal do anfitrião voltou depois de {_sinal.SemSinalMs / 1000} s.");
                AvisoFixo(null);
                break;
            case FaseDoSinal.Caiu:
                Encerrado($"A conexão com {_anfitriaoNome} caiu. Entre de novo pelo Cinema.");
                SoltarLigacao();   // se ele voltar, sabe que esta ligação acabou
                break;
        }
    }

    void AvisoFixo(string? texto)
    {
        _avisoFixo = texto;
        if (_sumirAviso != null) _ui.RemoveCallbacks(_sumirAviso);
        MostrarAvisoFixo();
    }

    /// <summary>O que fica na faixa quando o aviso passageiro some.</summary>
    void MostrarAvisoFixo()
    {
        if (_avisoFixo is { } t) _aviso.Text = t;
        _aviso.Visibility = _avisoFixo != null ? ViewStates.Visible : ViewStates.Gone;
    }
}
