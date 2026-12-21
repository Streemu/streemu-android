using Android.App;
using Streemu.Proto.Acompanhar;

namespace Streemu.Proto.Ui;

/// <summary>
/// O toque longo numa pessoa da lista (spec 038, seção 7, A4): a folha de ações do "Continuar assistindo". Marcado, o app espera a pessoa voltar quando ela
/// fechar a live e entra sozinho se ela abrir outra dentro do prazo (só com o app aberto na frente). Fica só no aparelho; a pessoa não sabe.
/// Ex.: <c>MenuDoAmigo.Mostrar(this, "c-ana", "Ana")</c>
/// </summary>
static class MenuDoAmigo
{
    static readonly (string Texto, int Minutos)[] Prazos = { ("Esperar 5 minutos", 5), ("Esperar 10 minutos", 10), ("Esperar 20 minutos", 20), ("Esperar até ele voltar", 0) };

    public static void Mostrar(Activity tela, string amigoId, string nick)
    {
        bool marcado = EstadoDeAcompanhar.Amigos.TryGetValue(amigoId, out int minutosDele);
        var acoes = new List<AcaoDaFolha>();
        if (tela is MainActivity principal && Streemu.Proto.Insignias.FicharioDoApp.Liberado && amigoId != Sessao.Conta.ContaId)   // o de um amigo de um grupo em comum; o meu abre pela aba Mais
            acoes.Add(new AcaoDaFolha(Resource.Drawable.ic_olho, "Ver fichário", () => principal.AbrirFichario(amigoId, nick)));
        foreach (var (texto, minutos) in Prazos)
            acoes.Add(new AcaoDaFolha(Resource.Drawable.ic_olho, texto, () => Marcar(amigoId, minutos), Marcada: marcado && minutosDele == minutos));
        if (ServicoDeAcompanhar.EsperaDe(amigoId) != null)
            acoes.Add(new AcaoDaFolha(Resource.Drawable.ic_fechar, "Parar de esperar", () => { ServicoDeAcompanhar.Parar(amigoId); Sessao.Avisar(); }));
        if (marcado)
            acoes.Add(new AcaoDaFolha(Resource.Drawable.ic_fechar, "Não acompanhar mais", () => Marcar(amigoId, null)));
        FolhaDeAcoes.Mostrar(tela, nick, acoes);   // o título era só "Continuar assistindo": agora a folha também abre o fichário
    }

    static void Marcar(string amigoId, int? minutos)
    {
        ServicoDeAcompanhar.AmigoMarcado(amigoId, minutos);
        Sessao.Avisar();   // a lista se redesenha com o indicador
    }

    /// <summary>O texto sob o nome: "esperando voltar" durante a espera, "acompanhando" se marcado, o estado de sempre senão.</summary>
    public static string Detalhe(string amigoId, string estado)
    {
        if (!EstadoDeAcompanhar.Acompanha(amigoId)) return estado;
        return ServicoDeAcompanhar.EsperaDe(amigoId) != null ? "Esperando voltar" : estado + " · acompanhando";
    }
}
