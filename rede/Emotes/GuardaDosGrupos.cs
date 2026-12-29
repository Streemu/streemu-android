using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Streemu.Net;

namespace Streemu.Emotes;

/// <summary>
/// As listas de emotes dos grupos no disco (spec 061, 6.4): o menu vale ao abrir o app, mesmo sem rede. Nada de quem enviou vai para o disco (conta, hora, novidade,
/// impedidos). Uma pasta por conta; sair do grupo, ser removido, sair da conta ou excluí-la apagam. Só quem lê e grava é o leitor das listas, fora da thread da tela.
/// </summary>
public sealed class GuardaDosGrupos
{
    const int Teto = 512 * 1024;
    readonly string _pasta;
    readonly HashSet<string> _entregues = new(StringComparer.Ordinal), _doDisco = new(StringComparer.Ordinal);

    /// <param name="raiz">A pasta de todas as contas (no cache do app).</param>
    public GuardaDosGrupos(string raiz, string conta) => _pasta = Path.Combine(raiz, Limpo(conta));

    static string Limpo(string id) => new([.. id.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-')]);
    string Arquivo(string grupo) => Path.Combine(_pasta, Limpo(grupo) + ".json");

    /// <summary>
    /// O leitor das listas com o disco na frente: a primeira leitura de um grupo guardado sai do disco (quem chama relê em seguida, ver <see cref="Entregues"/>);
    /// as outras vão à rede. Lista boa é guardada; grupo sem o recurso ou de que saí é apagado. Falha não mexe em nada.
    /// </summary>
    public Func<string, string?, Task<RespostaDosEmotes>> Leitor(Func<string, string?, Task<RespostaDosEmotes>> rede) => async (grupo, etag) =>
    {
        bool primeira;
        lock (_entregues) primeira = !_entregues.Contains(grupo);
        if (primeira && Ler(grupo) is { } guardada)
        {
            lock (_entregues) { _entregues.Add(grupo); _doDisco.Add(grupo); }
            return new(200, guardada.Json, guardada.Etag);
        }
        lock (_entregues) _entregues.Add(grupo);
        var r = await rede(grupo, etag);
        if (r.Status == 200 && r.Json != null) Guardar(grupo, r.Json, r.Etag);
        else if (r.Status is 403 or 404) Apagar(grupo);
        return r;
    };

    /// <summary>Se a última leitura deste grupo saiu do disco e ainda não foi conferida no servidor. Responde uma vez.</summary>
    public bool VeioDoDisco(string grupo) { lock (_entregues) return _doDisco.Remove(grupo); }

    public (string Json, string? Etag)? Ler(string grupo)
    {
        try
        {
            var arquivo = Arquivo(grupo);
            if (!File.Exists(arquivo) || new FileInfo(arquivo).Length > Teto) return null;
            if (JsonNode.Parse(File.ReadAllText(arquivo)) is not JsonObject o || o["lista"] is not JsonObject lista) return null;
            return (lista.ToJsonString(), o["etag"] is JsonValue v && v.TryGetValue(out string? etag) ? etag : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    public void Guardar(string grupo, string json, string? etag)
    {
        // o que não é uma lista que se entende não substitui a boa
        if (ListaDoGrupo.Ler(json, grupo) is not { } lista) return;
        var emotes = new JsonArray();
        foreach (var e in lista.Emotes)
        {
            var item = new JsonObject
            {
                ["nome"] = e.Nome, ["id"] = e.Id,
                ["estado"] = e.Emote.Estado switch { EstadoDoEmote.Ativo => "ativo", EstadoDoEmote.Bloqueado => "bloqueado", _ => "retirado" },
                ["meu"] = e.Meu,
            };
            if (e.Emote.Quadros > 1) { item["quadros"] = e.Emote.Quadros; item["ms"] = e.Emote.Ms; }
            emotes.Add(item);
        }
        var guardado = new JsonObject
        {
            ["lista"] = new JsonObject
            {
                ["formato"] = 1, ["versao"] = lista.Versao, ["limite"] = lista.Limite, ["pode_adicionar"] = lista.PodeAdicionar, ["dono"] = lista.Dono, ["todos"] = lista.Todos,
                ["emotes"] = emotes,
            },
        };
        // com o ETag do dono, um 304 manteria a lista sem quem enviou: ele sempre relê inteira
        if (!lista.Dono && etag != null) guardado["etag"] = etag;
        try
        {
            Directory.CreateDirectory(_pasta);
            var temporario = Arquivo(grupo) + ".tmp";
            File.WriteAllText(temporario, guardado.ToJsonString(), new UTF8Encoding(false));
            File.Move(temporario, Arquivo(grupo), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Apagar(string grupo)
    {
        try { File.Delete(Arquivo(grupo)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { }
    }

    /// <summary>Só ficam os grupos que ainda são meus.</summary>
    public void Manter(IEnumerable<string> grupos)
    {
        var ficam = grupos.Select(g => Limpo(g) + ".json").ToHashSet(StringComparer.Ordinal);
        try
        {
            if (!Directory.Exists(_pasta)) return;
            foreach (var arquivo in Directory.GetFiles(_pasta))
                if (!ficam.Contains(Path.GetFileName(arquivo))) File.Delete(arquivo);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        lock (_entregues) _entregues.RemoveWhere(g => !ficam.Contains(Limpo(g) + ".json"));
    }

    /// <summary>Saiu da conta: nada de nenhuma conta fica.</summary>
    public static void ApagarTudo(string raiz)
    {
        try { if (Directory.Exists(raiz)) Directory.Delete(raiz, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
