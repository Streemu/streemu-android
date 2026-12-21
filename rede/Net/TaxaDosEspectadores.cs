using System.Text.Json.Nodes;
using Streemu.Util;

namespace Streemu.Net;

/// <summary>
/// A taxa do monitor de cada espectador (<c>taxa_espectador {sessao, hz}</c>, spec do FPS da live; espelho de MainForm.FpsDaLive.cs no Windows) e o teto de FPS que ela impõe
/// a quem transmite: o menor monitor entre quem assiste, nunca abaixo de 60 e só para live acima de 60. Cada taxa vale 75 s (o espectador renova a cada 30 s, então duas
/// mensagens perdidas ainda cabem). Sem timer: a validade se confere quando alguém pergunta. Lógica pura, o relógio vem de quem chama.
/// </summary>
public sealed class TaxaDosEspectadores
{
    public const string Tipo = "taxa_espectador";
    public const int Piso = 60, HzMinimoValido = 24, HzMaximoValido = 1000;
    public static readonly TimeSpan Validade = TimeSpan.FromSeconds(75);

    readonly object _gate = new();
    readonly Dictionary<string, (int Hz, DateTime Quando)> _por = new();

    /// <summary>A taxa dita pela mensagem, ou nulo se faltou, não é inteiro ou está fora da faixa de monitor.</summary>
    public static int? Ler(JsonObject? msg)
    {
        long? hz = JsonSeguro.Numero(msg?["hz"]) is double d && d == Math.Floor(d) ? (long)d : null;
        return hz is >= HzMinimoValido and <= HzMaximoValido ? (int)hz : null;
    }

    /// <summary>Guarda a taxa da sessão (a validade recomeça). Devolve false se a mensagem não trouxe taxa válida.</summary>
    public bool Registrar(string sessao, JsonObject? msg, DateTime agora)
    {
        if (sessao == "" || Ler(msg) is not int hz) return false;
        lock (_gate) _por[sessao] = (hz, agora);
        return true;
    }

    public void Esquecer(string sessao) { lock (_gate) _por.Remove(sessao); }

    public void Limpar() { lock (_gate) _por.Clear(); }

    /// <summary>O menor monitor entre quem renovou a taxa há menos de 75 s (nulo = ninguém disse). Jogue fora o que venceu.</summary>
    public int? Menor(DateTime agora)
    {
        lock (_gate)
        {
            int? menor = null;
            foreach (var k in _por.Where(p => agora - p.Value.Quando > Validade).Select(p => p.Key).ToList()) _por.Remove(k);
            foreach (var p in _por.Values) if (menor == null || p.Hz < menor) menor = p.Hz;
            return menor;
        }
    }

    /// <summary>O FPS que a live pode ter: o pedido, limitado pelo menor monitor, mas só se o pedido passa de 60 e nunca abaixo de 60. Pedido de 60 ou menos fica como está.</summary>
    public static int Teto(int fpsPedido, int? menorHz)
    {
        if (fpsPedido <= Piso || menorHz is not int hz) return fpsPedido;
        return Math.Max(Piso, Math.Min(fpsPedido, hz));
    }

    /// <summary>O teto de agora para o FPS pedido (ver <see cref="Teto"/>).</summary>
    public int Teto(int fpsPedido, DateTime agora) => Teto(fpsPedido, Menor(agora));
}
