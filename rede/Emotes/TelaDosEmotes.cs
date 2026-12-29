using Streemu.Net;

namespace Streemu.Emotes;

/// <summary>O que a linha dos emotes no cartão do grupo mostra (spec 061, plano 3.3).</summary>
public sealed record LinhaDoGrupo(IReadOnlyList<Emote> Miniaturas, int Quantos, int Limite, int Novos, bool PodeAdicionar);

/// <summary>O que o toque num emote oferece a esta pessoa. <paramref name="AdicionadoPor"/> nulo = não se sabe (ou não é para saber): a linha não aparece.</summary>
public sealed record AcoesDoEmote(bool Renomear, bool Remover, string? AdicionadoPor, string? ImpedirRotulo, bool Impedido, bool Denunciar);

/// <summary>As regras de tela dos emotes do grupo, sem tela: as mesmas do emotes-grupo-modelo.ts do Windows.</summary>
public static class TelaDosEmotes
{
    public const int Miniaturas = 4;
    public const string QuemVe = "Quem está no grupo vê este emote.";

    /// <summary>Emote bloqueado pela moderação não ocupa vaga: a conta e o "cheio" são só dos outros.</summary>

    /// <summary>Nulo = nada aparece: recurso desligado, grupo que nunca respondeu ou ainda carregando.</summary>
    public static LinhaDoGrupo? Linha(ListaDoGrupo? lista) => lista == null ? null : new(
        [.. lista.Emotes.Where(e => e.Emote.Estado == EstadoDoEmote.Ativo).Reverse().Take(Miniaturas).Select(e => e.Emote)],   // as mais novas primeiro
        lista.Ativos, lista.Limite, lista.Novos, lista.PodeAdicionar);

    public static string Total(ListaDoGrupo lista) => $"{lista.Ativos} de {lista.Limite}";

    /// <param name="nome">conta → apelido no grupo; nulo quando não se sabe (os detalhes não chegaram, ou a pessoa saiu).</param>
    public static AcoesDoEmote Acoes(ListaDoGrupo lista, EmoteDoGrupo e, Func<string, string?> nome)
    {
        bool mexe = lista.PodeMexer(e);
        bool doDono = lista.Dono && !e.Meu && e.Conta != null;
        string? quem = doDono ? nome(e.Conta!) : null;
        bool impedido = doDono && lista.Impedidos.Contains(e.Conta!);
        string? rotulo = !doDono ? null
            : impedido ? $"Voltar a deixar {quem ?? "quem enviou"} adicionar"
            : $"Impedir {quem ?? "quem enviou"} de adicionar";
        return new(mexe, mexe, quem == null ? null : $"Adicionado por {quem}", rotulo, impedido, !e.Meu);
    }

    /// <summary>A frase do nome digitado, ou nulo quando serve. Os da Mumu e os deste grupo não podem repetir.</summary>
    public static string? ErroDoNome(string nome, ListaDoGrupo lista, IEnumerable<string> globais, string? menosId = null)
    {
        var daCasa = globais.ToHashSet(StringComparer.Ordinal);
        var usados = lista.Emotes.Where(e => e.Id != menosId).Select(e => e.Nome).Concat(daCasa).ToHashSet(StringComparer.Ordinal);
        var frase = NomeDeEmote.Validar(nome, usados);
        return frase != null && daCasa.Contains(nome) ? "A Mumu já usa esse nome. Escolha outro." : frase;
    }

    /// <summary>A linha de baixo do nome: o código como vai nas mensagens, ou o aviso de que outro grupo meu já o usa.</summary>
    public static string Codigo(string nome, string grupo, IEnumerable<GrupoDeEmotes> meus) =>
        meus.FirstOrDefault(g => g.Id != grupo && g.Catalogo.Emotes.Any(e => e.Nome == nome && e.Estado == EstadoDoEmote.Ativo)) is { } outro
            ? $"{outro.Nome} já tem :{nome}:. Com dois iguais, nenhum aparece no menu."
            : $"Nas mensagens: :{nome}:";

    /// <summary>Os avisos ao dono que ainda não foram mostrados, o mais antigo primeiro, e a chave para não repetir.</summary>
    public static IReadOnlyList<(AvisoDeEmotes Aviso, string Chave)> AvisosNovos(IEnumerable<AvisoDeEmotes> avisos, IReadOnlySet<string> mostrados) =>
        [.. avisos.Where(a => a.Novo).Select(a => (Aviso: a, Chave: $"{a.Grupo}:{a.Hora}")).Where(a => !mostrados.Contains(a.Chave)).OrderBy(a => a.Aviso.Hora)];
}
