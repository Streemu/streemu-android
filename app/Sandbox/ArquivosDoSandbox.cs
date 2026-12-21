#if (DEBUG && STREEMU_DEV) || STREEMU_TESTE_SANDBOX
using System.Text.Json.Nodes;

namespace Streemu.Proto.Sandbox;

/// <summary>
/// Os arquivos do sandbox e o que protege a conta de verdade que o aparelho já tinha. Sem Android (puro C#): testes/Rede o compila junto
/// (STREEMU_TESTE_SANDBOX) e prova os caminhos de perda de conta. Só existe no build DEV (<c>DEBUG &amp;&amp; STREEMU_DEV</c>) e no teste.
/// <para>
/// Regra de ouro: o <c>conta.json</c> que o app já tinha NUNCA é apagado nem sobrescrito sem uma reserva completa gravada antes
/// (<c>conta.antes.json</c>, com fsync, atômica). O marcador (<c>config.json</c>) só nasce depois da reserva. Ordem da entrada: reserva → marcador → troca da conta.
/// A saída devolve a reserva com um <c>Move</c> que substitui o arquivo de uma vez (nenhum instante sem conta). Uma reserva que já existe não é sobrescrita.
/// Sem marcador o sandbox não está ligado e <c>sair</c> não toca em nada. Se a pessoa entrou de verdade por cima (o servidor do conta.json deixa de ser o do
/// marcador), o sandbox se desliga sozinho e a reserva velha vai para <c>conta.antes.descartada.json</c>: nunca volta por cima do login novo.
/// </para>
/// </summary>
sealed class ArquivosDoSandbox
{
    public string Conta { get; }
    public string Pasta { get; }
    public string Marcador => Path.Combine(Pasta, "config.json");
    public string Reserva => Path.Combine(Pasta, "conta.antes.json");
    public string ReservaDescartada => Path.Combine(Pasta, "conta.antes.descartada.json");
    /// <summary>Onde ficam os arquivos que o script copia para o app (filmes de teste): nunca na pasta dos marcadores.</summary>
    public string PastaDeArquivos => Path.Combine(Pasta, "arquivos");

    public ArquivosDoSandbox(string pastaFiles)
    {
        Conta = Path.Combine(pastaFiles, "conta.json");
        Pasta = Path.Combine(pastaFiles, "sandbox");
        Directory.CreateDirectory(Pasta);
    }

    public bool Ligado => File.Exists(Marcador);

    /// <summary>O servidor gravado no conta.json do disco (nulo sem arquivo, ilegível ou sem servidor).</summary>
    public string? ServidorDaConta()
    {
        try { return File.Exists(Conta) && JsonNode.Parse(File.ReadAllText(Conta)) is JsonObject j ? j["servidor"]?.GetValue<string>() : null; }
        catch (Exception) { return null; }
    }

    public string? ServidorDoMarcador()
    {
        try { return Ligado && JsonNode.Parse(File.ReadAllText(Marcador)) is JsonObject j ? j["servidor"]?.GetValue<string>() : null; }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// O servidor do sandbox, se ele está ligado e ainda vale. Se a conta do disco é de outro servidor (a pessoa entrou de verdade por cima), desliga: apaga o marcador
    /// e põe a reserva velha de lado. Nunca mexe no conta.json. <paramref name="desligouSozinho"/> diz se foi isso que aconteceu.
    /// </summary>
    public string? ServidorLigadoValido(out bool desligouSozinho)
    {
        desligouSozinho = false;
        if (!Ligado) return null;
        string? marcado = ServidorDoMarcador(), daConta = ServidorDaConta();
        // conta.json ausente (a saída parou no meio) ainda é sandbox: a reserva continua valendo
        if (marcado != null && (daConta == null || daConta == marcado)) return marcado;
        try { File.Delete(Marcador); } catch (Exception) { }
        try { if (File.Exists(Reserva)) File.Move(Reserva, ReservaDescartada, overwrite: true); } catch (Exception) { }
        desligouSozinho = true;
        return null;
    }

    /// <summary>O que a entrada gravou, para desfazer se o servidor recusar a sessão.</summary>
    public sealed record Preparo(bool CriouReserva, byte[]? MarcadorAntigo);

    /// <summary>Antes de mexer na conta: reserva (se há conta e ainda não há reserva) e depois o marcador. Chame <see cref="ServidorLigadoValido"/> antes.</summary>
    public Preparo Preparar(JsonObject marcador)
    {
        bool criou = false;
        if (!Ligado && !File.Exists(Reserva) && File.Exists(Conta))
        {
            GravarAtomico(Reserva, File.ReadAllBytes(Conta));
            criou = true;
        }
        byte[]? antigo = Ligado ? File.ReadAllBytes(Marcador) : null;
        GravarAtomico(Marcador, System.Text.Encoding.UTF8.GetBytes(marcador.ToJsonString()));
        return new Preparo(criou, antigo);
    }

    /// <summary>A entrada falhou (o servidor recusou): volta ao que era. A conta nunca foi tocada.</summary>
    public void Desfazer(Preparo p)
    {
        try
        {
            if (p.MarcadorAntigo != null) GravarAtomico(Marcador, p.MarcadorAntigo);
            else File.Delete(Marcador);
            if (p.CriouReserva) File.Delete(Reserva);
        }
        catch (Exception) { }
    }

    public enum Saida { NaoEstavaLigado, DesligouSozinho, Restaurou, SemContaAnterior }

    /// <summary>
    /// A saída. Sem marcador não faz nada. Com ele: devolve a reserva por cima do conta.json (um Move que substitui) ou, sem reserva (o aparelho não tinha conta),
    /// apaga só a sessão do sandbox. Quem chama relê o conta.json depois.
    /// </summary>
    public Saida Sair()
    {
        if (!Ligado) return Saida.NaoEstavaLigado;
        if (ServidorLigadoValido(out bool sozinho) == null) return sozinho ? Saida.DesligouSozinho : Saida.NaoEstavaLigado;
        Saida r;
        if (File.Exists(Reserva)) { File.Move(Reserva, Conta, overwrite: true); r = Saida.Restaurou; }
        else { try { File.Delete(Conta); } catch (Exception) { } r = Saida.SemContaAnterior; }
        File.Delete(Marcador);
        return r;
    }

    /// <summary>Grava num arquivo temporário, força para o disco (fsync) e só então troca: ou o arquivo está inteiro ou não existe.</summary>
    static void GravarAtomico(string destino, byte[] dados)
    {
        var tmp = destino + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(dados, 0, dados.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, destino, overwrite: true);
    }
}
#endif
