using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;
using Streemu.Proto.Transmissao;

namespace Streemu.Proto.Ui;

/// <summary>
/// A aba Início (plano 007): quem está ao vivo em qualquer grupo da pessoa, logo no topo; depois quem está na sala e o cartão da pessoa. "Transmitir" é um botão fixo por cima
/// da rolagem (<see cref="BotaoTransmitir"/>), e o grupo aberto é o título da barra de cima.
/// </summary>
static partial class Telas
{
    // ================================================================================================ Início

    const int LarguraMinimaDaLive = 280, LarguraMinimaDeitado = 200, VaoDasLives = 12, LarguraDoPainel = 300, VaoDasAreas = 16;
    const int AmigosPorLinhaNoPainel = 3;

    /// <summary>Monta o Início inteiro. Ex.: <c>Telas.Inicio(this, Assistir, criar, entrar, ServicoTransmissao.Parar, ConvidarParaOGrupo)</c></summary>
    public static ScrollView Inicio(Context c, Action<Member> assistir, Action criarGrupo, Action entrarComConvite, Action parar, Action convidar, Action<Member>? enviarArquivo = null,
                                     Action? abrirFichario = null, Action<string, string?>? abrirInsignia = null, Func<View?>? outrasVersoes = null)
    {
        var sala = Sessao.Sala;
        float largura = Tema.LarguraDp(c) - (Tema.LarguraDp(c) >= 600 ? FundoDaSala.LarguraDaColuna + 48 : 32);
        // com a chave por conta (insignias07) o Início mostra nível, insígnia, moldura e cor do nome de cada um; sem ela fica como era
        var insignia = FicharioDoApp.Liberado ? abrirInsignia : null;
        var col = Tema.Coluna(c);
        int m = Margem(c);
        col.SetPadding(m, Tema.Dp(c, 4), m, m);
        col.SetClipToPadding(false);   // a fila de amigos rola até a borda da tela
        if (Atualizacao.Disponivel is { } nova) col.AddView(AvisoDaAtualizacao(c, nova));
        if (Atualizacao.BloqueiaSala) return Rolagem(c, col);
        if (!Telemetria.Respondido) col.AddView(AvisoDoDiagnostico(c));
        if (ServicoTransmissao.AoVivo) col.AddView(CartaoAoVivo(c, parar));
        if (ServicoTransmissao.Erro is { } erro) col.AddView(ComMargemDeCima(c, Tema.Texto(c, erro, 14, Tema.Erro), 12));

        var meuCartao = insignia != null && FicharioDoApp.Meu is { } meu ? ComMargemDeCima(c, CartaoDaPessoa(c, meu, abrirFichario, insignia), 20) : null;
        if (Sessao.SalaAcabou || (sala is not { Connected: true } && sala?.Members.Count is null or 0))
        {
            // o grupo aberto ainda não chegou, mas as lives dos outros já podem estar aqui
            if (Sessao.Lives.Count > 0)
            {
                AdicionarLives(c, col, assistir, insignia, largura);
                AdicionarOutrasVersoes(c, col, outrasVersoes);
            }
            col.AddView(EsperandoSala(c, sala, criarGrupo, entrarComConvite));
            // sem grupo não há sala para esperar: é o Início dessa conta
            if (Sessao.Lives.Count == 0 && sala == null && Sessao.Conta.Grupos.Count == 0) AdicionarOutrasVersoes(c, col, outrasVersoes);
            if (meuCartao != null) col.AddView(meuCartao);
            return Rolagem(c, col);
        }

        if (Tema.LarguraDp(c) >= 840)   // tablet deitado e celular deitado: as lives à esquerda, as pessoas à direita
        {
            var areas = Tema.Linha(c, GravityFlags.Top);
            var lives = Tema.Coluna(c);
            AdicionarLives(c, lives, assistir, insignia, largura - LarguraDoPainel - VaoDasAreas);
            AdicionarOutrasVersoes(c, lives, outrasVersoes);
            areas.AddView(lives, Tema.Lp(0, Tema.Ajusta, 1));
            var painel = Tema.Coluna(c);
            AdicionarAmigos(c, painel, sala!, assistir, convidar, enviarArquivo, insignia, emGrade: true);
            if (meuCartao != null) painel.AddView(meuCartao);
            var lpPainel = Tema.Lp(Tema.Dp(c, LarguraDoPainel), Tema.Ajusta);
            lpPainel.LeftMargin = Tema.Dp(c, VaoDasAreas);
            areas.AddView(painel, lpPainel);
            col.AddView(areas, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        }
        else
        {
            AdicionarLives(c, col, assistir, insignia, largura);
            AdicionarOutrasVersoes(c, col, outrasVersoes);
            AdicionarAmigos(c, col, sala!, assistir, convidar, enviarArquivo, insignia, emGrade: false);
            if (meuCartao != null) col.AddView(meuCartao);
        }
        return Rolagem(c, col);
    }

    /// <summary>O cartão das outras versões (spec 063, 4) vem logo depois das lives (ou do "Ninguém está transmitindo"), dentro da rolagem.</summary>
    static void AdicionarOutrasVersoes(Context c, LinearLayout col, Func<View?>? outrasVersoes)
    {
        if (outrasVersoes?.Invoke() is { } cartao) col.AddView(ComMargemDeCima(c, cartao, 16));
    }

    // ------------------------------------------------------------------------------------------------ lives

    /// <summary>Uma coluna (celular): a primeira live em destaque e as outras em linhas. Duas ou mais: cartões iguais em grade, e só o primeiro com o "Assistir" forte.</summary>
    static void AdicionarLives(Context c, LinearLayout col, Action<Member> assistir, Action<string, string?>? insignia, float larguraDp)
    {
        var lives = Sessao.Lives;   // de todos os grupos, a mais antiga primeiro
        var faltam = Sessao.OutrosSemConexao;
        if (lives.Count == 0) col.AddView(NinguemAoVivo(c, procurando: faltam.Count > 0));
        else LivesEmCartoes(c, col, lives, assistir, insignia, larguraDp);
        if (faltam.Count == 0) return;
        var aviso = Tema.Texto(c, faltam.Count == 1 ? $"Ainda sem conexão com {faltam[0]}." : $"Ainda sem conexão com {faltam.Count} grupos.", 13, Tema.TextoApagado);
        aviso.Gravity = lives.Count == 0 ? GravityFlags.Center : GravityFlags.Left;
        col.AddView(ComMargemDeCima(c, aviso, 8));
    }

    static void LivesEmCartoes(Context c, LinearLayout col, IReadOnlyList<LiveDoGrupo> lives, Action<Member> assistir, Action<string, string?>? insignia, float larguraDp)
    {
        // celular deitado: a tela é baixa e um cartão largo passaria dela, então cabem dois menores
        int minima = c.Resources!.Configuration!.ScreenHeightDp < 480 ? LarguraMinimaDeitado : LarguraMinimaDaLive;
        int colunas = Math.Clamp((int)((larguraDp + VaoDasLives) / (minima + VaoDasLives)), 1, 4);
        bool forte = !ServicoTransmissao.AoVivo;   // transmitindo, o botão forte da tela é o do cartão da minha live
        if (colunas == 1)
        {
            col.AddView(ComMargemDeCima(c, CartaoDeLive(c, lives[0], assistir, insignia, forte, larguraDp), 8));
            foreach (var l in lives.Skip(1)) col.AddView(ComMargemDeCima(c, LinhaDeLive(c, l, assistir, insignia), VaoDasLives));
            return;
        }
        float larguraDoCartao = (larguraDp - VaoDasLives * (colunas - 1)) / colunas;
        LinearLayout? linha = null;
        for (int i = 0; i < lives.Count; i++)
        {
            if (i % colunas == 0)
            {
                linha = Tema.Linha(c, GravityFlags.Top);
                linha.WeightSum = colunas;
                col.AddView(ComMargemDeCima(c, linha, i == 0 ? 8 : VaoDasLives));
            }
            var lp = Tema.Lp(0, Tema.Ajusta, 1);
            if (i % colunas > 0) lp.LeftMargin = Tema.Dp(c, VaoDasLives);
            linha!.AddView(CartaoDeLive(c, lives[i], assistir, insignia, forte && i == 0, larguraDoCartao), lp);
        }
    }

    /// <summary>A live grande: a miniatura em 16:9 no topo e, embaixo, quem é, o jogo e "Assistir". O cartão inteiro também assiste.</summary>
    static View CartaoDeLive(Context c, LiveDoGrupo daLista, Action<Member> assistir, Action<string, string?>? insignia, bool forte, float larguraDp)
    {
        var m = daLista.Pessoa;
        var live = m.Live!;
        var cartao = Tema.Coluna(c);
        cartao.Background = Tema.Tocavel(c, Tema.Cartao, Tema.RaioCartao);
        cartao.ClipToOutline = true;
        TornarLive(cartao, daLista, assistir);

        // a miniatura, com o selo AO VIVO, há quanto tempo e quantos assistem; a sombra de baixo deixa os dois legíveis numa imagem clara
        var quadro = QuadroDaLive(c, live.StreamId, 0, 56);
        var sombra = Tema.Coluna(c);
        sombra.AddView(new View(c), Tema.Lp(Tema.Cheio, 0, 2));
        sombra.AddView(new View(c) { Background = new GradientDrawable(GradientDrawable.Orientation.TopBottom!, new int[] { Color.Transparent.ToArgb(), Color.Argb(115, 0, 0, 0).ToArgb() }) },
            Tema.Lp(Tema.Cheio, 0, 1));
        quadro.AddView(sombra, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        int s = Tema.Dp(c, 10);
        quadro.AddView(Tema.Selo(c, "AO VIVO", Tema.AoVivo), Canto(GravityFlags.Top | GravityFlags.Left, s));
        if (Tema.AoVivoHa(live.SinceUnixMs) is { Length: > 0 } tempo) quadro.AddView(Chip(c, tempo), Canto(GravityFlags.Bottom | GravityFlags.Right, s));
        if (live.Watching > 0) quadro.AddView(Chip(c, live.Watching.ToString(), Resource.Drawable.ic_olho), Canto(GravityFlags.Bottom | GravityFlags.Left, s));
        cartao.AddView(quadro, Tema.Lp(Tema.Cheio, Tema.Ajusta));

        var info = Tema.Linha(c);
        int p = Tema.Dp(c, 12);
        info.SetPadding(p, p, p, p);
        var av = new Avatar(c);
        av.Mostrar(m.Id, m.Nick, Sessao.Avatar(m.Id), aoVivo: true);
        info.AddView(av, Tema.Lp(Tema.Dp(c, 44), Tema.Dp(c, 44)));
        var textos = Tema.Coluna(c);
        textos.SetPadding(p, 0, 0, 0);
        AdicionarNomeDaLive(c, textos, m, insignia, 18);
        textos.AddView(UmaLinha(Tema.Texto(c, live.Quality.Length > 0 ? $"{JogoDa(live)} · {live.Quality}" : JogoDa(live), 14, Tema.TextoApagado)));
        AdicionarGrupoDaLive(c, textos, daLista);
        info.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        cartao.AddView(info);

        var botao = BotaoAssistir(c, forte);
        botao.Click += (_, _) => EntrarNaLive(botao, m, assistir);
        // com a fonte grande ou num cartão estreito o botão tomaria o lugar do nome: desce para a linha de baixo, na largura toda
        if (c.Resources!.Configuration!.FontScale >= 1.3f || larguraDp < 300)
        {
            var lp = Tema.Lp(Tema.Cheio, Tema.Ajusta);
            lp.SetMargins(p, 0, p, p);
            cartao.AddView(botao, lp);
        }
        else
        {
            var lp = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
            lp.LeftMargin = Tema.Dp(c, 8);
            info.AddView(botao, lp);
        }
        return cartao;
    }

    /// <summary>As outras lives no celular: uma linha com a miniatura pequena à esquerda.</summary>
    static View LinhaDeLive(Context c, LiveDoGrupo daLista, Action<Member> assistir, Action<string, string?>? insignia)
    {
        var m = daLista.Pessoa;
        var live = m.Live!;
        var linha = Tema.Linha(c);
        int p = Tema.Dp(c, 8);
        linha.SetPadding(p, p, p, p);
        linha.Background = Tema.Tocavel(c, Tema.Cartao, Tema.RaioCartao);
        TornarLive(linha, daLista, assistir);
        var quadro = QuadroDaLive(c, live.StreamId, 12, 32);
        quadro.AddView(Tema.Selo(c, "AO VIVO", Tema.AoVivo), Canto(GravityFlags.Top | GravityFlags.Left, Tema.Dp(c, 6)));
        linha.AddView(quadro, Tema.Lp(Tema.Dp(c, 136), Tema.Ajusta));
        var textos = Tema.Coluna(c);
        textos.SetPadding(Tema.Dp(c, 12), 0, 0, 0);
        AdicionarNomeDaLive(c, textos, m, insignia, 16);
        textos.AddView(UmaLinha(Tema.Texto(c, JogoDa(live), 14, Tema.TextoApagado)));
        string quando = string.Join(" · ", new[] { Tema.AoVivoHa(live.SinceUnixMs), live.Watching > 0 ? $"{live.Watching} assistindo" : "" }.Where(x => x.Length > 0));
        if (quando.Length > 0) textos.AddView(Tema.Texto(c, quando, 13, Tema.TextoApagado));
        AdicionarGrupoDaLive(c, textos, daLista);
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        return linha;
    }

    /// <summary>O que o cartão e a linha de uma live têm em comum: o toque assiste, e o leitor de tela lê um item só, com tudo.</summary>
    static void TornarLive(View v, LiveDoGrupo daLista, Action<Member> assistir)
    {
        var m = daLista.Pessoa;
        var live = m.Live!;
        v.Clickable = true;
        v.Focusable = true;
        string tempo = Tema.AoVivoHa(live.SinceUnixMs);
        v.ContentDescription = string.Join(", ", new[]
        {
            $"Assistir {m.Nick}", JogoDa(live), live.Quality, tempo.Length > 0 ? $"ao vivo {tempo}" : "ao vivo",
            live.Watching > 0 ? $"{live.Watching} assistindo" : "", OutroGrupo(daLista) is { } grupo ? $"no grupo {grupo}" : "",
        }.Where(x => x.Length > 0));
        Tema.Responder(v);
        v.Click += (_, _) => EntrarNaLive(v, m, assistir);
    }

    static void EntrarNaLive(View v, Member m, Action<Member> assistir)
    {
        Tema.Vibrar(v, confirmar: true);
        assistir(m);
    }

    /// <summary>O nome do grupo de uma live que não é do grupo aberto; nulo quando é dele (o nome já está no título).</summary>
    static string? OutroGrupo(LiveDoGrupo l) => l.GrupoId != Sessao.GrupoId && l.GrupoNome.Length > 0 ? l.GrupoNome : null;

    static void AdicionarGrupoDaLive(Context c, LinearLayout textos, LiveDoGrupo l)
    {
        if (OutroGrupo(l) is { } grupo) textos.AddView(UmaLinha(Tema.Texto(c, $"no grupo {grupo}", 13, Tema.DestaqueSuave, negrito: true)));
    }

    static string JogoDa(LiveInfo live) => live.Game.Length > 0 ? live.Game : "Transmitindo";

    /// <summary>A miniatura da live em 16:9; sem ela ainda, o gato apagado.</summary>
    static Proporcao QuadroDaLive(Context c, string streamId, float raioDp, int gatoDp)
    {
        var quadro = new Proporcao(c, 16, 9);
        quadro.Background = Tema.Forma(c, Tema.Campo, raioDp);
        quadro.ClipToOutline = true;
        if (Sessao.Miniatura(streamId) is { } mini)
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
            quadro.AddView(gato, new FrameLayout.LayoutParams(Tema.Dp(c, gatoDp), Tema.Dp(c, gatoDp), GravityFlags.Center));
        }
        return quadro;
    }

    /// <summary>A informação escura por cima da miniatura (há quanto tempo, quantos assistem).</summary>
    static View Chip(Context c, string texto, int? icone = null)
    {
        var chip = Tema.Linha(c);
        chip.SetPadding(Tema.Dp(c, 8), Tema.Dp(c, 2), Tema.Dp(c, 8), Tema.Dp(c, 2));
        chip.Background = Tema.Forma(c, Color.Argb(170, 0, 0, 0), 40);
        if (icone is { } i) chip.AddView(Tema.Icone(c, i, Color.White, 14));
        var t = Tema.Texto(c, texto, 12, Color.White, negrito: true);
        if (icone != null) t.SetPadding(Tema.Dp(c, 4), 0, 0, 0);
        chip.AddView(t);
        return chip;
    }

    static void AdicionarNomeDaLive(Context c, LinearLayout textos, Member m, Action<string, string?>? insignia, float sp)
    {
        var nome = UmaLinha(Tema.Texto(c, m.Nick, sp, negrito: true));
        if (insignia != null) NomeEnfeitado.Aplicar(nome, m.Visual?.Cor, m.Visual?.Estilo);
        if (insignia != null && m.Visual?.Insignia is { } ins)
        {
            var rosto = RostoDaInsignia.Tocavel(c, ins, m.Visual.NivelDaMoldura, m.Id, 30, $"Ver insígnia de {m.Nick}", insignia);   // área de 44 dp: o toque nela não dispara o assistir
            var lp = Tema.Lp(Tema.Cheio, Tema.Ajusta);
            lp.TopMargin = lp.BottomMargin = -Tema.Dp(c, 6);   // a sobra da área de toque fica por cima das linhas vizinhas, que não são tocáveis
            textos.AddView(new NomeComRosto(c, nome, rosto, Tema.Dp(c, 44), Tema.Dp(c, 44)), lp);
        }
        else textos.AddView(nome);
    }

    static TextView UmaLinha(TextView t)
    {
        t.SetMaxLines(1);
        t.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        return t;
    }

    /// <summary>
    /// 44 dp à vista num alvo de 48 dp. O leitor de tela não para nele: o cartão inteiro já é o "Assistir".
    /// </summary>
    static TextView BotaoAssistir(Context c, bool forte)
    {
        var b = Tema.Botao(c, "Assistir", principal: forte);
        int folga = Tema.Dp(c, 2);
        b.Background = new InsetDrawable(forte ? Tema.FundoPrincipal(c, Tema.RaioBotao) : Tema.Tocavel(c, Tema.Neutro, Tema.RaioBotao), 0, folga, 0, folga);
        b.SetMinHeight(Tema.Dp(c, 48));
        b.SetPadding(Tema.Dp(c, 16), 0, Tema.Dp(c, 16), 0);   // depois do fundo: o recuo dele trocaria o respiro do texto
        b.Focusable = false;
        b.ImportantForAccessibility = ImportantForAccessibility.No;
        return b;
    }

    /// <summary>Ninguém ao vivo: a Mumu dormindo sobre um tapete, sem caixa, texto de explicação nem botão. <paramref name="procurando"/>: ainda falta ver um grupo.</summary>
    static View NinguemAoVivo(Context c, bool procurando)
    {
        var col = Tema.Coluna(c);
        col.SetGravity(GravityFlags.CenterHorizontal);
        col.SetPadding(0, Tema.Dp(c, 16), 0, Tema.Dp(c, 8));
        // deitado sobra pouca altura: a imagem encolhe para o resto aparecer sem rolar
        int lado = c.Resources!.Configuration!.ScreenHeightDp < 500 ? 120 : 200;
        var cena = new FrameLayout(c);
        var tapete = new GradientDrawable();
        tapete.SetShape(ShapeType.Oval);
        var cor = Tema.Selecionado;
        tapete.SetColor(Color.Argb(170, cor.R, cor.G, cor.B));
        tapete.SetStroke(Tema.Dp(c, 1), Tema.BordaForte, Tema.Dp(c, 5), Tema.Dp(c, 4));
        // o desenho termina a ~7/8 da altura da imagem: o tapete fica por baixo dele
        cena.AddView(new View(c) { Background = tapete },
            new FrameLayout.LayoutParams(Tema.Dp(c, lado * 1.1f), Tema.Dp(c, lado * 0.24f), GravityFlags.Top | GravityFlags.CenterHorizontal) { TopMargin = Tema.Dp(c, lado * 0.74f) });
        var img = new ImageView(c);
        img.SetImageResource(ArteDoTema.Para(c, Resource.Drawable.mumu_dormindo));
        img.SetScaleType(ImageView.ScaleType.FitCenter);
        cena.AddView(img, new FrameLayout.LayoutParams(Tema.Dp(c, lado), Tema.Dp(c, lado), GravityFlags.Top | GravityFlags.CenterHorizontal));
        col.AddView(cena, Tema.Lp(Tema.Dp(c, lado * 1.1f), Tema.Dp(c, lado)));
        var titulo = Tema.Texto(c, procurando ? "Procurando lives…" : ServicoTransmissao.AoVivo ? "Mais ninguém está transmitindo" : "Ninguém está transmitindo", 18, negrito: true);
        titulo.Gravity = GravityFlags.Center;
        titulo.SetPadding(0, Tema.Dp(c, 12), 0, 0);
        col.AddView(titulo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        return col;
    }

    // ------------------------------------------------------------------------------------------------ pessoas

    /// <summary>
    /// Quem está na sala (quem está ao vivo primeiro, com o anel vermelho) e, no fim, "Convidar". Em fila que rola de lado ou, no painel da tela larga, em
    /// grade que quebra linha.
    /// </summary>
    static void AdicionarAmigos(Context c, LinearLayout col, GroupRoom sala, Action<Member> assistir, Action convidar, Action<Member>? enviarArquivo, Action<string, string?>? insignia, bool emGrade)
    {
        var itens = sala.Friends.OrderByDescending(f => f.Live != null).ThenBy(f => f.Nick, StringComparer.CurrentCultureIgnoreCase)
            .Select(f => AmigoNaFileira(c, f, assistir, enviarArquivo, insignia)).Append(BotaoConvidar(c, convidar)).ToList();
        col.AddView(TituloDeSecao(c, "Na sala"));
        LinearLayout? linha = null;
        if (emGrade)
        {
            for (int i = 0; i < itens.Count; i++)
            {
                if (i % AmigosPorLinhaNoPainel == 0)
                {
                    linha = Tema.Linha(c, GravityFlags.Top);
                    linha.WeightSum = AmigosPorLinhaNoPainel;
                    col.AddView(linha, Tema.Lp(Tema.Cheio, Tema.Ajusta));
                }
                linha!.AddView(itens[i], Tema.Lp(0, Tema.Ajusta, 1));
            }
            return;
        }
        linha = Tema.Linha(c, GravityFlags.Top);
        foreach (var item in itens) linha.AddView(item);
        // a fila vai de ponta a ponta (margem negativa) e a margem da tela fica por dentro da rolagem: sem corte seco no meio de um avatar
        int m = Margem(c), beira = m - Tema.Dp(c, 8);
        var rolagem = new HorizontalScrollView(c) { HorizontalScrollBarEnabled = false };
        rolagem.SetClipToPadding(false);
        rolagem.SetPadding(beira, 0, beira, 0);
        rolagem.AddView(linha);
        var lp = Tema.Lp(Tema.Cheio, Tema.Ajusta);
        lp.LeftMargin = lp.RightMargin = -m;
        col.AddView(rolagem, lp);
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
        item.Click += (_, _) => { if (aoVivo) EntrarNaLive(item, m, assistir); else enviarArquivo!(m); };
        return item;
    }

    /// <summary>
    /// O cartão da própria pessoa: avatar, nome na cor dela com o rosto da insígnia ao lado, "Nível 7" com a barra e "28/72 XP", e à direita a insígnia em uso em miniatura (5:7).
    /// Tocar na miniatura ou no rosto abre a insígnia; no resto, o fichário. Sem insígnia em uso, a miniatura vira um espaço tracejado com "+" que abre o fichário. Nada anima.
    /// Costurado por dentro: é o colecionável do Início.
    /// </summary>
    static View CartaoDaPessoa(Context c, FicharioDaConta f, Action? abrirFichario, Action<string, string?> abrirInsignia)
    {
        var cartao = Tema.Linha(c);
        cartao.SetPadding(Tema.Dp(c, 14), Tema.Dp(c, 14), Tema.Dp(c, 14), Tema.Dp(c, 14));
        var linha = Tema.BordaForte;
        cartao.Background = new RippleDrawable(Android.Content.Res.ColorStateList.ValueOf(Tema.Atual.Brilho),
            Tema.Costurado(c, Tema.Forma(c, Tema.Cartao, Tema.RaioCartao, Tema.Borda), Tema.RaioCartao, Color.Argb(120, linha.R, linha.G, linha.B), 5),
            Tema.Forma(c, Color.White, Tema.RaioCartao));
        cartao.Clickable = true;
        cartao.Focusable = true;
        cartao.ContentDescription = "Seu fichário de insígnias";
        Tema.Responder(cartao);
        cartao.Click += (_, _) => abrirFichario?.Invoke();

        var av = new Avatar(c);
        string conta = Sessao.Conta.ContaId ?? "eu";
        av.Mostrar(conta, Sessao.Apelido, Sessao.Avatar(conta));
        av.ImportantForAccessibility = ImportantForAccessibility.No;
        cartao.AddView(av, Tema.Lp(Tema.Dp(c, 56), Tema.Dp(c, 56)));

        var textos = Tema.Coluna(c);
        textos.SetPadding(Tema.Dp(c, 14), 0, Tema.Dp(c, 12), 0);
        var nome = UmaLinha(Tema.Texto(c, Sessao.Apelido, 18, negrito: true));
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
            img.Background = Tema.Forma(c, Tema.Campo, Tema.RaioPeca);
            img.ClipToOutline = true;
            img.Clickable = true;
            img.ContentDescription = "Ver sua insígnia";
            img.Click += (_, _) => abrirInsignia(uso, null);
            FicharioDoApp.Mostrar(img, uso, f, Tema.Dp(c, 60), comMoldura: true);
            return img;
        }
        var vazio = new FrameLayout(c);
        var tracejado = new GradientDrawable();
        tracejado.SetColor(Color.Transparent);
        tracejado.SetCornerRadius(Tema.Dp(c, Tema.RaioPeca));
        tracejado.SetStroke(Tema.Dp(c, 1.5f), Tema.BordaForte, Tema.Dp(c, 5), Tema.Dp(c, 4));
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
    /// Um amigo da fileira com o visual: avatar de 56 dp num lugar de 92 dp, o rosto da insígnia com a moldura no canto de baixo à direita (40 dp, área de toque de 48 dp que abre a insígnia),
    /// o ponto de online no canto de baixo à esquerda quando há insígnia, o nome na cor dele e, se o servidor mandou, "Nível 7" pequeno embaixo.
    /// </summary>
    static LinearLayout ItemDoAmigoComVisual(Context c, View avatar, Member m, Color? ponto, Action<string, string?> abrirInsignia)
    {
        var vis = m.Visual;
        var item = Tema.Coluna(c);
        item.SetGravity(GravityFlags.CenterHorizontal);
        item.SetPadding(0, Tema.Dp(c, 4), 0, Tema.Dp(c, 4));
        item.Background = Tema.Tocavel(c, Color.Transparent, Tema.RaioBotao);
        var quadro = new FrameLayout(c);
        quadro.AddView(avatar, new FrameLayout.LayoutParams(Tema.Dp(c, 56), Tema.Dp(c, 56), GravityFlags.Left | GravityFlags.Top) { LeftMargin = Tema.Dp(c, 18) });
        bool temInsignia = vis?.Insignia != null;
        if (vis?.Insignia is { } ins)
            quadro.AddView(RostoDaInsignia.Tocavel(c, ins, vis.NivelDaMoldura, m.Id, 40, $"Ver insígnia de {m.Nick}", abrirInsignia),
                new FrameLayout.LayoutParams(Tema.Dp(c, 48), Tema.Dp(c, 48), GravityFlags.Bottom | GravityFlags.Right));
        if (ponto is { } cor)
            quadro.AddView(new View(c) { Background = Tema.Forma(c, cor, 8, Tema.Fundo) },
                new FrameLayout.LayoutParams(Tema.Dp(c, 15), Tema.Dp(c, 15), GravityFlags.Left | GravityFlags.Top)
                { LeftMargin = Tema.Dp(c, temInsignia ? 18 : 59), TopMargin = Tema.Dp(c, 42) });   // sem insígnia, o canto de baixo à direita do avatar, como sempre
        item.AddView(quadro, Tema.Lp(Tema.Dp(c, 92), Tema.Dp(c, 62)));
        var t = UmaLinha(Tema.Texto(c, m.Nick, 13, Tema.TextoApagado));
        t.Gravity = GravityFlags.Center;
        t.SetPadding(Tema.Dp(c, 2), Tema.Dp(c, 2), Tema.Dp(c, 2), 0);
        NomeEnfeitado.Aplicar(t, vis?.Cor, vis?.Estilo);
        item.AddView(t, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        if (vis?.NivelConta is { } nc)
        {
            var n = Tema.Texto(c, $"Nível {nc}", 12, Tema.TextoApagado);
            n.Gravity = GravityFlags.Center;
            item.AddView(n, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        }
        item.LayoutParameters = Tema.Lp(Tema.Dp(c, 92), Tema.Ajusta);
        return item;
    }

    static View BotaoConvidar(Context c, Action convidar)
    {
        var mais = new FrameLayout(c) { Background = Tema.Forma(c, Tema.Selecionado, 28) };
        mais.AddView(Tema.Icone(c, Resource.Drawable.ic_criar_grupo, Tema.DestaqueSuave), new FrameLayout.LayoutParams(Tema.Dp(c, 24), Tema.Dp(c, 24), GravityFlags.Center));
        var item = ItemDaFileira(c, mais, "Convidar", null);
        item.Clickable = true;
        item.ContentDescription = "Convidar para o grupo";
        item.Click += (_, _) => convidar();
        return item;
    }

    /// <summary>Um lugar da fileira: o círculo de 56 dp (com o ponto de online, se houver) e o nome embaixo.</summary>
    static LinearLayout ItemDaFileira(Context c, View circulo, string nome, Color? ponto)
    {
        var item = Tema.Coluna(c);
        item.SetGravity(GravityFlags.CenterHorizontal);
        item.SetPadding(0, Tema.Dp(c, 4), 0, Tema.Dp(c, 4));
        item.Background = Tema.Tocavel(c, Color.Transparent, Tema.RaioBotao);
        var quadro = new FrameLayout(c);
        quadro.AddView(circulo, new FrameLayout.LayoutParams(Tema.Dp(c, 56), Tema.Dp(c, 56)));
        if (ponto is { } cor)
            quadro.AddView(new View(c) { Background = Tema.Forma(c, cor, 8, Tema.Fundo) },
                new FrameLayout.LayoutParams(Tema.Dp(c, 15), Tema.Dp(c, 15), GravityFlags.Bottom | GravityFlags.Right));
        item.AddView(quadro, Tema.Lp(Tema.Dp(c, 56), Tema.Dp(c, 56)));
        var t = UmaLinha(Tema.Texto(c, nome, 13, Tema.TextoApagado));
        t.Gravity = GravityFlags.Center;
        t.SetPadding(Tema.Dp(c, 2), Tema.Dp(c, 6), Tema.Dp(c, 2), 0);
        item.AddView(t, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        item.LayoutParameters = Tema.Lp(Tema.Dp(c, 80), Tema.Ajusta);
        return item;
    }

    // ------------------------------------------------------------------------------------------------ transmitir

    /// <summary>
    /// O "Transmitir" fixo embaixo à direita, perto do polegar. Com uma live na tela o botão forte é o "Assistir", e este fica em tom de apoio; sem live, o
    /// forte é ele. Nulo quando não é para aparecer: já transmitindo, sem sala ou com atualização obrigatória.
    /// </summary>
    public static View? BotaoTransmitir(Context c, Action transmitir)
    {
        if (Sessao.Sala is not { } sala || ServicoTransmissao.AoVivo || Atualizacao.BloqueiaSala) return null;
        bool preparando = ServicoTransmissao.Preparando;
        bool pode = sala.Connected && !preparando;
        bool apoio = Sessao.Lives.Count > 0;
        // esperando a sala, apaga só o texto: o botão flutua por cima da lista, e transparente deixaria o que está atrás vazar
        var cor = !pode ? Tema.TextoApagado : apoio ? Tema.CorTexto : Color.White;
        var b = Tema.Linha(c, GravityFlags.Center);
        b.SetMinimumHeight(Tema.Dp(c, 56));
        // com lives numa tela baixa (ou com a letra grande) o rótulo taparia o nome de uma delas: fica só o ícone
        var tela = c.Resources!.Configuration!;
        bool soIcone = apoio && !preparando && (tela.ScreenHeightDp < 700 || tela.FontScale >= 1.3f);
        b.SetMinimumWidth(Tema.Dp(c, 56));
        b.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 8), Tema.Dp(c, soIcone ? 16 : 20), Tema.Dp(c, 8));
        b.Background = apoio || !pode ? Tema.Tocavel(c, Tema.Selecionado, 18, Tema.BordaForte) : Tema.FundoPrincipal(c, 18);
        b.Elevation = Tema.Dp(c, 6);
        b.AddView(Tema.Icone(c, Resource.Drawable.ic_ao_vivo, cor));
        var t = Tema.Texto(c, preparando ? "Abrindo…" : "Transmitir", 16, cor, negrito: true);
        t.SetPadding(Tema.Dp(c, 8), 0, 0, 0);
        if (!soIcone) b.AddView(t);
        b.ContentDescription = preparando ? "Abrindo a transmissão" : "Transmitir a tela";
        b.Clickable = true;
        b.Focusable = true;
        b.Enabled = pode;
        Tema.Responder(b);
        b.Click += (_, _) => transmitir();
        return b;
    }

    static View CartaoAoVivo(Context c, Action parar)
    {
        var k = Tema.Coluna(c);
        k.Background = Tema.Forma(c, Tema.Cartao, Tema.RaioCartao, Tema.AoVivo);
        k.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 14), Tema.Dp(c, 16), Tema.Dp(c, 14));
        var topo = Tema.Linha(c);
        topo.AddView(Tema.Selo(c, "AO VIVO", Tema.AoVivo));
        var titulo = Tema.Titulo(Tema.Texto(c, "Você está transmitindo", 16, negrito: true));
        titulo.SetPadding(Tema.Dp(c, 10), 0, 0, 0);
        topo.AddView(titulo);
        k.AddView(topo);
        if (ServicoTransmissao.Grupo is { Length: > 0 } grupo) k.AddView(UmaLinha(Tema.Texto(c, $"no grupo {grupo}", 14, Tema.DestaqueSuave, negrito: true)));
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
        return ComMargemDeCima(c, k, 12);
    }
}
