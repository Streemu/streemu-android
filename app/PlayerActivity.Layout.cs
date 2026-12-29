using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Proto.Player;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

// Onde fica cada coisa: a área do vídeo é a tela toda, em qualquer orientação, com os controles e as mensagens por cima (em pé, as mensagens vão logo abaixo de um
// vídeo deitado). O teclado e o recorte da câmera entram aqui. Nada recria a SurfaceView, reconecta nem reabre vídeo: só muda o tamanho e a posição do que já está na tela.
public partial class PlayerActivity
{
    bool _arrumarMarcado;
    (int Esq, int Topo, int Dir) _bordas;   // recorte da câmera e barras do sistema
    int _teclado, _barrasEmbaixo;   // px
    int _peDasMinis;   // o que as miniaturas deixam livre embaixo, no último Organizar

    /// <summary>A live em foco: a única, ou a do destaque. Na grade nenhuma é a principal.</summary>
    MolduraDaPeca? Principal() => _molduras.Count == 1 ? _molduras[0] : _destaque ? _principal ?? _doSom : null;

    sealed class Recorte(PlayerActivity a) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            a.AoMudarMargens(insets);
            return insets;
        }
    }

    void AoMudarMargens(WindowInsets insets)
    {
        int esq = 0, topo = 0, dir = 0, baixo = 0;
        if (OperatingSystem.IsAndroidVersionAtLeast(28) && insets.DisplayCutout is { } c) (esq, topo, dir) = (c.SafeInsetLeft, c.SafeInsetTop, c.SafeInsetRight);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var barras = insets.GetInsets(WindowInsets.Type.SystemBars());   // escondidas, contam zero; em janela dividida, não
            (esq, topo, dir, baixo) = (Math.Max(esq, barras.Left), Math.Max(topo, barras.Top), Math.Max(dir, barras.Right), barras.Bottom);
            _teclado = insets.GetInsets(WindowInsets.Type.Ime()).Bottom;   // já conta a barra de baixo
        }
        else
#pragma warning disable CA1422
            // deitado, a barra de três botões fica do lado e o teclado a traz de volta: sem a margem, ela cobriria o Enviar
            (esq, dir) = (Math.Max(esq, insets.SystemWindowInsetLeft), Math.Max(dir, insets.SystemWindowInsetRight));
#pragma warning restore CA1422
        _bordas = (esq, topo, dir);
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) _barrasEmbaixo = baixo;
        AvisarAsPecasDaBarra();
        MarcarArrumar();
    }

    void MedirTecladoAntigo()
    {
        var visivel = new Rect();
        _raiz.GetWindowVisibleDisplayFrame(visivel);
        var local = new int[2];
        _raiz.GetLocationOnScreen(local);
        int coberto = Math.Max(0, local[1] + _raiz.Height - visivel.Bottom);
        // menos que isto é a barra de navegação
        int teclado = coberto > Tema.Dp(this, 100) ? coberto : 0, barra = teclado > 0 ? 0 : coberto;
        if (teclado == _teclado && barra == _barrasEmbaixo) return;
        (_teclado, _barrasEmbaixo) = (teclado, barra);
        MarcarArrumar();
    }

    /// <summary>Fora do layout em curso: mudar margens dentro dele se perde.</summary>
    void MarcarArrumar()
    {
        if (_arrumarMarcado) return;
        _arrumarMarcado = true;
        _raiz.Post(() => { _arrumarMarcado = false; if (!_fechando) Arrumar(); });
    }

    void Arrumar()
    {
        int largura = _raiz.Width, altura = _raiz.Height;
        if (largura <= 0 || altura <= 0) return;
        ArrumarFaixa();
        bool comTeclado = CampoAberto && _teclado > 0;
        // com várias lives e a tela em pé, a de cima não fica embaixo do recorte (o nome e o "×" dela)
        int topo = _molduras.Count > 1 && altura > largura && !_emMinitela ? _bordas.Topo : 0;
        Margens(_area, Tema.Cheio, Tema.Cheio, 0, topo, 0, comTeclado ? _teclado + _faixaDoCampo.Height : 0);
        ArrumarBotoes();
        if (_destaque && _peDasMinis != PeDasMinis()) Organizar();
        ArrumarSobreposicoes();
        AtualizarMotivo();
        ArrumarMensagens(comTeclado);
        AjustarVoltar();
    }

    /// <summary>As miniaturas ficam acima do que tapa a borda de baixo: os controles, ou o campo sem teclado (com ele a área do vídeo já encolheu).</summary>
    int PeDasMinis() => _emMinitela || (CampoAberto && _teclado > 0) ? Tema.Dp(this, 8) : (CampoAberto ? _faixaDoCampo.Height : AlturaDosBotoes()) + Tema.Dp(this, 4);

    void ArrumarFaixa()
    {
        bool comTeclado = CampoAberto && _teclado > 0;
        // em tela larga o campo fica com uma largura de leitura, no meio
        int sobra = Math.Max(0, (_raiz.Width - _bordas.Esq - _bordas.Dir - Tema.Dp(this, LarguraMaximaDoCampoDp)) / 2), folga = Tema.Dp(this, 8);
        _faixaDoCampo.SetPadding(_bordas.Esq + sobra + folga, folga, _bordas.Dir + sobra + folga, folga + (comTeclado ? 0 : _barrasEmbaixo));
        Margens(_faixaDoCampo, Tema.Cheio, Tema.Ajusta, 0, 0, 0, comTeclado ? _teclado : 0);
    }

    /// <summary>A barra, a parte de baixo, os números e o aviso, afastados do recorte da câmera. As sombras vão até a borda: a folga é por dentro.</summary>
    void ArrumarSobreposicoes()
    {
        var (esq, topo, dir) = _bordas;
        int folga = Tema.Dp(this, 8);
        _barra.SetPadding(folga + esq, folga + topo, Tema.Dp(this, 20) + dir, Tema.Dp(this, 28));
        _baixo.SetPadding(folga + esq, Tema.Dp(this, 28), folga + dir, Tema.Dp(this, 12) + _barrasEmbaixo);
        int abaixoDaBarra = topo + Tema.Dp(this, 56), alto = Math.Max(Tema.Dp(this, 72), abaixoDaBarra);
        Margens(_numeros, Tema.Ajusta, Tema.Ajusta, Tema.Dp(this, 16) + esq, alto, Tema.Dp(this, 16) + dir, 0);
        Margens(_avisoVideo, Tema.Ajusta, Tema.Ajusta, esq, alto, dir, 0);
    }

    // só mexe se mudou: atribuir os mesmos parâmetros pediria um layout novo a cada vez
    static void Margens(View v, int largura, int altura, int esq, int topo, int dir, int baixo)
    {
        if (v.LayoutParameters is not FrameLayout.LayoutParams p) return;
        if (p.Width == largura && p.Height == altura && p.LeftMargin == esq && p.TopMargin == topo && p.RightMargin == dir && p.BottomMargin == baixo) return;
        (p.Width, p.Height, p.LeftMargin, p.TopMargin, p.RightMargin, p.BottomMargin) = (largura, altura, esq, topo, dir, baixo);
        v.LayoutParameters = p;
    }

    /// <summary>
    /// Onde ficam o aviso do motivo e as mensagens de cada peça. Com a tela em pé, as da principal vão logo abaixo do vídeo, se sobra lugar; senão ficam sobre ele,
    /// no pé, acima do que tapa a borda de baixo (controles, campo, miniaturas). Com o campo aberto sobem o que for preciso (nada fica cortado atrás do menu; o que
    /// não couber sai, a mais antiga primeiro); só com os botões, até a metade do vídeo.
    /// </summary>
    void ArrumarMensagens(bool comTeclado)
    {
        // o teclado e o campo com ele já saíram da área do vídeo
        int embaixo = comTeclado ? 0 : CampoAberto ? _faixaDoCampo.Height : _controlesVisiveis ? AlturaDosBotoes() : _barrasEmbaixo;
        int topoDasMinis = _molduras.Where(m => m.Sobreposta && m.Visibility == ViewStates.Visible).Select(m => (m.LayoutParameters as FrameLayout.LayoutParams)?.TopMargin ?? _area.Height).DefaultIfEmpty(_area.Height).Min();
        int acimaDasMinis = _area.Height - topoDasMinis, tapado = embaixo;
        if (_motivo.Visibility == ViewStates.Visible)
        {
            int pe = Math.Max(embaixo, acimaDasMinis) + Tema.Dp(this, 8);
            int lado = Tema.Dp(this, 16);
            Margens(_motivo, Tema.Ajusta, Tema.Ajusta, _bordas.Esq + lado, 0, _bordas.Dir + lado, pe + (comTeclado ? _teclado + _faixaDoCampo.Height : 0));
            tapado = pe + _motivo.Height;
        }
        // cabe a mensagem mais longa (cinco linhas e as folgas); com a letra grande do sistema ela é mais alta
        int minimo = (int)(Tema.Dp(this, 136) * Math.Max(1, Resources!.Configuration!.FontScale));
        bool emPe = _raiz.Height > _raiz.Width;
        var principal = Principal();
        foreach (var m in _molduras)
        {
            if (m.LayoutParameters is not FrameLayout.LayoutParams p) continue;
            int largura = p.Width > 0 ? p.Width : _area.Width, altura = p.Height > 0 ? p.Height : _area.Height;
            int subir = Math.Max(0, Math.Max(tapado, m.Sobreposta ? 0 : acimaDasMinis) - (_area.Height - p.TopMargin - altura));
            var (cima, baixo) = DisposicaoDoPlayer.Mensagens(altura, m.FimDoVideo(largura, altura), emPe && m == principal, subir, comTeclado ? 0 : AlturaDosBotoes(), CampoAberto ? altura : altura / 2, minimo);
            m.PosicionarReacoes(cima, baixo, p.LeftMargin < _bordas.Esq ? _bordas.Esq - p.LeftMargin : 0);
        }
    }
}
