#if DEBUG && STREEMU_DEV
using System.Text.Json.Nodes;
using Streemu.Net;

namespace Streemu.Proto;

/// <summary>Só no build DEV (sandbox, app/Sandbox): o que o sandbox precisa de dentro da Sessao, que é privado.</summary>
static partial class Sessao
{
    /// <summary>Fecha a sala e esquece o grupo, sem tocar na conta (o sandbox vai trocar de conta ou de servidor).</summary>
    internal static void SandboxFecharSala()
    {
        FecharSalas();
        GrupoId = null;
        Avisar();
    }

    /// <summary>O grupo guardado nas preferências (o último que a sala abriu).</summary>
    internal static string? SandboxGrupoSalvo => _prefs.GetString("grupo", null);

    /// <summary>Esquece o que era da conta anterior (fichário, avatares, sessões do Cinema) quando o sandbox entra ou sai.</summary>
    internal static void SandboxLimparDaConta()
    {
        Insignias.FicharioDoApp.Limpar();
        Filme.CinemaSala.Zerar();
        _prefs.Edit()!.Remove("grupo")!.Apply();
    }

    /// <summary>Nome da conta, grupos e papel de cada membro online (para a ação "estado").</summary>
    internal static JsonObject SandboxSala()
    {
        var o = new JsonObject { ["grupo"] = GrupoId, ["grupo_nome"] = NomeDoGrupo };
        var sala = Sala;
        o["conectada"] = sala?.Connected == true;
        o["status"] = sala?.Status;
        var online = new JsonArray();
        if (sala != null)
            foreach (var m in sala.Members)
                online.Add((JsonNode)new JsonObject { ["id"] = m.Id, ["nome"] = m.Nick, ["eu"] = m.Id == sala.MyId, ["versao"] = m.Version, ["live"] = m.Live?.StreamId });
        o["online"] = online;
        return o;
    }
}
#endif
