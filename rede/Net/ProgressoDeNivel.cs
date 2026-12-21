using System.Text.Json.Nodes;
using Streemu.Util;

namespace Streemu.Net;

/// <summary>
/// Onde a conta está na barra de XP (spec 042, 7.2.1): o nível, os minutos já andados dentro dele (<see cref="Atual"/>), o custo do próximo nível
/// (<see cref="Proximo"/>) e o total acumulado. 1 XP = 1 minuto de uso (curva <c>min(144, 16 + 8n)</c>, spec 044, 4.4). Os números são SEMPRE os do servidor
/// (<c>xp_conta</c> do <c>GET /conta/insignia</c>): o app não calcula curva, então mudar a curva lá não exige mudar aqui. O servidor só manda o <c>xp_conta</c> para
/// conta que aceitou a interface nova; sem ele a barra não existe. Cópia do <c>Net/ProgressoDeNivel.cs</c> do app Windows (sem a parte de teste da vitrine).
/// </summary>
public sealed record ProgressoDeNivel(int Nivel, int Atual, int Proximo, int Total)
{
    /// <summary>De 0 a 1, sempre abaixo de 1: a barra só fecha quando o nível sobe.</summary>
    public double Fracao => Proximo > 0 ? Math.Clamp((double)Atual / Proximo, 0, 0.999) : 0;

    /// <summary>"Nível 7 · 28/72 XP": o texto curto da barra.</summary>
    public string Texto => $"Nível {Nivel} · {Atual}/{Proximo} XP";

    /// <summary>
    /// Lê o <c>xp_conta</c> da resposta (<c>atual</c>, <c>proximo</c>, <c>total</c>); o nível é o <c>nivel_conta</c> da mesma resposta. Nulo se faltar o objeto, o nível ou um campo,
    /// se algum número não for inteiro ou se o custo do próximo nível não for positivo: servidor antigo ou resposta torta nunca desenha barra nem derruba a leitura.
    /// </summary>
    public static ProgressoDeNivel? DoJson(JsonNode? raiz)
    {
        if (raiz is not JsonObject j || j["xp_conta"] is not JsonObject xp) return null;
        if (Inteiro(j["nivel_conta"]) is not { } nivel || Inteiro(xp["atual"]) is not { } atual || Inteiro(xp["proximo"]) is not { } proximo || Inteiro(xp["total"]) is not { } total) return null;
        if (nivel < 0 || atual < 0 || proximo <= 0 || total < 0) return null;
        return new ProgressoDeNivel(nivel, Math.Min(atual, proximo - 1), proximo, total);
    }

    static int? Inteiro(JsonNode? no) => JsonSeguro.Inteiro(no) is { } l && l >= int.MinValue && l <= int.MaxValue ? (int)l : null;
}
