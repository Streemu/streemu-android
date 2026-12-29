using Android.Views;
using Streemu.Proto.Insignias;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

/// <summary>
/// A subtela Fichário com o fichário do Windows numa WebView (<see cref="FicharioWeb"/>); o nativo (TelaFichario.cs) é o plano B, sem aviso:
/// aparelho que não comporta, live ou transmissão, ou qualquer falha da página.
/// </summary>
public partial class MainActivity
{
    FicharioWeb? _ficharioWeb;
    View? _telaDoFicharioWeb;
    bool _ficharioNativo;   // a página falhou nesta abertura: fica o nativo até fechar

    /// <summary>Mostra (ou mantém) o fichário web no conteúdo. Falso = quem chama desenha o nativo. O redesenho não recria a WebView: só manda à página o que mudou.</summary>
    bool MostrarFicharioNaWeb()
    {
        if (_ficharioNativo || !FicharioWeb.Disponivel(this)) { SoltarFicharioWeb(); return false; }
        if (_revelando) { SoltarFicharioWeb(); return true; }   // uma WebView por vez: a revelação cobre a tela e tem a dela; ao fechar, o fichário volta (Revelar)
        if (_ficharioWeb is { } atual && atual.Alvo == _ficharioDe && ReferenceEquals(_telaDoFicharioWeb?.Parent, _conteudo)) { atual.Avisar(); return true; }
        SoltarFicharioWeb();
        var web = new FicharioWeb(this, _ficharioDe);
        web.Falhou = () =>
        {
            _ficharioNativo = true; _ficharioWeb = null; _telaDoFicharioWeb = null;
            if (_subtela == Subtela.Fichario && !IsDestroyed) MostrarAba();
        };
        _ficharioWeb = web;
        _telaDoFicharioWeb = Telas.FicharioNaWeb(this, _ficharioDe == null ? "Fichário" : $"Fichário de {_ficharioNick}", VoltarNaSubtela, web);
        _conteudo.RemoveAllViews();
        _telaAtual = null;
        _conteudo.AddView(_telaDoFicharioWeb);
        web.Iniciar();
        return true;
    }

    void SoltarFicharioWeb()
    {
        var web = _ficharioWeb;
        _ficharioWeb = null; _telaDoFicharioWeb = null;
        web?.Soltar();
    }

    /// <summary>O voltar (seta e sistema): no fichário web, fecha antes o que a página tiver por cima (zoom, ênfase, Ateliê, guia).</summary>
    void VoltarNaSubtela()
    {
        if (_subtela == Subtela.Fichario && _ficharioWeb is { Pronta: true } web)
        {
            web.Voltar(fechou => { if (!fechou && ReferenceEquals(web, _ficharioWeb)) FecharSubtela(); });
            return;
        }
        FecharSubtela();
    }

#if DEBUG && STREEMU_DEV
    /// <summary>Sandbox: abre o fichário (nulo se abriu, ou o motivo).</summary>
    internal string? SandboxAbrirFichario(string? conta)
    {
        FicharioDoApp.Garantir(this);
        if (!FicharioDoApp.Liberado) return "O fichário desta conta ainda não chegou (ou não tem insígnias ligadas).";
        EsquecerSubtela();
        AbrirFichario(conta, conta == null ? null : "amigo");
        return null;
    }

    /// <summary>Sandbox: o fichário aberto é web ou nativo, e o que a página tem por cima.</summary>
    internal void SandboxEstadoDoFichario(Action<System.Text.Json.Nodes.JsonObject> responder)
    {
        var o = new System.Text.Json.Nodes.JsonObject
        {
            ["aberto"] = _subtela is Subtela.Fichario or Subtela.Atelie,
            ["modo"] = _subtela is not (Subtela.Fichario or Subtela.Atelie) ? null : _ficharioWeb != null ? "web" : "nativo",
            ["carregou"] = _ficharioWeb?.Pronta == true, ["forcado"] = FicharioWeb.Forcado, ["disponivel"] = FicharioWeb.Disponivel(this),
        };
        if (_ficharioWeb is not { Pronta: true } web) { responder(o); return; }
        web.Estado(e =>
        {
            foreach (var campo in new[] { "montada", "fechado", "folhas", "cartas", "enfase", "atelie", "guia" })
                if (e?[campo] is { } v) o[campo] = v.DeepClone();
            responder(o);
        });
    }

    /// <summary>Sandbox: liga ou desliga a força do fichário web e redesenha.</summary>
    internal void SandboxForcarFichario(bool ligado)
    {
        FicharioWeb.Forcado = ligado;
        _ficharioNativo = false;
        if (_subtela == Subtela.Fichario) MostrarAba();
    }
#endif
}
