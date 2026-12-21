using Streemu.Filme;

namespace Streemu.Proto.Filme;

/// <summary>
/// A decisão de um <see cref="PlayerStream.Ir"/>, passo a passo e sem Android nem relógio próprio (quem chama passa o tempo em ms): o PlayerStream executa o passo, o teste o simula.
/// Um plano por <c>Ir</c>. Cuida de três coisas além de achar o quadro-chave:
/// <list type="bullet">
/// <item>o relógio do ponto: tocando, o filme anda enquanto se espera, e o ponto acompanha desde o INÍCIO do Ir (esperar com a rede caída também conta);</item>
/// <item>o buraco que o SRT deixou depois de uma queda (<see cref="CacheTs.Lugar.Buraco"/>): perto do fim espera ou abre nele, longe pede recarga ao anfitrião;</item>
/// <item>o freio dos pedidos de recarga (<see cref="PedidosDeRecarga"/>).</item>
/// </list>
/// </summary>
public sealed class PlanoDoIr(double alvo, long inicioMs, PedidosDeRecarga pedidos)
{
    /// <summary>Até quanto falta para o fim útil do buraco ainda compensa esperar, em vez de pedir ao anfitrião para reabrir o envio (que reinicia o SRT de todos).</summary>
    public const double EsperaMaxS = 5;
    /// <summary>Sem o quadro-chave depois do buraco: com o fluxo andando há menos que isto, ele ainda vem; sem andar, o ponto conta como perdido.</summary>
    public const long FluxoParadoMs = 3000;

    public enum Acao { Esperar, Abrir, Recarregar }

    /// <param name="Cache">De onde abrir (o cache de antes da queda, se o ponto está nele).</param>
    /// <param name="Pos">Posição em bytes do quadro-chave.</param>
    /// <param name="Chave">Carimbo do quadro-chave.</param>
    /// <param name="Ponto">O ponto do filme em que abrir (o do relógio; o fim do buraco quando se abre nele).</param>
    /// <param name="NoBuraco">O ponto caiu num buraco do que chegou (para o log).</param>
    /// <param name="FimDoBuraco">Onde o filme volta a ter imagem (NaN: o quadro-chave depois do buraco ainda não chegou).</param>
    public readonly record struct Passo(Acao Acao, CacheTs? Cache, long Pos, double Chave, double Ponto, bool NoBuraco, double FimDoBuraco, string? Motivo);

    double _s = alvo;
    readonly long _inicio = inicioMs;
    long _ultimoMs = inicioMs;
    double _ptsVisto = double.NaN;
    long _andouEm = inicioMs;

    /// <summary>O ponto do filme que o plano persegue agora.</summary>
    public double Ponto => _s;

    /// <param name="c">O cache da época mais nova.</param>
    /// <param name="anterior">O trecho de antes da queda, que o player ainda tem (ou nulo).</param>
    /// <param name="querTocar">O player foi mandado tocar. Falso NÃO quer dizer filme pausado: a Sessao pausa o player antes de cada Ir e só depois dá play no instante certo.</param>
    public Passo Proximo(CacheTs c, CacheTs? anterior, long agoraMs, bool querTocar)
    {
        if (querTocar) _s += (agoraMs - _ultimoMs) / 1000.0;
        _ultimoMs = agoraMs;
        double s = _s;
        var r = c.Procurar(s, out long pos, out double kf);
        if (r == CacheTs.Lugar.Pronto) return new(Acao.Abrir, c, pos, kf, s, false, double.NaN, null);
        // o SRT caiu e voltou nesta época: o ponto pode estar no trecho de antes da queda, que o player ainda tem
        if (r is CacheTs.Lugar.Antes or CacheTs.Lugar.Buraco && anterior != null && anterior.Procurar(s, out long posA, out double kfA) == CacheTs.Lugar.Pronto)
            return new(Acao.Abrir, anterior, posA, kfA, s, false, double.NaN, null);

        // só pede depois de a época atual ter mandado dados que não têm o ponto, e uma vez por época: época ainda abrindo (nenhum byte; o anfitrião recomprimindo um 4K
        // pesado leva vários s) ou pausada esperando só alimentava o laço de épocas do anfitrião (caso de 22/11, um pedido a cada 4 s)
        bool temDados = c.Bytes > 0 && !double.IsNaN(c.PtsMax);
        if (temDados) { _pedidos.Chegou(c.PtsMax, agoraMs); if (!c.PtsMax.Equals(_ptsVisto)) { _ptsVisto = c.PtsMax; _andouEm = agoraMs; } }

        bool buraco = r == CacheTs.Lugar.Buraco;
        double fim = buraco ? kf : double.NaN;
        if (buraco)
        {
            if (double.IsNaN(fim))
            {
                // a conexão voltou no meio de um GOP: o quadro-chave de depois do buraco ainda vem, se o fluxo está andando
                if (agoraMs - _andouEm < FluxoParadoMs) return new(Acao.Esperar, null, 0, double.NaN, s, true, fim, null);
            }
            else if (fim - s <= EsperaMaxS)
            {
                // tocando, o relógio chega ao fim do buraco sozinho: abrir antes mostraria o filme adiantado. Com o player parado a Sessao dá o play no instante certo e acerta o relógio
                // depois (ela pausa o player antes de cada Ir, mesmo com o filme tocando): abre já no fim do buraco
                if (querTocar) return new(Acao.Esperar, null, 0, double.NaN, s, true, fim, null);
                if (c.Procurar(fim, out long posF, out double kfF) == CacheTs.Lugar.Pronto) return new(Acao.Abrir, c, posF, kfF, fim, true, fim, null);
            }
        }
        // a conexão voltou um pouco à frente do ponto: tocando, o relógio chega lá antes de o anfitrião reabrir o envio para todos
        if (r == CacheTs.Lugar.Antes && querTocar && c.PrimeiraChave - s <= EsperaMaxS) return new(Acao.Esperar, null, 0, double.NaN, s, false, double.NaN, null);
        // o anfitrião pode adiar ou descartar o pedido (época recém-aberta): os primeiros repetem a cada 6 s, em vez de esperar os 15 s do fim (caso de 23/11)
        bool perdido = r is CacheTs.Lugar.Antes or CacheTs.Lugar.Buraco;
        if (temDados && _pedidos.Pedir(perdido, agoraMs - _inicio, agoraMs))
        {
            string motivo = r == CacheTs.Lugar.Antes ? "ficou antes do que chegou" : buraco ? "caiu num buraco do que chegou" : "não chegou em 12 s";
            return new(Acao.Recarregar, null, 0, double.NaN, s, buraco, fim, $"o ponto {s:F1} s {motivo}");
        }
        return new(Acao.Esperar, null, 0, double.NaN, s, buraco, fim, null);
    }

    readonly PedidosDeRecarga _pedidos = pedidos;
}
