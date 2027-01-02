using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Streemu.Net;

namespace Streemu.Proto.Ui;

/// <summary>
/// A aba Mais (spec 002): você, o diagnóstico, sobre (a versão e procurar atualização) e sair. Era a aba Conta até o plano 002.
/// </summary>
static partial class Telas
{
    // ================================================================================================ Mais

    /// <summary>Monta a aba Mais. Ex.: <c>Telas.Mais(this, TrocarApelido, ConfirmarSaida, AbrirNovidades)</c></summary>
    public static ScrollView Mais(Context c, Action trocarApelido, Action sair, Action abrirNovidades, Action abrirMenuDoAvatar, Action apoiar, Action abrirFichario)
    {
        var col = Tema.Coluna(c);
        int m = Margem(c);
        col.SetPadding(m, 0, m, m);
        // em tela larga a coluna fica com largura de leitura, centralizada
        var envelope = Tema.Coluna(c);
        envelope.SetGravity(GravityFlags.CenterHorizontal);
        envelope.AddView(col, new LinearLayout.LayoutParams(Math.Min(Tema.Dp(c, 640), c.Resources!.DisplayMetrics!.WidthPixels), Tema.Ajusta));
        col.AddView(TituloDeSecao(c, "Você"));
        col.AddView(CartaoDoNome(c, trocarApelido, abrirMenuDoAvatar));
        col.AddView(CartaoDoApoio(c, apoiar));
        // o nível já está no cartão do Início: aqui só o atalho para o fichário, e só para a conta liberada (insignias07, a mesma chave do Windows)
        if (Streemu.Proto.Insignias.FicharioDoApp.Meu is { Liberada: true })
        {
            var atalho = Cartao(c);
            atalho.AddView(LinhaComSeta(c, "Fichário de insígnias", abrirFichario));
            col.AddView(ComMargemDeCima(c, atalho, 12));
        }
        var novidades = Cartao(c);
        novidades.AddView(LinhaComSeta(c, "Novidades de cada versão", abrirNovidades));
        col.AddView(ComMargemDeCima(c, novidades, 12));
        col.AddView(TituloDeSecao(c, "Aparência"));
        col.AddView(CartaoDaAparencia(c));
        col.AddView(TituloDeSecao(c, "Diagnóstico"));
        col.AddView(CartaoDoDiagnostico(c));
        col.AddView(TituloDeSecao(c, "Avisos"));
        col.AddView(CartaoDosAvisos(c));
        col.AddView(TituloDeSecao(c, "Ao assistir"));
        col.AddView(CartaoDoAvisoDeQualidade(c));
        var outrosAparelhos = TituloDeSecao(c, "Em outros aparelhos");
        outrosAparelhos.Tag = MarcaDosOutrosAparelhos;   // o "Ver como" do cartão do Início rola até aqui
        col.AddView(outrosAparelhos);
        col.AddView(CartaoDosOutrosAparelhos(c));
        col.AddView(TituloDeSecao(c, "Sobre"));
        col.AddView(CartaoSobre(c));
        col.AddView(BotaoSair(c, sair));
        return Rolagem(c, envelope);
    }

    static View CartaoDoNome(Context c, Action trocarApelido, Action abrirMenuDoAvatar)
    {
        var cartao = Cartao(c);
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 14), Tema.Dp(c, 12), Tema.Dp(c, 14));
        linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
        linha.Clickable = true;
        linha.Click += (_, _) => trocarApelido();
        var av = new Avatar(c);
        string conta = Sessao.Conta.ContaId ?? "eu";
        av.Mostrar(conta, Sessao.Apelido, Sessao.Avatar(conta, grande: true));
        av.AnimarSozinho();   // o meu GIF mexe sozinho aqui, para eu ver como os amigos o veem
        av.ContentDescription = "Sua foto de perfil. Toque para trocar";
        av.Click += (_, _) => abrirMenuDoAvatar();   // clicável de propósito: o toque na foto não chega à linha (que troca o nome)
        linha.AddView(av, Tema.Lp(Tema.Dp(c, 52), Tema.Dp(c, 52)));
        var textos = Tema.Coluna(c);
        textos.SetPadding(Tema.Dp(c, 14), 0, Tema.Dp(c, 8), 0);
        textos.AddView(Tema.Texto(c, Sessao.Apelido, 18, negrito: true));
        textos.AddView(Tema.Texto(c, Sessao.EstadoDaFoto ?? "Toque para mudar o nome · na foto, para trocar a imagem", 14, Tema.TextoApagado));
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        linha.AddView(Tema.Icone(c, Resource.Drawable.ic_seta, Tema.TextoApagado));
        cartao.AddView(linha);
        return cartao;
    }

    /// <summary>"Apoiar o Streemu": abre a tela do recado da Mumu (o app só leva ao site de apoio, sem valor nem pagamento dentro dele).</summary>
    static View CartaoDoApoio(Context c, Action apoiar)
    {
        var cartao = Cartao(c);
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 12), Tema.Dp(c, 16), Tema.Dp(c, 12));
        linha.SetMinimumHeight(Tema.Dp(c, 64));
        linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
        linha.Clickable = true;
        linha.Click += (_, _) => apoiar();
        var coracao = Tema.Icone(c, Resource.Drawable.ic_coracao, Tema.Destaque, 28);
        coracao.ImportantForAccessibility = ImportantForAccessibility.No;
        linha.AddView(coracao);
        var textos = Tema.Coluna(c);
        textos.SetPadding(Tema.Dp(c, 16), 0, 0, 0);
        textos.AddView(Tema.Texto(c, "Apoiar o Streemu", 16, negrito: true));
        textos.AddView(Tema.Texto(c, "Dois amigos, sem anúncio · toque para saber mais", 13, Tema.TextoApagado));
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        linha.AddView(Tema.Icone(c, Resource.Drawable.ic_seta, Tema.TextoApagado));
        cartao.AddView(linha);
        return ComMargemDeCima(c, cartao, 12);
    }

    static View CartaoDoDiagnostico(Context c)
    {
        var cartao = Cartao(c);
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 12), Tema.Dp(c, 16), Tema.Dp(c, 12));
        linha.SetMinimumHeight(Tema.Dp(c, 64));
        linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
        linha.Clickable = true;
        var textos = Tema.Coluna(c);
        textos.AddView(Tema.Texto(c, "Enviar diagnóstico", 16));
        var estado = Tema.Texto(c, "", 13, Tema.TextoApagado);
        textos.AddView(estado);
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        var chave = new Chave(c);
        linha.AddView(chave, Tema.Lp(Tema.Dp(c, 52), Tema.Dp(c, 32)));
        void Mostrar()
        {
            chave.Ligada = Telemetria.Ligado;
            estado.Text = EstadoDoDiagnostico();
        }
        linha.Click += (_, _) => { Telemetria.Ligado = !Telemetria.Ligado; Telemetria.Respondido = true; Mostrar(); };
        Mostrar();
        cartao.AddView(linha);
        var sobre = Tema.Texto(c, Telemetria.TextoDoAviso, 13, Tema.TextoApagado);
        sobre.SetPadding(Tema.Dp(c, 16), 0, Tema.Dp(c, 16), Tema.Dp(c, 14));
        cartao.AddView(sobre);
        return cartao;
    }

    /// <summary>O interruptor dos avisos por cima da tela (live de amigo e pedido de arquivo) com o app fechado; liga o serviço em segundo plano.</summary>
    static View CartaoDosAvisos(Context c)
    {
        var cartao = Cartao(c);
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 12), Tema.Dp(c, 16), Tema.Dp(c, 12));
        linha.SetMinimumHeight(Tema.Dp(c, 64));
        linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
        linha.Clickable = true;
        var textos = Tema.Coluna(c);
        textos.AddView(Tema.Texto(c, "Avisos de lives e arquivos", 16));
        textos.AddView(Tema.Texto(c, "Mostra um aviso por cima da tela quando um amigo abre uma live ou quer te mandar um arquivo (com Aceitar e Recusar), mesmo com o app fechado. Mantém o Streemu conectado em segundo plano, com um aviso fixo discreto.", 13, Tema.TextoApagado));
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        var chave = new Chave(c);
        linha.AddView(chave, Tema.Lp(Tema.Dp(c, 52), Tema.Dp(c, 32)));
        chave.Ligada = Streemu.Proto.Avisos.AvisosDeSegundoPlano.Ligado(c);
        linha.Click += (_, _) =>
        {
            bool novo = !Streemu.Proto.Avisos.AvisosDeSegundoPlano.Ligado(c);
            Streemu.Proto.Avisos.AvisosDeSegundoPlano.Definir(c, novo);
            chave.Ligada = novo;
        };
        cartao.AddView(linha);
        return cartao;
    }

    static View CartaoDoAvisoDeQualidade(Context c)
    {
        var cartao = Cartao(c);
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 12), Tema.Dp(c, 16), Tema.Dp(c, 12));
        linha.SetMinimumHeight(Tema.Dp(c, 64));
        linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
        linha.Clickable = true;
        var textos = Tema.Coluna(c);
        textos.AddView(Tema.Texto(c, "Aviso de qualidade na tela", 16));
        textos.AddView(Tema.Texto(c, "Um sinal amarelo ou vermelho no canto do vídeo quando a rede, o celular ou quem transmite atrapalha. Vale a partir da próxima live.", 13, Tema.TextoApagado));
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        var chave = new Chave(c);
        linha.AddView(chave, Tema.Lp(Tema.Dp(c, 52), Tema.Dp(c, 32)));
        chave.Ligada = Streemu.Proto.Player.AvisoDeQualidade.Ligado(c);
        linha.Click += (_, _) => { bool novo = !Streemu.Proto.Player.AvisoDeQualidade.Ligado(c); Streemu.Proto.Player.AvisoDeQualidade.Definir(c, novo); chave.Ligada = novo; };
        cartao.AddView(linha);
        return cartao;
    }

    public const string MarcaDosOutrosAparelhos = "outros-aparelhos";

    // Os endereços que a seção "Em outros aparelhos" manda (spec 063). Para o Windows vai a página inicial, e não o instalador: o link pode ser
    // aberto no próprio celular.
    const string SiteParaWindows = "https://www.streemu.com.br/";
    const string SiteNoNavegador = "https://www.streemu.com.br/app";

    /// <summary>"Em outros aparelhos" (spec 063, 3): só as versões que não são esta; tocar manda o link pelo compartilhar do Android.</summary>
    static View CartaoDosOutrosAparelhos(Context c)
    {
        var cartao = Cartao(c);
        cartao.AddView(LinhaDeOutroAparelho(c, Resource.Drawable.ic_monitor, "Windows", "O app completo, no computador.",
            "Enviar o link do Streemu para Windows", "Streemu para Windows: ", SiteParaWindows));
        cartao.AddView(Fio(c), Tema.Lp(Tema.Cheio, Tema.Dp(c, 1)));
        cartao.AddView(LinhaDeOutroAparelho(c, Resource.Drawable.ic_globo, "Navegador", "Sem instalar nada, no computador.",
            "Enviar o link do Streemu no navegador", "Streemu no navegador: ", SiteNoNavegador));
        return cartao;
    }

    static View LinhaDeOutroAparelho(Context c, int icone, string nome, string apoio, string descricao, string frase, string endereco)
    {
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 10), Tema.Dp(c, 12), Tema.Dp(c, 10));
        linha.SetMinimumHeight(Tema.Dp(c, 52));
        linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
        linha.Clickable = true;
        // o leitor de tela troca o texto das filhas por este: leva o nome e o apoio junto da ação
        linha.ContentDescription = $"{nome}. {apoio} {descricao}";
        linha.Click += (_, _) =>
        {
            // sem app para compartilhar, o link vai para a área de transferência
            if (!Convites.AbrirCompartilhar(c, frase + endereco, descricao)) Convites.Copiar(c, endereco, "Link do Streemu");
        };
        linha.AddView(Tema.Icone(c, icone, Tema.CorTexto));
        var textos = Tema.Coluna(c);
        textos.SetPadding(Tema.Dp(c, 14), 0, Tema.Dp(c, 8), 0);
        textos.AddView(Tema.Texto(c, nome, 16));
        textos.AddView(Tema.Texto(c, apoio, 14, Tema.TextoApagado));
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));
        var acao = Tema.Texto(c, "Enviar link", 14, Tema.TextoApagado);
        // com a fonte grande, à direita ele espremeria o nome: desce para baixo do apoio
        if (c.Resources!.Configuration!.FontScale >= 1.3f)
        {
            acao.SetPadding(0, Tema.Dp(c, 4), 0, 0);
            textos.AddView(acao);
        }
        else linha.AddView(acao);
        return linha;
    }

    static string EstadoDoDiagnostico() =>
        !Telemetria.Ligado ? "Desligado: nada é gravado nem enviado"
        : Telemetria.UltimoErro is { } e ? "Último envio falhou: " + e
        : Telemetria.UltimoOk is { } ok ? $"Ligado · último envio às {ok:HH:mm}" : "Ligado";

    /// <summary>A versão instalada e "Procurar atualização" como uma linha com seta (o botão cinza de largura inteira destoava dos cartões).</summary>
    static View CartaoSobre(Context c)
    {
        var cartao = Cartao(c);
        cartao.AddView(LinhaSimples(c, $"Streemu para Android · {Atualizacao.VersaoInstalada}"));
        cartao.AddView(Fio(c), Tema.Lp(Tema.Cheio, Tema.Dp(c, 1)));
        if (ReabrirDepoisDeAtualizar.FaltaPermissao(c) && c is Android.App.Activity tela)
        {
            cartao.AddView(LinhaComSeta(c, "Reabrir sozinho ao atualizar", () => ReabrirDepoisDeAtualizar.AbrirConfiguracoes(tela)));
            cartao.AddView(Fio(c), Tema.Lp(Tema.Cheio, Tema.Dp(c, 1)));
        }
        bool ocupado = Atualizacao.Ocupado;
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), 0, Tema.Dp(c, 12), 0);
        linha.SetMinimumHeight(Tema.Dp(c, 52));
        linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
        linha.Clickable = !ocupado;
        linha.Click += (_, _) => { if (!Atualizacao.Ocupado) Atualizacao.Verificar(manual: true); };
        linha.AddView(Tema.Texto(c, ocupado ? "Procurando atualização..." : "Procurar atualização", 16, ocupado ? Tema.TextoApagado : Tema.CorTexto),
            Tema.Lp(0, Tema.Ajusta, 1));
        if (!ocupado) linha.AddView(Tema.Icone(c, Resource.Drawable.ic_seta, Tema.TextoApagado));
        cartao.AddView(linha);
        return cartao;
    }

    static View Fio(Context c) => new(c) { Background = new Android.Graphics.Drawables.ColorDrawable(Tema.Fio) };

    /// <summary>Uma linha tocável de 52 dp com o texto e a seta (Novidades).</summary>
    static View LinhaComSeta(Context c, string texto, Action tocar)
    {
        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), 0, Tema.Dp(c, 12), 0);
        linha.SetMinimumHeight(Tema.Dp(c, 52));
        linha.Background = Tema.Tocavel(c, Tema.Cartao, 0);
        linha.Clickable = true;
        linha.ContentDescription = texto;
        linha.Click += (_, _) => tocar();
        linha.AddView(Tema.Texto(c, texto, 16), Tema.Lp(0, Tema.Ajusta, 1));
        linha.AddView(Tema.Icone(c, Resource.Drawable.ic_seta, Tema.TextoApagado));
        return linha;
    }

    static View BotaoSair(Context c, Action sair)
    {
        var b = Tema.Botao(c, "Sair da conta", principal: false);
        b.SetTextColor(Tema.Erro);
        b.Background = Tema.Tocavel(c, Tema.Cartao, 14, Tema.Borda);
        b.Click += (_, _) => sair();
        return ComMargemDeCima(c, b, 24);
    }
}
