using System.Text.RegularExpressions;

namespace Streemu.Util;

/// <summary>
/// Tira o nome de arquivo de vídeo do texto que sai do celular. O título do filme diz o que a pessoa assiste (spec 018 do app Windows): a origem do log não o grava, e esta é a
/// segunda barreira, para o que escapa por outro caminho, como a mensagem de uma exceção do sistema com o caminho do arquivo. Espelha o <c>Higiene</c> do Windows, com os caminhos e os
/// <c>content://</c> do Android. Um título sem extensão não dá para reconhecer aqui: quem escreve no log é que não pode mandar.
/// </summary>
public static partial class SemNomeDeVideo
{
    const string Extensoes = "mkv|mp4|avi|mov|wmv|webm|m4v|flv|mpg|mpeg|m2ts|ogv|3gp";
    // só dentro de um caminho: soltas, "ts" e companhia também são palavras do log
    const string ExtensoesDeCaminho = Extensoes + "|ts|mts|vob|ogm|divx|asf|rmvb|f4v|3g2";

    // o provedor de arquivos põe o nome no fim do endereço (content://…/document/primary%3AMovies%2FNome.mkv)
    [GeneratedRegex(@"content://[^\s""'<>]+", RegexOptions.IgnoreCase)] private static partial Regex Conteudo();
    // as exceções de E/S do .NET citam o caminho entre aspas simples, com os espaços do nome (dentro de um JSON a aspa vem com a barra)
    [GeneratedRegex(@"(\\?[""'])[^""'\r\n]{1,400}?\.(?:" + Extensoes + @")\1", RegexOptions.IgnoreCase)] private static partial Regex EntreAspas();
    // caminho do armazenamento, ou o id de documento do Android ("primary:Movies/Nome.mkv", "1A2B-3C4D:…"): o nome pode ter espaço, apóstrofo e dois-pontos, então vai até a extensão. Apagar texto a mais é
    // melhor que deixar um pedaço do título
    [GeneratedRegex(@"(?:/(?:storage|sdcard|data|mnt)/|\b(?:primary|home|raw|[0-9A-F]{4}-[0-9A-F]{4}):)[^""\r\n]{1,400}?\.(?:" + ExtensoesDeCaminho + @")(?![A-Za-z0-9])", RegexOptions.IgnoreCase)] private static partial Regex Caminho();
    [GeneratedRegex(@"(?<![A-Za-z0-9])[^\s\\/""'<>|*?;,:]*[^\s\\/""'<>|*?;,:.]\.(?:" + Extensoes + @")(?![A-Za-z0-9])", RegexOptions.IgnoreCase)] private static partial Regex Solto();

    /// <summary>Ex.: <c>Could not find file '/data/x/Meu Filme.mkv'.</c> → <c>Could not find file '&lt;video&gt;'.</c></summary>
    public static string Limpar(string texto)
    {
        texto = Conteudo().Replace(texto, "content://<arquivo>");
        texto = Caminho().Replace(texto, "<video>");   // antes das aspas: um apóstrofo no nome fecharia a aspa no meio do título
        texto = EntreAspas().Replace(texto, "$1<video>$1");
        return Solto().Replace(texto, "<video>");
    }
}
