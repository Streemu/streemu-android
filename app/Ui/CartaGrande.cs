using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;

namespace Streemu.Proto.Ui;

/// <summary>
/// A insígnia grande, em tela cheia, no mesmo palco da revelação (<see cref="PalcoDaInsignia"/>): o motor do Windows (<see cref="MotorNoPalco"/>, o mesmo da revelação: camadas, efeito por raridade, inclinação pelo toque, pinça)
/// ou, com live tocando, WebView antiga ou sem o pacote, a arte parada com os mesmos gestos (<see cref="CartaParada"/>), que também é o que aparece na hora enquanto o motor carrega. Embaixo, o nome, a
/// raridade, o nível e a frase; na própria conta, a moldura, o acabamento, "Destacar" e "Usar" (no pé), que respondem na hora sem fechar a tela e voltam atrás se o servidor recusar.
/// Com zoom o painel some e fica só "Tamanho normal"; o voltar do sistema primeiro desfaz o zoom, depois fecha. A escolha vai ao servidor pelo <c>escolher</c> (nulo tira).
/// Ex.: <c>CartaGrande.Mostrar(this, "mumu-pipoca", FicharioDoApp.Meu!, propria: true, EscolherInsignia)</c>; de um amigo, com <c>contaDoAmigo</c> (é de onde vem o bilhete da arte).
/// </summary>
static class CartaGrande
{
    public static void Mostrar(Activity tela, string id, FicharioDaConta dono, bool propria, Func<string?, Task<bool>> escolher, Func<string, Task<bool>>? alternarDestaque = null, Func<string, int?, Task<string?>>? definirMoldura = null, string? contaDoAmigo = null)
    {
        var catalogo = FicharioDoApp.Da(id);
        CartaParada? parada = null;
        bool ampliada = false, fechada = false, comMotor = !FicharioDoApp.EmLive && CartaDoMotor.Disponivel(tela);
        int acabamento = (propria ? FicharioDoApp.Meu : dono)?.AcabamentoDe(id) ?? 0; // o que a insígnia veste (spec 057); só o motor desenha
        var palco = new MotorNoPalco(tela);
        void MudarAcabamento(int grau) { acabamento = grau; palco.Acabamento(grau); }
        void Normal() { palco.Normal(); parada?.Normal(); }
        ImageView? ImagemDaParada() => (parada?.GetChildAt(0) as FrameLayout)?.GetChildAt(0) as ImageView;
        var dialogo = new PalcoDaInsignia.TelaCheia(tela, () => { if (!ampliada) return false; Normal(); return true; });
        void Fechar() { if (!fechada && dialogo.IsShowing) dialogo.Dismiss(); }

        var raiz = PalcoDaInsignia.Raiz(tela, out var luzes);
        raiz.AddView(palco, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));

        // com fonte grande ou deitado o painel passa da altura que sobra: rola em vez de cortar os botões
        var rolagemDoPainel = new ScrollView(tela) { VerticalScrollBarEnabled = false, FillViewport = true };
        raiz.AddView(rolagemDoPainel, new FrameLayout.LayoutParams(0, 0));
        PalcoDaInsignia.BotaoDeFechar(tela, raiz, Fechar);

        var normal = PalcoDaInsignia.BotaoDeTamanhoNormal(tela, raiz, Normal);

        void AoZoom(bool com)
        {
            ampliada = com;
            normal.Visibility = com ? ViewStates.Visible : ViewStates.Gone;
            rolagemDoPainel.Visibility = com ? ViewStates.Invisible : ViewStates.Visible;
        }
        palco.PedeFechar = Fechar; palco.Zoom = AoZoom;

#if DEBUG && STREEMU_DEV
        ArranjoDaInsignia arranjo = default;
        var doSandbox = new PalcoDaInsignia.Aberta("grande", () => (id, true, 1, 1, parada == null ? null : PalcoDaInsignia.NaTela(raiz, arranjo.Carta)), () => palco.Estado, Fechar);
#endif
        // girar a tela destrói a Activity sem fechar a caixa: a saída das vistas também encerra
        void Encerrar()
        {
            if (fechada) return;
            fechada = true;
            palco.Desligar();
            luzes.SemHalo();
            FicharioDoApp.SoltarGrande(ImagemDaParada());
#if DEBUG && STREEMU_DEV
            if (PalcoDaInsignia.DoSandbox == doSandbox) PalcoDaInsignia.DoSandbox = null;
#endif
        }
        raiz.ViewDetachedFromWindow += (_, _) => Encerrar();
        dialogo.DismissEvent += (_, _) => Encerrar();
        PalcoDaInsignia.Exibir(dialogo, raiz, comMotor);
#if DEBUG && STREEMU_DEV
        PalcoDaInsignia.DoSandbox = doSandbox;
#endif

        raiz.Post(() =>   // só agora o tamanho de verdade (barras do sistema, tela dividida) é conhecido
        {
            if (fechada) return;
            var (largura, altura) = PalcoDaInsignia.Area(raiz);
            int coluna = PalcoDaInsignia.Coluna(tela, largura, altura);
            int larguraDoPainel = coluna > 0 ? coluna : Math.Min(Tema.Dp(tela, PalcoDaInsignia.LarguraDoPainelDp), largura);
            var painel = Painel(tela, id, catalogo, dono, propria, larguraDoPainel, coluna > 0, escolher, alternarDestaque, definirMoldura, MudarAcabamento);
            rolagemDoPainel.AddView(painel);
            var medidas = PalcoDaInsignia.Arranjar(tela, largura, altura, PalcoDaInsignia.AlturaNatural(painel, larguraDoPainel), 0);
#if DEBUG && STREEMU_DEV
            arranjo = medidas;
#endif
            var t = medidas.Texto;
            PalcoDaInsignia.Posicionar(rolagemDoPainel, t with { X = t.X + (t.W - larguraDoPainel) / 2, W = larguraDoPainel });
            if (coluna > 0) palco.LayoutParameters = new FrameLayout.LayoutParams(largura - coluna, Tema.Cheio);
            // a arte fica no meio do que sobra acima do "rodapé": o centro dele é o da insígnia no arranjo
            int rodape = MotorNoPalco.Rodape(medidas.Carta, altura), lado = medidas.Carta.W;
            luzes.Centrar(raiz, medidas.Carta);
            luzes.Halo(catalogo?.Raridade, Tema.AnimacoesLigadas(tela));
            parada = new CartaParada(tela, Arte(tela, id, dono, lado, arteEmAlta: !comMotor, conta: contaDoAmigo), lado, rodape) { PedeFechar = Fechar, Zoom = AoZoom };
            palco.AddView(parada, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            if (Tema.AnimacoesLigadas(tela))
            {
                parada.Alpha = 0; parada.ScaleX = parada.ScaleY = 0.96f;
                parada.PivotX = (largura - coluna) / 2f; parada.PivotY = medidas.Carta.Y + medidas.Carta.H / 2;
                parada.Animate()!.Alpha(1f).ScaleX(1f).ScaleY(1f).SetDuration(180)!.Start();
            }
            if (comMotor) palco.Ligar(id, dono, parada, ImagemDaParada()!, lado, rodape, acabamento, contaDoAmigo);
        });
    }

    /// <summary>
    /// O que fica embaixo (ou ao lado) da insígnia: o nome, a raridade com o nível, a frase e, na própria conta, a moldura, o acabamento e os botões no pé. Os botões respondem na hora e esperam o servidor
    /// travados; o que vale é o fichário (<see cref="FicharioDoApp.Meu"/>), então uma recusa volta atrás sozinha.
    /// </summary>
    static LinearLayout Painel(Activity tela, string id, InsigniaDoCatalogo? catalogo, FicharioDaConta dono, bool propria, int largura, bool deitado,
        Func<string?, Task<bool>> escolher, Func<string, Task<bool>>? alternarDestaque, Func<string, int?, Task<string?>>? definirMoldura, Action<int> mudarAcabamento)
    {
        FicharioDaConta Agora() => propria ? FicharioDoApp.Meu ?? dono : dono;
        int recuo = Tema.Dp(tela, 16), util = largura - 2 * recuo;
        var painel = Tema.Coluna(tela);
        painel.SetGravity(GravityFlags.CenterHorizontal);
        painel.SetPadding(recuo, Tema.Dp(tela, 4), recuo, recuo);
        painel.Clickable = true;   // o toque no painel não chega à insígnia (que fecharia)
        if (deitado) painel.AddView(new Space(tela), Tema.Lp(1, 0, 1));
        var nome = Tema.Texto(tela, catalogo?.Nome ?? "Insígnia", 22, negrito: true);
        nome.Gravity = GravityFlags.Center;
        painel.AddView(nome);
        var linha = Tema.Linha(tela, GravityFlags.Center);
        if (catalogo != null)
        {
            var selo = PalcoDaInsignia.Selo(tela);
            PalcoDaInsignia.VestirSelo(selo, catalogo.Raridade);
            linha.AddView(selo);
        }
        var detalhes = Tema.Texto(tela, "", 14, Tema.TextoApagado);
        linha.AddView(detalhes);
        painel.AddView(linha, CaixaDoApp.MargemDeCima(tela, 8));
        if (!string.IsNullOrWhiteSpace(catalogo?.Frase))
        {
            var frase = Tema.Texto(tela, catalogo.Frase, 14, Tema.TextoApagado);
            frase.Gravity = GravityFlags.Center;
            painel.AddView(frase, CaixaDoApp.MargemDeCima(tela, 8));
        }

        bool? usoPendente = null, destaquePendente = null, usarPrincipal = null;
        bool EmUso() => usoPendente ?? Agora().EmUso == id;
        bool EmDestaque() => destaquePendente ?? Agora().Destaque.Contains(id);
        TextView? usar = null, destaque = null;
        void Atualizar()
        {
            var partes = new List<string>();
            if (Agora().Niveis.TryGetValue(id, out var n) && n > 0) partes.Add($"Nível\u00a0{n}");
            bool emUso = EmUso();
            if (emUso) partes.Add("Em\u00a0uso");
            detalhes.Text = string.Join("  ·  ", partes);
            detalhes.SetPadding(catalogo != null && partes.Count > 0 ? Tema.Dp(tela, 10) : 0, 0, 0, 0);
            if (usar != null)
            {
                usar.Text = emUso ? "Tirar" : "Usar";
                usar.ContentDescription = emUso ? "Tirar a insígnia em uso" : "Usar como insígnia";
                if (usarPrincipal != !emUso) { usarPrincipal = !emUso; Vestir(tela, usar, principal: !emUso); }   // só quando muda: trocar o fundo corta o ripple do toque
                usar.Enabled = usoPendente == null; usar.Alpha = usar.Enabled ? 1f : 0.7f;
            }
            if (destaque != null)
            {
                destaque.Text = EmDestaque() ? "Tirar destaque" : "Destacar";
                destaque.Enabled = destaquePendente == null; destaque.Alpha = destaque.Enabled ? 1f : 0.7f;
            }
        }
        if (!propria) { Atualizar(); if (deitado) painel.AddView(new Space(tela), Tema.Lp(1, 0, 1)); return painel; }

        int nivel = Agora().Niveis.GetValueOrDefault(id);
        var ajustes = new List<View>();
        if (definirMoldura != null && nivel > 0)
            ajustes.Add(LinhaDaMoldura(tela, id, nivel, Agora().Molduras.TryGetValue(id, out var escolhida) ? escolhida : nivel, definirMoldura));
        if (FicharioDoApp.Meu?.Atelie?.Cartas.ContainsKey(id) == true)
            ajustes.Add(BotaoDeAcabamento(tela, id, mudarAcabamento));
        if (ajustes.Count > 0)
        {
            int solta = View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified), ocupa = Tema.Dp(tela, 8);
            foreach (var v in ajustes) { v.Measure(solta, solta); ocupa += v.MeasuredWidth; }
            bool lado = ajustes.Count == 2 && ocupa <= util;
            var grupo = lado ? Tema.Linha(tela, GravityFlags.Center) : Tema.Coluna(tela);
            grupo.SetGravity(GravityFlags.Center);
            for (int i = 0; i < ajustes.Count; i++)
            {
                var lp = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
                if (i > 0) { if (lado) lp.LeftMargin = Tema.Dp(tela, 8); else lp.TopMargin = Tema.Dp(tela, 8); }
                grupo.AddView(ajustes[i], lp);
            }
            painel.AddView(grupo, CaixaDoApp.MargemDeCima(tela, 12));
        }

        painel.AddView(new Space(tela), Tema.Lp(1, 0, 1));   // os botões ficam no pé
        var botoes = new List<View>();
        if (alternarDestaque != null)
        {
            destaque = Tema.Botao(tela, "Destacar", principal: false);
            destaque.Click += async (_, _) =>
            {
                if (destaquePendente != null) return;
                destaquePendente = !EmDestaque(); Atualizar();
                try { await alternarDestaque(id); }
                catch (Exception e) { Streemu.Util.Log.Info("[insignias] destaque: " + e.GetType().Name); }
                destaquePendente = null; Atualizar();
            };
            botoes.Add(destaque);
        }
        usar = Tema.Botao(tela, "Usar", principal: false);
        usar.Click += async (_, _) =>
        {
            if (usoPendente != null) return;
            bool quer = !EmUso();
            usoPendente = quer; Atualizar();
            try { await escolher(quer ? id : null); }
            catch (Exception e) { Streemu.Util.Log.Info("[insignias] usar: " + e.GetType().Name); }
            usoPendente = null; Atualizar();
        };
        botoes.Add(usar);
        bool empilhar = botoes.Count == 2 && PalcoDaInsignia.Empilhar(tela, usar, util, "Tirar destaque", "Tirar");
        painel.AddView(CaixaDoApp.LinhaDeBotoes(tela, botoes, empilhar), CaixaDoApp.MargemDeCima(tela, 16));

        void AoMudar() => painel.Post(Atualizar);
        painel.ViewAttachedToWindow += (_, _) => { Sessao.Mudou += AoMudar; Atualizar(); };
        painel.ViewDetachedFromWindow += (_, _) => Sessao.Mudou -= AoMudar;
        Atualizar();
        return painel;
    }

    static void Vestir(Activity tela, TextView botao, bool principal)
    {
        var p = Paleta.De(tela);
        botao.SetTextColor(principal ? Color.White : p.TextoNeutro);
        botao.Background = principal ? Tema.FundoPrincipal(tela, Tema.RaioBotao) : Tema.Tocavel(tela, p.Neutro, Tema.RaioBotao);
    }

    /// <summary>"Acabamento: Especial": abre a folha com os acabamentos liberados e o "Reforçar" (spec 057, 3).</summary>
    static View BotaoDeAcabamento(Activity tela, string id, Action<int> mudar)
    {
        var botao = Tema.Botao(tela, "", principal: false);
        botao.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
        botao.SetPadding(Tema.Dp(tela, 12), 0, Tema.Dp(tela, 12), 0);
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
        FicharioDoApp.MostrarGrande(img, id, dono, lado, baixar: arteEmAlta, conta: conta, aoAparecer: aoAparecer);   // sem arteEmAlta (revelação, motor carregando) não baixa nem compõe: só a moldura que já está no cache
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
        menos.SetMinWidth(Tema.Dp(tela, 48)); mais.SetMinWidth(Tema.Dp(tela, 48));
        menos.SetMinHeight(Tema.Dp(tela, 48)); mais.SetMinHeight(Tema.Dp(tela, 48));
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
        valor.SetMinWidth(Tema.Dp(tela, 36)); valor.SetPadding(Tema.Dp(tela, 4), 0, Tema.Dp(tela, 4), 0);
        var lpV = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
        var lpM = Tema.Lp(Tema.Ajusta, Tema.Dp(tela, 48)); lpM.LeftMargin = Tema.Dp(tela, 8);
        linha.AddView(menos, lpM); linha.AddView(valor, lpV); linha.AddView(mais, Tema.Lp(Tema.Ajusta, Tema.Dp(tela, 48)));
        return linha;
    }

    internal static string Rotulo(string raridade) => raridade switch
    {
        "incomum" => "Incomum", "rara" => "Rara", "ultrarara" => "Ultrarara", "única" or "unica" => "Única", _ => "Comum",
    };

    /// <summary>A cor da raridade no tema de agora (as mesmas do app Windows).</summary>
    internal static Color CorDaRaridade(string raridade) => PalcoDaInsignia.Cor(ContasDaInsignia.CorDaRaridade(raridade, Tema.Atual.Claro));
}
