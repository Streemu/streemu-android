using System.Text.Json.Nodes;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Transmissao;
using Streemu.Util;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto.Insignias;

/// <summary>
/// O nível, a insígnia em uso e o fichário no celular (spec 042 e 043; o app só mostra o que o servidor devolve). O que vive aqui: o último fichário da conta (também em disco, para abrir sem rede),
/// o fichário do amigo que a pessoa abriu, o catálogo e a arte (cache em disco, <see cref="ArteDeInsignias"/>) e as miniaturas já decodificadas.
/// Regras de desempenho: a rede roda em Task fora da thread da tela, com no máximo uma consulta por vez e uma por minuto; o bitmap é decodificado no tamanho em que aparece (inSampleSize);
/// nada de rede enquanto o aparelho transmite (só o que já está em disco); falha de rede nunca vira aviso: a tela mostra o que tem.
/// </summary>
static class FicharioDoApp
{
    static readonly TimeSpan IntervaloDaConta = TimeSpan.FromSeconds(60), VidaDoBilhete = TimeSpan.FromMinutes(8);
    static int _memoriaDeBitmaps = 6 * 1024 * 1024;

    static Context? _app;
    static ArteDeInsignias? _arte;
    static string _arquivoMeu = "";
    static int _ocupado;
    static DateTime _ultimaDaConta = DateTime.MinValue, _bilheteDe = DateTime.MinValue, _falhouEm = DateTime.MinValue;
    static readonly SemaphoreSlim _decodificando = new(2, 2);

    static FicharioDaConta? _meu;
    static string? _donoDoMeu;
    static readonly object _travaMeu = new(); // a thread da tela e as Tasks (consulta, vistas, escolhas) trocam o _meu: toda troca que parte do valor antigo passa por aqui

    /// <summary>O fichário da própria conta: o último que o servidor mandou, ou o que ficou no disco. Nulo se nunca houve, ou se era de outra conta que entrou neste celular antes.</summary>
    public static FicharioDaConta? Meu { get { var m = _meu; var dono = _donoDoMeu; return m != null && dono != null && dono == Sessao.Conta.ContaId ? m : null; } }

    /// <summary>Troca o fichário da própria conta a partir do valor que está lá agora (sem perder a troca de outra thread).</summary>
    static void Alterar(Func<FicharioDaConta, FicharioDaConta> troca) { lock (_travaMeu) { if (Meu is { } m) _meu = troca(m); } }
    /// <summary>O fichário do amigo aberto agora (<see cref="AmigoId"/>). Nulo enquanto carrega ou se falhou.</summary>
    public static FicharioDaConta? Amigo { get; private set; }
    public static string? AmigoId { get; private set; }
    /// <summary>A consulta do amigo terminou sem resultado (sem rede, ou ele não está num grupo em comum).</summary>
    public static bool AmigoFalhou { get; private set; }
    /// <summary>A consulta falhou porque o servidor recusou (amigo fora de um grupo em comum, limite de consultas), não por falta de internet.</summary>
    public static bool AmigoIndisponivel { get; private set; }
    /// <summary>A conta foi liberada para as insígnias da 0.7.0 (campo <c>insignias07</c> do servidor, o mesmo que liga fichário, nível e Mumu no Windows). Sem isto, nada disso aparece.</summary>
    public static bool Liberado => Meu is { Liberada: true };
    public static bool Carregando => _ocupado == 1;

    public static CatalogoDeInsignias? Catalogo => _arte?.Catalogo;

    /// <summary>Transmitindo ou assistindo (a minitela deixa abrir o fichário com a live tocando): o pacote de até 4 MB e a montagem das camadas ficam para depois.</summary>
    internal static bool EmLive => ServicoTransmissao.AoVivo || ServicoTransmissao.Preparando || PlayerActivity.Aberto;

    /// <summary>Idempotente: prepara o cache e lê o último fichário do disco. Chamar antes de usar o resto.</summary>
    public static void Garantir(Context c)
    {
        if (_arte != null) return;
        _app = c.ApplicationContext;
        try { if (_app!.GetSystemService(Context.ActivityService) is ActivityManager am) _memoriaDeBitmaps = Math.Clamp(am.MemoryClass * 1024 * 1024 / 8, 6 * 1024 * 1024, 24 * 1024 * 1024); } catch (Exception) { }
        _arte = new ArteDeInsignias(System.IO.Path.Combine(_app!.CacheDir!.AbsolutePath, "insignias"), BaseDaArte());
        _arquivoMeu = System.IO.Path.Combine(_app.FilesDir!.AbsolutePath, "fichario.json");
        // o disco fora da thread da tela (quem chama é o início do app); quando termina, a tela se redesenha com o que achou
        _ = Task.Run(() =>
        {
            try
            {
                CarregarVistas();
                if (File.Exists(_arquivoMeu) && JsonNode.Parse(File.ReadAllText(_arquivoMeu)) is JsonObject j)
                {
                    bool achou = false;
                    lock (_travaMeu) if (_meu == null) { _meu = FicharioDaConta.DoJson(j); _donoDoMeu = JsonSeguro.Texto(j["dono"]); achou = true; }
                    if (achou) Sessao.Avisar();
                }
            }
            catch (Exception) { /* arquivo velho ou torto: espera o servidor */ }
        });
    }

#if DEBUG && STREEMU_DEV
    /// <summary>Só no build DEV: no sandbox a arte vem do servidor de teste (que pode não servi-la), nunca do Worker de produção.</summary>
    static string? BaseDaArte() => Sandbox.SandboxDev.BaseDasInsignias;

    /// <summary>Só no build DEV: o sandbox trocou de servidor com o app já aberto; a arte passa a vir do novo endereço.</summary>
    public static void SandboxTrocarArte()
    {
        if (_app == null) return;
        _arte = new ArteDeInsignias(System.IO.Path.Combine(_app.CacheDir!.AbsolutePath, "insignias"), BaseDaArte());
    }
#else
    static string? BaseDaArte() => null;
#endif

    internal const string ContaMudou = "A conta mudou. Abra o fichário de novo.";
    static int _noAtelie, _versaoDoAtelie, _versaoDaEscolha;
    static string? _lidoDe; // a conta cujo fichário já veio do servidor nesta execução (o do disco pode não ter o que foi escolhido no PC)
    static DateTime _lidoEm = DateTime.MinValue;
    static readonly TimeSpan VidaDoVisual = TimeSpan.FromSeconds(30); // mais velho que isto, relê antes de gravar por cima
    static readonly TimeSpan LeituraRecente = TimeSpan.FromSeconds(5); // abrir o fichário relê se a última leitura é mais velha: a ordem arrumada no computador aparece

    /// <summary>A ordem das insígnias, que é da conta (<see cref="OrdemDoFichario"/>): a tela arruma por ela e toda leitura da conta passa por ela.</summary>
    internal static readonly OrdemDoFichario OrdemDaConta = new(new OrdemNasPreferencias(), () => Sessao.Conta.TemConta ? Sessao.Conta.ContaId : null,
        // transmitindo, nada de rede do fichário: fica pendente e a leitura de depois da live reenvia
        (conta, ids) => ServicoTransmissao.AoVivo ? Task.FromResult(new EnvioDaOrdem(false)) : Task.Run(() => Sessao.Conta.DefinirOrdemDoFicharioAsync(conta, ids)), RelerAposRecusaAsync, Sessao.Avisar);

    /// <summary>A cópia da ordem neste aparelho, nas preferências do fichário web (a chave "ordem:" é a de antes: ninguém perde a arrumação).</summary>
    sealed class OrdemNasPreferencias : IGuardaDaOrdem
    {
        static ISharedPreferences? P => _app?.GetSharedPreferences(FonteDoFichario.Preferencias, FileCreationMode.Private);
        public IReadOnlyList<string> Ler(string conta) => P?.GetString("ordem:" + conta, null) is { Length: > 0 } t ? t.Split(',') : [];
        public void Gravar(string conta, IReadOnlyList<string> ordem) => P?.Edit()!.PutString("ordem:" + conta, string.Join(",", ordem))!.Apply();
        public bool Pendente(string conta) => P?.GetBoolean("ordem_pendente:" + conta, false) == true;
        public void MarcarPendente(string conta, bool pendente)
        {
            var e = P?.Edit();
            if (e == null) return;
            if (pendente) e.PutBoolean("ordem_pendente:" + conta, true); else e.Remove("ordem_pendente:" + conta);
            e.Apply();
        }
    }

    /// <summary>A pessoa abriu o próprio fichário: relê a conta, salvo se acabou de ler. Sem laço: a leitura que avisa a tela já a deixa recente (e depois de falha vale o intervalo de <see cref="AtualizarMeu"/>).</summary>
    public static void RelerSeVelho()
    {
        if (_lidoDe != Sessao.Conta.ContaId || DateTime.UtcNow - _lidoEm > LeituraRecente) AtualizarMeu(forcar: true);
    }

    /// <summary>A última leitura falhou: tenta mais uma vez, sem esperar o minuto de <see cref="AtualizarMeu"/>. Quem chama garante que é uma vez só.</summary>
    public static void RelerSeFalhou()
    {
        if (_falhouEm == DateTime.MinValue) return;
        _falhouEm = DateTime.MinValue;
        AtualizarMeu(forcar: true);
    }

    /// <summary>O servidor recusou um id da ordem: a leitura nova diz o que a conta tem, e a ordem reenvia filtrada.</summary>
    static async Task RelerAposRecusaAsync()
    {
        if (ServicoTransmissao.AoVivo) return;
        if (await RelerAsync()) Sessao.Avisar();
    }

    /// <summary>Um pedido do Ateliê está no ar: os botões ficam apagados e um segundo toque não sai.</summary>
    public static bool AtelieOcupado => _noAtelie == 1;

    /// <summary>Esquece o que é da conta (sair da conta): o fichário não pode aparecer para a próxima pessoa que entrar neste celular.</summary>
    public static void Limpar()
    {
        lock (_travaMeu) { _meu = null; _donoDoMeu = null; }
        Amigo = null; AmigoId = null; AmigoFalhou = false; AmigoIndisponivel = false; _ultimaDaConta = DateTime.MinValue; _falhouEm = DateTime.MinValue; _vistas.Clear(); RevelarAoChegar = false;
        _lidoDe = null; _enfeitesEnviados.Clear();
        OrdemDaConta.Esquecer();
        GuardarVistas();
        try { if (_arquivoMeu.Length > 0) File.Delete(_arquivoMeu); } catch (Exception) { }
    }

    /// <summary>
    /// Pergunta ao servidor o fichário da conta, em segundo plano. Sem <paramref name="forcar"/>, no máximo uma vez por minuto. Só redesenha se algo mudou (ou com <paramref name="redesenhar"/>).
    /// Não faz nada sem conta, sem o app preparado ou com o aparelho transmitindo.
    /// </summary>
    public static void AtualizarMeu(bool forcar = false, bool redesenhar = false)
    {
        if (_arte == null || !Sessao.Conta.TemConta || ServicoTransmissao.AoVivo) return;
        if (!forcar && DateTime.UtcNow - _ultimaDaConta < IntervaloDaConta) return;
        if (DateTime.UtcNow - _falhouEm < IntervaloDaConta) return; // depois de uma falha nem a consulta forçada repete antes de 60 s (sem rede, redesenhar não pode virar laço de tentativas)
        if (Interlocked.Exchange(ref _ocupado, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            bool mudou = false; List<string>? novas = null;
            try
            {
                var contaDoPedido = Sessao.Conta.ContaId; // a conta pode trocar durante o pedido: a resposta de uma não vale para outra
                var catalogo = await _arte.AtualizarCatalogoAsync();
                int versao = Volatile.Read(ref _versaoDoAtelie), versaoDaEscolha = Volatile.Read(ref _versaoDaEscolha), versaoDaOrdem = OrdemDaConta.Versao;
                var novo = await Sessao.Conta.FicharioAsync(null, catalogo?.Ids);
                _ultimaDaConta = DateTime.UtcNow;
                if (novo == null) _falhouEm = DateTime.UtcNow;
                else if (contaDoPedido == null || contaDoPedido != Sessao.Conta.ContaId) { /* trocou de conta no meio: descarta */ }
                else
                {
                    var antes = Retrato(Meu);
                    _falhouEm = DateTime.MinValue;
                    _bilheteDe = DateTime.UtcNow;
                    // a vista que o servidor ainda não soube (rede caiu no meio) não volta a ser nova
                    if (!_vistas.IsEmpty) novo = novo with { Novas = novo.Novas.Where(n => !_vistas.ContainsKey(n)).ToList() };
                    lock (_travaMeu) // conferir e trocar juntos: a escolha que cair no meio espera e entra por cima (Alterar)
                    {
                        // uma escolha feita enquanto a consulta viajava vale mais que a resposta, que é de antes dela
                        if (versao != Volatile.Read(ref _versaoDoAtelie) && Meu is { } agora) novo = novo with { Atelie = agora.Atelie, Visual = agora.Visual };
                        novo = ComAsEscolhas(novo, versaoDaEscolha);
                        _meu = novo; _donoDoMeu = contaDoPedido;
                    }
                    _lidoDe = contaDoPedido; _lidoEm = DateTime.UtcNow;
                    var depois = Retrato(novo);
                    // só avisa se algo novo chegou (ou se a tela pediu para redesenhar com bilhetes novos e a consulta deu certo)
                    if (antes != depois) { mudou = true; Guardar(); }
                    else if (redesenhar) mudou = true;
                    // a ordem vem fora do Retrato (mora nas preferências): a que a conta trouxe também redesenha
                    if (OrdemDaConta.Lida(contaDoPedido, novo, versaoDaOrdem)) mudou = true;
                    if (!_vistas.IsEmpty) _ = EnviarVistasAsync();
                    novas = RevelarAoChegar ? NovasParaRevelar(novo) : null;
                    if (novas != null) RevelarAoChegar = false;
                }
            }
            catch (Exception e) { _falhouEm = DateTime.UtcNow; LogApp.Info("[insignias] atualizar: " + e.GetType().Name); }
            finally
            {
                Interlocked.Exchange(ref _ocupado, 0);
                if (mudou || Meu == null || _arte?.Catalogo == null) Sessao.Avisar();   // sem nada para mostrar, a tela ainda espera saber que a leitura acabou
                if (novas is { Count: > 0 }) AoTerNovas?.Invoke(novas);
            }
        });
    }

    /// <summary>O que a tela mostra do fichário, para só redesenhar quando algo muda (o Ateliê não vai ao disco, então não está no JSON).</summary>
    static string Retrato(FicharioDaConta? f) => f == null ? "" : f.ParaJson().ToJsonString() + "|" + string.Join(",", f.Novas) + "|" + f.Atelie?.Assinatura();

    /// <summary>Lê o fichário da própria conta agora, esperando a resposta. Falso = não veio (ou a conta trocou no meio).</summary>
    static async Task<bool> RelerAsync()
    {
        try
        {
            var dono = Sessao.Conta.ContaId;
            int versaoDaEscolha = Volatile.Read(ref _versaoDaEscolha), versaoDaOrdem = OrdemDaConta.Versao;
            var novo = await Sessao.Conta.FicharioAsync(null, _arte?.Catalogo?.Ids);
            if (novo == null || dono == null || dono != Sessao.Conta.ContaId) return false;
            if (!_vistas.IsEmpty) novo = novo with { Novas = novo.Novas.Where(n => !_vistas.ContainsKey(n)).ToList() };
            Interlocked.Increment(ref _versaoDoAtelie);
            lock (_travaMeu) { _meu = ComAsEscolhas(novo, versaoDaEscolha); _donoDoMeu = dono; }
            _lidoDe = dono; _lidoEm = DateTime.UtcNow;
            Guardar();
            OrdemDaConta.Lida(dono, novo, versaoDaOrdem);
            return true;
        }
        catch (Exception e) { LogApp.Info("[insignias] reler: " + e.GetType().Name); return false; }
    }

    /// <summary>A insígnia em uso, o destaque e a moldura escolhidos enquanto a leitura viajava (a <paramref name="versao"/> é a de antes do pedido) valem mais que a resposta, que é de antes deles.</summary>
    static FicharioDaConta ComAsEscolhas(FicharioDaConta lido, int versao)
        => versao != Volatile.Read(ref _versaoDaEscolha) && Meu is { } m ? lido with { EmUso = m.EmUso, Esconder = m.Esconder, Destaque = m.Destaque, Molduras = m.Molduras } : lido;

    // ------------------------------------------------------------------ o Ateliê (spec 057)

    /// <summary>
    /// Um pedido do Ateliê de cada vez. Devolve nulo se deu certo, vazio se não há o que dizer (já havia um pedido no ar, ou a conta trocou) ou a frase de erro.
    /// Recusado ou sem resposta, relê o fichário: a carta pode já ter avançado e o servidor pode já ter cobrado. O pedido nunca se repete sozinho.
    /// </summary>
    static async Task<string?> NoAtelieAsync(Func<Task<ResultadoAtelie>> pedido)
    {
        if (Interlocked.Exchange(ref _noAtelie, 1) == 1) return "";
        try
        {
            Sessao.Avisar(); // apaga os botões
            var dono = Sessao.Conta.ContaId;
            var r = await pedido();
            if (dono != Sessao.Conta.ContaId) return "";
            if (r.Ok) { Interlocked.Increment(ref _versaoDoAtelie); Alterar(m => m with { Atelie = r.Atelie }); return null; }
            if (r.Reler) await RelerAsync();
            return r.Texto ?? "Não deu certo. Tente de novo.";
        }
        finally { Interlocked.Exchange(ref _noAtelie, 0); Sessao.Avisar(); }
    }

    public static Task<string?> CosturarAsync(string item) => NoAtelieAsync(() => Sessao.Conta.CosturarEnfeiteAsync(item));
    public static Task<string?> ReforcarAsync(string id, int passo) => NoAtelieAsync(() => Sessao.Conta.ReforcarAsync(id, passo));
    public static Task<string?> EscolherAcabamentoAsync(string id, int valor) => NoAtelieAsync(() => Sessao.Conta.EscolherAcabamentoAsync(id, valor));
    public static Task<string?> EnfeitarNomeAsync(string lugar, string valor) =>
        NoAtelieAsync(() => Sessao.Conta.EnfeitarNomeAsync(EstiloDoNome.Com(Meu?.Atelie?.Nome, lugar, valor)));

    /// <summary>Põe no fichário a capa, o bolso ou o pingente. Devolve como <see cref="NoAtelieAsync"/>.</summary>
    public static async Task<string?> VestirAsync(string lugar, string valor)
    {
        if (Interlocked.Exchange(ref _noAtelie, 1) == 1) return "";
        try
        {
            Sessao.Avisar();
            string? v = EnfeitesConhecidos.EhPadrao(lugar, valor) ? null : valor;
            // o tipo, a cor e o nome vão em todo pedido: com uma leitura velha, relê antes para não desfazer o que mudou no PC
            var dono = Sessao.Conta.ContaId;
            if ((_lidoDe == null || _lidoDe != dono || DateTime.UtcNow - _lidoEm > VidaDoVisual) && !await RelerAsync())
                return dono != Sessao.Conta.ContaId ? "" : "Não deu para conferir o seu fichário. Confira a internet e tente de novo.";
            var atual = Meu?.Visual;
            return lugar == "capa" ? await GravarVisualAsync(v, atual?.Cor, atual?.Nome) : await GravarVisualAsync(atual?.Tipo, atual?.Cor, atual?.Nome, new Dictionary<string, string?> { [lugar] = v });
        }
        finally { Interlocked.Exchange(ref _noAtelie, 0); Sessao.Avisar(); }
    }

    public static Task<string?> EnfeitarNomeAsync(EstiloDoNome nome) => NoAtelieAsync(() => Sessao.Conta.EnfeitarNomeAsync(nome));

    static readonly HashSet<string> _enfeitesEnviados = new(StringComparer.Ordinal); // só a thread da tela mexe

    /// <summary>A pessoa viu estes enfeites novos: avisa o servidor, sem esperar e sem aviso de erro (se falhar, a próxima abertura tenta de novo).</summary>
    public static async void MarcarEnfeitesVistos(IReadOnlyList<string> ids)
    {
        try
        {
            if (ServicoTransmissao.AoVivo) return;
            var novos = ids.Where(_enfeitesEnviados.Add).Take(ContaLeve.EnfeitesVistosPorPedido).ToList();
            if (novos.Count == 0) return;
            var dono = Sessao.Conta.ContaId;
            var r = await Sessao.Conta.MarcarEnfeitesVistosAsync(novos);
            if (!r.Ok) { foreach (var id in novos) _enfeitesEnviados.Remove(id); return; }
            if (dono == Sessao.Conta.ContaId)
                Alterar(m => m.Atelie is { } a ? m with { Atelie = a with { Novos = a.Novos.Where(n => !novos.Contains(n)).ToList() } } : m);
        }
        catch (Exception e) { LogApp.Info("[atelie] vistos: " + e.GetType().Name); }
    }

    /// <summary>
    /// Grava o fichário como a tela manda (a página do PC ou a caixa nativa): ela diz sempre todos os campos, mas só vale o que mudou em relação ao <paramref name="mostrado"/>, o que ela mostrava.
    /// Leitura velha é refeita antes, como em <see cref="VestirAsync"/>: senão trocar o nome aqui desfaria a cor trocada no PC. Nulo se deu certo, ou a frase. Um pedido por vez, junto com os do Ateliê.
    /// </summary>
    public static async Task<string?> DefinirVisualAsync(VisualDoFichario v, VisualDoFichario? mostrado)
    {
        if (Interlocked.Exchange(ref _noAtelie, 1) == 1) return "Ainda salvando a escolha anterior. Tente de novo em instantes.";
        try
        {
            var dono = Sessao.Conta.ContaId;
            if ((_lidoDe == null || _lidoDe != dono || DateTime.UtcNow - _lidoEm > VidaDoVisual) && !await RelerAsync())
                return dono != Sessao.Conta.ContaId ? ContaMudou : "Não deu para conferir o seu fichário. Confira a internet e tente de novo.";
            if (dono != Sessao.Conta.ContaId) return ContaMudou;
            var (tipo, cor, nome, enfeites) = VisualDoFichario.SoOQueMudou(mostrado, v, Meu?.Visual);
            var erro = await GravarVisualAsync(tipo, cor, nome, enfeites);
            return erro is { Length: 0 } ? ContaMudou : erro;
        }
        finally { Interlocked.Exchange(ref _noAtelie, 0); Sessao.Avisar(); }
    }

    /// <summary>A pessoa escondeu a insígnia do nome (o servidor já confirmou): marca já, sem esperar a próxima consulta.</summary>
    public static void Esconder()
    {
        Interlocked.Increment(ref _versaoDaEscolha);
        Alterar(m => m with { Esconder = true }); Guardar();
        Sessao.Avisar();
        AtualizarMeu(forcar: true);
    }

    /// <summary>A miniatura do catálogo em bytes (WebP), do disco ou baixada. Chamar fora da thread da tela. Nulo em qualquer falha.</summary>
    public static async Task<byte[]?> MiniaturaAsync(string id, string? conta)
    {
        if (_arte == null || Da(id) is not { MiniaturaSha: not null } insignia) return null;
        try
        {
            var caminho = _arte.MiniaturaGuardada(insignia);
            if (caminho == null && !ServicoTransmissao.AoVivo)
                caminho = await _arte.MiniaturaAsync(insignia, Meu?.Bilhetes.GetValueOrDefault(id) ?? (conta != null && conta == AmigoId ? Amigo?.Bilhetes.GetValueOrDefault(id) : null));
            return caminho == null ? null : await File.ReadAllBytesAsync(caminho);
        }
        catch (Exception e) { LogApp.Info("[insignias] miniatura da pagina: " + e.GetType().Name); return null; }
    }

    // ------------------------------------------------------------------ revelação das insígnias novas e escolhas do fichário

    /// <summary>A tela abriu o fichário e quer a revelação assim que a leitura que está em curso (ou a próxima) trouxer insígnias novas. Zera ao entregar.</summary>
    public static bool RevelarAoChegar { get; set; }
    /// <summary>Quem mostra a revelação (a tela principal); chamado fora da thread da tela, com as insígnias novas que o catálogo conhece, da mais antiga à mais nova.</summary>
    public static Action<IReadOnlyList<string>>? AoTerNovas { get; set; }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _vistas = new(StringComparer.Ordinal); // as vistas que o servidor ainda não soube
    static int _enviandoVistas;
    const string PreferenciasDeVistas = "insignias_vistas";

    /// <summary>As vistas pendentes ficam nas preferências (por conta): fechar o app antes de o servidor saber não faz a carta voltar a ser nova.</summary>
    static void GuardarVistas()
    {
        try
        {
            if (_app == null) return;
            var e = _app.GetSharedPreferences(PreferenciasDeVistas, FileCreationMode.Private)!.Edit()!;
            var conta = Sessao.Conta.ContaId;
            if (_vistas.IsEmpty || conta == null) e.Remove("pendentes"); else e.PutString("pendentes", conta + "|" + string.Join(",", _vistas.Keys));
            e.Apply();
        }
        catch (Exception) { }
    }

    static void CarregarVistas()
    {
        try
        {
            var texto = _app?.GetSharedPreferences(PreferenciasDeVistas, FileCreationMode.Private)?.GetString("pendentes", null);
            var partes = texto?.Split('|', 2);
            if (partes is not { Length: 2 } || partes[0] != Sessao.Conta.ContaId) return; // de outra conta (ou sem conta ainda): não vale aqui
            foreach (var id in partes[1].Split(',', StringSplitOptions.RemoveEmptyEntries)) if (id.Length <= 64) _vistas[id] = 0;
        }
        catch (Exception) { }
    }

    /// <summary>Só as novas que esta conta tem e o catálogo já conhece (sem arte não há o que revelar), e nunca durante a transmissão.</summary>
    static List<string>? NovasParaRevelar(FicharioDaConta f) =>
        ServicoTransmissao.AoVivo || !f.Liberada ? null : f.Novas.Where(id => Da(id) != null && !_vistas.ContainsKey(id)).ToList();

    /// <summary>A pessoa viu a carta: some da lista de novas já, e o servidor é avisado em segundo plano (uma por vez, como o Windows). Falha de rede deixa pendente: a próxima leitura tenta de novo e a carta não volta a ser nova.</summary>
    public static void MarcarVista(string id)
    {
        if (Meu is { } m && m.Novas.Contains(id)) { Alterar(x => x with { Novas = x.Novas.Where(n => n != id).ToList() }); _vistas[id] = 0; GuardarVistas(); }
        EnviarVistasAsync().ContinueWith(_ => { }, TaskScheduler.Default);
    }

    static async Task EnviarVistasAsync()
    {
        if (Interlocked.Exchange(ref _enviandoVistas, 1) == 1) return;
        try
        {
            while (_vistas.Keys.FirstOrDefault() is { } id)
            {
                var dono = Sessao.Conta.ContaId;
                var (ok, novas, permanente) = await Sessao.Conta.MarcarVistasAsync(new[] { id });
                if (dono != Sessao.Conta.ContaId) return;
                if (permanente) { _vistas.TryRemove(id, out _); GuardarVistas(); continue; } // o servidor recusou (400): repetir não adianta, e a vista pendente não pode travar a fila
                if (!ok) return; // sem rede ou sem a rota: segue pendente (nunca vira aviso)
                _vistas.TryRemove(id, out _);
                GuardarVistas();
                if (novas != null) Alterar(m => m with { Novas = novas.Where(n => m.Insignias.Contains(n) && !_vistas.ContainsKey(n)).ToList() });
            }
        }
        catch (Exception e) { LogApp.Info("[insignias] vistas: " + e.GetType().Name); }
        finally { Interlocked.Exchange(ref _enviandoVistas, 0); }
    }

    /// <summary>Grava o destaque no servidor. Devolve a frase de erro, ou nulo se deu certo (o fichário já mostra o novo destaque).</summary>
    public static async Task<string?> DefinirDestaqueAsync(IReadOnlyList<string> ids)
    {
        var conta = Sessao.Conta.ContaId;
        var (ok, texto, guardado) = await Sessao.Conta.DefinirDestaqueAsync(ids);
        if (conta != Sessao.Conta.ContaId) return ContaMudou;
        if (!ok) return texto ?? "Não deu certo. Tente de novo.";
        Interlocked.Increment(ref _versaoDaEscolha);
        Alterar(m => m with { Destaque = guardado ?? ids }); Guardar();
        Sessao.Avisar();
        return null;
    }

    /// <summary>Escolhe a moldura de uma insígnia (nulo = acompanha o nível). Devolve a frase de erro, ou nulo se deu certo.</summary>
    public static async Task<string?> DefinirMolduraAsync(string id, int? moldura)
    {
        var conta = Sessao.Conta.ContaId;
        var (ok, texto) = await Sessao.Conta.DefinirMolduraAsync(id, moldura);
        if (conta != Sessao.Conta.ContaId) return ContaMudou;
        if (!ok) return texto ?? "Não deu certo. Tente de novo.";
        Interlocked.Increment(ref _versaoDaEscolha);
        Alterar(m =>
        {
            var molduras = new Dictionary<string, int>(m.Molduras);
            if (moldura is { } v) molduras[id] = v; else molduras.Remove(id);
            return m with { Molduras = molduras };
        });
        Guardar();
        return null;
    }

    /// <summary>
    /// Grava o fichário. Os <paramref name="enfeites"/> (bolso, pingente, fonte) só vão quando são eles que mudam: os ausentes o servidor mantém, mesmo trocados no PC há um segundo.
    /// Vazio = a conta trocou no meio, e a resposta não vale para a que entrou.
    /// </summary>
    static async Task<string?> GravarVisualAsync(string? tipo, string? cor, string? nome, IReadOnlyDictionary<string, string?>? enfeites = null)
    {
        var dono = Sessao.Conta.ContaId;
        var (ok, texto, visual) = await Sessao.Conta.DefinirVisualDoFicharioAsync(tipo, cor, nome, enfeites);
        if (dono != Sessao.Conta.ContaId) return "";
        if (!ok) return texto ?? "Não deu certo. Tente de novo.";
        Interlocked.Increment(ref _versaoDoAtelie); _lidoEm = DateTime.UtcNow;
        Alterar(m => m with { Visual = visual }); Guardar(); // o que o servidor guardou (ele pode ter ajustado), não o que foi enviado
        return null;
    }

    static void Guardar()
    {
        try
        {
            if (_meu?.ParaJson() is { } j) { j["dono"] = _donoDoMeu; File.WriteAllText(_arquivoMeu, j.ToJsonString()); }
        }
        catch (IOException) { }
    }

    /// <summary>Abre o fichário de um amigo (de um grupo em comum). Redesenha ao terminar, com resultado ou com <see cref="AmigoFalhou"/>.</summary>
    public static void AbrirAmigo(string conta)
    {
        if (_arte == null) return;
        if (AmigoId == conta && Amigo != null) return; // já aberto: o que a sala mostrou vale; sair e voltar pede de novo
        AmigoId = conta; Amigo = null; AmigoFalhou = false; AmigoIndisponivel = false;
        _ = Task.Run(async () =>
        {
            FicharioDaConta? f = null; bool indisponivel = false;
            try
            {
                if (!ServicoTransmissao.AoVivo)
                {
                    var catalogo = await _arte.AtualizarCatalogoAsync();
                    (f, indisponivel) = await Sessao.Conta.FicharioDetalhadoAsync(conta, catalogo?.Ids);
                }
            }
            catch (Exception e) { LogApp.Info("[insignias] amigo: " + e.GetType().Name); }
            if (AmigoId != conta) return; // a pessoa já abriu outro
            Amigo = f; AmigoFalhou = f == null; AmigoIndisponivel = f == null && indisponivel;
            Sessao.Avisar();
        });
    }

    public static void FecharAmigo() { AmigoId = null; Amigo = null; AmigoFalhou = false; AmigoIndisponivel = false; }

    /// <summary>Marca já a insígnia que a pessoa acabou de escolher (o servidor confirmou), sem esperar a próxima consulta.</summary>
    public static void DefinirEmUso(string? id)
    {
        Interlocked.Increment(ref _versaoDaEscolha);
        Alterar(m => m with { EmUso = id, Esconder = id == null && m.Esconder }); Guardar();   // escolher uma volta a mostrá-la no nome
        Sessao.Avisar();
        AtualizarMeu(forcar: true);
    }

    // ------------------------------------------------------------------ miniaturas

    static readonly object _trava = new();
    static readonly Dictionary<string, Bitmap> _bitmaps = new();
    static readonly List<string> _ordem = new();
    static int _bytes;

    static Bitmap? Lembrado(string chave)
    {
        lock (_trava)
        {
            if (!_bitmaps.TryGetValue(chave, out var b)) return null;
            _ordem.Remove(chave); _ordem.Add(chave);
            return b;
        }
    }

    static void Lembrar(string chave, Bitmap b)
    {
        lock (_trava)
        {
            if (_bitmaps.ContainsKey(chave)) return;
            _bitmaps[chave] = b; _ordem.Add(chave); _bytes += b.ByteCount;
            while (_bytes > _memoriaDeBitmaps && _ordem.Count > 1)
            {
                var velha = _ordem[0]; _ordem.RemoveAt(0);
                if (_bitmaps.Remove(velha, out var tirado)) _bytes -= tirado.ByteCount;
            }
        }
    }

    /// <summary>A insígnia no catálogo (nome, raridade, frase), ou nulo se o catálogo ainda não chegou ou não a conhece.</summary>
    public static InsigniaDoCatalogo? Da(string id) => _arte?.Catalogo?.Por(id);

    /// <summary>
    /// Põe a miniatura da insígnia no <paramref name="vista"/>: na hora, se já está decodificada; senão decodifica (do disco) ou baixa em segundo plano e põe quando chega.
    /// Decodifica em até <paramref name="larguraPx"/> de largura (inSampleSize). <paramref name="aoAparecer"/> roda na thread da tela quando a imagem entrou no <paramref name="vista"/>. Sem arte ainda, deixa o fundo do <paramref name="vista"/> (o cartão) à mostra.
    /// </summary>
    public static void Mostrar(ImageView vista, string id, FicharioDaConta dono, int larguraPx, Action? aoAparecer = null, bool comMoldura = false, bool soDoCache = false)
    {
        vista.SetImageDrawable(null);
        if (_arte == null || Da(id) is not { MiniaturaSha: { } sha } insignia) return;
        var chave = sha; // só o sha: um tamanho diferente aproveita o bitmap já decodificado (o ImageView ajusta), em vez de decodificar de novo
        vista.Tag = new Java.Lang.String(chave);
        if (aoAparecer != null) { var uma = aoAparecer; bool avisou = false; aoAparecer = () => { if (!avisou) { avisou = true; uma(); } }; } // a arte simples e a com moldura chegam em tempos diferentes: quem espera é avisado uma vez
        string? chaveMoldura = null; int alvoMoldura = 0;
        if (comMoldura && insignia.PacoteSha is { } shaPacote)
        {
            alvoMoldura = Math.Clamp((larguraPx + 39) / 40 * 40, 120, 360);
            chaveMoldura = "m:" + shaPacote + ":" + alvoMoldura;
            // já composta nesta sessão: entra na hora, sem passar pela arte simples
            if (Lembrado(chaveMoldura) is { } comBorda) { vista.Tag = new Java.Lang.String(chaveMoldura); vista.SetImageBitmap(comBorda); aoAparecer?.Invoke(); return; }
        }
        // soDoCache (a carta grande e a revelação): moldura só se já estiver composta no disco; nem baixa nem compõe, e a arte simples só entra se não houver moldura (sem troca no meio)
        if (soDoCache && chaveMoldura != null && ArquivoDaMoldura(insignia.PacoteSha!, alvoMoldura) is { } composta && File.Exists(composta))
        {
            var etiquetaSimples = chave; var chaveM = chaveMoldura; int alvoM = alvoMoldura;
            _ = Task.Run(async () =>
            {
                Bitmap? comBorda = null;
                await _decodificando.WaitAsync();
                try { comBorda = Decodificar(composta, alvoM); } catch (Exception) { } finally { _decodificando.Release(); }
                if (comBorda == null) { vista.Post(() => { if (vista.Tag?.ToString() == etiquetaSimples) MostrarSimples(vista, insignia, dono, larguraPx, chave, aoAparecer); }); return; }
                Lembrar(chaveM, comBorda);
                vista.Post(() => { if (vista.Tag?.ToString() != etiquetaSimples) return; vista.Tag = new Java.Lang.String(chaveM); vista.SetImageBitmap(comBorda); aoAparecer?.Invoke(); });
            });
            return;
        }
        if (chaveMoldura != null && !soDoCache) MostrarComMoldura(vista, id, dono, chave, chaveMoldura, alvoMoldura, aoAparecer);
        MostrarSimples(vista, insignia, dono, larguraPx, chave, aoAparecer);
    }

    static string? ArquivoDaMoldura(string shaPacote, int alvo) => _app == null ? null : System.IO.Path.Combine(_app.CacheDir!.AbsolutePath, "insignias-molduras", shaPacote[..16] + "-" + alvo + ".webp");

    /// <summary>A arte simples da miniatura (240 px, a do catálogo): da memória, do disco ou baixada.</summary>
    static void MostrarSimples(ImageView vista, InsigniaDoCatalogo insignia, FicharioDaConta dono, int larguraPx, string chave, Action? aoAparecer)
    {
        if (_arte == null) return;
        if (Lembrado(chave) is { } pronto) { vista.SetImageBitmap(pronto); aoAparecer?.Invoke(); return; }
        var id = insignia.Id;
        var bilhete = dono.Bilhetes.GetValueOrDefault(id);
        bool semRede = ServicoTransmissao.AoVivo;
        _ = Task.Run(async () =>
        {
            await _decodificando.WaitAsync();
            try
            {
                var caminho = _arte.MiniaturaGuardada(insignia);
                if (caminho == null && !semRede) caminho = await _arte.MiniaturaAsync(insignia, bilhete);
                if (caminho == null)
                {
                    // sem arquivo e sem bilhete que sirva (o app abriu do disco, ou o bilhete venceu): pede um bilhete novo, uma vez por consulta
                    if (!semRede && DateTime.UtcNow - _bilheteDe > VidaDoBilhete && ReferenceEquals(dono, Meu)) AtualizarMeu(forcar: true, redesenhar: true);
                    return;
                }
                var bmp = Decodificar(caminho, larguraPx);
                if (bmp == null) { try { File.Delete(caminho); } catch (IOException) { } return; }
                Lembrar(chave, bmp);
                vista.Post(() => { if (vista.Tag?.ToString() == chave) { vista.SetImageBitmap(bmp); aoAparecer?.Invoke(); } });
            }
            catch (Exception e) { LogApp.Info("[insignias] miniatura: " + e.GetType().Name); }
            finally { _decodificando.Release(); }
        });
    }

    static readonly SemaphoreSlim _molduras = new(1, 1);
    const int MiniaturasComMolduraNoDisco = 120;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _semMoldura = new(StringComparer.Ordinal); // pacotes que não trazem moldura (nesta sessão): não baixa nem compõe de novo
    static readonly Dictionary<string, GrupoDaMoldura> _esperando = new(StringComparer.Ordinal); // a composição em curso de cada chave e quem a espera (a mesma insígnia em duas telas compõe uma vez só)
    static readonly TimeSpan GracaDaSaida = TimeSpan.FromSeconds(3); // a rotação tira a vista velha antes de pôr a nova: o download em curso não pode morrer nesse intervalo

    sealed class GrupoDaMoldura
    {
        public VistasDaFila Fila { get; } = new();
        public List<EsperaDaMoldura> Itens { get; } = new();
    }
    static int _grandesEmCurso;
    static readonly object _travaGrade = new();
    static CancellationTokenSource _grade = new();

    sealed class EsperaDaMoldura
    {
        public EsperaDaMoldura(ImageView vista, string etiqueta, Action? aoAparecer, int numero) { Vista = vista; Etiqueta = etiqueta; AoAparecer = aoAparecer; Numero = numero; }
        public ImageView Vista { get; }
        public string Etiqueta { get; }
        public Action? AoAparecer { get; }
        public int Numero { get; }
    }

    /// <summary>
    /// A miniatura com a moldura (<see cref="MolduraParada"/>): do disco se já foi composta (uma imagem pequena por insígnia e tamanho), senão do pacote (do disco ou baixado, uma insígnia por vez), composta fora da thread da tela
    /// e guardada. Troca a arte simples quando fica pronta; sem pacote, sem moldura nele ou com qualquer falha, a arte simples continua (e com live ou transmissão só vale o que já está no disco).
    /// </summary>
    static void MostrarComMoldura(ImageView vista, string id, FicharioDaConta dono, string etiqueta, string chave, int alvo, Action? aoAparecer)
    {
        if (_app == null || Da(id) is not { PacoteSha: { } sha } || _semMoldura.ContainsKey(sha)) return;
        var arquivo = ArquivoDaMoldura(sha, alvo)!;
        var conta = ReferenceEquals(dono, Amigo) ? AmigoId : null; // o fichário de um amigo: o bilhete do pacote vem dele
        var bilhete = dono.Bilhetes.GetValueOrDefault(id);
        // todas as vistas da mesma chave (destaque e grade, ou a tela recriada ao girar) dividem UM grupo, e portanto o mesmo cancelamento: o trabalho só é cancelado quando a última sai
        GrupoDaMoldura grupo; EsperaDaMoldura espera; bool primeiro;
        lock (_esperando)
        {
            primeiro = !_esperando.TryGetValue(chave, out var existente) || existente.Fila.Cancelar.IsCancellationRequested;
            grupo = primeiro ? (_esperando[chave] = new GrupoDaMoldura()) : existente!;
            int numero = grupo.Fila.Entrar(out _);
            espera = new EsperaDaMoldura(vista, etiqueta, aoAparecer, numero);
            grupo.Itens.Add(espera);
        }
        vista.ViewDetachedFromWindow += (_, _) => grupo.Fila.Sair(espera.Numero, GracaDaSaida);
        if (!primeiro) return;
        var saiu = grupo.Fila.Cancelar;
        _ = Task.Run(async () =>
        {
            Bitmap? bmp = null;
            try
            {
                bmp = await LerOuComporMolduraAsync(id, conta, bilhete, chave, arquivo, alvo, saiu);
                if (bmp != null) Lembrar(chave, bmp);
            }
            catch (Exception e) { LogApp.Info("[insignias] miniatura com moldura: " + e.GetType().Name); }
            finally
            {
                List<EsperaDaMoldura> quem;
                lock (_esperando) { quem = grupo.Itens.ToList(); if (_esperando.TryGetValue(chave, out var atual) && ReferenceEquals(atual, grupo)) _esperando.Remove(chave); }
                if (bmp != null)
                    foreach (var q in quem)
                    {
                        var pronto = bmp; var q2 = q;
                        q.Vista.Post(() =>
                        {
                            var tag = q2.Vista.Tag?.ToString();
                            if (tag != q2.Etiqueta && tag != chave) return; // o ImageView já é de outra insígnia (ou da carta grande)
                            q2.Vista.Tag = new Java.Lang.String(chave);
                            q2.Vista.SetImageBitmap(pronto);
                            q2.AoAparecer?.Invoke();
                        });
                    }
            }
        });
    }

    static async Task<Bitmap?> LerOuComporMolduraAsync(string id, string? conta, string? bilhete, string chave, string arquivo, int alvo, CancellationTokenSource saiu)
    {
        var sha = Da(id)?.PacoteSha;
        if (sha == null) return null;
        Bitmap? DoDisco()
        {
            if (!File.Exists(arquivo)) return null;
            var b = Decodificar(arquivo, alvo);
            if (b != null) { try { File.SetLastWriteTimeUtc(arquivo, DateTime.UtcNow); } catch (Exception) { } } // a limpeza tira o que ficou sem uso, não o mais antigo de criar
            return b;
        }
        await _decodificando.WaitAsync();
        try { if (DoDisco() is { } lido) return lido; } finally { _decodificando.Release(); }
        if (EmLive) return null; // com live só o que já está composto: nada de baixar nem compor
        try
        {
            await _molduras.WaitAsync(saiu.Token);
            try
            {
                // quem esperou na fila pode encontrar o trabalho pronto
                if (Lembrado(chave) is { } feito) return feito;
                await _decodificando.WaitAsync();
                try { if (DoDisco() is { } lido) return lido; } finally { _decodificando.Release(); }
                PacoteDeInsignia? pacote = null;
                // a carta grande aberta tem a vez: a grade espera (e o download que ela já fazia é cancelado pela grande)
                while (pacote == null)
                {
                    while (Volatile.Read(ref _grandesEmCurso) > 0) await Task.Delay(250, saiu.Token);
                    CancellationTokenSource vez;
                    lock (_travaGrade) vez = _grade;
                    using var junto = CancellationTokenSource.CreateLinkedTokenSource(saiu.Token, vez.Token);
                    try { pacote = await PacoteAsync(id, conta, junto.Token, bilhete, semConsulta: true); }
                    catch (OperationCanceledException) when (!saiu.IsCancellationRequested) { continue; } // foi a carta grande: tenta de novo quando ela acabar
                    if (saiu.IsCancellationRequested) return null;
                    if (pacote == null && !vez.IsCancellationRequested) return null; // sem rede, sem bilhete ou pacote ruim: fica a arte simples
                }
                var bmp = MolduraParada.Compor(pacote, alvo, out bool semMoldura);
                if (bmp == null) { if (semMoldura) _semMoldura[sha] = 0; return null; } // sem moldura no pacote: lembra e fica a arte simples; falha de memória fica para a próxima vez
                Guardar(arquivo, bmp, MiniaturasComMolduraNoDisco);
                return bmp;
            }
            finally { _molduras.Release(); }
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>A carta grande vai pedir o pacote: a grade cancela o que baixa e espera. Devolve o pacote.</summary>
    static async Task<PacoteDeInsignia?> PacoteDaGrandeAsync(string id, string? conta, CancellationToken cancelar)
    {
        Interlocked.Increment(ref _grandesEmCurso);
        try
        {
            CancellationTokenSource velha;
            lock (_travaGrade) { velha = _grade; _grade = new CancellationTokenSource(); }
            try { velha.Cancel(); } catch (ObjectDisposedException) { }
            return await PacoteAsync(id, conta, cancelar);
        }
        finally { Interlocked.Decrement(ref _grandesEmCurso); }
    }

    // ------------------------------------------------------------------ o pacote (motor da carta grande e o rosto das listas)

    static readonly SemaphoreSlim _pacotes = new(1, 1);
    const int PacotesNoCache = 16;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _bilheteDoAmigoFalhou = new();

    /// <summary>
    /// O pacote da insígnia: do disco (com o SHA-256 conferido de novo) ou baixado, um por vez, com o bilhete da própria conta ou, se ela não tem a insígnia, com o que vem no fichário do amigo
    /// <paramref name="conta"/> (id <c>c-…</c>). Sem rede com live ou transmissão: só o disco. Nulo em qualquer falha. Chamar fora da thread da tela. Ex.: <c>await FicharioDoApp.PacoteAsync("mumu-pipoca", "c-ana")</c>
    /// </summary>
    public static async Task<PacoteDeInsignia?> PacoteAsync(string id, string? conta, CancellationToken cancelar = default, string? bilheteDado = null, bool semConsulta = false)
    {
        if (_arte == null || _app == null || Da(id) is not { PacoteSha: { } sha }) return null;
        // um trabalho por pacote: grade, Início e cartão de nível pedem o mesmo sha e esperam o mesmo download; ele só é cancelado quando nenhum deles precisa mais (os parâmetros do primeiro valem)
        try { return await _pacotesEmCurso.Executar(sha, ct => PacoteSemJuntarAsync(id, conta, ct, bilheteDado, semConsulta), cancelar); }
        catch (System.OperationCanceledException) { return null; }
    }

    // 8 s de graça: quem sai da tela não derruba o download se a grade redesenha, o Início abre ou o próximo da fila pede o mesmo pacote logo depois (o pacote é de até 4 MB: recomeçar custa caro)
    static readonly TrabalhoCompartilhado<PacoteDeInsignia?> _pacotesEmCurso = new(TimeSpan.FromSeconds(8));

    static async Task<PacoteDeInsignia?> PacoteSemJuntarAsync(string id, string? conta, CancellationToken cancelar, string? bilheteDado, bool semConsulta)
    {
        if (_arte == null || _app == null || Da(id) is not { PacoteSha: { } sha } insignia) return null;
        var pasta = System.IO.Path.Combine(_app.CacheDir!.AbsolutePath, "insignias-pacotes");
        var arquivo = System.IO.Path.Combine(pasta, sha + ".pack");
        await _pacotes.WaitAsync(cancelar);
        try
        {
            if (File.Exists(arquivo))
            {
                var guardado = await File.ReadAllBytesAsync(arquivo, cancelar);
                if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(guardado)).Equals(sha, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.SetLastWriteTimeUtc(arquivo, DateTime.UtcNow); } catch (Exception) { }
                    return PacoteDeInsignia.Ler(guardado);
                }
                File.Delete(arquivo);
            }
            if (EmLive) return null;
            string? bilhete = null;
            if (insignia.Bilhete)
            {
                // bilheteDado: o do fichário que a tela já tem (a grade não pode fazer uma consulta por insígnia: o servidor limita a uma por minuto); semConsulta: sem ele, não pede outro
                bilhete = bilheteDado ?? (DateTime.UtcNow - _bilheteDe < VidaDoBilhete ? Meu?.Bilhetes.GetValueOrDefault(id) : null);
                if (bilhete == null && !semConsulta) bilhete = await BilheteFrescoAsync(id, conta);
                if (bilhete == null) return null;
            }
            // o limite de tempo do HttpClient não cobre o corpo: sem este, uma rede que cai no meio prenderia a fila de todas as insígnias. E a live que começa fica com a rede toda.
            using var prazo = CancellationTokenSource.CreateLinkedTokenSource(cancelar);
            prazo.CancelAfter(TimeSpan.FromSeconds(30));
            using var vigia = new System.Threading.Timer(_ => { if (EmLive) try { prazo.Cancel(); } catch (ObjectDisposedException) { } }, null, 500, 500);
            var bytes = await _arte.PacoteAsync(insignia, bilhete, prazo.Token);
            if (bytes == null) return null;
            Directory.CreateDirectory(pasta);
            var tmp = arquivo + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, cancelar);
            File.Move(tmp, arquivo, overwrite: true);
            var todos = new DirectoryInfo(pasta).GetFiles("*.pack");
            foreach (var velho in todos.Where(x => x.FullName != arquivo).OrderBy(x => x.LastWriteTimeUtc).Take(Math.Max(0, todos.Length - PacotesNoCache))) { try { velho.Delete(); } catch (IOException) { } }
            return PacoteDeInsignia.Ler(bytes);
        }
        catch (System.OperationCanceledException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogApp.Info("[insignias] pacote: " + e.GetType().Name); return null; }
        finally { _pacotes.Release(); }
    }

    /// <summary>Um bilhete novo: o da própria conta se ela tem a insígnia, senão o do fichário do amigo. Uma recusa vale 5 minutos por conta (o servidor limita a 30 consultas por minuto).</summary>
    static async Task<string?> BilheteFrescoAsync(string id, string? conta)
    {
        bool minha = conta == null || conta == Sessao.Conta.ContaId || Meu?.Insignias.Contains(id) == true;
        var chave = (minha ? "eu" : conta!) + "|" + id;
        if (_bilheteDoAmigoFalhou.TryGetValue(chave, out var quando) && DateTime.UtcNow - quando < TimeSpan.FromMinutes(5)) return null;
        var (f, recusou) = await Sessao.Conta.FicharioDetalhadoAsync(minha ? null : conta, Catalogo?.Ids);
        var bilhete = f?.Bilhetes.GetValueOrDefault(id);
        if (bilhete == null) { if (recusou || f != null) _bilheteDoAmigoFalhou[chave] = DateTime.UtcNow; } // sem rede não é recusa: pode tentar de novo já
        else _bilheteDoAmigoFalhou.TryRemove(chave, out _);
        return bilhete;
    }

    // ------------------------------------------------------------------ a arte em alta (carta grande)

    static readonly SemaphoreSlim _compondo = new(1, 1);
    const int GrandesNoCache = 12;

    /// <summary>
    /// Troca a miniatura da carta grande pela carta parada em alta COM moldura (<see cref="MolduraParada"/>), montada do pacote da insígnia sem o motor de efeitos do PC, no tamanho em que aparece
    /// (480, 720 ou 1080 px de largura, cada camada decodificada com inSampleSize). O resultado vai para o disco (poucas cartas, as mais recentes) e a próxima abertura é instantânea. A arte sem moldura só entra se o
    /// pacote não traz moldura. Só baixa o pacote (até 4 MB) fora de transmissão e uma carta por vez; sem <paramref name="baixar"/> ou com live, só vale o que já está no disco (a regra: <see cref="EscolhaDaArteGrande"/>).
    /// Qualquer falha deixa o que está na tela. Devolve na hora, sem esperar. <paramref name="aoAparecer"/> roda na thread da tela quando a imagem em alta entra (a revelação a mostra em fade).
    /// </summary>
    public static void MostrarGrande(ImageView vista, string id, FicharioDaConta dono, int larguraPx, bool baixar = true, string? conta = null, Action? aoAparecer = null)
    {
        if (_arte == null || _app == null || Da(id) is not { PacoteSha: { } sha }) return;
        if (vista.Tag?.ToString() == "g:" + sha) return; // já está com a imagem em alta: nada a decodificar de novo
        // a carta grande fechou: o que ainda não começou não começa, e o download em curso é cancelado (rede e CPU de um aparelho de 2 GB não são para uma carta que ninguém vê)
        var fechou = new CancellationTokenSource();
        vista.ViewDetachedFromWindow += (_, _) => { try { fechou.Cancel(); } catch (ObjectDisposedException) { } };
        // 1080 px só onde cabe: um bitmap de 6,5 MB num aparelho de pouca memória pesa mais que a moldura vale
        int alvo = larguraPx <= 480 ? 480 : larguraPx <= 720 || _memoriaDeBitmaps < 12 * 1024 * 1024 ? 720 : 1080;
        var pasta = System.IO.Path.Combine(_app.CacheDir!.AbsolutePath, "insignias-grandes");
        var arquivo = System.IO.Path.Combine(pasta, sha[..16] + "-" + alvo + ".webp");
        var arquivoMoldura = System.IO.Path.Combine(_app.CacheDir.AbsolutePath, "insignias-grandes-moldura", sha[..16] + "-" + alvo + ".webp");
        var etiqueta = vista.Tag?.ToString();
        _ = Task.Run(async () =>
        {
            await _compondo.WaitAsync();
            try
            {
                if (fechou.IsCancellationRequested) return;
                Bitmap? bmp = null;
                PacoteDeInsignia? pacote = null;
                for (int volta = 0; volta < 3 && bmp == null; volta++) // a escolha é refeita quando um arquivo do cache estava corrompido (apagado) ou o pacote se mostrou sem moldura
                {
                    var fonte = EscolhaDaArteGrande.Escolher(File.Exists(arquivoMoldura), File.Exists(arquivo), _semMoldura.ContainsKey(sha), EmLive, baixar);
                    if (fonte == FonteDaArteGrande.Nenhuma) return;
                    if (fonte is FonteDaArteGrande.MolduraEmCache or FonteDaArteGrande.SimplesEmCache)
                    {
                        var caminho = fonte == FonteDaArteGrande.MolduraEmCache ? arquivoMoldura : arquivo;
                        bmp = Decodificar(caminho, alvo);
                        if (bmp != null) { try { File.SetLastWriteTimeUtc(caminho, DateTime.UtcNow); } catch (Exception) { } }
                        else { try { File.Delete(caminho); } catch (IOException) { } } // corrompido: apaga e escolhe de novo
                        continue;
                    }
                    pacote ??= await PacoteDaGrandeAsync(id, conta, fechou.Token);
                    if (pacote == null || fechou.IsCancellationRequested) return;
                    if (fonte == FonteDaArteGrande.ComporMoldura)
                    {
                        bmp = MolduraParada.Compor(pacote, alvo, out bool semMoldura);
                        if (bmp != null) Guardar(arquivoMoldura, bmp, GrandesNoCache);
                        else if (semMoldura) _semMoldura[sha] = 0; // só o pacote sem moldura vale lembrar; falha de memória fica para a próxima vez
                        else return;
                    }
                    else
                    {
                        bmp = Compor(pacote, alvo);
                        if (bmp != null) Guardar(arquivo, bmp);
                        else return;
                    }
                }
                if (bmp == null) return;
                var pronto = bmp;
                vista.Post(() =>
                {
                    var tag = vista.Tag?.ToString();
                    // a miniatura com moldura pode ter trocado a etiqueta no meio do caminho (m:<pacote>:...)
                    if (!vista.IsAttachedToWindow || (tag != etiqueta && tag?.StartsWith("m:" + sha + ":", StringComparison.Ordinal) != true)) return; // a caixa fechou ou o ImageView é de outra carta
                    vista.Tag = new Java.Lang.String("g:" + sha); // a decodificação da miniatura que ainda estiver a caminho não pode vir por cima
                    vista.SetImageBitmap(pronto);
                    aoAparecer?.Invoke();
                });
            }
            catch (Exception e) { LogApp.Info("[insignias] arte grande: " + e.GetType().Name); }
            finally { _compondo.Release(); fechou.Dispose(); }
        });
    }

    /// <summary>A carta grande fechou: devolve já a memória da imagem em alta (até 6,5 MB), que não está no cache de miniaturas. Só mexe no que <see cref="MostrarGrande"/> pôs.</summary>
    public static void SoltarGrande(ImageView? vista)
    {
        try
        {
            if (vista?.Tag?.ToString() is { } t && t.StartsWith("g:", StringComparison.Ordinal) && vista.Drawable is Android.Graphics.Drawables.BitmapDrawable { Bitmap: { } b })
            {
                vista.SetImageDrawable(null);
                vista.Tag = null; // pede de novo se a carta voltar à tela (o MostrarGrande sai cedo com a etiqueta g:)
                b.Recycle();
            }
        }
        catch (Exception) { }
    }

    /// <summary>Empilha as camadas de arte do pacote numa imagem de <paramref name="largura"/> px (a proporção do manifesto, em geral 5:7). Nulo se o pacote não serve.</summary>
    static Bitmap? Compor(PacoteDeInsignia pacote, int largura)
    {
        var camadas = pacote.CamadasDaArteEstatica();
        if (camadas.Count == 0) return null;
        var (w, h) = PacoteDeInsignia.Tamanho(pacote.Manifesto()) ?? (1000, 1400);
        int altura = (int)Math.Round(largura * (double)h / w);
        var saida = Bitmap.CreateBitmap(largura, altura, Bitmap.Config.Argb8888!)!;
        try
        {
            using var tela = new Canvas(saida);
            using var pincel = new Paint(PaintFlags.FilterBitmap);
            var destino = new Rect(0, 0, largura, altura);
            int desenhadas = 0;
            foreach (var nome in camadas)
            {
                if (pacote.Posicao(nome) is not { } p) continue;
                var medida = new BitmapFactory.Options { InJustDecodeBounds = true };
                BitmapFactory.DecodeByteArray(pacote.Bytes, p.Pos, p.Tam, medida);
                if (medida.OutWidth <= 0 || medida.OutWidth > 4096 || medida.OutHeight > 4096) continue;
                int amostra = 1;
                while (medida.OutWidth / (amostra * 2) >= largura) amostra *= 2; // uma camada de cada vez, no tamanho em que aparece: 2 GB de RAM não comporta 9 camadas de 1000x1400
                var camada = BitmapFactory.DecodeByteArray(pacote.Bytes, p.Pos, p.Tam, new BitmapFactory.Options { InSampleSize = amostra });
                if (camada == null) continue;
                try { tela.DrawBitmap(camada, null, destino, pincel); }
                finally { camada.Recycle(); camada.Dispose(); } // devolve a memória já, sem esperar o GC (a próxima camada já vem)
                desenhadas++;
            }
            if (desenhadas > 0) return saida;
        }
        catch (Exception e) when (e is Java.Lang.OutOfMemoryError or Java.Lang.RuntimeException or InvalidOperationException) { LogApp.Info("[insignias] compor: " + e.GetType().Name); }
        saida.Recycle();
        return null;
    }

#pragma warning disable CA1422
    static Bitmap.CompressFormat WebpAntigo() => Bitmap.CompressFormat.Webp!;   // o WebP com alfa dos Androids 9 a 10 (o WebpLossy só existe do 11 em diante)
#pragma warning restore CA1422

    static void Guardar(string arquivo, Bitmap bmp, int limite = GrandesNoCache)
    {
        try
        {
            var pasta = System.IO.Path.GetDirectoryName(arquivo)!;
            Directory.CreateDirectory(pasta);
            var tmp = arquivo + ".tmp";
            using (var f = File.Create(tmp)) bmp.Compress(OperatingSystem.IsAndroidVersionAtLeast(30) ? Bitmap.CompressFormat.WebpLossy! : WebpAntigo(), 90, f);
            File.Move(tmp, arquivo, overwrite: true);
            var todos = new DirectoryInfo(pasta).GetFiles("*.webp");
            foreach (var velho in todos.Where(x => x.FullName != arquivo).OrderBy(x => x.LastWriteTimeUtc).Take(Math.Max(0, todos.Length - limite))) { try { velho.Delete(); } catch (IOException) { } }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Lê o arquivo no menor tamanho que ainda cobre <paramref name="larguraPx"/>: a miniatura de 240 px só é reduzida quando a tela pede menos de 120 px.</summary>
    static Bitmap? Decodificar(string caminho, int larguraPx)
    {
        var medida = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeFile(caminho, medida);
        if (medida.OutWidth <= 0) return null;
        int amostra = 1;
        while (medida.OutWidth / (amostra * 2) >= larguraPx) amostra *= 2;
        return BitmapFactory.DecodeFile(caminho, new BitmapFactory.Options { InSampleSize = amostra }); // ARGB_8888 de propósito: RGB_565 perde a transparência (cantos da miniatura ficariam pretos) e não deu para conferir no aparelho
    }
}
