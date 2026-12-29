using Android.App;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;
using Streemu.Proto.Player;

namespace Streemu.Proto.Ui;

/// <summary>
/// O motor do Windows (<see cref="CartaDoMotor"/>) assumindo o lugar da arte parada, na revelação e na insígnia grande: ele entra por baixo dela e, quando avisa que está pronto, a parada some em 140 ms.
/// Nunca com live, transmissão ou minitela tocando (começou no meio, volta a parada) e no máximo uma WebView viva no app. Falha ou demora do motor: fica a parada, sem aviso.
/// Quem usa põe esta view atrás da arte, ocupando a área em que a insígnia se centraliza.
/// Ex.: <c>motor.Ligar(id, dono, arteParada, imagem, larguraPx, MotorNoPalco.Rodape(carta, altura), acabamento);</c> e <c>motor.Desligar()</c> ao trocar de insígnia ou fechar.
/// </summary>
sealed class MotorNoPalco : FrameLayout
{
    const int TrocaMs = 140;
    static MotorNoPalco? _comMotor;   // quem tem a WebView viva: abrir outra devolve a parada a este

    sealed record Alvo(string Id, FicharioDaConta Dono, View Parada, ViewGroup Casa, ImageView Imagem, int Lado, int Rodape, string? Conta)
    {
        public float Escala { get; } = Imagem.ScaleX;   // a sobra que o InclinarCarta dá à imagem da parada
    }

    public Action? PedeFechar;
    public Action<bool>? Zoom;
    /// <summary>A revelação: a insígnia já virou na tela, então o motor não repete a abertura da raridade.</summary>
    public bool SemAbertura;
    /// <summary>Em segundo plano solta a WebView (e a carrega de novo na volta), em vez de só pausá-la.</summary>
    public bool SoltarEmSegundoPlano;

    readonly Activity _tela;
    CartaDoMotor? _motor;
    Alvo? _alvo, _guardado;
    int _vez, _acabamento;
    bool _ligado, _ampliada;

    public MotorNoPalco(Activity tela) : base(tela) => _tela = tela;

    /// <summary>O "rodapé" do motor para a insígnia ficar onde o arranjo a pôs, numa área de <paramref name="altura"/> px: o motor a centraliza no que sobra acima dele.</summary>
    public static int Rodape(Ret carta, int altura) => altura - 2 * (carta.Y + carta.H / 2);

    /// <summary>"parada", "carregando" ou "ligado".</summary>
    public string Estado => _alvo == null ? "parada" : _ligado ? "ligado" : "carregando";
    /// <summary>O motor foi pedido e a arte parada ainda está na frente dele.</summary>
    public bool Carregando => _alvo != null && !_ligado;
    /// <summary>Pedido ou no ar (inclusive o solto pelo segundo plano, que volta).</summary>
    public bool Ativo => _alvo != null || _guardado != null;

    /// <summary>Carrega o motor por baixo da <paramref name="parada"/> (que já está na tela, com a <paramref name="imagem"/> dentro). Só quem chama sabe se deve: sem live e com <see cref="CartaDoMotor.Disponivel"/>.</summary>
    public void Ligar(string id, FicharioDaConta dono, View parada, ImageView imagem, int lado, int rodape, int acabamento, string? conta = null)
    {
        _acabamento = acabamento;
        Ligar(new Alvo(id, dono, parada, (ViewGroup)parada.Parent!, imagem, lado, rodape, conta));
    }

    void Ligar(Alvo a)
    {
        Desligar();
        if (SoltarEmSegundoPlano && WindowVisibility != ViewStates.Visible) { _guardado = a; return; }
        _alvo = a;
        _ = Carregar(a, _vez);
    }

    async Task Carregar(Alvo a, int vez)
    {
        PacoteDeInsignia? pacote = null;
        try { pacote = await Task.Run(() => FicharioDoApp.PacoteAsync(a.Id, a.Conta)); }
        catch (Exception e) { Streemu.Util.Log.Info("[insignias] motor no palco: " + e.GetType().Name); }
        if (vez != _vez || _tela.IsDestroyed) return;
        if (pacote == null || FicharioDoApp.EmLive) { _alvo = null; ArteEmAlta(a); return; }
        if (_comMotor != this) _comMotor?.Parar();
        _comMotor = this;
        // o motor Costura desce a insígnia 2,5% da altura dela (para as orelhas na janela do PC): sem a abertura para disfarçar, sobe o mesmo tanto e a troca não pula
        int rodape = a.Rodape + (SemAbertura && pacote.Moldura() is { Costura: true } ? a.Lado * 7 / 100 : 0);
        var motor = _motor = new CartaDoMotor(_tela, pacote, a.Lado, rodape, _acabamento)
        {
            SemAbertura = SemAbertura,
            PedeFechar = () => PedeFechar?.Invoke(),
            Zoom = com => { _ampliada = com; Zoom?.Invoke(com); },
        };
        motor.Falhou = () => { Parar(); ArteEmAlta(a); };
        motor.Pronta = () => Assumir(a, motor);
        Transmissao.ServicoTransmissao.Mudou += LiveMudou;
        // embaixo da arte parada: enquanto carrega, os toques ficam com quem chamou
        AddView(motor, 0, new LayoutParams(Tema.Cheio, Tema.Cheio));
        motor.Iniciar();
#if DEBUG
        if (Java.Lang.JavaSystem.GetProperty("streemu.medir") == "1") motor.PostDelayed(() => _motor?.Medir(), 6000);
#endif
    }

    void Assumir(Alvo a, CartaDoMotor motor)
    {
        (a.Parada as CartaParada)?.Normal();
        if (SemAbertura) a.Imagem.Animate()!.ScaleX(1).ScaleY(1).SetDuration(TrocaMs)!.Start();   // a parada encosta no tamanho do motor enquanto some
        // fora da tela (e não só invisível): assim o sensor da arte parada também desliga
        a.Parada.Animate()!.Alpha(0).SetDuration(TrocaMs)!.WithEndAction(new Java.Lang.Runnable(() =>
        {
            if (_motor != motor) return;
            a.Casa.RemoveView(a.Parada);
            FicharioDoApp.SoltarGrande(a.Imagem);
            _ligado = true;
        }))!.Start();
    }

    void ArteEmAlta(Alvo a) => FicharioDoApp.MostrarGrande(a.Imagem, a.Id, a.Dono, a.Lado, conta: a.Conta);

    /// <summary>Solta a WebView sem devolver a arte parada: para quando quem chamou vai descartá-la (outra insígnia, a grade, fechar).</summary>
    public void Desligar()
    {
        _vez++;
        Transmissao.ServicoTransmissao.Mudou -= LiveMudou;
        var m = _motor; _motor = null;
        _alvo = _guardado = null;
        _ligado = false;
        if (_comMotor == this) _comMotor = null;
        if (m != null) { m.Soltar(); RemoveView(m); }
        if (_ampliada) { _ampliada = false; Zoom?.Invoke(false); }
    }

    /// <summary>Volta para a arte parada no tamanho normal (o motor falhou ou uma transmissão começou).</summary>
    public void Parar()
    {
        var a = _alvo ?? _guardado;
        Desligar();
        if (a == null) return;
        a.Parada.Animate()!.Cancel();
        a.Parada.Alpha = 1; a.Parada.ScaleX = a.Parada.ScaleY = 1;
        a.Imagem.Animate()!.Cancel(); a.Imagem.ScaleX = a.Imagem.ScaleY = a.Escala;
        if (a.Parada.Parent == null) a.Casa.AddView(a.Parada, 0);
        // a imagem em alta foi devolvida quando o motor assumiu: volta do que está no aparelho (nada de baixar nem compor aqui); sem a alta no disco, fica a miniatura
        a.Imagem.Alpha = 1;
        if (a.Imagem.Drawable == null)
        {
            FicharioDoApp.Mostrar(a.Imagem, a.Id, a.Dono, a.Lado, comMoldura: true, soDoCache: true);
            FicharioDoApp.MostrarGrande(a.Imagem, a.Id, a.Dono, a.Lado, baixar: false, conta: a.Conta);
        }
        (a.Parada as CartaParada)?.Normal();
    }

    /// <summary>Volta do zoom do motor ao tamanho normal.</summary>
    public void Normal() => _motor?.Normal();

    public void Acabamento(int grau) { _acabamento = grau; _motor?.Acabamento(grau); }

    void LiveMudou() => _tela.RunOnUiThread(ConferirLive);

    void ConferirLive() { if (_motor != null && FicharioDoApp.EmLive) Parar(); }

    // a minitela não avisa pelo serviço: conferir na volta do foco
    public override void OnWindowFocusChanged(bool temFoco) { base.OnWindowFocusChanged(temFoco); if (temFoco) Post(ConferirLive); }

    protected override void OnWindowVisibilityChanged(ViewStates visibility)
    {
        base.OnWindowVisibilityChanged(visibility);
        if (SoltarEmSegundoPlano) Post(ConferirSegundoPlano);   // depois: mexer nas vistas no meio do aviso da janela não é seguro
    }

    void ConferirSegundoPlano()
    {
        if (WindowVisibility != ViewStates.Visible)
        {
            if (_alvo is { } a) { Parar(); _guardado = a; }
        }
        else if (_guardado is { } g)
        {
            _guardado = null;
            if (!FicharioDoApp.EmLive) Ligar(g);
        }
    }
}
