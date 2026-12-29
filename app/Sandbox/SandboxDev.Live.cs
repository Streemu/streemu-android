#if DEBUG && STREEMU_DEV
using System.Text.Json.Nodes;
using Android.Content;
using Streemu.Proto.Transmissao;

namespace Streemu.Proto.Sandbox;

// As lives e as reações (spec 041) no sandbox de DEV: assistir uma ou mais lives, transmitir a tela do aparelho de teste, mandar e ler mensagens. As pessoas e os textos são de mentira, por isso aparecem na resposta.
static partial class SandboxDev
{
    static JsonObject Resposta(string? recusa) => recusa == null ? Ok() : Falha("recusada", recusa);

    static JsonObject EstadoDaLive()
    {
        var o = new JsonObject { ["transmitindo"] = ServicoTransmissao.AoVivo, ["erro"] = ServicoTransmissao.Erro, ["assistindo_a_mim"] = ServicoTransmissao.Assistindo, ["pecas"] = PlayerActivity.SandboxPecas() };
        if (Anfitriao.Ativo is { } a)
        {
            o["podem_reagir"] = a.PodemReagir;
            o["permitidas"] = PreferenciasDeReacoes.Permitidas;
            o["conversa"] = new JsonArray(a.Conversa.Select(l => (JsonNode)new JsonObject { ["de"] = l.Mensagem.De, ["nome"] = l.Mensagem.Nome, ["texto"] = l.Mensagem.Texto, ["eu"] = l.Mensagem.Eu, ["vezes"] = l.Vezes }).ToArray());
        }
        return o;
    }

    /// <summary><c>--es dono A[,B]</c>: a primeira pelo mesmo Intent do Início, as outras pelo "+" do player.</summary>
    static async Task<JsonObject> LiveAssistirAsync(Context c, string? donos)
    {
        if (!Sessao.AlgumaSalaConectada) return Falha("sem_sala", "Nenhuma sala de grupo está conectada.");
        var nomes = (donos ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (nomes.Length == 0) return Falha("sem_dono", "Faltou --es dono <nome>[,<nome>].");
        for (int k = 0; k < nomes.Length; k++)
        {
            var achada = Sessao.Lives.FirstOrDefault(l => string.Equals(l.Pessoa.Nick, nomes[k], StringComparison.OrdinalIgnoreCase));
            if (achada?.Pessoa is not { Live: { } live } m) return Falha("sem_live", nomes[k] + " não está ao vivo em nenhum grupo.");
            if (k == 0)
            {
                try
                {
                    c.StartActivity(new Intent(c, typeof(PlayerActivity)).AddFlags(ActivityFlags.NewTask).PutExtra("conta", m.Id).PutExtra("apelido", m.Nick).PutExtra("sala", live.StreamId)
                        .PutExtra("jogo", live.Game).PutExtra("qualidade", live.Quality).PutExtra("desde", live.SinceUnixMs).PutExtra("grupo", achada.GrupoId));
                }
                catch (Exception e) { return Falha("nao_abriu", "O Android não deixou abrir o player: " + e.Message); }
            }
            else PlayerActivity.SandboxAbrirMais(m, achada.GrupoId);
            if (!await Esperar(() => PlayerActivity.SandboxTocando(m.Id), 25_000)) { var f = Estado(); f["ok"] = false; f["erro"] = "sem_imagem"; f["texto"] = "A live de " + m.Nick + " não deu imagem em 25 s."; return f; }
        }
        return Estado();
    }

    // não vai no Intent: a tela principal é exportada, e outro app do aparelho começaria a captura sem o diálogo. Aqui só chega quem passou pelo receptor (permissão DUMP)
    static int _pediuTransmitir;
    internal static bool TomarPedidoDeTransmitir() => Interlocked.Exchange(ref _pediuTransmitir, 0) == 1;

    static async Task<JsonObject> LiveTransmitirAsync(Context c)
    {
        if (Sessao.Sala is not { Connected: true }) return Falha("sem_sala", "A sala do grupo não está conectada.");
        Volatile.Write(ref _pediuTransmitir, 1);
        try { c.StartActivity(new Intent(c, typeof(MainActivity)).AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop)); }
        catch (Exception e) { TomarPedidoDeTransmitir(); return Falha("nao_abriu", "O Android não deixou abrir o app: " + e.Message); }
        await Esperar(() => ServicoTransmissao.AoVivo || ServicoTransmissao.Erro != null, 20_000);
        TomarPedidoDeTransmitir();   // a tela não o viu: não pode sobrar para um Intent de fora
        var r = Estado();
        if (!ServicoTransmissao.AoVivo) { r["ok"] = false; r["erro"] = "nao_transmitiu"; r["texto"] = ServicoTransmissao.Erro ?? "A captura não começou em 20 s (o script libera a captura por appops ao instalar)."; }
        return r;
    }

    static JsonObject Reagir(string? dono, string? texto)
    {
        if (string.IsNullOrEmpty(texto)) return Falha("sem_texto", "Faltou --es texto <mensagem>.");
        return PlayerActivity.SandboxReagir(dono, texto, out var recusa) ? Resposta(recusa) : Falha("sem_live", "Nenhuma live dessa pessoa aberta aqui.");
    }

    static JsonObject Silenciar(string? pessoa, bool calar)
    {
        if (Anfitriao.Ativo is not { } a) return Falha("sem_live", "Este aparelho não está transmitindo.");
        if (Sessao.Todas?.Friends.FirstOrDefault(f => string.Equals(f.Nick, pessoa, StringComparison.OrdinalIgnoreCase)) is not { } m) return Falha("sem_pessoa", "Ninguém com esse nome nos grupos.");
        a.Silenciar(m.Id, calar);
        return Ok();
    }

    static async Task<bool> Esperar(Func<bool> cond, int ms)
    {
        for (long fim = Environment.TickCount64 + ms; Environment.TickCount64 < fim; await Task.Delay(150)) if (cond()) return true;
        return cond();
    }
}
#endif
