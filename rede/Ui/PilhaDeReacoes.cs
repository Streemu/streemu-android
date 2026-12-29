namespace Streemu.Ui.ReacoesNaTela;

/// <summary>Uma mensagem para mostrar. <paramref name="De"/> é o id da pessoa; <paramref name="Nome"/>, o que aparece para mim; <paramref name="Ids"/>, o campo <c>emotes</c> dela (nome e id dos de grupo).</summary>
public sealed record MensagemDeReacao(string De, string Nome, string Texto, bool Eu = false, IReadOnlyDictionary<string, string>? Ids = null);

/// <summary>
/// As mensagens à vista sobre a tela ou o vídeo: quanto cada uma dura, quando entra e sai, e a repetida que vira ×N. Só conta de tempo (ms do chamador), sem janela, para os testes.
/// </summary>
public sealed class PilhaDeReacoes
{
    public const int EntradaMs = 160, SaidaMs = 220, JuntarMs = 4000, MaximoDeVezes = 99;

    public sealed class Item(MensagemDeReacao mensagem, long nasceu)
    {
        public MensagemDeReacao Mensagem { get; } = mensagem;
        public long Nasceu { get; } = nasceu;
        public int Vezes { get; internal set; } = 1;
        internal long Ultima = nasceu;
        /// <summary>Quando começa a sair.</summary>
        public long Sai { get; internal set; }

        /// <summary>Quanto dela está à vista, de 0 a 1 (entrando, inteira, saindo).</summary>
        public double Presenca(long agora) => Math.Clamp(Math.Min((agora - Nasceu) / (double)EntradaMs, 1 - (agora - Sai) / (double)SaidaMs), 0, 1);
        internal bool Mexendo(long agora) => agora - Nasceu < EntradaMs || agora >= Sai;
    }

    readonly List<Item> _itens = [];
    readonly Func<Net.IResolvedorDeEmotes?>? _emotes;

    /// <param name="emotes">Quem resolve os códigos (o emote de um grupo dura como emoji); nulo = só os embutidos.</param>
    public PilhaDeReacoes(int maximo, Func<Net.IResolvedorDeEmotes?>? emotes = null) { Maximo = maximo; _emotes = emotes; }

    public IReadOnlyList<Item> Itens => _itens;
    int _maximo;
    /// <summary>Quantas cabem; diminuir (a peça encolheu) tira as mais antigas no próximo <see cref="Avancar"/>.</summary>
    public int Maximo { get => _maximo; set => _maximo = Math.Max(1, value); }

    /// <summary>Emoji se entende num relance; texto precisa de tempo de leitura.</summary>
    public static int DuracaoMs(string texto, Net.IResolvedorDeEmotes? emotes = null, IReadOnlyDictionary<string, string>? ids = null) =>
        Net.Reacoes.SoEmoji(texto, emotes, ids) ? 4000 : Math.Min(10_000, 5000 + 45 * texto.Length);

    /// <summary>Verdadeiro se entrou uma nova; falso se juntou com a igual que ainda está à vista.</summary>
    public bool Acrescentar(MensagemDeReacao m, long agora)
    {
        var igual = _itens.LastOrDefault(i => i.Mensagem.De == m.De && i.Mensagem.Texto == m.Texto && agora - i.Ultima <= JuntarMs && agora < i.Sai);
        if (igual != null)
        {
            igual.Vezes = Math.Min(MaximoDeVezes, igual.Vezes + 1);
            igual.Ultima = agora;
            igual.Sai = Math.Max(igual.Sai, agora + DuracaoMs(m.Texto, _emotes?.Invoke(), m.Ids));
            return false;
        }
        _itens.Add(new Item(m, agora) { Sai = agora + DuracaoMs(m.Texto, _emotes?.Invoke(), m.Ids) });
        TirarExcesso(agora);
        return true;
    }

    void TirarExcesso(long agora)
    {
        int sobram = _itens.Count(i => agora < i.Sai) - Maximo;
        foreach (var i in _itens)
        {
            if (sobram <= 0) break;
            if (agora >= i.Sai) continue;
            i.Sai = agora;
            sobram--;
        }
    }

    /// <summary>Tira as que acabaram de sair e devolve em quantos ms olhar de novo: 0 = há algo se mexendo; nulo = vazia, nada a fazer.</summary>
    public int? Avancar(long agora)
    {
        TirarExcesso(agora);
        _itens.RemoveAll(i => agora - i.Sai >= SaidaMs);
        if (_itens.Count == 0) return null;
        return _itens.Any(i => i.Mexendo(agora)) ? 0 : (int)Math.Max(1, _itens.Min(i => i.Sai) - agora);
    }

    public void Limpar() => _itens.Clear();
}

/// <summary>A conversa da minha live, em memória: some com ela e nunca vai a disco.</summary>
public sealed class ConversaDeReacoes
{
    public const int Maximo = 50;
    public sealed record Linha(int N, MensagemDeReacao Mensagem, long QuandoUnixMs, int Vezes);

    readonly List<Linha> _linhas = [];
    int _numero;
    public IReadOnlyList<Linha> Linhas => _linhas;

    public void Acrescentar(MensagemDeReacao m, long agoraUnixMs)
    {
        // só a última: juntar com uma do meio da conversa mudaria a ordem do que foi dito
        if (_linhas.Count > 0 && _linhas[^1] is var u && u.Mensagem.De == m.De && u.Mensagem.Texto == m.Texto && agoraUnixMs - u.QuandoUnixMs <= PilhaDeReacoes.JuntarMs)
            _linhas[^1] = u with { Vezes = Math.Min(PilhaDeReacoes.MaximoDeVezes, u.Vezes + 1), QuandoUnixMs = agoraUnixMs };
        else _linhas.Add(new Linha(++_numero, m, agoraUnixMs, 1));
        if (_linhas.Count > Maximo) _linhas.RemoveAt(0);
    }

    public Linha? Achar(int n) => _linhas.FirstOrDefault(l => l.N == n);
    public void Limpar() => _linhas.Clear();
}
