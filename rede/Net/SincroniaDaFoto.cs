using System.Text.Json.Nodes;
using Streemu.Util;

namespace Streemu.Net;

/// <summary>O lado do aparelho da foto: a cópia local, que continua sendo a mandada por P2P aos apps antigos.</summary>
public interface IFotoLocal
{
    /// <summary>Os arquivos para o primeiro envio automático da foto escolhida neste aparelho, ou null se não há o que mandar.</summary>
    (byte[] Grande, byte[] Mini)? ParaPrimeiroEnvio();
    /// <summary>A foto do servidor passa a ser a do aparelho. Falso se os bytes não abriram (tenta de novo na próxima).</summary>
    bool Adotar(byte[] grande);
    void Apagar();
}

/// <summary>
/// Quem manda na minha foto é o servidor (spec 058, 4): troca ou remoção feita em outro aparelho chega aqui, a foto de uma conta não passa para outra
/// e o primeiro envio automático acontece uma vez por conta, só para quem o servidor diz que nunca teve foto (<c>foto_ja_teve: false</c>). Uma operação por vez, para uma resposta velha não desfazer a escolha nova.
/// O registro (<paramref name="arquivo"/>) guarda de quem é a foto do aparelho, qual id ela copia e para quais contas o primeiro envio já está resolvido.
/// </summary>
public sealed class SincroniaDaFoto
{
    readonly ContaLeve _conta;
    readonly string _arquivo;
    readonly IFotoLocal _local;
    readonly SemaphoreSlim _uma = new(1, 1);
    readonly object _gate = new();
    string? _dono, _foto;
    readonly HashSet<string> _resolvidas = new();

    public SincroniaDaFoto(ContaLeve conta, string arquivo, IFotoLocal local)
    {
        _conta = conta; _arquivo = arquivo; _local = local;
        Ler();
    }

    /// <summary>Null = ainda não se sabe se o servidor guarda foto.</summary>
    public bool? ServidorGuarda { get; private set; }

    /// <summary>O id da minha foto no servidor, só se ela é da conta aberta agora.</summary>
    public string? MinhaFoto { get { lock (_gate) return _dono != null && _dono == _conta.ContaId ? _foto : null; } }

    /// <summary>Sem rede: a foto escolhida por outra conta neste aparelho sai antes de aparecer ou ir para alguém.</summary>
    public void ConferirDono()
    {
        var atual = _conta.ContaId;
        if (atual == null) return;
        bool deOutra;
        lock (_gate)
        {
            if (_dono == atual) return;
            deOutra = _dono != null; // sem dono = escolhida antes desta versão: é de quem está no aparelho
            _dono = atual;
            _foto = null;
        }
        if (deOutra) _local.Apagar();
        Gravar();
    }

    /// <summary>Pergunta ao servidor e acerta o aparelho. Devolve se algo mudou. Não lança.</summary>
    public async Task<bool> SincronizarAsync()
    {
        await _uma.WaitAsync();
        try
        {
            ConferirDono();
            var conta = _conta.ContaId;
            if (conta == null) return false;
            var (respondeu, guarda, id, jaTeve) = await _conta.FotoNoServidorAsync();
            if (!respondeu || _conta.ContaId != conta) return false;
            ServidorGuarda = guarda;
            if (!guarda) return false;
            string? antes;
            lock (_gate) antes = _foto;
            if (id != null) return await AdotarAsync(conta, id, antes);
            if (antes != null)
            {
                _local.Apagar(); // removida em outro aparelho
                Anotar(conta, null);
                return true;
            }
            if (jaTeve == true) { _local.Apagar(); Anotar(conta, null); return true; } // removida em outro aparelho antes de este sincronizar: a cópia daqui também sai
            return jaTeve == false && await PrimeiroEnvioAsync(conta); // sem o campo, não envia sozinho
        }
        catch (Exception e) { Log.Info("[foto] sincronizar: " + e.GetType().Name); return false; }
        finally { _uma.Release(); }
    }

    async Task<bool> AdotarAsync(string conta, string id, string? antes)
    {
        // o servidor tem foto: o primeiro envio desta conta está resolvido mesmo que o download falhe agora
        bool novidade;
        lock (_gate) novidade = _resolvidas.Add(conta);
        if (novidade) Gravar();
        if (id == antes) return false;
        var bytes = await _conta.BaixarFotoAsync(id, grande: true);
        if (bytes == null || _conta.ContaId != conta || !_local.Adotar(bytes)) return false;
        Anotar(conta, id);
        return true;
    }

    async Task<bool> PrimeiroEnvioAsync(string conta)
    {
        lock (_gate) if (_resolvidas.Contains(conta)) return false;
        if (_local.ParaPrimeiroEnvio() is not { } f) return false;
        var r = await _conta.EnviarFotoAsync(f.Grande, f.Mini, guarda: true, inicial: true);
        if (r.Situacao == SituacaoDaFoto.Feito) { Anotar(conta, r.Foto); return true; }
        if (r.Situacao == SituacaoDaFoto.Recusada) Anotar(conta, null); // o mesmo arquivo seria recusado para sempre
        return false;
    }

    /// <summary>
    /// Troca a foto. <paramref name="aplicar"/> põe a nova no aparelho na hora e devolve como desfazer; se o servidor não aceitar, a anterior volta.
    /// </summary>
    public async Task<ResultadoFoto> EnviarAsync(byte[] grande, byte[] mini, Func<Action> aplicar)
    {
        await _uma.WaitAsync();
        try
        {
            ConferirDono();
            var conta = _conta.ContaId;
            var desfazer = aplicar();
            if (conta == null) return new(SituacaoDaFoto.SemSuporte);
            await DescobrirAsync();
            if (TrocouDeConta(conta)) return DaContaAnterior();
            if (ServidorGuarda == false) return new(SituacaoDaFoto.SemSuporte);
            var r = await _conta.EnviarFotoAsync(grande, mini, ServidorGuarda == true);
            if (TrocouDeConta(conta)) return DaContaAnterior();
            if (r.Situacao == SituacaoDaFoto.Feito) Anotar(conta, r.Foto);
            else if (!r.Ok) desfazer();
            return r;
        }
        catch (Exception e) { Log.Info("[foto] trocar: " + e.GetType().Name); return new(SituacaoDaFoto.Falhou, Texto: FotoDaConta.Frase(null)); }
        finally { _uma.Release(); }
    }

    /// <summary>Remove a foto. Se o servidor não confirmou, a do aparelho fica (senão ela voltaria sozinha do servidor).</summary>
    public async Task<ResultadoFoto> RemoverAsync()
    {
        await _uma.WaitAsync();
        try
        {
            ConferirDono();
            var conta = _conta.ContaId;
            if (conta == null) { _local.Apagar(); return new(SituacaoDaFoto.SemSuporte); }
            await DescobrirAsync();
            string? antes;
            lock (_gate) antes = _foto;
            var r = ServidorGuarda == false ? new ResultadoFoto(SituacaoDaFoto.SemSuporte) : await _conta.RemoverFotoAsync(ServidorGuarda == true);
            // sem resposta e sem nunca ter tido foto no servidor: não há o que voltar, a remoção vale no aparelho
            if (!r.Ok && (antes != null || ServidorGuarda == true)) return r;
            _local.Apagar();
            Anotar(conta, null);
            return r.Ok ? r : new(SituacaoDaFoto.SemSuporte);
        }
        catch (Exception e) { Log.Info("[foto] remover: " + e.GetType().Name); return new(SituacaoDaFoto.Falhou, Texto: FotoDaConta.Frase(null)); }
        finally { _uma.Release(); }
    }

    /// <summary>Outra pessoa entrou neste aparelho durante o envio. Só sair (sem conta) não conta: quem volta reencontra a foto.</summary>
    bool TrocouDeConta(string conta) => _conta.ContaId is { } atual && atual != conta;

    /// <summary>Nem a foto nova nem a que ela substituiu são de quem está no aparelho agora: desfazer devolveria a antiga à conta errada.</summary>
    ResultadoFoto DaContaAnterior()
    {
        _local.Apagar();
        lock (_gate) { _dono = _conta.ContaId; _foto = null; }
        Gravar();
        return new(SituacaoDaFoto.Falhou, Texto: FotoDaConta.Frase(null));
    }

    async Task DescobrirAsync()
    {
        if (ServidorGuarda != null) return;
        var (respondeu, guarda, _, _) = await _conta.FotoNoServidorAsync();
        if (respondeu) ServidorGuarda = guarda;
    }

    /// <summary>O primeiro envio desta conta está resolvido e a foto do aparelho copia <paramref name="foto"/>.</summary>
    void Anotar(string conta, string? foto)
    {
        lock (_gate) { _dono = conta; _foto = foto; _resolvidas.Add(conta); }
        Gravar();
    }

    void Ler()
    {
        try
        {
            if (!File.Exists(_arquivo) || JsonNode.Parse(File.ReadAllText(_arquivo)) is not JsonObject j) return;
            _dono = JsonSeguro.Texto(j["dono"]) is { Length: > 0 } d ? d : null;
            _foto = FotoDaConta.IdValido(JsonSeguro.Texto(j["foto"]));
            if (j["resolvidas"] is JsonArray a)
                foreach (var x in a) if (JsonSeguro.Texto(x) is { Length: > 0 } c) _resolvidas.Add(c);
        }
        catch (Exception e) { Log.Info("[foto] ler registro: " + e.GetType().Name); }
    }

    void Gravar()
    {
        try
        {
            string texto;
            lock (_gate)
                texto = new JsonObject { ["dono"] = _dono, ["foto"] = _foto, ["resolvidas"] = new JsonArray(_resolvidas.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()) }.ToJsonString();
            Directory.CreateDirectory(Path.GetDirectoryName(_arquivo)!);
            File.WriteAllText(_arquivo, texto);
        }
        catch (Exception e) { Log.Info("[foto] gravar registro: " + e.GetType().Name); }
    }
}
