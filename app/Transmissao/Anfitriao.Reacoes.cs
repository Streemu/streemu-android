using System.Text.Json.Nodes;
using Streemu.Net;
using Streemu.Ui.ReacoesNaTela;
using Streemu.Util;

namespace Streemu.Proto.Transmissao;

/// <summary>
/// As reações da live do celular (spec 041), do lado de quem transmite: responde ao <c>reacao_ola</c>, recebe, repassa aos outros e escreve para todos, com o protocolo do app Windows
/// (MainForm.Reacoes.cs). A conversa fica só na memória e some com a live; o texto nunca vai a log, telemetria nem disco.
/// </summary>
sealed partial class Anfitriao
{
    readonly object _travaReacoes = new();
    readonly HostDeReacoes _reacoes = new();
    readonly ConversaDeReacoes _conversa = new();
    readonly BaldeDeReacoes _baldeMeu = BaldeDeReacoes.DeQuemManda();

    /// <summary>A conversa, os silenciados ou a permissão mudou, ou a live acabou. Vem de qualquer thread.</summary>
    public static event Action? ReacoesMudaram;
    /// <summary>Chegou mensagem de um espectador (para a notificação). Vem de qualquer thread.</summary>
    public event Action? ReacaoRecebida;

    public IReadOnlyList<ConversaDeReacoes.Linha> Conversa { get { lock (_travaReacoes) return _conversa.Linhas.ToArray(); } }
    /// <summary>Quantos espectadores têm um app que sabe reagir.</summary>
    public int PodemReagir { get { lock (_travaReacoes) return _reacoes.Capazes.Count; } }
    public bool EstaSilenciado(string pessoa) { lock (_travaReacoes) return _reacoes.EstaSilenciado(pessoa); }

    void OuvirReacoes(Espectador e)
    {
        var porta = new PortaDeReacoes(souOHost: true);
        e.Link.Tunnel.Control += msg =>
        {
            if (porta.Deixar(msg, Environment.TickCount64) is not { } tipo || !_rodando) return;
            if (tipo == Reacoes.Ola) AoChegarOla(e);
            else if (tipo == Reacoes.Reacao && PreferenciasDeReacoes.Permitidas) AoReagirem(e, Reacoes.LerReacao(msg), Reacoes.LerEmotes(msg));
        };
    }

    void AoChegarOla(Espectador e)
    {
        lock (_gate)
        {
            if (!_espectadores.TryGetValue(e.Link.SessionId, out var atual) || atual != e) return;
            lock (_travaReacoes) _reacoes.Chegou(e.Link.SessionId);
        }
        e.Link.Tunnel.SendControl(Reacoes.MontarEstado(PreferenciasDeReacoes.Permitidas));
        ReacoesMudaram?.Invoke();
    }

    // o host repassa os ids mesmo sem conhecer os emotes: quem assiste pode ter o grupo que ele não tem
    void AoReagirem(Espectador e, string texto, IReadOnlyDictionary<string, string>? ids)
    {
        IReadOnlyList<string> destinos;
        lock (_travaReacoes)
        {
            if (!_reacoes.Aceitar(e.Link.PeerId, texto, Environment.TickCount64)) return;
            destinos = _reacoes.Destinos(e.Link.SessionId);
            string nome = Reacoes.LimparNome(e.Apelido);
            Sessao.ServicoDosEmotes.QuererDoTexto(texto, ids);   // a conversa pode estar fechada: a imagem já vem
            _conversa.Acrescentar(new(e.Link.PeerId, nome.Length > 0 ? nome : "?", texto, Ids: ids), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        Repassar(e.Link.PeerId, e.Apelido, texto, ids, destinos);
        ReacaoRecebida?.Invoke();
        ReacoesMudaram?.Invoke();
    }

    void Repassar(string de, string nome, string texto, IReadOnlyDictionary<string, string>? ids, IReadOnlyList<string> destinos)
    {
        nome = Reacoes.LimparNome(nome);
        foreach (var e in _lista)
            if (destinos.Contains(e.Link.SessionId) && e.Link.Connected) e.Link.Tunnel.SendControl(Reacoes.MontarReacaoDe(de, nome, texto, ids));
    }

    /// <summary>Quem transmite escreve para todos. Nulo = foi; senão a frase da recusa.</summary>
    public string? Responder(string texto)
    {
        var emotes = Sessao.Emotes;
        texto = Reacoes.Limpar(texto, emotes: emotes);
        if (!_rodando || !PreferenciasDeReacoes.Permitidas || Sessao.Conta.ContaId is not { } eu) return "As mensagens estão desligadas nesta live.";
        if (texto.Length == 0) return "Escreva algo antes de enviar.";
        IReadOnlyList<string> destinos;
        var ids = Reacoes.EmotesDoTexto(texto, emotes);
        Sessao.ServicoDosEmotes.QuererDoTexto(texto, ids);
        lock (_travaReacoes)
        {
            if (!_baldeMeu.Tirar(Environment.TickCount64)) return "Espere um instante para mandar outra.";
            destinos = _reacoes.Destinos(null);
            _conversa.Acrescentar(new(eu, "Você", texto, Eu: true, Ids: ids), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        Repassar(eu, Sessao.Apelido, texto, ids, destinos);
        ReacoesMudaram?.Invoke();
        return null;
    }

    /// <summary>Vale até a live acabar.</summary>
    public void Silenciar(string pessoa, bool calar)
    {
        lock (_travaReacoes) { if (calar) _reacoes.Silenciar(pessoa); else _reacoes.Dessilenciar(pessoa); }
        ReacoesMudaram?.Invoke();
    }

    /// <summary>Liga ou desliga as mensagens; quem está assistindo fica sabendo na hora. Vale também sem live no ar (guarda a escolha).</summary>
    public static void Permitir(bool ligado)
    {
        if (PreferenciasDeReacoes.Permitidas == ligado) return;
        PreferenciasDeReacoes.Permitidas = ligado;
        if (Ativo is { } a)
        {
            IReadOnlyList<string> todos;
            lock (a._travaReacoes) todos = a._reacoes.Destinos(null);
            foreach (var e in a._lista) if (todos.Contains(e.Link.SessionId)) e.Link.Tunnel.SendControl(Reacoes.MontarEstado(ligado));
        }
        ReacoesMudaram?.Invoke();
    }

    void EsquecerReacoes(string sid)
    {
        bool sabia;
        lock (_travaReacoes) sabia = _reacoes.Saiu(sid);
        if (sabia) ReacoesMudaram?.Invoke();
    }

    void FecharReacoes()
    {
        lock (_travaReacoes)
        {
            if (_reacoes.Aceitas + _reacoes.Recusadas > 0) Log.Info($"[reações] na live: {_reacoes.Aceitas} mensagem(ns) recebida(s), {_reacoes.Recusadas} descartada(s) por limite ou silêncio.");
            _reacoes.Zerar();
            _conversa.Limpar();
        }
        ReacoesMudaram?.Invoke();
    }
}
