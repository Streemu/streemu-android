using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Transmissao;
using Streemu.Proto.Ui;
using Logcat = Android.Util.Log;

namespace Streemu.Proto;

/// <summary>
/// A tela com conta: a barra de cima, a navegação entre as abas e o que as abas pedem à tela (assistir, trocar o nome, sair).
/// </summary>
public partial class MainActivity
{
    // ================================================================================================ Início

    void MontarInicio()
    {
        bool larga = Tema.LarguraDp(this) >= 600;
        // o fundo pinta a cor das barras por trás da navegação; o conteúdo e a barra de cima são transparentes sobre ele
        _raiz.Background = new FundoDaSala(_raiz, larga ? FaixaDaNavegacao.AEsquerda : FaixaDaNavegacao.Embaixo);
        _conteudo = new FrameLayout(this);
        var coluna = Tema.Coluna(this);
        _barraDeCima = BarraDeCima();
        coluna.AddView(_barraDeCima, Tema.Lp(Tema.Cheio, Tema.Ajusta));
        coluna.AddView(_conteudo, Tema.Lp(Tema.Cheio, 0, 1));
        if (larga)
        {
            var linha = Tema.Linha(this, GravityFlags.Top);
            linha.AddView(Navegacao(vertical: true), Tema.Lp(Tema.Dp(this, FundoDaSala.LarguraDaColuna), Tema.Cheio));
            linha.AddView(coluna, Tema.Lp(0, Tema.Cheio, 1));
            _raiz.AddView(linha);
        }
        else
        {
            coluna.AddView(Navegacao(vertical: false), Tema.Lp(Tema.Cheio, Tema.Dp(this, 72)));
            _raiz.AddView(coluna);
        }
        MostrarAba();
        AoEntrarNaAba(_aba);
    }

    /// <summary>
    /// O que cada aba pede ao entrar (não a cada redesenho, que acontece a cada mudança da sala): o Início, as miniaturas das lives; Grupos, o papel e
    /// o tamanho de cada grupo, que o servidor só sabe perguntando a cada sala.
    /// </summary>
    void AoEntrarNaAba(Aba aba)
    {
        Sessao.PedirMiniaturas(aba == Aba.Inicio);
        if (aba == Aba.Grupos) Sessao.PedirDetalhesDosGrupos();
        if (aba == Aba.Inicio) PedirOFicharioDoInicio();   // o Início precisa saber se a conta está liberada para mostrar nível e insígnias
        if (aba == Aba.Mais) PrepararFichario();   // o nível e a insígnia em uso (um pedido por minuto, e nenhum durante a transmissão)
    }

    View _barraDeCima = null!, _seletorDeGrupo = null!;
    TextView _tituloDaBarra = null!, _emblema = null!, _nomeDoGrupo = null!, _estadoDoGrupo = null!;

    /// <summary>
    /// A barra de cima, sem cor própria: no Início, o grupo aberto (o título e o seletor, com o estado da sala embaixo); nas outras abas, o nome da aba.
    /// À direita, você. O <see cref="AtualizarBarra"/> preenche, sem remontar.
    /// </summary>
    View BarraDeCima()
    {
        var barra = Tema.Linha(this);
        barra.SetMinimumHeight(Tema.Dp(this, 64));   // mínima: com a fonte grande a barra cresce
        int margem = Tema.Dp(this, Tema.LarguraDp(this) >= 600 ? 24 : 16), respiro = Tema.Dp(this, 4);
        barra.SetPadding(margem - respiro, respiro, Tema.Dp(this, 8), respiro);
        var meio = new FrameLayout(this);
        _seletorDeGrupo = SeletorDeGrupo();
        meio.AddView(_seletorDeGrupo, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.CenterVertical));
        _tituloDaBarra = Tema.Titulo(Tema.Texto(this, "", 22, negrito: true));
        _tituloDaBarra.SetMaxLines(1);
        _tituloDaBarra.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _tituloDaBarra.SetPadding(respiro, 0, 0, 0);
        meio.AddView(_tituloDaBarra, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.CenterVertical));
        barra.AddView(meio, Tema.Lp(0, Tema.Ajusta, 1));
        barra.AddView(AvatarDaBarra(), Tema.Lp(Tema.Dp(this, 48), Tema.Dp(this, 48)));
        return barra;
    }

    /// <summary>O emblema do grupo, o nome com a setinha e o estado da sala; o bloco todo abre a folha "Trocar de grupo".</summary>
    View SeletorDeGrupo()
    {
        var s = Tema.Linha(this);
        s.SetMinimumHeight(Tema.Dp(this, 48));
        int respiro = Tema.Dp(this, 4);
        s.SetPadding(respiro, respiro, Tema.Dp(this, 8), respiro);
        s.Background = Tema.Tocavel(this, Color.Transparent, Tema.RaioBotao);
        s.Clickable = true;
        s.Focusable = true;
        s.Click += (_, _) => EscolherGrupo();
        _emblema = Tema.Texto(this, "", 16, Color.White, negrito: true);
        _emblema.SetTextSize(Android.Util.ComplexUnitType.Dip, 16);   // o quadro não cresce com a fonte
        _emblema.Gravity = GravityFlags.Center;
        s.AddView(_emblema, Tema.Lp(Tema.Dp(this, 40), Tema.Dp(this, 40)));
        var textos = Tema.Coluna(this);
        textos.SetPadding(Tema.Dp(this, 10), 0, 0, 0);
        _nomeDoGrupo = Tema.Texto(this, "", 20, negrito: true);
        _nomeDoGrupo.SetMaxLines(1);
        _nomeDoGrupo.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        // o NomeComRosto dá primeiro o lugar da setinha, e o nome fica com o que sobra (reticências)
        textos.AddView(new NomeComRosto(this, _nomeDoGrupo, Tema.Icone(this, Resource.Drawable.ic_abrir, Tema.TextoApagado, 20), Tema.Dp(this, 20), Tema.Dp(this, 20)), Tema.Lp(Tema.Ajusta, Tema.Ajusta));
        _estadoDoGrupo = Tema.Texto(this, "", 13, Tema.TextoApagado);
        _estadoDoGrupo.SetMaxLines(1);
        _estadoDoGrupo.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        // as duas linhas ajustadas ao texto: com a largura do pai (o padrão da coluna), uma sairia cortada na largura da outra ou do texto anterior
        textos.AddView(_estadoDoGrupo, Tema.Lp(Tema.Ajusta, Tema.Ajusta));
        s.AddView(textos);
        return s;
    }

    /// <summary>Você, no canto da barra: um toque abre a aba Mais, onde ficam o seu nome e a conta.</summary>
    View AvatarDaBarra()
    {
        var toque = new FrameLayout(this) { Clickable = true, ContentDescription = "Você e a conta" };
        toque.Background = Tema.Tocavel(this, Color.Transparent, 24);
        _eu = new Avatar(this);
        toque.AddView(_eu, new FrameLayout.LayoutParams(Tema.Dp(this, 36), Tema.Dp(this, 36), GravityFlags.Center));
        toque.Click += (_, _) =>
        {
            if (_aba != Aba.Mais) Tema.Vibrar(toque);
            EsquecerSubtela(); _aba = Aba.Mais; MostrarAba(); AoEntrarNaAba(Aba.Mais);
        };
        return toque;
    }

    /// <summary>Com uma subtela aberta a barra some: a subtela tem o próprio título, com voltar.</summary>
    void AtualizarBarra()
    {
        _barraDeCima.Visibility = _subtela == Subtela.Nenhuma ? ViewStates.Visible : ViewStates.Gone;
        string conta = Sessao.Conta.ContaId ?? "eu";
        _eu.Mostrar(conta, Sessao.Apelido, Sessao.Avatar(conta));

        bool comSeletor = _aba == Aba.Inicio && Sessao.Conta.Grupos.Count > 0;
        _seletorDeGrupo.Visibility = comSeletor ? ViewStates.Visible : ViewStates.Gone;
        _tituloDaBarra.Visibility = comSeletor ? ViewStates.Gone : ViewStates.Visible;
        if (!comSeletor)
        {
            _tituloDaBarra.Text = _aba == Aba.Inicio ? "Streemu" : ItensDaNavegacao.First(i => i.Aba == _aba).Nome;
            return;
        }
        string nome = Sessao.NomeDoGrupo is { Length: > 0 } n ? n : "Sem grupo";
        var (estado, cor) = EstadoDaSala();
        _nomeDoGrupo.Text = nome;
        _emblema.Text = Iniciais(nome);
        _emblema.Background = Tema.Forma(this, Tema.CorDe(Sessao.GrupoId ?? nome), 12);
        _estadoDoGrupo.Text = estado;
        _estadoDoGrupo.SetTextColor(cor);
        _seletorDeGrupo.ContentDescription = $"Grupo {nome}, {estado}. Trocar de grupo";
    }

    /// <summary>A linha embaixo do nome do grupo: quem está na sala além de você, ou por que ainda não dá para saber.</summary>
    static (string Texto, Color Cor) EstadoDaSala()
    {
        if (Atualizacao.BloqueiaSala) return ("Atualização necessária", Tema.Aviso);
        if (Sessao.SalaAcabou) return ("Sem acesso ao grupo", Tema.Aviso);
        if (Sessao.Sala is not { Connected: true } sala) return ("Conectando…", Tema.Aviso);
        var amigos = sala.Friends.ToList();
        if (amigos.Count == 0) return ("Só você por aqui", Tema.TextoApagado);
        return ($"{amigos.Count} online", Tema.TextoApagado);   // sem contar lives: o Início mostra as de todos os grupos
    }

    /// <summary>As iniciais das duas primeiras palavras ("Turma do Fundão" = "TD"); sem letra nenhuma (só emoji), o primeiro sinal do nome.</summary>
    static string Iniciais(string nome)
    {
        var letras = nome.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => char.IsLetterOrDigit(p, 0))
            .Take(2).Select(p => System.Globalization.StringInfo.GetNextTextElement(p)).ToList();
        return letras.Count > 0 ? string.Concat(letras).ToUpper() : System.Globalization.StringInfo.GetNextTextElement(nome);
    }

    /// <summary>"Convidar" do Início: o link do grupo aberto agora (o mesmo de "Convidar" na aba Grupos).</summary>
    void ConvidarParaOGrupo()
    {
        if (Sessao.Conta.Grupos.FirstOrDefault(g => g.Id == Sessao.GrupoId) is { } grupo) Convites.Convidar(this, grupo);
    }

    /// <summary>A folha "Trocar de grupo": um item por grupo da conta, com o visto no aberto.</summary>
    void EscolherGrupo()
    {
        if (Atualizacao.BloqueiaSala) { MostrarAtualizacao(); return; }
        var gs = Sessao.Conta.Grupos;
        if (gs.Count == 0) return;
        var acoes = gs.Select(g => new AcaoDaFolha(Resource.Drawable.ic_grupo, g.Nome, () => Sessao.AbrirSala(g.Id), Marcada: g.Id == Sessao.GrupoId)).ToList();
        FolhaDeAcoes.Mostrar(this, "Trocar de grupo", acoes);
    }

    static readonly (Aba Aba, int Icone, string Nome)[] ItensDaNavegacao =
    {
        (Aba.Inicio, Resource.Drawable.ic_inicio, "Início"), (Aba.Grupos, Resource.Drawable.ic_grupo, "Grupos"),
        (Aba.Cinema, Resource.Drawable.ic_cinema, "Cinema"), (Aba.Arquivos, Resource.Drawable.ic_arquivos, "Arquivos"),
        (Aba.Mais, Resource.Drawable.ic_mais, "Mais"),
    };

    const string ChaveDaAba = "aba_nome";

    /// <summary>"Não lançado" só aparece nas Novidades do build de teste: no publicado, quem entrega já renomeou a seção para a versão.</summary>
#if DEBUG
    const bool MostrarNaoLancado = true;
#else
    const bool MostrarNaoLancado = false;
#endif
    Avatar _eu = null!;

    /// <summary>
    /// A aba guardada ao girar a tela ou ao voltar pelo Recentes. Guardada pelo nome: o número do 0.1.6 ("aba", 2 = Conta) cairia em Cinema.
    /// Nome ausente ou desconhecido abre o Início. Ex.: <c>_aba = AbaSalva(savedInstanceState);</c>
    /// </summary>
    static Aba AbaSalva(Bundle? estado)
    {
        string? nome = estado?.GetString(ChaveDaAba);
        // Enum.TryParse aceitaria "2" como número; só nomes conhecidos valem
        return nome != null && Enum.GetNames<Aba>().Contains(nome) ? Enum.Parse<Aba>(nome) : Aba.Inicio;
    }

    View Navegacao(bool vertical)
    {
        var nav = vertical ? Tema.Coluna(this) : Tema.Linha(this);
        nav.SetBackgroundColor(Tema.Barra);
        nav.SetGravity(vertical ? GravityFlags.CenterHorizontal | GravityFlags.Top : GravityFlags.Center);
        if (vertical) nav.SetPadding(0, Tema.Dp(this, 12), 0, 0);
        foreach (var (aba, icone, nome) in ItensDaNavegacao)
        {
            var item = Tema.Coluna(this);
            item.SetGravity(GravityFlags.Center);
            item.Clickable = true;
            item.ContentDescription = nome;
            // o ícone da aba atual fica dentro de uma pílula: a convenção de navegação do Android
            var pilula = new FrameLayout(this);
            pilula.AddView(Tema.Icone(this, icone, Tema.TextoApagado), new FrameLayout.LayoutParams(Tema.Dp(this, 24), Tema.Dp(this, 24), GravityFlags.Center));
            item.AddView(pilula, Tema.Lp(Tema.Dp(this, 60), Tema.Dp(this, 32)));
            var rotulo = Tema.Texto(this, nome, 12, Tema.TextoApagado, negrito: true);
            // o rótulo cresce com a fonte só até 1,3×: mais que isso os cinco não cabem lado a lado
            rotulo.SetTextSize(Android.Util.ComplexUnitType.Dip, 12 * Math.Min(Resources!.Configuration!.FontScale, 1.3f));
            rotulo.SetMaxLines(1);
            var lpR = Tema.Lp(Tema.Ajusta, Tema.Ajusta);
            lpR.TopMargin = Tema.Dp(this, 4);
            item.AddView(rotulo, lpR);
            item.Background = Tema.Tocavel(this, Color.Transparent, 16);
            item.Click += (_, _) =>
            {
                if (_aba == aba && FecharSeAberta()) return;                   // tocar na aba de novo fecha a subtela aberta nela
                if (_aba == aba) { _telaAtual?.SmoothScrollTo(0, 0); return; }   // tocar na aba atual volta ao topo
                Tema.Vibrar(item);
                EsquecerSubtela();
                _aba = aba;
                MostrarAba();
                AoEntrarNaAba(aba);
            };
            nav.AddView(item, vertical ? Tema.Lp(Tema.Cheio, Tema.Dp(this, 64)) : Tema.Lp(0, Tema.Cheio, 1));
            _botoesNav.Add((aba, item));
        }
        if (!vertical) return nav;
        // deitado, um celular tem ~360 dp de altura útil: 5 itens de 64 dp cabem, e a rolagem segura telas ainda mais baixas (POCO X6 Pro, 2026-11-21)
        var rolagem = new ScrollView(this) { FillViewport = true, VerticalScrollBarEnabled = false };
        rolagem.SetBackgroundColor(Tema.Barra);
        rolagem.AddView(nav);
        return rolagem;
    }

    void MostrarAba()
    {
        OuvirArquivos();
        AtualizarBarra();
        OutrasVersoesDoApp.Conferir();   // spec 063: uma consulta por abertura (e quando a conta muda), em segundo plano
        _cartaoDasOutrasVersoes = null;
        foreach (var (aba, item) in _botoesNav)
        {
            bool atual = aba == _aba;
            var pilula = (FrameLayout)item.GetChildAt(0)!;
            pilula.Background = atual ? Tema.Forma(this, Tema.Selecionado, 16) : null;
            ((ImageView)pilula.GetChildAt(0)!).ImageTintList = Android.Content.Res.ColorStateList.ValueOf(atual ? Tema.DestaqueSuave : Tema.TextoApagado);
            ((TextView)item.GetChildAt(1)!).SetTextColor(atual ? Tema.CorTexto : Tema.TextoApagado);
            item.Selected = atual;
        }
        if (_telaAtual != null && _abaDaTela != _aba) Streemu.Proto.Avatares.RelogioDeAvatar.ParaTudo();   // trocou de aba: o GIF da aba anterior não anima escondido
        // o fichário web (MainActivity.FicharioWeb.cs) fica montado: recriar a WebView a cada mudança da sala piscaria a tela e perderia a folha aberta
        if (_subtela == Subtela.Fichario && MostrarFicharioNaWeb()) { _abaDaTela = _aba; _subtelaDaTela = _subtela; return; }
        if (_subtela != Subtela.Fichario) SoltarFicharioWeb();
        // a rolagem só fica na mesma tela: mesma aba e mesma subtela (abrir Novidades com Mais rolada abria Novidades no meio)
        int rolagem = _telaAtual != null && _abaDaTela == _aba && _subtelaDaTela == _subtela ? _telaAtual.ScrollY : 0;
        bool focoNosOutros = _abaDaTela == _aba && FocoNosOutrosAparelhos(_telaAtual);
        _conteudo.RemoveAllViews();
        _telaAtual = _aba switch
        {
            _ when _subtela == Subtela.Fichario => Telas.Fichario(this, FecharSubtela, _ficharioDe, _ficharioNick, AbrirCarta, PersonalizarOFichario, AbrirAtelie),   // vale em qualquer aba: o fichário de um amigo abre pelo Início e pelo Grupos
            _ when _subtela == Subtela.Atelie => TelaDoAtelie(),
            Aba.Inicio when _subtela == Subtela.Transmitir => Telas.Transmitir(this, FecharSubtela, EscolherQualidade, EscolherSom, ComecarTransmissao),
            Aba.Mais when _subtela == Subtela.Novidades => Telas.Novidades(this, FecharSubtela, Novidades.Ler(), Atualizacao.VersaoInstalada, MostrarNaoLancado),
            Aba.Inicio => Telas.Inicio(this, Assistir, () => Convites.PedirCriacao(this), () => Convites.PedirConvite(this),
                                       ServicoTransmissao.Parar, ConvidarParaOGrupo,
                                       EnvioArquivos.EnvioDeArquivos.Liberado ? EnviarArquivoPara : null, () => AbrirFichario(), AbrirInsigniaDe, CartaoDasOutrasVersoes),
            Aba.Grupos => Telas.Grupos(this, Assistir, () => Convites.PedirCriacao(this), () => Convites.PedirConvite(this),
                                      g => Convites.Convidar(this, g), g => Convites.ConfirmarSaidaDoGrupo(this, g), AbrirInsigniaDe),
            Aba.Cinema => Telas.Cinema(this, TenhoOArquivo, BaixarOFilme, AssistirBaixado, a => Filme.BaixarFilme.Parar(Streemu.Util.JsonSeguro.Texto(a["filme"]) ?? ""), AssistirPelaTransmissao, CriarSessao),
            Aba.Arquivos when EnvioArquivos.EnvioDeArquivos.Liberado => Telas.Arquivos(this, _estadoArquivos, AcoesArquivos(), EnvioArquivos.EnvioDeArquivos.Fluxo, AmigosOnline()),
            Aba.Arquivos => Telas.EmBreve(this, Resource.Drawable.mumu_dormindo, "Arquivos em breve", "Enviar fotos, vídeos e documentos direto para um amigo."),
            _ => Telas.Mais(this, TrocarApelido, ConfirmarSaida, () => AbrirSubtela(Subtela.Novidades), MenuDoAvatar, AbrirApoiar, () => AbrirFichario()),
        };
        _abaDaTela = _aba;
        _subtelaDaTela = _subtela;
        InserirConvite(_telaAtual);
        // o convite de apoio só se arma aqui, depois de o Início montado: o outro cartão espera
        if (_conviteArmado && _cartaoDasOutrasVersoes != null) _cartaoDasOutrasVersoes.Visibility = ViewStates.Gone;
        _botaoFixo = null;
        _conteudo.AddView(_telaAtual);
        // o "Transmitir" fica fixo por cima do Início, e o fim da lista ganha folga para não ficar embaixo dele
        if (_aba == Aba.Inicio && _subtela == Subtela.Nenhuma && Telas.BotaoTransmitir(this, AbrirTelaTransmitir) is { } transmitir)
        {
            int borda = Tema.Dp(this, 16);
            _conteudo.AddView(transmitir, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Bottom | GravityFlags.End) { MarginEnd = borda, BottomMargin = borda });
            _botaoFixo = transmitir;
            var lista = _telaAtual.GetChildAt(0)!;
            lista.SetPadding(lista.PaddingLeft, lista.PaddingTop, lista.PaddingRight, Tema.Dp(this, 96));
        }
        // o botão "Enviar arquivos" fica fixo no rodapé da aba Enviar, por cima do fim da rolagem (mockup do projeto)
        if (_aba == Aba.Arquivos && EnvioArquivos.EnvioDeArquivos.Liberado && EnvioArquivos.EnvioDeArquivos.Fluxo != null && !_estadoArquivos.NoHistorico)
            _conteudo.AddView(Telas.RodapeDeArquivos(this, _estadoArquivos, AcoesArquivos()), new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, Android.Views.GravityFlags.Bottom));
        // redesenho na mesma aba (chegou uma miniatura, alguém entrou): a rolagem fica onde estava
        if (rolagem > 0) { var t = _telaAtual; t.Post(() => t.ScrollTo(0, rolagem)); }
        if (_irParaOutrosAparelhos) RolarAteOutrosAparelhos(_telaAtual);
        else if (focoNosOutros) DevolverFocoAosOutrosAparelhos(_telaAtual);
    }

    void Assistir(Member m)
    {
        if (Atualizacao.BloqueiaSala) { MostrarAtualizacao(); return; }
        if (m.Live == null) return;
        AnotarEntradaNoPlayer();
        string? grupo = Sessao.Lives.FirstOrDefault(l => l.Pessoa.Id == m.Id)?.GrupoId;   // a live pode ser de um grupo que não é o aberto
        StartActivity(new Intent(this, typeof(PlayerActivity)).PutExtra("grupo", grupo)
            .PutExtra("conta", m.Id).PutExtra("apelido", m.Nick).PutExtra("sala", m.Live.StreamId)
            .PutExtra("jogo", m.Live.Game).PutExtra("qualidade", m.Live.Quality).PutExtra("desde", m.Live.SinceUnixMs));
    }

    /// <summary>"Mudar nome da conta" (aba Mais): grava pelo servidor, e a troca vale em todos os aparelhos.</summary>
    void TrocarApelido() => PedirNome("Mudar nome da conta", "É como os amigos veem você em todos os aparelhos.", Sessao.Apelido);

    /// <summary>Conta sem nome depois do renovar: o diálogo "Escolha seu nome", uma vez só.</summary>
    void OferecerNomeSeFaltar()
    {
        if (_dialogoNome || !Sessao.PrecisaEscolherNome) return;
        Sessao.NomeOferecido();
        PedirNome("Escolha seu nome", "É como os amigos veem você em todos os aparelhos.", Sessao.SugestaoDeNome);
    }

    bool _dialogoNome;

    void PedirNome(string titulo, string texto, string inicial)
    {
        _dialogoNome = true;
        CaixaDeTexto.Mostrar(this, titulo, texto, inicial, ContaLeve.NomeMaximo, SalvarNome, () => _dialogoNome = false);
    }

    /// <summary>
    /// O "Salvar" da caixa de nome. Devolve null se deu certo (a caixa fecha) ou a frase de erro: com erro ou sem rede a caixa fica aberta e o texto digitado
    /// não se perde.
    /// </summary>
    async Task<string?> SalvarNome(string digitado)
    {
        var nome = digitado.Trim();
        if (nome.Length == 0) return "Escreva um nome.";
        if (nome == Sessao.Conta.Nome) return null;
        var (ok, aviso) = await Sessao.Conta.MudarNomeAsync(nome);
        if (!ok) return aviso ?? "Não deu certo. Tente de novo.";
        Toast.MakeText(this, "Seu nome agora é " + (Sessao.Conta.Nome ?? nome) + ".", ToastLength.Short)?.Show();
        return null;
    }

    void ConfirmarSaida()
    {
        CaixaDoApp.Confirmar(this, "Sair da conta?", "Este celular deixa de ser um dispositivo da sua conta Streemu. Para voltar, é só entrar de novo.",
            "Sair", () => _ = Sessao.SairDaContaAsync(), perigosa: true);
    }
}
