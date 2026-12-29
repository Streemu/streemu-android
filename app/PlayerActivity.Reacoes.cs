using Android.Views;
using Android.Widget;
using Streemu.Proto.Player;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

// As reações no player (spec 041). As mensagens vão por cima de cada vídeo (com a tela em pé e o vídeo deitado, logo abaixo dele). Os emojis de um toque ficam nos
// controles; para escrever, o campo é um só: abre pela pílula "Mensagem" (ou pela carinha, já nos emotes), na borda de baixo e translúcido, e fala com a live que está
// tocando o som, a mesma da barra de cima. Com o teclado aberto o vídeo encolhe para o espaço que sobra em vez de ficar atrás dele. Nada aqui reconecta nem reabre vídeo.
public partial class PlayerActivity
{
    const int LarguraMaximaDoCampoDp = 680;

    CampoDeReagir _campo = null!;
    LinearLayout _faixaDoCampo = null!;
    MolduraDaPeca? _reagindoEm;   // de quem é o texto que está no campo
    Java.Lang.Object? _voltarDoCampo;

    bool CampoAberto => _faixaDoCampo.Visibility == ViewStates.Visible;

    void MontarReacoes()
    {
        Window!.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateHidden);
        _campo = new CampoDeReagir(this, Reagir, MostrarMensagens, translucido: true);
        // a grade fecha o teclado, que deixaria as barras do sistema para trás
        _campo.GradeMudou += aberta => { if (aberta) TelaCheia(); MarcarArrumar(); };
        _faixaDoCampo = Tema.Linha(this, GravityFlags.Center);
        _faixaDoCampo.SetBackgroundColor(Android.Graphics.Color.Argb(140, 0, 0, 0));   // o vídeo continua aparecendo atrás
        _faixaDoCampo.Clickable = true;   // tocar entre os botões não é tocar no vídeo
        _faixaDoCampo.Visibility = ViewStates.Gone;
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) _faixaDoCampo.AccessibilityPaneTitle = "Reagir";
        _faixaDoCampo.AddView(_campo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        _faixaDoCampo.LayoutChange += (_, e) => { if (e.Bottom - e.Top != e.OldBottom - e.OldTop) MarcarArrumar(); };
        _raiz.AddView(_faixaDoCampo, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, GravityFlags.Bottom));
        // antes do Android 11 não há medida do teclado: numa janela em tela cheia, só a área visível da janela conta que ele abriu
        // Com o campo escondido ainda mede até o teclado sair; o do editor de proporção é de outra janela e não conta
        if (!OperatingSystem.IsAndroidVersionAtLeast(30))
            _raiz.ViewTreeObserver!.GlobalLayout += (_, _) => { if (_editorProporcao == null && (CampoAberto || _teclado > 0)) MedirTecladoAntigo(); };
    }

    void OuvirReacoes(MolduraDaPeca m)
    {
        m.Peca.ReacoesMudaram += AtualizarReacoes;
        m.Peca.ReacaoChegou += m.Reacoes.Acrescentar;
    }

    string? Reagir(string texto) => _reagindoEm is { } m && _molduras.Contains(m) ? m.Peca.Reagir(texto) : "Esta live acabou.";

    /// <summary>O emoji de um toque, direto dos controles: manda na hora; a recusa vira um aviso.</summary>
    void MandarRapido(string emoji)
    {
        if (Reagir(emoji) is { } recusa) AvisarControle(recusa);
        Controles(true);
    }

    /// <summary>A carinha dos controles: o campo já no menu dos emotes.</summary>
    void AbrirEmotes()
    {
        AbrirCampo();
        if (CampoAberto) _campo.AbrirGrade();
    }

    void MostrarMensagens(bool ligado)
    {
        PreferenciasDeReacoes.SobreOVideo = ligado;
        MostrarOuEsconderCamadas();
    }

    /// <summary>A miniatura não mostra mensagens, nem a minitela.</summary>
    void MostrarOuEsconderCamadas()
    {
        foreach (var m in _molduras) m.Reacoes.Ativa = !m.Sobreposta && !_emMinitela && PreferenciasDeReacoes.SobreOVideo;
    }

    /// <summary>A live do som ou o que ela aceita mudou. Trocar de live apaga o que estava escrito (era para outra pessoa).</summary>
    void AtualizarReacoes()
    {
        if (_fechando) return;
        if (_reagindoEm != _doSom)
        {
            _reagindoEm = _doSom;   // antes de fechar: o FecharCampo volta aqui
            FecharCampo(limpar: true);
        }
        // a live só parar de aceitar (a ligação oscilou) não fecha o campo no meio da escrita; a que acabou em erro, sim
        if (_doSom?.Peca.Fase == FaseDaPeca.Erro && (CampoAberto || _campo.TemTexto)) FecharCampo(limpar: true);
        if (_doSom is { } m) _campo.Dica = _molduras.Count > 1 ? $"Mensagem para {m.Peca.Apelido}" : "Mande uma mensagem";
        MarcarArrumar();   // a pílula e os emojis aparecem se ela aceita
    }

    /// <param name="teclado">Já com o cursor na caixa e o teclado aberto.</param>
    void AbrirCampo(bool teclado = false)
    {
        if (_emMinitela || _doSom is not { } m || !m.Peca.PodeReagir) return;
        if (!CampoAberto)
        {
            _faixaDoCampo.Visibility = ViewStates.Visible;
            _faixaDoCampo.BringToFront();
            Controles(false);
            AjustarVoltar();
            MarcarArrumar();
        }
        if (teclado) _campo.Escrever();
    }

    /// <summary>Fecha o campo, o teclado e a grade.</summary>
    void FecharCampo(bool limpar = false)
    {
        if (!CampoAberto)
        {
            _campo.Soltar(limpar);
            return;
        }
        _faixaDoCampo.Visibility = ViewStates.Gone;
        _campo.Soltar(limpar);
        _teclado = 0;
        if (!OperatingSystem.IsAndroidVersionAtLeast(30)) _barrasEmbaixo = 0;   // escondidas de novo, e sem o campo não se mede mais
        AjustarVoltar();
        TelaCheia();   // o teclado traz as barras do sistema de volta
        AtualizarReacoes();
    }

    // ================================================================================================ o voltar fecha a busca dos emotes, a grade e depois o campo

    void VoltarNoCampo()
    {
        if (!_campo.Voltar()) FecharCampo();
        MarcarArrumar();
    }

    // do Android 13 em diante o voltar só chega aqui com o registro, que só existe enquanto há o que fechar: senão ele sairia do player
    void AjustarVoltar()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        if (CampoAberto && _voltarDoCampo == null)
        {
            var v = new VoltarDoCampo(VoltarNoCampo);
            _voltarDoCampo = v;
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, v);
        }
        else if (!CampoAberto && _voltarDoCampo is VoltarDoCampo v)
        {
            OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(v);
            _voltarDoCampo = null;
        }
    }

#pragma warning disable CS0672, CA1422
    public override void OnBackPressed()
    {
        if (CampoAberto) { VoltarNoCampo(); return; }
        base.OnBackPressed();
    }
#pragma warning restore CS0672, CA1422

    sealed class VoltarDoCampo(Action fechar) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => fechar();
    }
}
