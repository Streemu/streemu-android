using Streemu.Net;
using Streemu.Ui.ReacoesNaTela;

namespace Streemu.Proto.Player;

// As reações desta live (spec 041): a sessão é de cada peça, então com várias lives cada uma tem a sua conversa. As regras moram em rede/Net/ReacoesDoEspectador.cs.
sealed partial class PecaDoPlayer
{
    readonly ReacoesDoEspectador _reacoes = new();
    string? _liveDasReacoes;

    /// <summary>Quem transmite aceita mensagens e a imagem está na tela (na thread da tela).</summary>
    public bool PodeReagir => _tocando && _reacoes.Pode;
    /// <summary>O host passou a aceitar (ou não) mensagens. Vem na thread da tela.</summary>
    public event Action? ReacoesMudaram;
    /// <summary>Uma mensagem para mostrar sobre este vídeo. Vem na thread da tela.</summary>
    public event Action<MensagemDeReacao>? ReacaoChegou;

    void PrepararReacoes()
    {
        _reacoes.Mudou += () => Ui(() => { if (!_fechando) ReacoesMudaram?.Invoke(); });
        _reacoes.Chegou += (de, nome, texto, ids) => Ui(() => { if (!_fechando) ReacaoChegou?.Invoke(Mensagem(de, nome, texto, ids)); });
    }

    /// <summary>Trocar de rede cria outra ligação para a mesma live: a pessoa não perde o botão nem o que estava escrevendo.</summary>
    void OuvirReacoes(PeerLink link, string live)
    {
        _reacoes.Ligar(link.Tunnel, outraLive: _liveDasReacoes != live);
        _liveDasReacoes = live;
    }

    /// <summary>Nulo = foi (e já aparece aqui); senão a frase da recusa.</summary>
    public string? Reagir(string texto)
    {
        var (foi, recusa, ids) = _reacoes.Enviar(texto, Sessao.Emotes);
        if (foi != null) Sessao.ServicoDosEmotes.QuererDoTexto(foi, ids);
        if (foi != null) ReacaoChegou?.Invoke(new(Sessao.Conta.ContaId ?? "eu", "Você", foi, Eu: true, Ids: ids));
        return recusa;
    }

    static MensagemDeReacao Mensagem(string de, string nome, string texto, IReadOnlyDictionary<string, string>? ids)
    {
        // mensagens escondidas ou só a miniatura: sem pedir aqui, o código ficaria a live toda
        Sessao.ServicoDosEmotes.QuererDoTexto(texto, ids);
        if (de == Sessao.Conta.ContaId) return new(de, "Você", texto, Eu: true, Ids: ids);
        return new(de, Reacoes.LimparNome(Sessao.Sala?.Friends.FirstOrDefault(f => f.Id == de)?.Nick) is { Length: > 0 } conhecido ? conhecido : nome, texto, Ids: ids);
    }
}
