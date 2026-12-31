namespace Streemu.Media;

/// <summary>Um formato que o navegador ofereceu: o número (payload type) e a linha <c>fmtp</c> dele.</summary>
readonly record struct FormatoOferecido(int Numero, string Fmtp);

/// <summary>Escolhe, na oferta do navegador, com que H.264 e Opus responder. Texto puro, sem a biblioteca de WebRTC.</summary>
static class PonteSaidaOferta
{
    // Os encoders do app geram Main ou High; o navegador decodifica os dois com o mesmo decodificador. Main primeiro: na prova T4, High custou bem mais CPU.
    static readonly string[] PerfisPreferidos = ["4d", "64", "42"];

    /// <summary>H.264 com <c>packetization-mode=1</c>, no perfil preferido. Ex.: <c>H264(sdp).Numero</c> → 102.</summary>
    public static FormatoOferecido H264(string sdp) => Formatos(sdp, "H264/90000")
        .Where(f => f.Fmtp.Contains("packetization-mode=1", StringComparison.Ordinal))
        .OrderBy(f => Preferencia(f.Fmtp))
        .Select(f => (FormatoOferecido?)f)
        .FirstOrDefault() ?? throw new InvalidDataException("A oferta do navegador não tem H.264 com packetization-mode=1.");

    public static FormatoOferecido Opus(string sdp) => Formatos(sdp, "opus/48000/2")
        .Select(f => (FormatoOferecido?)f)
        .FirstOrDefault() ?? throw new InvalidDataException("A oferta do navegador não tem opus/48000/2.");

    static int Preferencia(string fmtp)
    {
        int i = fmtp.IndexOf("profile-level-id=", StringComparison.OrdinalIgnoreCase);
        if (i < 0 || i + 19 > fmtp.Length) return PerfisPreferidos.Length;
        int ordem = Array.IndexOf(PerfisPreferidos, fmtp.Substring(i + 17, 2).ToLowerInvariant());
        return ordem < 0 ? PerfisPreferidos.Length : ordem;
    }

    static IEnumerable<FormatoOferecido> Formatos(string sdp, string codec)
    {
        var linhas = sdp.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var linha in linhas.Where(l => l.StartsWith("a=rtpmap:", StringComparison.Ordinal) && l.EndsWith(" " + codec, StringComparison.OrdinalIgnoreCase)))
        {
            if (!int.TryParse(linha.AsSpan(9, linha.IndexOf(' ') - 9), out int numero)) continue;
            string prefixo = $"a=fmtp:{numero} ";
            string fmtp = linhas.FirstOrDefault(l => l.StartsWith(prefixo, StringComparison.Ordinal)) is { } f ? f[prefixo.Length..] : "";
            yield return new FormatoOferecido(numero, fmtp);
        }
    }
}
