using System.Text.Json.Nodes;
using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Streemu.Net;
using Streemu.Proto.Transmissao;
using Streemu.Proto.Ui;
using LogApp = Streemu.Util.Log;

namespace Streemu.Proto.Insignias;

/// <summary>
/// O lado do Android da <see cref="PonteDoFichario"/>: traduz o que o app já tem (<see cref="FicharioDoApp"/>, a sala, os avatares) e usa as mesmas ações das telas nativas.
/// Usado só na thread da tela (menos <see cref="ManifestoAsync"/>, que lê o pacote numa Task).
/// </summary>
sealed class FonteDoFichario : IAppDoFichario
{
    const string Preferencias = "fichario_web";
    const int LadoDoAvatar = 72;
    const string Ocupado = "Ainda salvando a escolha anterior. Tente de novo em instantes.";

    readonly Context _c;
    readonly string? _alvo;
    readonly GavetaDePacotes _gaveta;
    readonly Dictionary<string, (Bitmap De, string Url)> _avatares = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _rostos = new(StringComparer.Ordinal);
    JsonObject? _molduras;

    public FonteDoFichario(Context c, string? contaDoAmigo, GavetaDePacotes gaveta)
    {
        _c = c; _alvo = contaDoAmigo; _gaveta = gaveta;
    }

    ISharedPreferences Guardado => _c.GetSharedPreferences(Preferencias, FileCreationMode.Private)!;

    public string? ContaId => Sessao.Conta.TemConta ? Sessao.Conta.ContaId : null;
    public string Apelido => Sessao.Apelido;
    public string Versao => Atualizacao.VersaoInstalada;
    public bool TemaClaro => Tema.Atual.Claro;
    public string? Alvo => _alvo;
    public bool Carregando => FicharioDoApp.Carregando;
    public FicharioDaConta? Meu => FicharioDoApp.Meu;
    public IReadOnlyList<InsigniaDoCatalogo> Catalogo => FicharioDoApp.Catalogo?.Insignias ?? [];

    public FichaDoAmigo Amigo(string conta)
    {
        if (conta != FicharioDoApp.AmigoId) return new(null, false, "Esse fichário não está aberto. Volte e abra de novo.");
        if (FicharioDoApp.Amigo is { } f) return new(f, false, null);
        if (!FicharioDoApp.AmigoFalhou) return new(null, true, null);
        return new(null, false, FicharioDoApp.AmigoIndisponivel ? "Esse fichário não está disponível agora. Tente de novo mais tarde." : "Não deu para abrir agora. Confira a internet e tente de novo.");
    }

    public string? Rosto(string id)
    {
        if (_rostos.TryGetValue(id, out var pronto)) return pronto;
        // só o rosto que o app já guardou: a lista nunca baixa um pacote por causa dele
        if (FicharioDoApp.Da(id)?.PacoteSha is not { Length: >= 16 } sha || !sha.All(Uri.IsHexDigit)) return null;
        try
        {
            var arquivo = System.IO.Path.Combine(_c.CacheDir!.AbsolutePath, "insignias-rostos", sha[..16].ToLowerInvariant() + ".png");
            var info = new FileInfo(arquivo);
            if (!info.Exists || info.Length is 0 or > 64 * 1024) return null;
            return _rostos[id] = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(arquivo));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public string? Avatar(string? conta)
    {
        conta ??= Sessao.Conta.ContaId;
        if (conta == null) return null;
        try
        {
            if (Sessao.Avatar(conta) is not { IsRecycled: false } bmp) return null;
            if (_avatares.TryGetValue(conta, out var guardado) && ReferenceEquals(guardado.De, bmp)) return guardado.Url;
            var url = Url(bmp, LadoDoAvatar);
            _avatares[conta] = (bmp, url);
            return url;
        }
        catch (Exception e) { LogApp.Info("[fichario] avatar: " + e.GetType().Name); return null; }
    }

    static string Url(Bitmap bmp, int lado)
    {
        var menor = Bitmap.CreateScaledBitmap(bmp, lado, lado, true)!;
        try
        {
            using var saida = new MemoryStream();
            menor.Compress(Bitmap.CompressFormat.Png!, 100, saida);
            return "data:image/png;base64," + Convert.ToBase64String(saida.ToArray());
        }
        finally { if (!ReferenceEquals(menor, bmp)) menor.Recycle(); }
    }

    public IReadOnlyList<PessoaDaSala> Sala
    {
        get
        {
            var saida = new List<PessoaDaSala>();
            if (Sessao.Todas is not { } todas) return saida;
            var eu = Sessao.Conta.ContaId;
            foreach (var m in todas.Friends) if (m.Id != eu) saida.Add(new(m.Id, m.Nick, m.Visual, true, m.Live != null));
            foreach (var a in todas.Ausentes) if (a.Id != eu && saida.All(p => p.Id != a.Id)) saida.Add(new(a.Id, a.Nick, a.Visual, false));
            return saida;
        }
    }

    public ModoDoApp Modo
    {
        get
        {
            bool live = ServicoTransmissao.AoVivo || ServicoTransmissao.Preparando;
            var energia = _c.GetSystemService(Context.PowerService) as PowerManager;
            var som = _c.GetSystemService(Context.AudioService) as AudioManager;
            bool leve = !Tema.AnimacoesLigadas(_c) || energia?.IsPowerSaveMode == true || Guardado.GetBoolean("leve", false);
            // som só com o toque do aparelho ligado e sem música tocando: o fichário não fala por cima de ninguém
            bool tocar = som != null && som.RingerMode == RingerMode.Normal && !som.IsMusicActive;
            return new(leve, tocar, live, PlayerActivity.Aberto);
        }
    }

    public void EscolherLeve(bool leve) => Guardado.Edit()!.PutBoolean("leve", leve)!.Apply();

    public IReadOnlyList<string> Ordem
    {
        get => ContaId is { } c && Guardado.GetString("ordem:" + c, null) is { Length: > 0 } t ? t.Split(',') : [];
        set { if (ContaId is { } c) Guardado.Edit()!.PutString("ordem:" + c, string.Join(",", value))!.Apply(); }
    }

    public IReadOnlyList<string> DicasVistas => Guardado.GetString("dicas", null) is { Length: > 0 } t ? t.Split(',') : [];

    public void MarcarDicas(IReadOnlyList<string> ids) => Guardado.Edit()!.PutString("dicas", string.Join(",", DicasVistas.Union(ids)))!.Apply();

    public JsonObject Molduras()
    {
        if (_molduras == null)
        {
            var o = new JsonObject();
            for (int n = 1; n <= PonteDoFichario.MolduraMaxima; n++)
                if (VisualPublico.FaixaDoNivel(n) is { } f && MolduraDaInsignia.Obter(_c, f.Faixa, f.N) is { } bmp) o[n.ToString(System.Globalization.CultureInfo.InvariantCulture)] = Url(bmp, 72);
            _molduras = o;
        }
        return (JsonObject)_molduras.DeepClone();
    }

    public async Task<JsonNode?> ManifestoAsync(string insignia, string? conta) => (await _gaveta.ObterAsync(insignia, conta ?? _alvo))?.Manifesto();

    public void ErroDaPagina(string codigo, string? onde) => LogApp.Info($"[fichario] erro da pagina: {codigo} {onde}");

    public async Task<string?> EscolherAsync(string? insignia)
    {
        var conta = ContaId;
        var (ok, texto) = insignia == null ? await Sessao.Conta.EsconderInsigniaAsync() : await Sessao.Conta.EscolherInsigniaAsync(insignia);
        if (conta != ContaId) return FicharioDoApp.ContaMudou;
        if (!ok) return texto ?? "Não deu certo. Tente de novo.";
        if (insignia == null) FicharioDoApp.Esconder(); else FicharioDoApp.DefinirEmUso(insignia);
        return null;
    }

    public async Task<string?> DefinirMolduraAsync(string insignia, int? moldura)
    {
        var erro = await FicharioDoApp.DefinirMolduraAsync(insignia, moldura);
        if (erro == null) Sessao.Avisar();
        return erro;
    }

    public Task<string?> DefinirDestaqueAsync(IReadOnlyList<string> ids) => FicharioDoApp.DefinirDestaqueAsync(ids);
    public Task<string?> DefinirVisualAsync(VisualDoFichario visual, VisualDoFichario? mostrado) => FicharioDoApp.DefinirVisualAsync(visual, mostrado);

    public async Task<string?> NoAtelieAsync(PedidoDoAtelie p)
    {
        if (p.Acao == "vistos") { FicharioDoApp.MarcarEnfeitesVistos(p.Itens!); return null; }
        var erro = p.Acao switch
        {
            "costurar" => await FicharioDoApp.CosturarAsync(p.Item!),
            "reforcar" => await FicharioDoApp.ReforcarAsync(p.Insignia!, FicharioDoApp.Meu!.Atelie!.Cartas[p.Insignia!].Passo),
            "acabamento" => await FicharioDoApp.EscolherAcabamentoAsync(p.Insignia!, p.Valor!.Value),
            "nome" => await FicharioDoApp.EnfeitarNomeAsync(new EstiloDoNome(p.Fonte, p.Efeito, p.Placa)),
            _ => "Não deu certo. Tente de novo.",
        };
        return erro is { Length: 0 } ? Ocupado : erro;
    }
}
