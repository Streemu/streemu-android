namespace Streemu.Net;

/// <summary>
/// Um trabalho por chave, dividido por todos que o pedem (o mesmo pacote pedido pela grade, pelo Início e pelo cartão de nível): quem chega com o trabalho em curso espera o dele em vez de começar outro,
/// e o trabalho só é cancelado quando <b>nenhum</b> interessado resta. Cada interessado pode desistir (seu próprio <c>CancellationToken</c>) sem derrubar o trabalho dos outros.
/// </summary>
public sealed class TrabalhoCompartilhado<T>
{
    sealed class Entrada
    {
        public int Interessados;
        public readonly CancellationTokenSource Cancelar = new();
        public Task<T> Tarefa = null!;
    }

    readonly object _trava = new();
    readonly Dictionary<string, Entrada> _em = new(StringComparer.Ordinal);

    /// <summary>Quantos trabalhos estão em curso (para o teste).</summary>
    public int EmCurso { get { lock (_trava) return _em.Count; } }

    /// <summary>
    /// Espera o resultado do trabalho da <paramref name="chave"/>, começando-o (com <paramref name="trabalho"/>) se ninguém o fez. O token que o trabalho recebe só é cancelado quando todos desistiram.
    /// Lança <see cref="OperationCanceledException"/> se <paramref name="cancelar"/> (o de quem chamou) for cancelado.
    /// </summary>
    public async Task<T> Executar(string chave, Func<CancellationToken, Task<T>> trabalho, CancellationToken cancelar = default)
    {
        Entrada e;
        lock (_trava)
        {
            if (!_em.TryGetValue(chave, out e!))
            {
                var nova = e = new Entrada();
                _em[chave] = nova;
                nova.Tarefa = Task.Run(async () =>
                {
                    try { return await trabalho(nova.Cancelar.Token); }
                    finally { lock (_trava) { if (_em.TryGetValue(chave, out var atual) && ReferenceEquals(atual, nova)) _em.Remove(chave); } }
                });
            }
            e.Interessados++;
        }
        try { return await e.Tarefa.WaitAsync(cancelar); }
        finally
        {
            bool ninguem;
            lock (_trava) ninguem = --e.Interessados == 0 && !e.Tarefa.IsCompleted;
            if (ninguem) _ = Task.Run(async () =>
            {
                // a graça: quem pede logo depois (a tela que se redesenha, o Início que abre, o próximo da fila) ainda encontra o download em curso; só cancela se ninguém apareceu
                await Task.Delay(_graca);
                lock (_trava)
                {
                    if (e.Interessados != 0 || e.Tarefa.IsCompleted) return;
                    if (_em.TryGetValue(chave, out var atual) && ReferenceEquals(atual, e)) _em.Remove(chave); // quem chegar agora começa outro
                    try { e.Cancelar.Cancel(); } catch (ObjectDisposedException) { }
                }
            });
        }
    }

    readonly TimeSpan _graca;
    public TrabalhoCompartilhado(TimeSpan? graca = null) { _graca = graca ?? TimeSpan.Zero; }
}
