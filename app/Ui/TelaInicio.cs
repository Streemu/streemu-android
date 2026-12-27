using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;
using Streemu.Proto.Transmissao;

namespace Streemu.Proto.Ui;

/// <summary>
/// A aba Início (spec 002): "Sua sala", quem está ao vivo no grupo, os amigos online e o cartão "Transmitir a tela".
/// </summary>
static partial class Telas
{
    // ================================================================================================ Início

    /// <summary>Monta o Início inteiro. Ex.: <c>Telas.Inicio(this, Assistir, criar, entrar, Transmitir, ServicoTransmissao.Parar, ConvidarParaOGrupo, EscolherGrupo)</c></summary>
    public static ScrollView Inicio(Context c, Action<Member> assistir, Action criarGrupo, Action entrarComConvite, Action transmitir, Action parar, Action convidar, Action<View> escolherGrupo, Action<Member>? enviarArquivo = null,
                                     Action? abrirFichario = null, Action<string, string?>? abrirInsignia = null)
    {
        var sala = Sessao.Sala;
        // com a chave por conta (insignias07) o Início mostra nível, insígnia, moldura e cor do nome de cada um; sem ela fica como era
        var insignia = FicharioDoApp.Liberado ? abrirInsignia : null;
        var col = Tema.Coluna(c);
        int m = Margem(c);
        col.SetPadding(m, 0, m, m);
        if (Atualizacao.Disponivel is { } nova) col.AddView(AvisoDaAtualizacao(c, nova));
        if (Atualizacao.BloqueiaSala) return Rolagem(c, col);
        if (!Telemetria.Respondido) col.AddView(AvisoDoDiagnostico(c));
        if (Sessao.Conta.Grupos.Count > 0) col.AddView(LinhaDoGrupo(c, sala, escolherGrupo));
        col.AddView(TituloDaTela(c, "Sua sala"));
        if (insignia != null && FicharioDoApp.Meu is { } meu) col.AddView(ComMargemDeCima(c, CartaoDaPessoa(c, meu, abrirFichario, insignia), 8));
        if (sala is not { Connected: true } && sala?.Members.Count is null or 0)
        {
            col.AddView(EsperandoSala(c, sala, criarGrupo, entrarComConvite));
            return Rolagem(c, col);
        }
        AdicionarLives(c, col, sala!, assistir, insignia);
        AdicionarAmigosOnline(c, col, sala!, assistir, convidar, enviarArquivo, insignia);
        col.AddView(CartaoDeTransmissao(c, sala, transmitir, parar));
        return Rolagem(c, col);
    }

    /// <summary>
    /// Em cima do "Sua sala", como no mockup: à direita, o grupo aberto (toque para trocar); à esquerda, "Conectando" só enquanto a sala não está
    /// pronta. É o lugar do "PC conectado" do mockup, que não existe no celular (spec 002).
    /// </summary>
    static View LinhaDoGrupo(Context c, GroupRoom? sala, Action<View> escolherGrupo)
    {
        var linha = Tema.Linha(c);
        linha.SetPadding(0, Tema.Dp(c, 14), 0, 0);
        if (sala is { Connected: false }) linha.AddView(SeloConectando(c));
        linha.AddView(new View(c), Tema.Lp(0, 1, 1));
        linha.AddView(SeletorDeGrupo(c, escolherGrupo));
        return linha;
    }

    static View SeletorDeGrupo(Context c, Action<View> escolherGrupo)
    {
        var s = Tema.Linha(c);
        s.SetPadding(Tema.Dp(c, 12), 0, Tema.Dp(c, 8), 0);
        s.SetMinimumHeight(Tema.Dp(c, 44));
        s.Background = Tema.Tocavel(c, Tema.Cartao, 12, Tema.Borda);
        s.Clickable = true;
        s.ContentDescription = "Trocar de grupo";
        s.AddView(Tema.Icone(c, Resource.Drawable.ic_grupo, Tema.DestaqueSuave, 20));
        var nome = Tema.Texto(c, Sessao.NomeDoGrupo is { Length: > 0 } n ? n : "Sem grupo", 15, negrito: true);
        nome.SetMaxLines(1);
        nome.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        nome.SetMaxWidth(Tema.Dp(c, 200));
        nome.SetPadding(Tema.Dp(c, 8), 0, Tema.Dp(c, 4), 0);
        s.AddView(nome);
        s.AddView(Tema.Icone(c, Resource.Drawable.ic_abrir, Tema.TextoApagado, 20));
        s.Click += (_, _) => escolherGrupo(s);
        return s;
    }

    static View SeloConectando(Context c)
    {
        var s = Tema.Linha(c);
        s.SetPadding(Tema.Dp(c, 10), Tema.Dp(c, 6), Tema.Dp(c, 12), Tema.Dp(c, 6));
        s.Background = Tema.Forma(c, Tema.Cartao, 16, Tema.Aviso);
        s.AddView(new View(c) { Background = Tema.Forma(c, Tema.Aviso, 4) }, Tema.Lp(Tema.Dp(c, 8), Tema.Dp(c, 8)));
        var t = Tema.Texto(c, "Conectando", 13, Tema.Aviso, negrito: true);
        t.SetPadding(Tema.Dp(c, 6), 0, 0, 0);
        s.AddView(t);
        return s;
    }

    static void AdicionarLives(Context c, LinearLayout col, GroupRoom sala, Action<Member> assistir, Action<string, string?>? insignia)
    {
        var lives = sala.Friends.Where(f => f.Live != null).OrderBy(f => f.Live!.SinceUnixMs).ToList();
        if (lives.Count == 0) { col.AddView(NinguemAoVivo(c)); return; }
        col.AddView(TituloDeSecao(c, "Ao vivo agora", lives.Count.ToString()));
        GradeDeLives(c, col, lives, assistir, insignia);
    }

    /// <summary>Colunas pela largura: 1 no celular em pé, 2 deitado ou num dobrável, 3 ou mais em tablet (cartão de no mínimo ~300 dp).</summary>
    static void GradeDeLives(Context c, LinearLayout col, List<Member> lives, Action<Member> assistir, Action<string, string?>? insignia)
    {
        float larguraUtil = Tema.LarguraDp(c) - (Tema.LarguraDp(c) >= 600 ? 88 + 48 : 32);
        int colunas = Math.Clamp((int)(larguraUtil / 300), 1, 4);
        LinearLayout? linha = null;
        for (int i = 0; i < lives.Count; i++)
        {
            if (i % colunas == 0)
            {
                linha = Tema.Linha(c, GravityFlags.Top);
                linha.WeightSum = colunas;
                col.AddView(linha, Tema.Lp(Tema.Cheio, Tema.Ajusta));
            }
            var lp = Tema.Lp(0, Tema.Ajusta, 1);
            lp.SetMargins(i % colunas == 0 ? 0 : Tema.Dp(c, 6), 0, i % colunas == colunas - 1 ? 0 : Tema.Dp(c, 6), Tema.Dp(c, 14));
            linha!.AddView(CartaoDeLive(c, lives[i], assistir, insignia), lp);
        }
    }

    /// <summary>Ninguém ao vivo: o Mumu dormindo num cartão, sem texto de explicação nem botão (riscados no mockup, spec 002).</summary>
    static View NinguemAoVivo(Context c)
    {
        var k = Tema.Coluna(c);
        k.SetGravity(GravityFlags.CenterHorizontal);
        k.Background = Tema.Forma(c, Tema.Cartao, 16, Tema.Borda);
        k.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 16), Tema.Dp(c, 16), Tema.Dp(c, 20));
        var img = new ImageView(c);
        img.SetImageResource(ArteDoTema.Para(c, Resource.Drawable.mumu_dormindo));
        img.SetScaleType(ImageView.ScaleType.FitCenter);
        k.AddView(img, Tema.Lp(Tema.Dp(c, 128), Tema.Dp(c, 96)));
        var rotulo = Tema.Texto(c, "AO VIVO NO GRUPO", 12, Tema.DestaqueSuave, negrito: true);
        rotulo.LetterSpacing = 0.08f;
        rotulo.SetPadding(0, Tema.Dp(c, 12), 0, Tema.Dp(c, 4));
        rotulo.Gravity = GravityFlags.Center;   // o texto ocupa a largura do cartão: a gravidade da coluna não o centraliza
        k.AddView(rotulo);
        var titulo = Tema.Texto(c, "Ninguém está transmitindo", 18, negrito: true);
        titulo.Gravity = GravityFlags.Center;
        k.AddView(titulo);
        return ComMargemDeCima(c, k, 12);
    }

    /// <summary>A fileira de amigos online (quem está ao vivo primeiro, com o anel vermelho) e, no fim, "Convidar". Rola de lado se não couber.</summary>
    static void AdicionarAmigosOnline(Context c, LinearLayout col, GroupRoom sala, Action<Member> assistir, Action convidar, Action<Member>? enviarArquivo, Action<string, string?>? insignia)
    {
        var amigos = sala.Friends.OrderByDescending(f => f.Live != null).ThenBy(f => f.Nick, StringComparer.CurrentCultureIgnoreCase).ToList();
        col.AddView(TituloDeSecao(c, "Amigos online", amigos.Count.ToString()));
        var fileira = Tema.Linha(c, GravityFlags.Top);
        foreach (var f in amigos) fileira.AddView(AmigoNaFileira(c, f, assistir, enviarArquivo, insignia));
        fileira.AddView(BotaoConvidar(c, convidar));
        var rolagem = new HorizontalScrollView(c) { HorizontalScrollBarEnabled = false };
        rolagem.AddView(fileira);
        col.AddView(rolagem, Tema.Lp(Tema.Cheio, Tema.Ajusta));
    }

    /// <summary>
    /// Um amigo na fileira. Ao vivo: o toque assiste. Sem live: o toque abre "Enviar arquivo" com ele já escolhido (spec 030, D9). Ao vivo, o
    /// envio fica no toque longo, para o toque curto não mudar o que ele fazia.
    /// </summary>
    static View AmigoNaFileira(Context c, Member m, Action<Member> assistir, Action<Member>? enviarArquivo, Action<string, string?>? insignia)
    {
        bool aoVivo = m.Live != null;
        var av = new Avatar(c);
        av.Mostrar(m.Id, m.Nick, Sessao.Avatar(m.Id), aoVivo);
        av.AnimarSozinho();   // GIF de amigo online mexe sozinho aqui (no máximo 2 por vez, spec 005)
        var item = insignia != null ? ItemDoAmigoComVisual(c, av, m, aoVivo ? null : Tema.Ok, insignia) : ItemDaFileira(c, av, m.Nick, aoVivo ? null : Tema.Ok);
        item.ContentDescription = aoVivo ? $"Assistir {m.Nick}" : enviarArquivo != null ? $"Enviar arquivo para {m.Nick}" : $"{m.Nick}, online";
        if (enviarArquivo != null)
        {
            item.LongClickable = true;
            item.LongClick += (_, e) => { enviarArquivo(m); e.Handled = true; };
        }
        if (!aoVivo && enviarArquivo == null) return item;
        item.Clickable = true;
        item.Click += (_, _) => { if (aoVivo) assistir(m); else enviarArquivo!(m); };
        return item;
    }

    /// <summary>
    /// O cartão da própria pessoa, logo abaixo de "Sua sala": avatar, nome na cor dela com o rosto da insígnia ao lado, "Nível 7" com a barra e "28/72 XP", e à direita a insígnia em uso em miniatura (5:7).
    /// Tocar na miniatura ou no rosto abre a insígnia; no resto, o fichário. Sem insígnia em uso, a miniatura vira um espaço tracejado com "+" que abre o fichário. Nada anima.
    /// </summary>
    static View CartaoDaPessoa(Context c, FicharioDaConta f, Action? abrirFichario, Action<string, string?> abrirInsignia)
    {
        var cartao = Tema.Linha(c);
        cartao.SetPadding(Tema.Dp(c, 14), Tema.Dp(c, 14), Tema.Dp(c, 14), Tema.Dp(c, 14));
        cartao.Background = Tema.Tocavel(c, Tema.Cartao, 16, Tema.Borda);
        cartao.Clickable = true;
        cartao.ContentDescription = "Seu fichário de insígnias";
        cartao.Click += (_, _) => abrirFichario?.Invoke();

        var av = new Avatar(c);
        string conta = Sessao.Conta.ContaId ?? "eu";
        av.Mostrar(conta, Sessao.Apelido, Sessao.Avatar(conta));
        av.ImportantForAccessibility = ImportantForAccessibility.No;
        cartao.AddView(av, Tema.Lp(Tema.Dp(c, 56), Tema.Dp(c, 56)));

        var textos = Tema.Coluna(c);
        textos.SetPadding(Tema.Dp(c, 14), 0, Tema.Dp(c, 12), 0);
        var nome = Tema.Texto(c, Sessao.Apelido, 18, negrito: true);
        nome.SetMaxLines(1); nome.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        NomeEnfeitado.Aplicar(nome, f.Cor, f.Atelie?.Nome);
        if (f.EmUso is { } uso)
        {
            int moldura = f.Molduras.TryGetValue(uso, out var m) ? m : f.Niveis.GetValueOrDefault(uso);   // a moldura escolhida; sem escolha, a do nível da insígnia
            var rosto = RostoDaInsignia.Tocavel(c, uso, moldura, null, 32, "Ver sua insígnia", abrirInsignia);
            var lpN = Tema.Lp(Tema.Cheio, Tema.Ajusta);
            lpN.TopMargin = lpN.BottomMargin = -Tema.Dp(c, 6);
            textos.AddView(new NomeComRosto(c, nome, rosto, Tema.Dp(c, 44), Tema.Dp(c, 44)), lpN);
        }
        else textos.AddView(nome);
        int nivel = f.Xp?.Nivel ?? f.NivelConta;
        if (nivel > 0)
        {
            textos.AddView(Tema.Texto(c, $"Nível {nivel}", 14, Tema.TextoApagado));
            textos.AddView(Barra(c, f.Xp?.Fracao ?? f.FracaoConta), BarraLp(c));
            if (f.Xp != null) textos.AddView(Tema.Texto(c, $"{f.Xp.Atual}/{f.Xp.Proximo} XP", 13, Tema.TextoApagado));
        }
        cartao.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));

        cartao.AddView(MiniaturaDoCartao(c, f, abrirFichario, abrirInsignia), Tema.Lp(Tema.Dp(c, 60), Tema.Dp(c, 84)));
        return cartao;
    }

    /// <summary>A insígnia em uso, parada, em 5:7 (60 x 84 dp, cantos redondos); sem insígnia, um espaço tracejado com "+" que abre o fichário.</summary>
    static View MiniaturaDoCartao(Context c, FicharioDaConta f, Action? abrirFichario, Action<string, string?> abrirInsignia)
    {
        if (f.EmUso is { } uso)
        {
            var img = new ImageView(c);
            img.SetScaleType(ImageView.ScaleType.FitCenter); // a moldura tem a proporção do quadro (5:7): cortar levaria a borda
            img.Background = Tema.Forma(c, Tema.Campo, 10);
            img.ClipToOutline = true;
            img.Clickable = true;
            img.ContentDescription = "Ver sua insígnia";
            img.Click += (_, _) => abrirInsignia(uso, null);
            FicharioDoApp.Mostrar(img, uso, f, Tema.Dp(c, 60), comMoldura: true);
            return img;
        }
        var vazio = new FrameLayout(c);
        var tracejado = new Android.Graphics.Drawables.GradientDrawable();
        tracejado.SetColor(Color.Transparent);
        tracejado.SetCornerRadius(Tema.Dp(c, 10));
        tracejado.SetStroke(Tema.Dp(c, 1.5f), Tema.Borda, Tema.Dp(c, 5), Tema.Dp(c, 4));
        vazio.Background = tracejado;
        var mais = Tema.Texto(c, "+", 24, Tema.TextoApagado);
        mais.Gravity = GravityFlags.Center;
        vazio.AddView(mais, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        vazio.Clickable = true;
        vazio.ContentDescription = "Escolher uma insígnia";
        vazio.Click += (_, _) => abrirFichario?.Invoke();
        return vazio;
    }

    /// <summary>
    /// Um amigo da fileira com o visual: avatar de 60 dp num lugar de 92 dp, o rosto da insígnia com a moldura no canto de baixo à direita (40 dp, área de toque de 48 dp que abre a insígnia),
    /// o ponto de online no canto de baixo à esquerda quando há insígnia, o nome na cor dele e, se o servidor mandou, "Nível 7" pequeno embaixo.
    /// </summary>
    static LinearLayout ItemDoAmigoComVisual(Context c, View avatar, Member m, Color? ponto, Action<string, string?> abrirInsignia)
    {
        var vis = m.Visual;
        var item = Tema.Coluna(c);
        item.SetGravity(GravityFlags.CenterHorizontal);
        item.SetPadding(0, Tema.Dp(c, 4), 0, Tema.Dp(c, 4));
        item.Background = Tema.Tocavel(c, Color.Transparent, 14);
        var quadro = new FrameLayout(c);
        quadro.AddView(avatar, new FrameLayout.LayoutParams(Tema.Dp(c, 60), Tema.Dp(c, 60), GravityFlags.Left | GravityFlags.Top) { LeftMargin = Tema.Dp(c, 16) });
        bool temInsignia = vis?.Insignia != null;
        if (vis?.Insignia is { } ins)
            quadro.AddView(RostoDaInsignia.Tocavel(c, ins, vis.NivelDaMoldura, m.Id, 40, $"Ver insígnia de {m.Nick}", abrirInsignia),
                new FrameLayout.LayoutParams(Tema.Dp(c, 48), Tema.Dp(c, 48), GravityFlags.Bottom | GravityFlags.Right));
        if (ponto is { } cor)
            quadro.AddView(new View(c) { Background = Tema.Forma(c, cor, 8, Tema.Fundo) },
                new FrameLayout.LayoutParams(Tema.Dp(c, 15), Tema.Dp(c, 15), GravityFlags.Left | GravityFlags.Top)
                { LeftMargin = Tema.Dp(c, temInsignia ? 16 : 61), TopMargin = Tema.Dp(c, 45) });   // sem insígnia, o canto de baixo à direita do avatar, como sempre
        item.AddView(quadro, Tema.Lp(Tema.Dp(c, 92), Tema.Dp(c, 70)));
        var t = Tema.Texto(c, m.Nick, 13, Tema.TextoApagado);
        t.SetMaxLines(1);
        t.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        t.Gravity = GravityFlags.Center;
        t.SetPadding(Tema.Dp(c, 2), Tema.Dp(c, 4), Tema.Dp(c, 2), 0);
        NomeEnfeitado.Aplicar(t, vis?.Cor, vis?.Estilo);
        item.AddView(t, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        if (vis?.NivelConta is { } nc)
        {
            var n = Tema.Texto(c, $"Nível {nc}", 11, Tema.TextoApagado);
            n.Gravity = GravityFlags.Center;
            item.AddView(n, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        }
        item.LayoutParameters = Tema.Lp(Tema.Dp(c, 92), Tema.Ajusta);
        return item;
    }

    static View BotaoConvidar(Context c, Action convidar)
    {
        var mais = Tema.Texto(c, "+", 24, Tema.DestaqueSuave, negrito: true);
        mais.Gravity = GravityFlags.Center;
        mais.Background = Tema.Forma(c, Tema.Selecionado, 26);
        var item = ItemDaFileira(c, mais, "Convidar", null);
        item.Clickable = true;
        item.ContentDescription = "Convidar para o grupo";
        item.Click += (_, _) => convidar();
        return item;
    }

    /// <summary>Um lugar da fileira: o círculo de 52 dp (com o ponto de online, se houver) e o nome embaixo.</summary>
    static LinearLayout ItemDaFileira(Context c, View circulo, string nome, Color? ponto)
    {
        var item = Tema.Coluna(c);
        item.SetGravity(GravityFlags.CenterHorizontal);
        item.SetPadding(0, Tema.Dp(c, 4), 0, Tema.Dp(c, 4));
        item.Background = Tema.Tocavel(c, Color.Transparent, 14);
        var quadro = new FrameLayout(c);
        quadro.AddView(circulo, new FrameLayout.LayoutParams(Tema.Dp(c, 52), Tema.Dp(c, 52)));
        if (ponto is { } cor)
            quadro.AddView(new View(c) { Background = Tema.Forma(c, cor, 8, Tema.Fundo) },
                new FrameLayout.LayoutParams(Tema.Dp(c, 15), Tema.Dp(c, 15), GravityFlags.Bottom | GravityFlags.Right));
        item.AddView(quadro, Tema.Lp(Tema.Dp(c, 52), Tema.Dp(c, 52)));
        var t = Tema.Texto(c, nome, 13, Tema.TextoApagado);
        t.SetMaxLines(1);
        t.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        t.Gravity = GravityFlags.Center;
        t.SetPadding(Tema.Dp(c, 2), Tema.Dp(c, 6), Tema.Dp(c, 2), 0);
        item.AddView(t, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        item.LayoutParameters = Tema.Lp(Tema.Dp(c, 76), Tema.Ajusta);
        return item;
    }

    /// <summary>
    /// "Transmitir a tela", no fim do Início. Parado: uma linha (ícone, título, seta) que abre a tela Transmitir. Ao vivo: quantos assistem e
    /// "Parar transmissão".
    /// </summary>
    static View CartaoDeTransmissao(Context c, GroupRoom? sala, Action transmitir, Action parar)
    {
        if (ServicoTransmissao.AoVivo) return CartaoAoVivo(c, parar);
        bool preparando = ServicoTransmissao.Preparando;
        bool pode = sala is { Connected: true } && !preparando;
        var k = Tema.Linha(c);
        k.SetPadding(Tema.Dp(c, 14), Tema.Dp(c, 12), Tema.Dp(c, 12), Tema.Dp(c, 12));
        k.Background = Tema.Tocavel(c, Tema.Cartao, 16, Tema.Borda);
        k.Clickable = pode;
        k.Alpha = pode ? 1f : 0.5f;
        k.Click += (_, _) => { if (pode) transmitir(); };
        k.AddView(IconeEmQuadro(c, Resource.Drawable.ic_ao_vivo), Tema.Lp(Tema.Dp(c, 44), Tema.Dp(c, 44)));
        var textos = Tema.Coluna(c);
        textos.SetPadding(Tema.Dp(c, 14), 0, Tema.Dp(c, 8), 0);
        textos.AddView(Tema.Texto(c, preparando ? "Abrindo a transmissão..." : "Transmitir a tela", 16, negrito: true));
        if (ServicoTransmissao.Erro is { } erro) textos.AddView(Tema.Texto(c, erro, 13, Tema.Erro));
        k.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        k.AddView(Tema.Icone(c, Resource.Drawable.ic_seta, Tema.TextoApagado));
        return ComMargemDeCima(c, k, 20);
    }

    static View CartaoAoVivo(Context c, Action parar)
    {
        var k = Tema.Coluna(c);
        k.Background = Tema.Forma(c, Tema.Cartao, 16, Tema.AoVivo);
        k.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 14), Tema.Dp(c, 16), Tema.Dp(c, 14));
        var topo = Tema.Linha(c);
        topo.AddView(Tema.Selo(c, "AO VIVO", Tema.AoVivo));
        var titulo = Tema.Texto(c, "Você está transmitindo a tela", 16, negrito: true);
        titulo.SetPadding(Tema.Dp(c, 10), 0, 0, 0);
        topo.AddView(titulo);
        k.AddView(topo);
        int n = ServicoTransmissao.Assistindo;
        k.AddView(Tema.Texto(c, (n == 0 ? "Esperando amigos" : n == 1 ? "1 pessoa assistindo" : $"{n} pessoas assistindo") + " · " + Qualidade.Escolhida(c).Nome,
            14, Tema.TextoApagado), Tema.Lp(Tema.Cheio, Tema.Ajusta));
        if (c is Android.App.Activity tela)
        {
            var mensagens = Tema.Botao(c, "Mensagens da live");
            mensagens.Click += (_, _) => FolhaDaConversa.Mostrar(tela);
            var lpM = Tema.Lp(Tema.Cheio, Tema.Ajusta);
            lpM.TopMargin = Tema.Dp(c, 12);
            k.AddView(mensagens, lpM);
        }
        var botaoParar = Tema.Botao(c, "Parar transmissão", principal: false);
        botaoParar.Click += (_, _) => parar();
        var lpP = Tema.Lp(Tema.Cheio, Tema.Ajusta);
        lpP.TopMargin = Tema.Dp(c, 12);
        k.AddView(botaoParar, lpP);
        return ComMargemDeCima(c, k, 20);
    }

    static View CartaoDeLive(Context c, Member m, Action<Member> assistir, Action<string, string?>? insignia)
    {
        var live = m.Live!;
        var cartao = Tema.Coluna(c);
        cartao.Background = Tema.Tocavel(c, Tema.Cartao, 16);
        cartao.ClipToOutline = true;
        cartao.Clickable = true;
        cartao.ContentDescription = $"Assistir {m.Nick}, {live.Game}";
        cartao.Click += (_, _) => assistir(m);

        // a miniatura em 16:9, com o selo LIVE, a qualidade e quantos assistem por cima
        var quadro = new Proporcao(c, 16, 9);
        quadro.Background = Tema.Forma(c, Tema.Campo, 0);
        if (Sessao.Miniatura(live.StreamId) is { } mini)
        {
            var img = new ImageView(c);
            img.SetImageBitmap(mini);
            img.SetScaleType(ImageView.ScaleType.CenterCrop);
            quadro.AddView(img, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        }
        else
        {
            var gato = new ImageView(c) { Alpha = 0.35f };
            gato.SetImageResource(ArteDoTema.Para(c, Resource.Drawable.gato));
            quadro.AddView(gato, new FrameLayout.LayoutParams(Tema.Dp(c, 56), Tema.Dp(c, 56), GravityFlags.Center));
        }
        int s = Tema.Dp(c, 10);
        quadro.AddView(Tema.Selo(c, "AO VIVO", Tema.AoVivo), Canto(GravityFlags.Top | GravityFlags.Left, s));
        if (live.Quality.Length > 0) quadro.AddView(Tema.Selo(c, live.Quality, Color.Argb(170, 0, 0, 0)), Canto(GravityFlags.Top | GravityFlags.Right, s));
        if (live.Watching > 0)
        {
            var olhos = Tema.Linha(c);
            olhos.SetPadding(Tema.Dp(c, 6), Tema.Dp(c, 2), Tema.Dp(c, 8), Tema.Dp(c, 2));
            olhos.Background = Tema.Forma(c, Color.Argb(170, 0, 0, 0), 6);
            olhos.AddView(Tema.Icone(c, Resource.Drawable.ic_olho, Color.White, 14));
            var n = Tema.Texto(c, live.Watching.ToString(), 12, Color.White, negrito: true);
            n.SetPadding(Tema.Dp(c, 4), 0, 0, 0);
            olhos.AddView(n);
            quadro.AddView(olhos, Canto(GravityFlags.Bottom | GravityFlags.Right, s));
        }
        cartao.AddView(quadro, Tema.Lp(Tema.Cheio, Tema.Ajusta));

        var info = Tema.Linha(c);
        info.SetPadding(Tema.Dp(c, 12), Tema.Dp(c, 12), Tema.Dp(c, 12), Tema.Dp(c, 14));
        var av = new Avatar(c);
        av.Mostrar(m.Id, m.Nick, Sessao.Avatar(m.Id), aoVivo: true);
        info.AddView(av, Tema.Lp(Tema.Dp(c, 44), Tema.Dp(c, 44)));
        var textos = Tema.Coluna(c);
        textos.SetPadding(Tema.Dp(c, 12), 0, 0, 0);
        var nome = Tema.Texto(c, m.Nick, 16, negrito: true);
        nome.SetMaxLines(1); nome.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        if (insignia != null) NomeEnfeitado.Aplicar(nome, m.Visual?.Cor, m.Visual?.Estilo);
        if (insignia != null && m.Visual?.Insignia is { } ins)
        {
            var rosto = RostoDaInsignia.Tocavel(c, ins, m.Visual.NivelDaMoldura, m.Id, 30, $"Ver insígnia de {m.Nick}", insignia);   // área de 44 dp: o toque nela não dispara o assistir
            var lpN = Tema.Lp(Tema.Cheio, Tema.Ajusta);
            lpN.TopMargin = lpN.BottomMargin = -Tema.Dp(c, 6);   // a sobra da área de toque fica por cima das linhas vizinhas, que não são tocáveis
            textos.AddView(new NomeComRosto(c, nome, rosto, Tema.Dp(c, 44), Tema.Dp(c, 44)), lpN);
        }
        else textos.AddView(nome);
        var jogo = Tema.Texto(c, live.Game.Length > 0 ? live.Game : "Transmitindo", 14, Tema.TextoApagado);
        jogo.SetMaxLines(1); jogo.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        textos.AddView(jogo);
        info.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        var tempo = Tema.Texto(c, Tema.AoVivoHa(live.SinceUnixMs), 12, Tema.TextoApagado);
        info.AddView(tempo);
        cartao.AddView(info);
        return cartao;
    }
}
