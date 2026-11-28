using Android.Content;
using Streemu.Acompanhar;

namespace Streemu.Proto.Acompanhar;

/// <summary>
/// Os amigos que a pessoa marcou em "Continuar assistindo" (spec 038) e o prazo padrão da espera. Fica só no aparelho (SharedPreferences "streemu"),
/// nunca vai à sala nem à telemetria: o amigo não sabe que é acompanhado. A lista é a mesma instância que a regra lê, então marcar vale na hora.
/// Ex.: <c>EstadoDeAcompanhar.Definir("c-ana", 10)</c> espera 10 min; <c>0</c> espera até a Ana voltar; <c>null</c> desmarca.
/// </summary>
static class EstadoDeAcompanhar
{
    const string ChaveAmigos = "acompanhar_amigos", ChavePadrao = "acompanhar_padrao_min";
    public const int PrazoPadraoDeFabrica = 10;

    static ISharedPreferences? _prefs;
    static readonly Dictionary<string, int> _amigos = new();

    /// <summary>Id do amigo → minutos (5, 10 ou 20; 0 = até ele voltar; negativo = usar o prazo padrão). Só a thread da tela escreve.</summary>
    public static IReadOnlyDictionary<string, int> Amigos => _amigos;
    public static int PrazoPadraoMinutos { get; private set; } = PrazoPadraoDeFabrica;

    public static void Carregar(Context c)
    {
        _prefs = c.GetSharedPreferences("streemu", FileCreationMode.Private)!;
        PrazoPadraoMinutos = _prefs.GetInt(ChavePadrao, PrazoPadraoDeFabrica);
        _amigos.Clear();
        foreach (var (id, min) in AmigosAcompanhadosJson.Ler(_prefs.GetString(ChaveAmigos, null))) _amigos[id] = min;
    }

    public static bool Acompanha(string amigoId) => _amigos.ContainsKey(amigoId);

    /// <summary><paramref name="minutos"/> nulo desmarca o amigo.</summary>
    public static void Definir(string amigoId, int? minutos)
    {
        if (minutos is null) _amigos.Remove(amigoId); else _amigos[amigoId] = minutos.Value;
        _prefs?.Edit()?.PutString(ChaveAmigos, AmigosAcompanhadosJson.Escrever(_amigos))?.Apply();
    }
}
