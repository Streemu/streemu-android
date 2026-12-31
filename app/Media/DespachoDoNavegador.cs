namespace Streemu.Media;

enum DestinoWeb
{
    /// <summary>A sessão não é de uma live que eu assisto: segue para quem atende os meus espectadores do navegador.</summary>
    NaoEMinha,
    /// <summary>É de uma live que eu assisto, mas não vale (outra conexão, repetida).</summary>
    Ignorar,
    Tratar,
    /// <summary>Candidato que chegou antes da resposta: fica em fila.</summary>
    Guardar,
}

/// <summary>O que o app lembra de uma sessão do navegador que ele assiste, para decidir o que fazer com cada <c>web_*</c>.</summary>
readonly record struct SessaoAssistida(string PeerId, bool Respondida, string? Cx, bool VideoLigado);

/// <summary>
/// A mesma mensagem <c>web_*</c> pode ser de uma live que eu assisto ou de alguém que me assiste pelo navegador (spec 045, seção 13): quem separa é a sessão.
/// Só o dono da sessão mexe nela; a resposta fixa a conexão (<c>cx</c>) e, com o vídeo já ligado, parar e recusar valem de qualquer conexão da mesma conta
/// (a sala do navegador pode ter caído e voltado).
/// </summary>
static class DespachoDoNavegador
{
    public static DestinoWeb Decidir(string tipo, string de, string? cx, SessaoAssistida? minha)
    {
        if (tipo is not ("web_resposta" or "web_candidato" or "web_parar" or "web_recusado")) return DestinoWeb.NaoEMinha;
        // sessão minha com outro remetente: não é desta conversa (quem atende os meus espectadores confere o dono do jeito dele)
        if (minha is not { } s || s.PeerId != de) return DestinoWeb.NaoEMinha;
        bool mesmaConexao = cx == s.Cx;
        return tipo switch
        {
            "web_resposta" => s.Respondida ? DestinoWeb.Ignorar : DestinoWeb.Tratar,
            "web_candidato" => !s.Respondida ? DestinoWeb.Guardar : mesmaConexao ? DestinoWeb.Tratar : DestinoWeb.Ignorar,
            // a recusa pode vir no lugar da resposta
            _ => s.VideoLigado || !s.Respondida || mesmaConexao ? DestinoWeb.Tratar : DestinoWeb.Ignorar,
        };
    }
}
