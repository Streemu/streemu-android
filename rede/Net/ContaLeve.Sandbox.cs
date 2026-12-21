#if DEBUG
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Streemu.Net;

/// <summary>
/// Só Debug (o Release nem compila isto): entrar na conta sem navegador nem código, para o sandbox de DEV (app/Sandbox). Quem chama já tem o
/// dispositivo e o segredo que o servidor de teste deu em /conta/login/retirar; aqui só se renova a sessão e se guarda como se o login tivesse terminado.
/// </summary>
public sealed partial class ContaLeve
{
    /// <summary>
    /// Renova com o dispositivo e o segredo dados; ok grava a sessão (e a lista de grupos). Falha deixa a conta como estava e diz o motivo.
    /// Espera a renovação em andamento (<c>_renovando</c>): sem isso o <see cref="AcessoAsync"/> poderia gravar a sessão velha por cima da nova. Quem chama já guardou a reserva da conta anterior.
    /// </summary>
    public async Task<(bool Ok, string? Erro)> EntrarComSessaoDeTesteAsync(string servidor, string? conta, string dispositivo, string segredo)
    {
        servidor = servidor.TrimEnd('/');
        await _renovando.WaitAsync();
        try
        {
            HttpStatusCode st; JsonObject? j;
            try { (st, j) = await Chamar(servidor, "/conta/renovar", ComPc(new JsonObject { ["dispositivo"] = dispositivo, ["segredo"] = segredo, ["apelido"] = "" })); }
            catch (Exception e) { return (false, $"sem resposta do servidor de teste ({servidor}): {e.GetType().Name}. Ele está no ar e o adb reverse da porta está feito?"); }   // o Android lança WebException, que o Chamar não pega
            if (st == 0) return (false, $"sem resposta do servidor de teste ({servidor}): ele está no ar e o adb reverse da porta está feito?");
            if (st != HttpStatusCode.OK || j?["acesso"] == null) return (false, $"o servidor de teste recusou a sessão ({(int)st} {Texto(j)})");
            ZerarNaMemoria();   // sem Apagar(): ele apagaria o arquivo, e o conta.json só muda no Guardar (a reserva da conta anterior já está em disco)
            Servidor = servidor; _dispositivo = dispositivo; ContaId = conta;
            _segredoCifrado = Convert.ToBase64String(_cifrar(Encoding.UTF8.GetBytes(segredo)));
            Guardar(j);
            return (true, null);
        }
        finally { _renovando.Release(); }
    }

    /// <summary>Relê o conta.json do disco (depois de o sandbox devolver o arquivo que havia antes, ou de apagar o dele). Espera a renovação em andamento.</summary>
    public async Task RecarregarDoDiscoAsync()
    {
        await _renovando.WaitAsync();
        try { ZerarNaMemoria(); Ler(); }
        finally { _renovando.Release(); }
    }

    void ZerarNaMemoria()
    {
        lock (_gate) { _acesso = null; _acessoExpira = 0; }
        Nome = null; NomeConhecido = false; Servidor = null; ContaId = null; _dispositivo = null; _segredoCifrado = null;
        Grupos = Array.Empty<GrupoDaConta>();
    }
}
#endif
