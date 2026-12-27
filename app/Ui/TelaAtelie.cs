using Android.Content;
using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;

namespace Streemu.Proto.Ui;

/// <summary>
/// O Ateliê (spec 057, seção 7): o saldo de retalhos, um lugar por vez (capa, bolso, pingente, fonte, efeito, placa) e as peças que o servidor mandou. A peça que falta diz o caminho.
/// Capa, bolso e pingente só têm o nome aqui (o desenho é o do PC); fonte, efeito e placa mostram o próprio nome enfeitado.
/// </summary>
static partial class Telas
{
    /// <summary>Ex.: <c>Telas.Atelie(this, FecharSubtela, "capa", novos, escolherLugar, usar, costurar)</c></summary>
    public static ScrollView Atelie(Context c, Action voltar, string lugar, IReadOnlySet<string> novosVistos, Action<string> escolherLugar, Action<ItemDoAtelie> usar, Action<ItemDoAtelie> costurar)
    {
        var col = Tema.Coluna(c);
        int m = Margem(c);
        col.SetPadding(m, 0, m, m);
        col.AddView(TituloComVoltar(c, "Ateliê", voltar));
        if (FicharioDoApp.Meu is not { Atelie: { } atelie } meu)
        {
            col.AddView(Vazio(c, Resource.Drawable.mumu_dormindo, "Ateliê indisponível", "Volte ao fichário e tente de novo daqui a pouco."));
            return Rolagem(c, col);
        }
        col.AddView(Tema.Texto(c, AtelieDaConta.FraseDosRetalhos(atelie.Retalhos), 20, negrito: true));
        col.AddView(Tema.Texto(c, "Retalhos vêm de insígnias repetidas e de cada nível novo.", 13, Tema.TextoApagado));

        var novos = new HashSet<string>(novosVistos, StringComparer.Ordinal);
        novos.UnionWith(atelie.Novos);
        // duas linhas de três, sem rolagem de lado: cabe com fonte grande e não volta ao começo a cada redesenho
        for (int i = 0; i < EnfeitesConhecidos.Lugares.Count; i += 3)
        {
            var linha = Tema.Linha(c);
            for (int k = i; k < i + 3; k++)
            {
                var id = EnfeitesConhecidos.Lugares[k];
                bool novo = novos.Any(n => n.StartsWith(id + "-", StringComparison.Ordinal));
                bool atual = id == lugar;
                var chip = Tema.Texto(c, EnfeitesConhecidos.Titulo(id) + (novo ? " •" : ""), 14, atual ? Tema.CorTexto : Tema.TextoApagado, negrito: true);
                chip.Gravity = GravityFlags.Center;
                chip.SetMinHeight(Tema.Dp(c, 48));
                chip.Background = Tema.Tocavel(c, atual ? Tema.Selecionado : Tema.Campo, 12, atual ? Tema.Destaque : Tema.Borda);
                chip.Clickable = true; chip.Focusable = true;
                chip.Selected = atual;
                chip.ContentDescription = EnfeitesConhecidos.Titulo(id) + (novo ? ", com enfeite novo" : "");
                chip.Click += (_, _) => escolherLugar(id);
                var lp = Tema.Lp(0, Tema.Ajusta, 1); if (k > i) lp.LeftMargin = Tema.Dp(c, 8);
                linha.AddView(chip, lp);
            }
            col.AddView(ComMargemDeCima(c, linha, i == 0 ? 16 : 8));
        }
        if (lugar is "capa" or "bolso" or "pingente")
            col.AddView(ComMargemDeCima(c, Tema.Texto(c, "O desenho aparece no fichário visto no PC.", 13, Tema.TextoApagado), 12));

        var pecas = Cartao(c);
        var porId = atelie.Catalogo.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var valor in EnfeitesConhecidos.Do(lugar))
            if (porId.TryGetValue(lugar + "-" + valor, out var item) && (item.Tem || item.Raridade != "unica"))
                pecas.AddView(LinhaDaPeca(c, meu, atelie, lugar, valor, item, novos.Contains(item.Id), usar, costurar));
        col.AddView(ComMargemDeCima(c, pecas, 12));
        return Rolagem(c, col);
    }

    static View LinhaDaPeca(Context c, FicharioDaConta meu, AtelieDaConta atelie, string lugar, string valor, ItemDoAtelie item, bool novo,
        Action<ItemDoAtelie> usar, Action<ItemDoAtelie> costurar)
    {
        var nome = EnfeitesConhecidos.Nome(item.Id);
        var escolhido = lugar switch { "capa" => meu.Visual?.Tipo, "bolso" => meu.Visual?.Bolso, "pingente" => meu.Visual?.Pingente, _ => EstiloDoNome.Valor(atelie.Nome, lugar) };
        bool emUso = item.Tem && (escolhido ?? EnfeitesConhecidos.Padrao(lugar)) == valor;
        bool costura = !item.Tem && item.Preco is { } p && atelie.Retalhos >= p;

        var linha = Tema.Linha(c);
        linha.SetPadding(Tema.Dp(c, 16), Tema.Dp(c, 8), Tema.Dp(c, 12), Tema.Dp(c, 8));
        linha.SetMinimumHeight(Tema.Dp(c, 64));
        var textos = Tema.Coluna(c);
        textos.SetPadding(0, 0, Tema.Dp(c, 8), 0);
        textos.AddView(Tema.Texto(c, novo ? nome + " · Novo" : nome, 16, negrito: true));
        var detalhe = CartaGrande.Rotulo(item.Raridade);
        if (!costura && item.Caminho(id => FicharioDoApp.Da(id)?.Nome) is { } caminho)
        {
            detalhe += " · " + caminho;
            if (item.Preco is { } preco) detalhe += $" · faltam {preco - atelie.Retalhos}";
        }
        textos.AddView(Tema.Texto(c, detalhe, 13, Tema.TextoApagado));
        if (lugar is "fonte" or "efeito" or "placa")
        {
            var prova = Tema.Texto(c, Sessao.Apelido, 17, negrito: true);
            prova.SetMaxLines(1); prova.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
            NomeEnfeitado.Aplicar(prova, meu.Cor, EstiloDoNome.Com(atelie.Nome, lugar, valor));
            prova.ImportantForAccessibility = ImportantForAccessibility.No;
            var lp = Tema.Lp(Tema.Ajusta, Tema.Ajusta); lp.TopMargin = Tema.Dp(c, 4);
            textos.AddView(prova, lp);
        }
        linha.AddView(textos, Tema.Lp(0, Tema.Ajusta, 1));

        if (emUso) linha.AddView(Tema.Selo(c, "EM USO", Tema.Destaque));
        else if (item.Tem || costura)
        {
            var botao = Tema.Botao(c, item.Tem ? "Usar" : "Costurar · " + item.Preco, principal: item.Tem);
            botao.SetMinHeight(Tema.Dp(c, 48));
            botao.SetMinWidth(Tema.Dp(c, 80));
            botao.ContentDescription = item.Tem ? "Usar " + nome : $"Costurar {nome} por {AtelieDaConta.FraseDosRetalhos(item.Preco ?? 0)}";
            botao.Enabled = !FicharioDoApp.AtelieOcupado;
            botao.Alpha = botao.Enabled ? 1f : 0.5f;
            botao.Click += (_, _) => { if (item.Tem) usar(item); else costurar(item); };
            linha.AddView(botao, Tema.Lp(Tema.Ajusta, Tema.Ajusta));
        }
        return linha;
    }
}
