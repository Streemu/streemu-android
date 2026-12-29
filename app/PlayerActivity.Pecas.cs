using Android.Views;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Player;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

// As peças do player (spec 003): abrir e fechar lives, a grade, o destaque com as miniaturas, qual live toca o som, e as travas (decodificador e dados móveis).
public partial class PlayerActivity
{
    readonly List<MolduraDaPeca> _molduras = [];
    readonly Dictionary<MolduraDaPeca, FaseDaPeca> _fases = [];
    MolduraDaPeca? _principal, _doSom;
    bool _destaque, _minisEscondidas, _avisouDados;

    // ================================================================================================ abrir e fechar

    void AbrirPeca(PecaDoPlayer peca)
    {
        var m = new MolduraDaPeca(this, peca);
        peca.Quantas = () => _molduras.Count;
        peca.Indice = _molduras.Count;
        peca.Mudou += () => AoMudarPeca(m);
        peca.NumerosMudaram += AtualizarNumeros;
        OuvirReacoes(m);
        m.Tocada += AoTocarPeca;
        m.DuasVezes += AoTocarDuasVezes;
        m.FecharPedido += FecharPeca;
        m.SomPedido += mm => { _doSom = mm; AplicarSom(); };
        m.DeNovoPedido += mm => mm.Peca.TentarDeNovo();
        m.EsperaMudou += _ => MarcarArrumar();
        _molduras.Add(m);
        Acompanhar.ServicoDeAcompanhar.AssistindoMudou(peca.Conta, true);   // spec 038: só espera de volta quem eu estava assistindo
        _doSom ??= m;
        _area.AddView(m, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
        foreach (var x in _molduras) x.Multi(_molduras.Count > 1);
        AvisarAsPecasDaBarra();
        Organizar();
        AplicarSom();
        peca.Iniciar();
    }

    /// <summary>Fecha uma peça (o "×" ou o "Fechar" do erro): as outras continuam. Fechar a última fecha o player, como antes.</summary>
    void FecharPeca(MolduraDaPeca m)
    {
        if (_molduras.Count <= 1) { Finish(); return; }
        _molduras.Remove(m);
        Acompanhar.ServicoDeAcompanhar.AssistindoMudou(m.Peca.Conta, false);
        _fases.Remove(m);
        m.Peca.Fechar();
        _area.RemoveView(m);
        if (_aproximada == m) _aproximada = null;
        if (_principal == m) _principal = _molduras[0];
        if (_doSom == m) _doSom = _principal != null && _destaque ? _principal : _molduras[0];
        for (int i = 0; i < _molduras.Count; i++) _molduras[i].Peca.Indice = i;
        foreach (var x in _molduras) x.Multi(_molduras.Count > 1);
        if (_molduras.Count == 1) _destaque = false;
        Organizar();
        AplicarSom();
        AtualizarNumeros();
        AtualizarTelaAcesa();
    }

    /// <summary>A tela só fica acesa com alguma live tocando ou conectando: na minitela, o aviso de live terminada ficava por cima dos outros apps sem deixar o celular apagar.</summary>
    void AtualizarTelaAcesa()
    {
        if (_molduras.Any(x => x.Peca.Fase != FaseDaPeca.Erro)) Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        else Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    /// <summary>O estado de uma peça mudou (espera, erro, primeiro quadro, tamanho do vídeo): redesenha a moldura e, na primeira imagem, mostra os controles.</summary>
    void AoMudarPeca(MolduraDaPeca m)
    {
        if (_fechando || !_molduras.Contains(m)) return;
        var p = m.Peca;
        m.Atualizar();
        AtualizarMinitela();
        AtualizarTelaAcesa();
        _fases.TryGetValue(m, out var antes);
        _fases[m] = p.Fase;
        if (m == _doSom) { AtualizarGrupoDosEmotes(); AtualizarBarra(); AtualizarReacoes(); }
        if (p.Fase != FaseDaPeca.Tocando && _molduras.Count == 1) { _editorProporcao?.Dismiss(); Controles(false); }
        if (p.Fase == FaseDaPeca.Tocando && antes != FaseDaPeca.Tocando)
        {
            if (!CampoAberto) Controles(true);   // a live voltou enquanto a pessoa escrevia: os botões ficariam atrás do campo
            if (p.TomarAvisoDeVideo()) MostrarAvisoDeVideo(p.AvisoVideo);
        }
        MarcarArrumar();   // o tamanho do vídeo muda onde vão as mensagens, e o erro, o que o aviso de baixo diz
    }

    // ================================================================================================ grade e destaque

    /// <summary>Põe cada moldura no seu retângulo (grade ou destaque) e escolhe a camada da Surface de cada uma. Não reconecta nem reabre nada.</summary>
    void Organizar()
    {
        int n = _molduras.Count, w = _area.Width, h = _area.Height;
        if (n == 0 || w <= 0 || h <= 0) return;
        bool destaque = n > 1 && _destaque;
        int principal = destaque ? Math.Max(0, _molduras.IndexOf(_principal!)) : 0;
        _peDasMinis = PeDasMinis();
        var r = destaque ? DisposicaoDoPlayer.Destaque(n, principal, w, h, Tema.Dp(this, 6), Tema.Dp(this, 8), _peDasMinis)
                         : DisposicaoDoPlayer.Grade(n, w, h, Tema.Dp(this, 4));
        for (int i = 0; i < n; i++)
        {
            var m = _molduras[i];
            bool mini = destaque && i != principal;
            m.Modo = n == 1 || (destaque && !mini) ? _enquadramento : Enquadramento.Original;
            m.Personalizada = _proporcaoPersonalizada;
            m.Aproximada = m == _aproximada && !_emMinitela && (n == 1 || (destaque && !mini));
            m.TrocarVideo(sobreposta: mini);
            m.Visibility = mini && _minisEscondidas ? ViewStates.Gone : ViewStates.Visible;
            if (m.LayoutParameters is not FrameLayout.LayoutParams p || p.Width != r[i].W || p.Height != r[i].H || p.LeftMargin != r[i].X || p.TopMargin != r[i].Y)
                m.LayoutParameters = new FrameLayout.LayoutParams(r[i].W, r[i].H, GravityFlags.Top | GravityFlags.Start) { LeftMargin = r[i].X, TopMargin = r[i].Y };
            m.Ajustar();
        }
        // as miniaturas desenham por último, para o nome e o "×" ficarem por cima da principal
        for (int i = 0; i < n; i++) if (destaque && i != principal) _molduras[i].BringToFront();
        MostrarOuEsconderCamadas();
        MarcarArrumar();
    }

    /// <summary>Toque numa peça: com uma só, mostra ou esconde os controles. Com várias, uma peça fora do destaque vira a principal (um modelo só para "tornar principal").</summary>
    void AoTocarPeca(MolduraDaPeca m)
    {
        if (_molduras.Count > 1 && (!_destaque || m != _principal)) { m.EsquecerToque(); DefinirPrincipal(m); return; }
        if (CampoAberto) { m.EsquecerToque(); FecharCampo(); return; }
        if (m.Peca.EstaTocando) Controles(!_controlesVisiveis);
    }

    /// <summary>Dois toques na live única ou na do destaque (o primeiro já mostrou os controles): aproxima ou desfaz, e os controles saem.</summary>
    void AoTocarDuasVezes(MolduraDaPeca m)
    {
        if (m != Principal() || !m.Peca.EstaTocando) return;
        AlternarAproximacao(m);
        Controles(false);
    }

    void DefinirPrincipal(MolduraDaPeca m)
    {
        (_principal, _destaque, _doSom) = (m, true, m);
        Organizar();
        AplicarSom();
    }

    void AlternarModo()
    {
        if (_destaque) _destaque = false;
        else (_principal, _destaque) = (_doSom ?? _molduras[0], true);
        Organizar();
        AplicarSom();
    }

    void AlternarMiniaturas()
    {
        _minisEscondidas = !_minisEscondidas;
        Organizar();
    }

    /// <summary>Só uma live toca o som (várias juntas viram barulho no alto-falante do celular): a escolhida, a menos que o "Sem som" esteja ligado.</summary>
    void AplicarSom()
    {
        int n = _molduras.Count;
        foreach (var m in _molduras)
        {
            m.Peca.Mudo = _mudoGlobal || (n > 1 && m != _doSom);
            m.SomLigado(n > 1 && m == _doSom && !_mudoGlobal);
        }
        AtualizarGrupoDosEmotes();
        AtualizarBarra();
        AtualizarReacoes();
    }

    /// <summary>Os emotes em comum são os do grupo da live em foco, não os do grupo aberto no app (spec 061, 4.1).</summary>
    void AtualizarGrupoDosEmotes()
    {
        if (_aberto == this) Sessao.AssistindoNoGrupo(true, (_doSom ?? _principal)?.Peca.GrupoId ?? Sessao.GrupoId);
    }

    // ================================================================================================ o "+" e as travas

    /// <summary>"+" do player: lista as lives de todos os grupos que ainda não estão abertas.</summary>
    void AdicionarLive()
    {
        if (!Sessao.AlgumaSalaConectada) { AvisarControle("Sem conexão com o grupo."); return; }
        var abertas = _molduras.Select(m => m.Peca.Conta).ToHashSet();
        var opcoes = Sessao.Lives.Where(l => !abertas.Contains(l.Pessoa.Id)).ToList();
        if (opcoes.Count == 0) { AvisarControle("Ninguém mais está ao vivo."); return; }
        bool variosGrupos = Sessao.Conta.Grupos.Count > 1;
        var nomes = opcoes.Select(l => $"{l.Pessoa.Nick} · {string.Join(" ", new[] { l.Pessoa.Live!.Game, l.Pessoa.Live.Quality }.Where(s => s.Length > 0))}"
                                       + (variosGrupos ? $" · {l.GrupoNome}" : "")).ToArray();
        var acoes = opcoes.Select((l, i) => new AcaoDaFolha(Resource.Drawable.ic_mais_live, nomes[i], () => TentarAbrir(l.Pessoa, l.GrupoId))).ToList();
        Abrir(FolhaDeAcoes.Mostrar(this, "Assistir mais uma live", acoes));
    }

    /// <summary>Antes de abrir a próxima live: o decodificador aguenta a soma das lives abertas e a nova? E, nos dados móveis, quanto isso gasta?</summary>
    void TentarAbrir(Member f, string grupo)
    {
        if (f.Live is not { } live || _molduras.Count >= MaximoDePecas) return;
        var qualidades = _molduras.Select(m => m.Peca.Qualidade).Append(live.Quality).Select(q => Aparelho.LerQualidade(q) ?? (1920, 1080, 60)).ToList();
        _ = Task.Run(() =>
        {
            var r = Aparelho.AguentaVarias(qualidades, out var detalhe);
#if DEBUG
            // só no Debug: força o limite do critério C6 sem precisar de um celular fraco (adb ... --ei limite_lives 2)
            if (Intent!.GetIntExtra("limite_lives", 0) is > 0 and var limite && qualidades.Count > limite) (r, detalhe) = (Aparelho.Aguenta.Nao, $"limite de teste de {limite} lives");
#endif
            Streemu.Util.Log.Info($"CAPACIDADE de {qualidades.Count} lives: {r} ({detalhe})");
            Telemetria.Evento("capacidade", new System.Text.Json.Nodes.JsonObject { ["pecas"] = qualidades.Count, ["resultado"] = r.ToString(), ["detalhe"] = detalhe });
            RunOnUiThread(() => { if (!_fechando) Decidir(f, live, grupo, r); });
        });
    }

    void Decidir(Member f, LiveInfo live, string grupo, Aparelho.Aguenta r)
    {
        int n = _molduras.Count + 1;
        if (r == Aparelho.Aguenta.Nao)
        {
            Avisar("Este celular não aguenta mais uma live",
                   $"O decodificador de vídeo do aparelho não promete dar conta de {n} lives nessa qualidade ao mesmo tempo. Feche uma delas (no ×) e abra de novo, ou peça para quem transmite baixar a qualidade.");
            return;
        }
        if (!_avisouDados && _rede?.IsActiveNetworkMetered == true)
        {
            double mbit = _molduras.Sum(m => m.Peca.MbitEstimado) + (Aparelho.LerQualidade(live.Quality) is { } q ? 8.0 * q.W * q.H * q.Fps / (1920.0 * 1080 * 60) : 8);
            double gbPorHora = mbit * 0.45;   // Mbit/s x 3600 s / 8 / 1000
            Abrir(CaixaDoApp.Confirmar(this, "Você está nos dados móveis",
                $"Cada live gasta uns {gbPorHora / n:0.0} GB por hora. Com {n} lives abertas, uns {gbPorHora:0.0} GB por hora.",
                "Abrir assim mesmo", () => { _avisouDados = true; AbrirDaSala(f, live, grupo); }));
            return;
        }
        AbrirDaSala(f, live, grupo);
    }

    void AbrirDaSala(Member f, LiveInfo live, string grupo)
    {
        if (_fechando || _molduras.Count >= MaximoDePecas || _molduras.Any(m => m.Peca.Conta == f.Id)) return;
        AbrirPeca(new PecaDoPlayer(this, RunOnUiThread, f.Id, f.Nick, live.Game, live.Quality, live.SinceUnixMs, null, grupo));
    }

    void Avisar(string titulo, string texto) =>
        Abrir(CaixaDoApp.Mostrar(this, titulo, texto, [new BotaoDaCaixa("Entendi", Principal: true)]));
}
