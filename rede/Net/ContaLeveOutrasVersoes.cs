using System.Net;
using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>
/// As rotas do cartão "outras versões" (spec 063, 4). Nada aqui lança nem vai para o log: servidor sem a rota (404), sem rede, demora ou resposta estranha
/// querem dizer "não mostra", em silêncio. Os dois pedidos só saem se a conta do aparelho ainda for a pedida.
/// </summary>
public sealed partial class ContaLeve
{
    const string RotaDasOutrasVersoes = "/conta/outras-versoes?de=android";

    /// <summary>O que falta para esta conta conhecer; nulo = não mostrar.</summary>
    public async Task<IReadOnlyList<string>?> OutrasVersoesAsync(string conta)
    {
        try
        {
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Get, RotaDasOutrasVersoes, null, conta);
            return texto == null && st == HttpStatusCode.OK ? OutrasVersoes.LerFaltam(j) : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>"mostrou", "ver" ou "fechou". Verdadeiro só com o <c>ok</c> do servidor.</summary>
    public async Task<bool> ResponderOutrasVersoesAsync(string conta, string acao)
    {
        try
        {
            var (st, j, texto) = await ChamarComTokenAsync(HttpMethod.Post, RotaDasOutrasVersoes, new JsonObject { ["acao"] = acao }, conta);
            return texto == null && st == HttpStatusCode.OK && j?["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) && ok;
        }
        catch (Exception) { return false; }
    }
}
