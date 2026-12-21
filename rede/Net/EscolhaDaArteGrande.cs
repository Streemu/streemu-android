namespace Streemu.Net;

/// <summary>De onde vem a imagem da carta grande parada (sem o motor): a regra, separada do Android para o teste poder cobri-la.</summary>
public enum FonteDaArteGrande
{
    /// <summary>Nada a trocar: fica o que já está na tela (a miniatura, com ou sem moldura).</summary>
    Nenhuma,
    /// <summary>A carta com moldura que já está composta no disco.</summary>
    MolduraEmCache,
    /// <summary>A arte sem moldura que já está composta no disco (só quando o pacote não traz moldura).</summary>
    SimplesEmCache,
    /// <summary>Compor do pacote, com moldura.</summary>
    ComporMoldura,
    /// <summary>Compor do pacote, sem moldura (o pacote não traz moldura).</summary>
    ComporSimples,
}

public static class EscolhaDaArteGrande
{
    /// <summary>
    /// Regra: com moldura em cache, ela; a arte sem moldura só vale se o pacote já se mostrou sem moldura (<paramref name="semMoldura"/>), nunca para trocar uma carta com borda por uma sem;
    /// compor só com <paramref name="baixar"/> e fora de live (a revelação e a live só usam cache).
    /// </summary>
    public static FonteDaArteGrande Escolher(bool molduraEmCache, bool simplesEmCache, bool semMoldura, bool emLive, bool baixar)
    {
        if (!semMoldura && molduraEmCache) return FonteDaArteGrande.MolduraEmCache;
        if (semMoldura && simplesEmCache) return FonteDaArteGrande.SimplesEmCache;
        if (baixar && !emLive) return semMoldura ? FonteDaArteGrande.ComporSimples : FonteDaArteGrande.ComporMoldura;
        return FonteDaArteGrande.Nenhuma;
    }
}
