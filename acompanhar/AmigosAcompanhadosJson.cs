using System.Text.Json;
using System.Text.Json.Nodes;

namespace Streemu.Acompanhar;

/// <summary>
/// O formato em que a lista de amigos acompanhados fica guardada no aparelho (spec 038): um objeto JSON "id do amigo" → minutos. Feito com
/// <see cref="JsonNode"/> e NÃO com <c>JsonSerializer</c> por reflexão: o app Android compila com <c>TrimMode=full</c>, onde a reflexão do serializador fica
/// desligada e lança <c>JsonSerializerIsReflectionDisabled</c> logo na abertura (as versões 0.1.19 e 0.1.20 travaram por isso; ver <c>arquivos/ContextosJson.cs</c>).
/// O build de Debug não faz trimming, então só um build de Release, ou o teste com a reflexão desligada, pega esse erro.
/// Ex.: <c>AmigosAcompanhadosJson.Ler(AmigosAcompanhadosJson.Escrever(lista))</c> devolve a mesma lista.
/// </summary>
public static class AmigosAcompanhadosJson
{
    public static string Escrever(IReadOnlyDictionary<string, int> amigos)
    {
        var objeto = new JsonObject();
        foreach (var (id, minutos) in amigos) objeto[id] = minutos;
        return objeto.ToJsonString();
    }

    /// <summary>Texto vazio, malformado ou de outro formato vira lista vazia, e entrada com valor que não é inteiro é ignorada: perder uma marca é melhor que travar a abertura do app.</summary>
    public static Dictionary<string, int> Ler(string? json)
    {
        var amigos = new Dictionary<string, int>();
        if (string.IsNullOrWhiteSpace(json)) return amigos;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject objeto) return amigos;
            foreach (var (id, valor) in objeto)
                if (valor is JsonValue v && v.TryGetValue<int>(out int minutos)) amigos[id] = minutos;
        }
        catch (JsonException) { }
        return amigos;
    }
}
