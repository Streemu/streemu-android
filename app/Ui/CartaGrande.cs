using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;

namespace Streemu.Proto.Ui;

/// <summary>
/// A insígnia grande, em tela cheia: o motor do Windows (<see cref="CartaDoMotor"/>: camadas, efeito por raridade, inclinação pelo toque, pinça) ou, com live tocando, WebView antiga ou sem o pacote, a arte
/// parada com os mesmos gestos (<see cref="CartaParada"/>), que também é o que aparece na hora enquanto o motor carrega. Embaixo, a raridade e o nível; na própria conta, "Usar", "Destacar" e a moldura.
/// Com zoom o painel some e fica só "Tamanho normal"; o voltar do sistema primeiro desfaz o zoom, depois fecha. A escolha vai ao servidor pelo <c>escolher</c> (nulo tira).
/// Ex.: <c>CartaGrande.Mostrar(this, "mumu-pipoca", FicharioDoApp.Meu!, propria: true, EscolherInsignia)</c>; de um amigo, com <c>contaDoAmigo</c> (é de onde vem o bilhete da arte).
/// </summary>
static class CartaGrande
{
    public static void Mostrar(Activity tela, string id, FicharioDaConta dono, bool propria, Action<string?> escolher, Action<string>? alternarDestaque = null, Func<string, int?, Task<string?>>? definirMoldura = null, string? contaDoAmigo = null)
    {
        var catalogo = FicharioDoApp.Da(id);
        CartaDoMotor? motor = null; CartaParada? parada = null;
        bool ampliada = false, fechada = false, comMotor = !FicharioDoApp.EmLive && CartaDoMotor.Disponivel();
        int ladoGrande = 0;
        int acabamento = (propria ? FicharioDoApp.Meu : dono)?.AcabamentoDe(id) ?? 0; // o que a insígnia veste (spec 057); só o motor desenha
        void MudarAcabamento(int grau) { acabamento = grau; motor?.Acabamento(grau); }
        void Normal() { motor?.Normal(); parada?.Normal(); }
        ImageView? ImagemDaParada() => (parada?.GetChildAt(0) as FrameLayout)?.GetChildAt(0) as ImageView;
        var dialogo = new Caixa(tela, () => { if (!ampliada) return false; Normal(); return true; });
        void Fechar() { if (!fechada && dialogo.IsShowing) dialogo.Dismiss(); }

        var raiz = new FrameLayout(tela);
        raiz.SetFitsSystemWindows(true);
        raiz.SetBackgroundColor(Color.Argb(244, Tema.Barra.R, Tema.Barra.G, Tema.Barra.B));
        var palco = new FrameLayout(tela);
        raiz.AddView(palco, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));

        bool deitado = tela.Resources!.Configuration!.Orientation == Android.Content.Res.Orientation.Landscape;
        var painel = Painel(tela, id, catalogo, dono, propria, Fechar, escolher, alternarDestaque, definirMoldura, comFrase: !comMotor, MudarAcabamento);
        // com fonte grande ou deitado o painel passa da altura da tela: rola em vez de cortar os botões
        var rolagemDoPainel = new ScrollView(tela) { VerticalScrollBarEnabled = false };
        rolagemDoPainel.AddView(painel);
        int larguraDoPainel = deitado ? Tema.Dp(tela, 300) : Math.Min(Tema.Dp(tela, 440), tela.Resources.DisplayMetrics!.WidthPixels);
        raiz.AddView(rolagemDoPainel, new FrameLayout.LayoutParams(larguraDoPainel, Tema.Ajusta, deitado ? GravityFlags.CenterVertical | GravityFlags.Right : GravityFlags.Bottom | GravityFlags.CenterHorizontal));

        var fechar = Tema.Icone(tela, Resource.Drawable.ic_fechar, Tema.CorTexto);
        fechar.SetScaleType(ImageView.ScaleType.CenterInside);
        fechar.Background = Tema.Tocavel(tela, Tema.Cartao, 24, Tema.Borda);
        fechar.ContentDescription = "Fechar"; fechar.Clickable = true;
        fechar.Click += (_, _) => Fechar();
        raiz.AddView(fechar, new FrameLayout.LayoutParams(Tema.Dp(tela, 48), Tema.Dp(tela, 48), GravityFlags.Top | GravityFlags.Right) { TopMargin = Tema.Dp(tela, 12), RightMargin = Tema.Dp(tela, 12) });

        var normal = Tema.Botao(tela, "Tamanho normal", principal: false);
        normal.Visibility = ViewStates.Gone;
        normal.Click += (_, _) => Normal();
        raiz.AddView(normal, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Bottom | GravityFlags.CenterHorizontal) { BottomMargin = Tema.Dp(tela, 24) });

        void AoZoom(bool com)
        {
            ampliada = com;
            normal.Visibility = com ? ViewStates.Visible : ViewStates.Gone;
            rolagemDoPainel.Visibility = com ? ViewStates.Invisible : ViewStates.Visible;
        }

        dialogo.SetContentView(raiz);
        dialogo.DismissEvent += (_, _) => { fechada = true; Transmissao.ServicoTransmissao.Mudou -= LiveMudou; motor?.Soltar(); motor = null; FicharioDoApp.SoltarGrande(ImagemDaParada()); };
        dialogo.Window!.SetBackgroundDrawable(new Android.Graphics.Drawables.ColorDrawable(Color.Transparent));
        if (!OperatingSystem.IsAndroidVersionAtLeast(35)) { dialogo.Window.AddFlags(WindowManagerFlags.DrawsSystemBarBackgrounds); dialogo.Window.SetStatusBarColor(Tema.Barra); dialogo.Window.SetNavigationBarColor(Tema.Barra); }
        dialogo.Show();
        dialogo.Window.SetLayout(Tema.Cheio, Tema.Cheio);
        Janela.IconesDasBarras(dialogo.Window, Tema.Atual.Claro);

        raiz.Post(() =>   // só agora o tamanho de verdade (barras do sistema, tela dividida) é conhecido
        {
            if (fechada) return;
            int rodape = deitado ? 0 : rolagemDoPainel.Height, util = palco.Width - (deitado ? rolagemDoPainel.Width : 0), alto = palco.Height - rodape;
            if (deitado) palco.LayoutParameters = new FrameLayout.LayoutParams(util, Tema.Cheio);
            // a folga em volta deixa a insígnia inclinada, as orelhas e a Mumu que sai da moldura aparecerem sem corte
            int lado = Math.Clamp(Math.Min((int)(util * 0.78f), (int)(alto * 0.82f * 5 / 7)), Tema.Dp(tela, 120), Tema.Dp(tela, 380));
            ladoGrande = lado;
            parada = new CartaParada(tela, Arte(tela, id, dono, lado, arteEmAlta: !comMotor, conta: contaDoAmigo), lado, rodape) { PedeFechar = Fechar, Zoom = AoZoom };
            palco.AddView(parada, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            if (comMotor) _ = Ligar(lado, rodape);
        });

        // volta para a arte parada no tamanho normal (o motor falhou ou uma transmissão começou)
        void Parar()
        {
            Transmissao.ServicoTransmissao.Mudou -= LiveMudou;
            var m = motor; motor = null;
            m?.Soltar(); if (m != null) palco.RemoveView(m);
            if (fechada || parada == null) return;
            parada.Animate()!.Cancel(); parada.Alpha = 1;
            if (parada.Parent == null)
            {
                palco.AddView(parada, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
                // a imagem em alta foi devolvida quando o motor assumiu: volta do cache em disco (nada de baixar nem compor aqui)
                if (ImagemDaParada() is { Drawable: null } img) FicharioDoApp.MostrarGrande(img, id, dono, ladoGrande, baixar: false, conta: contaDoAmigo);
            }
            parada.Normal();
            if (ampliada) AoZoom(false);
        }
        void LiveMudou() => tela.RunOnUiThread(() => { if (motor != null && FicharioDoApp.EmLive) Parar(); });

        async Task Ligar(int lado, int rodape)
        {
            PacoteDeInsignia? pacote = null;
            try { pacote = await Task.Run(() => FicharioDoApp.PacoteAsync(id, contaDoAmigo)); }
            catch (Exception e) { Streemu.Util.Log.Info("[insignias] carta grande: " + e.GetType().Name); }
            if (fechada || tela.IsDestroyed || parada == null) return;
            void ArteEmAlta() { if (!fechada && parada != null) FicharioDoApp.MostrarGrande((ImageView)((FrameLayout)parada.GetChildAt(0)!).GetChildAt(0)!, id, dono, lado, conta: contaDoAmigo); }
            if (pacote == null || FicharioDoApp.EmLive) { ArteEmAlta(); return; }
            motor = new CartaDoMotor(tela, pacote, lado, rodape, acabamento) { PedeFechar = Fechar, Zoom = AoZoom };
            motor.Falhou = () => { Parar(); ArteEmAlta(); };
            // fora da tela (e não só invisível): assim o sensor da arte parada também desliga
            motor.Pronta = () => { parada.Normal(); parada.Animate()!.Alpha(0).SetDuration(140)!.WithEndAction(new Java.Lang.Runnable(() => { if (motor != null) { palco.RemoveView(parada); FicharioDoApp.SoltarGrande(ImagemDaParada()); } }))!.Start(); };
            Transmissao.ServicoTransmissao.Mudou += LiveMudou;
            // embaixo da arte parada: enquanto carrega, os toques ficam com ela
            palco.AddView(motor, 0, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            motor.Iniciar();
#if DEBUG
            if (Java.Lang.JavaSystem.GetProperty("streemu.medir") == "1") motor.PostDelayed(() => motor?.Medir(), 6000);
#endif
        }
    }

    /// <summary>A janela em tela cheia; o voltar passa primeiro por quem abriu (o zoom).</summary>
    sealed class Caixa : Dialog
    {
        readonly Func<bool> _voltar;
        public Caixa(Activity tela, Func<bool> voltar) : base(tela, Android.Resource.Style.ThemeTranslucentNoTitleBar) { _voltar = voltar; }
#pragma warning disable CS0672, CA1422 // o Dialog registra ele mesmo o voltar preditivo (Android 13+) e chega aqui em todas as versões
        public override void OnBackPressed() { if (!_voltar()) base.OnBackPressed(); }
#pragma warning restore CS0672, CA1422
    }

    /// <summary>O que fica embaixo da insígnia: o nome, a raridade com o nível e, na própria conta, a moldura e os botões.</summary>
    static LinearLayout Painel(Activity tela, string id, InsigniaDoCatalogo? catalogo, FicharioDaConta dono, bool propria, Action fechar, Action<string?> escolher, Action<string>? alternarDestaque, Func<string, int?, Task<string?>>? definirMoldura, bool comFrase, Action<int> mudarAcabamento)
    {
        var painel = Tema.Coluna(tela);
        painel.SetGravity(GravityFlags.CenterHorizontal);
        painel.SetPadding(Tema.Dp(tela, 20), Tema.Dp(tela, 4), Tema.Dp(tela, 20), Tema.Dp(tela, 20));
        painel.Clickable = true;   // o toque no painel não chega à insígnia (que fecharia)
        var nome = Tema.Texto(tela, catalogo?.Nome ?? "Insígnia", 20, negrito: true);
        nome.Gravity = GravityFlags.Center;
        painel.AddView(nome);
        var linha = Tema.Linha(tela, GravityFlags.Center);
        if (catalogo != null) linha.AddView(Tema.Selo(tela, Rotulo(catalogo.Raridade), CorDaRaridade(catalogo.Raridade)));
        if (dono.Niveis.TryGetValue(id, out var nivel) && nivel > 0)
        {
            var n = Tema.Texto(tela, $"Nível {nivel}", 14, Tema.TextoApagado);
            n.SetPadding(Tema.Dp(tela, 10), 0, 0, 0);
            linha.AddView(n);
        }
        painel.AddView(linha, CaixaDoApp.MargemDeCima(tela, 8));
        if (comFrase && !string.IsNullOrWhiteSpace(catalogo?.Frase))   // com o motor ela está no verso da insígnia
        {
            var frase = Tema.Texto(tela, catalogo.Frase, 14, Tema.TextoApagado);
            frase.Gravity = GravityFlags.Center;
            painel.AddView(frase, CaixaDoApp.MargemDeCima(tela, 6));
        }
        if (!propria) return painel;

        if (FicharioDoApp.Meu?.Atelie?.Cartas.ContainsKey(id) == true)
            painel.AddView(BotaoDeAcabamento(tela, id, mudarAcabamento), CaixaDoApp.MargemDeCima(tela, 12));
        if (definirMoldura != null && nivel > 0)
            painel.AddView(LinhaDaMoldura(tela, id, nivel, dono.Molduras.TryGetValue(id, out var escolhida) ? escolhida : nivel, definirMoldura), CaixaDoApp.MargemDeCima(tela, 12));
        bool emUso = dono.EmUso == id;
        var usar = Tema.Botao(tela, emUso ? "Tirar" : "Usar", principal: !emUso);
        usar.ContentDescription = emUso ? "Tirar a insígnia em uso" : "Usar como insígnia";
        usar.Click += (_, _) => { fechar(); escolher(emUso ? null : id); };
        var botoes = new List<View>();
        if (alternarDestaque != null)
        {
            var destaque = Tema.Botao(tela, dono.Destaque.Contains(id) ? "Tirar destaque" : "Destacar", principal: false);
            destaque.Click += (_, _) => { fechar(); alternarDestaque(id); };
            botoes.Add(destaque);
        }
        botoes.Add(usar);
        painel.AddView(CaixaDoApp.LinhaDeBotoes(tela, botoes), CaixaDoApp.MargemDeCima(tela, 14));
        return painel;
    }

    /// <summary>"Acabamento: Especial": abre a folha com os acabamentos liberados e o "Reforçar" (spec 057, 3).</summary>
    static View BotaoDeAcabamento(Activity tela, string id, Action<int> mudar)
    {
        var botao = Tema.Botao(tela, "", principal: false);
        CartaNoAtelie? Carta() => FicharioDoApp.Meu?.Atelie is { } a && a.Cartas.TryGetValue(id, out var c) ? c : null;
        void Atualizar()
        {
            botao.Text = "Acabamento: " + CartaNoAtelie.Acabamentos[Carta()?.EmUso ?? 0];
            botao.Enabled = !FicharioDoApp.AtelieOcupado;
            botao.Alpha = botao.Enabled ? 1f : 0.5f;
        }
        async void Pedir(Func<Task<string?>> pedido, string? deuCerto)
        {
            try
            {
                if (FicharioDoApp.AtelieOcupado) return;
                int antes = Carta()?.Liberado ?? 0;
                var tarefa = pedido();
                Atualizar();
                var erro = await tarefa;
                Atualizar();
                if (Carta() is { } c) mudar(c.EmUso); // também depois de um erro: a carta pode ter avançado em outro aparelho
                if (erro == null && Carta() is { } novo && novo.Liberado > antes) deuCerto = CartaNoAtelie.Acabamentos[novo.Liberado] + " liberado!";
                var aviso = erro ?? deuCerto;
                if (!string.IsNullOrEmpty(aviso)) Toast.MakeText(tela, aviso, ToastLength.Short)?.Show();
            }
            catch (Exception e) { Streemu.Util.Log.Info("[atelie] acabamento: " + e.GetType().Name); Atualizar(); }
        }
        botao.Click += (_, _) =>
        {
            if (FicharioDoApp.AtelieOcupado || FicharioDoApp.Meu?.Atelie is not { } atelie || Carta() is not { } c) return;
            var acoes = new List<AcaoDaFolha>();
            for (int i = 0; i <= c.Liberado; i++)
            {
                int grau = i;
                acoes.Add(new(Resource.Drawable.ic_destaque, CartaNoAtelie.Acabamentos[grau], () => { if (grau != c.EmUso) Pedir(() => FicharioDoApp.EscolherAcabamentoAsync(id, grau), null); }, Marcada: grau == c.EmUso));
            }
            if (c is { Reforco: { } preco, Proximo: { } proximo })
            {
                int saldo = atelie.Retalhos, passos = Math.Max(1, proximo - c.Passo);
                string nome = CartaNoAtelie.Acabamentos[Math.Min(c.Liberado + 1, 3)];
                string rotulo = "Reforçar · " + AtelieDaConta.FraseDosRetalhos(preco) + (saldo < preco ? $" (faltam {preco - saldo})" : "");
                acoes.Add(new(Resource.Drawable.ic_mais, rotulo, () =>
                {
                    if (saldo < preco) { Toast.MakeText(tela, $"Faltam {AtelieDaConta.FraseDosRetalhos(preco - saldo)}. Suba de nível ou ganhe uma insígnia repetida.", ToastLength.Long)?.Show(); return; }
                    CaixaDoApp.Confirmar(tela, "Reforçar esta insígnia?",
                        $"Custa {AtelieDaConta.FraseDosRetalhos(preco)}. Você tem {saldo}. " + (passos == 1 ? $"Libera o {nome}." : $"Depois disto, faltam {passos - 1} para o {nome}."),
                        "Reforçar", () => Pedir(() => FicharioDoApp.ReforcarAsync(id, c.Passo), "Reforçada."));
                }));
            }
            FolhaDeAcoes.Mostrar(tela, "Acabamento · " + AtelieDaConta.FraseDosRetalhos(atelie.Retalhos), acoes);
        };
        // um pedido do Ateliê feito antes de abrir a carta ainda pode estar no ar: quando ele acaba, o botão volta a valer
        void AoMudar() => botao.Post(Atualizar);
        botao.ViewAttachedToWindow += (_, _) => { Sessao.Mudou += AoMudar; Atualizar(); };
        botao.ViewDetachedFromWindow += (_, _) => Sessao.Mudou -= AoMudar;
        Atualizar();
        return botao;
    }

    /// <summary>A largura da carta na revelação, em px.</summary>
    internal static int LadoDaCarta(Activity tela) => Math.Min(Tema.Dp(tela, 220), tela.Resources!.DisplayMetrics!.WidthPixels - Tema.Dp(tela, 120));

    /// <summary>
    /// A caixa da carta: a miniatura (com moldura se já estiver no cache, senão a de 240 px) na hora e, fora de transmissão, a carta parada em alta COM moldura no lugar dela assim que o pacote chega e é montado
    /// (<see cref="FicharioDoApp.MostrarGrande"/>; no cache em disco é imediato). Sem arte, o fundo do cartão fica à mostra.
    /// </summary>
    internal static FrameLayout Arte(Activity tela, string id, FicharioDaConta dono, int lado, bool arteEmAlta = true, Action? aoAparecer = null, string? conta = null)
    {
        var moldura = new FrameLayout(tela) { Background = Tema.Forma(tela, Tema.Campo, 14) };
        moldura.ClipToOutline = true;
        var img = new ImageView(tela);
        img.SetScaleType(ImageView.ScaleType.FitCenter);
        moldura.AddView(img, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        // moldura só se já estiver composta no disco (nada de baixar nem compor aqui: a carta grande compõe a dela em MostrarGrande, a revelação e o motor carregando só usam o que existe); assim a imagem
        // não troca no meio e não pisca de sem borda para com borda
        FicharioDoApp.Mostrar(img, id, dono, lado, aoAparecer, comMoldura: true, soDoCache: true);
        FicharioDoApp.MostrarGrande(img, id, dono, lado, baixar: arteEmAlta, conta: conta);   // sem arteEmAlta (revelação, motor carregando) não baixa nem compõe: só a moldura que já está no cache
        moldura.ContentDescription = FicharioDoApp.Da(id)?.Nome ?? "Insígnia";
        InclinarCarta.Ligar(tela, moldura);   // mimo só do celular: parallax e brilho suave ao inclinar (o sensor só liga com a carta na tela)
        return moldura;
    }

    /// <summary>"Moldura  −  7  +": a moldura que os amigos veem na insígnia, de 0 (sem) até o nível alcançado. Voltar ao nível volta a acompanhá-lo (o servidor guarda "sem escolha").</summary>
    static View LinhaDaMoldura(Activity tela, string id, int nivel, int atual, Func<string, int?, Task<string?>> definir)
    {
        var linha = Tema.Linha(tela, GravityFlags.Center);
        linha.AddView(Tema.Texto(tela, "Moldura", 14, Tema.TextoApagado));
        var valor = Tema.Texto(tela, atual == 0 ? "sem" : atual.ToString(), 16, negrito: true);
        valor.Gravity = GravityFlags.Center;
        var menos = Tema.Botao(tela, "−", principal: false); var mais = Tema.Botao(tela, "+", principal: false);
        menos.SetMinWidth(Tema.Dp(tela, 52)); mais.SetMinWidth(Tema.Dp(tela, 52));
        menos.SetPadding(0, 0, 0, 0); mais.SetPadding(0, 0, 0, 0);
        menos.ContentDescription = "Moldura menor"; mais.ContentDescription = "Moldura maior";
        bool ocupado = false;
        void Atualizar() { valor.Text = atual == 0 ? "sem" : atual.ToString(); menos.Alpha = atual > 0 ? 1f : 0.4f; mais.Alpha = atual < nivel ? 1f : 0.4f; }
        async void Mudar(int novo)
        {
            if (ocupado || novo < 0 || novo > nivel || novo == atual) return;
            ocupado = true;
            try
            {
                var erro = await definir(id, novo == nivel ? null : novo);
                if (erro != null) { Toast.MakeText(tela, erro, ToastLength.Short)?.Show(); return; }
                atual = novo; Atualizar();
            }
            catch (Exception) { }
            finally { ocupado = false; }
        }
        menos.Click += (_, _) => Mudar(atual - 1);
        mais.Click += (_, _) => Mudar(atual + 1);
        Atualizar();
        var lpV = Tema.Lp(Tema.Dp(tela, 56), Tema.Ajusta);
        var lpM = Tema.Lp(Tema.Ajusta, Tema.Dp(tela, 44)); lpM.LeftMargin = Tema.Dp(tela, 14);
        linha.AddView(menos, lpM); linha.AddView(valor, lpV); linha.AddView(mais, Tema.Lp(Tema.Ajusta, Tema.Dp(tela, 44)));
        return linha;
    }

    internal static string Rotulo(string raridade) => raridade switch
    {
        "incomum" => "Incomum", "rara" => "Rara", "ultrarara" => "Ultrarara", "única" or "unica" => "Única", _ => "Comum",
    };

    internal static Color CorDaRaridade(string raridade) => raridade switch
    {
        "incomum" => Color.ParseColor("#2E9E6B"),
        "rara" => Color.ParseColor("#3B82F6"),
        "ultrarara" => Color.ParseColor("#A855F7"),
        "única" or "unica" => Color.ParseColor("#C98A0B"),
        _ => Color.ParseColor("#6B7280"),
    };
}
