using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace Streemu.Util;

/// <summary>
/// O amigo como <c>amigo-N</c> em tudo que sobe do celular (igual ao Windows, app/Streemu/Telemetria/Pseudonimos.cs, spec 018 D32): nome, apelido e id de
/// quem está na sala viram um número que vale só nesta abertura do app. Dois caminhos: na origem (<see cref="Para"/>, nos eventos da live) e no envio
/// (<see cref="Aplicar"/>, no texto do log e dos eventos). Melhor esforço: nome que o app nunca viu passa. Fica de fora a própria pessoa (o envio é identificado).
/// </summary>
public static class Pseudonimos
{
    public const string Prefixo = "amigo-";
    const string Convidado = "convidado";
    static readonly object _g = new();
    static readonly Dictionary<string, int> _numeros = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, int> _texto = new(StringComparer.OrdinalIgnoreCase);
    static int _ultimo;
    static Regex? _regex;

    /// <summary>Só os testes.</summary>
    public static void Reiniciar() { lock (_g) { _numeros.Clear(); _texto.Clear(); _ultimo = 0; _regex = null; } }

    /// <summary>Ensina um amigo (id e nome): os dois viram o mesmo <c>amigo-N</c>.</summary>
    public static void Registrar(string? id, string? nome) => Numero(id, nome);

    /// <summary>O <c>amigo-N</c> deste amigo (prefere o id). Sem id nem nome: nulo. "convidado" sem id volta como está.</summary>
    public static string? Para(string? id, string? nome)
    {
        if (string.Equals(nome?.Trim(), Convidado, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(id)) return Convidado;
        int n = Numero(id, nome);
        return n == 0 ? null : Prefixo + n;
    }

    static int Numero(string? id, string? nome)
    {
        id = id?.Trim(); nome = nome?.Trim();
        bool temId = !string.IsNullOrEmpty(id), temNome = !string.IsNullOrEmpty(nome) && !string.Equals(nome, Convidado, StringComparison.OrdinalIgnoreCase);
        if (!temId && !temNome) return 0;
        lock (_g)
        {
            int n = 0;
            if (temId && _numeros.TryGetValue(id!, out var porId)) n = porId;
            else if (temNome && _numeros.TryGetValue(nome!, out var porNome)) n = porNome;
            if (n == 0) n = ++_ultimo;
            if (temId) Guardar(id!, n);
            if (temNome) Guardar(nome!, n);
            return n;
        }
    }

    static void Guardar(string termo, int n)
    {
        if (_numeros.TryAdd(termo, n) && termo.Length >= 3)
        {
            _texto[termo] = n;
            var json = JavaScriptEncoder.Default.Encode(termo);
            if (json != termo) _texto[json] = n;
            var solto = JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(termo);
            if (solto != termo) _texto[solto] = n;
            _regex = null;
        }
    }

    static readonly HashSet<string> Reservadas = new(StringComparer.OrdinalIgnoreCase)
    {
        "live", "lives", "sala", "papel", "tipo", "erro", "aviso", "filme", "amigo", "grupo", "falha", "captura", "telemetria", "discord", "streemu",
        "transmissao", "transmite", "assiste", "envia", "ligacao", "sessao", "encerrada", "propria", "privada", "relay", "direto", "host", "viewer",
    };

    /// <summary>Apelido que também é um valor solto de JSON ou CSV (1080, 59.5, true, null): só entre aspas ou colchetes, senão a troca estragaria a linha e o evento se perderia. O preço: numa frase solta ("1080 parou de transmitir") esse apelido, que é só um número, fica como está.</summary>
    static string Termo(string k) => ValorSolto.IsMatch(k) ? "(?<=[\"\\[])" + Regex.Escape(k) + "(?=[\"\\]])" : Regex.Escape(k);
    static readonly Regex ValorSolto = new(@"^(?:[-+\d.,eE]+|true|false|null)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Troca cada amigo conhecido (nome ou id, palavra inteira, sem diferenciar maiúsculas) por <c>amigo-N</c>; chave de JSON não é trocada.</summary>
    public static string Aplicar(string texto)
    {
        if (texto.Length == 0) return texto;
        Regex r; Dictionary<string, int> mapa;
        lock (_g)
        {
            if (_texto.Count == 0) return texto;
            _regex ??= new Regex(@"(?<![\p{L}\p{N}])(" + string.Join("|", _texto.Keys.Where(k => !Reservadas.Contains(k)).DefaultIfEmpty("\uFFFF").OrderByDescending(k => k.Length).Select(Termo)) + @")(?![\p{L}\p{N}])(?!""\s*:)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            r = _regex; mapa = new Dictionary<string, int>(_texto, StringComparer.OrdinalIgnoreCase);
        }
        return r.Replace(texto, m => mapa.TryGetValue(m.Value, out var n) ? Prefixo + n : Prefixo + "0");
    }
}
