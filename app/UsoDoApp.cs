using Streemu.Net;
using Streemu.Proto.EnvioArquivos;
using Streemu.Proto.Filme;
using Streemu.Proto.Player;
using Streemu.Proto.Transmissao;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto;

/// <summary>
/// O pulso de uso por conta (spec 042, 7.7), a base do XP: a cada segundo diz ao <see cref="PulsoDeUso"/> (a mesma regra do app Windows, em rede/Net) o que está em uso e com quais contas
/// do outro lado, e ele devolve a mensagem <c>{t:"uso", m:[{min, r, com}]}</c> a cada 5 minutos (e uma vez quando o último recurso para). Vai pela sala do grupo, só com conta logada e
/// sala conectada; sem isso nada é guardado. Em memória: quem perde a conexão perde o que acumulou (a spec manda assim).
/// <para>
/// Onde o app sabe de cada recurso: transmitir = <see cref="Anfitriao"/> no ar (com quem assiste ligado); assistir = peça do player com imagem (<see cref="PecaDoPlayer"/>); filme = tela do
/// filme com o outro lado ligado (<see cref="FilmeActivity"/>); arquivo = pedido em Transferindo (<see cref="PresencaDeArquivos"/>).
/// </para>
/// O mesmo tique de 1 s leva, a cada 5 s, a taxa do monitor de quem assiste ao host (<c>taxa_espectador</c>). Leve: UM timer, só leituras de listas pequenas, nada no laço de mídia; falha nunca chega à tela.
/// </summary>
static class UsoDoApp
{
    static readonly PulsoDeUso _pulso = new();
    static Timer? _timer;
    static int _tique, _emVoo;
    static bool _falhouNoLog;

    public static void Iniciar()
    {
        if (_timer != null) return;
        _timer = new Timer(_ => Tique(), null, Rapido, Rapido);
    }

    static readonly TimeSpan Rapido = TimeSpan.FromSeconds(1), Lento = TimeSpan.FromSeconds(5);
    static bool _lento;

    /// <summary>Barato, sem montar listas: algum recurso do pulso pode estar em uso? (peça do player, live, filme, arquivo)</summary>
    static bool AlgoEmUso() => Anfitriao.NoAr || PecaDoPlayer.TemPecas() || FilmeActivity.TemTela() || PresencaDeArquivos.TemPedidoEmAberto();

    /// <summary>
    /// O serviço de avisos mantém o processo o dia todo: sem nada em uso (e sem minuto pendente para fechar) o tique espaça para 5 s e nem monta os retratos; com algo em uso volta a 1 s.
    /// </summary>
    static void Tique()
    {
        if (Interlocked.Exchange(ref _emVoo, 1) == 1) return;   // um tique que demorou não se empilha
        try
        {
            var sala = Sessao.SalaDoUso;   // um pulso só: é da conta, não do grupo
            Sessao.PassoDosEmotes(AlgoEmUso());
            bool pronto = Sessao.Iniciada && Sessao.Conta.TemConta && sala is { Connected: true };
            bool uso = pronto && (_pulso.Pendentes > 0 || AlgoEmUso());   // pendente precisa do passo a 1 s: é ele que manda o que sobrou quando o último recurso para
            System.Text.Json.Nodes.JsonObject? mensagem;
            lock (_pulso) mensagem = _pulso.Passo(DateTime.UtcNow, pronto, uso ? UsoDeAgora() : default);
            if (mensagem != null && sala != null) _ = sala.EnviarUso(mensagem);
            if (pronto)
            {
                _tique++;
                if (_tique % 5 == 0) PecaDoPlayer.TaxaDasPecas();
                else if (uso) PecaDoPlayer.TaxaDasPecas(soSemTaxa: true);   // a taxa ainda não foi dita: tenta a cada segundo, não a cada 5 (LIV-418)
            }
            bool devagar = !uso;
            if (devagar != _lento)
            {
                _lento = devagar;
                _timer?.Change(devagar ? Lento : Rapido, devagar ? Lento : Rapido);
            }
        }
        catch (Exception e)
        {
            if (!_falhouNoLog) { _falhouNoLog = true; LogApp.Info("[uso] o pulso de uso falhou: " + e.Message); }   // uma vez só: é por segundo
        }
        finally { Volatile.Write(ref _emVoo, 0); }
    }

    /// <summary>
    /// As salas vão fechar (sair da conta, atualização obrigatória): manda o que acumulou, sem esperar o ritmo (como o Windows em <c>EnviarUsoAoSair</c>). Nunca lança; quem chama
    /// fora da thread da tela espera o <see cref="Task"/> (curto) antes de fechar as salas.
    /// </summary>
    internal static Task EncerrarEEnviar(GroupRoom? sala)
    {
        try
        {
            bool pronto = sala is { Connected: true } && Sessao.Iniciada && Sessao.Conta.TemConta;
            System.Text.Json.Nodes.JsonObject? mensagem;
            lock (_pulso) mensagem = _pulso.Encerrar(DateTime.UtcNow, pronto, pronto ? UsoDeAgora() : default);
            return mensagem != null && sala != null ? sala.EnviarUso(mensagem) : Task.CompletedTask;
        }
        catch { return Task.CompletedTask; }
    }

    static UsoAgora UsoDeAgora() => new(Anfitriao.ContasQueAssistem(), PecaDoPlayer.ContasAssistindo(), FilmeActivity.ContasDoFilme(), PresencaDeArquivos.ContasTransferindo());
}
