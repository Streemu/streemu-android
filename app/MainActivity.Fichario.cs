using Android.Widget;
using Streemu.Proto.Insignias;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

/// <summary>
/// O fichário na tela principal: o nível na aba Mais, o fichário (o seu, ou o de uma pessoa da lista pelo toque longo) como subtela e a insígnia grande.
/// A rede e o cache moram em <see cref="FicharioDoApp"/>; aqui só abre as telas e leva a escolha ao servidor.
/// </summary>
public partial class MainActivity
{
    string? _ficharioDe, _ficharioNick;

    /// <summary>A aba Mais abriu: prepara o cache e pede o nível (no máximo um pedido por minuto, nunca durante a transmissão).</summary>
    void PrepararFichario()
    {
        FicharioDoApp.Garantir(this);
        FicharioDoApp.AoTerNovas = AoTerInsigniasNovas;
        FicharioDoApp.AtualizarMeu();
    }

    bool _revelando;
    IReadOnlyList<string>? _novasGuardadas;   // chegaram com a tela em segundo plano: a revelação espera a Activity voltar

    /// <summary>
    /// A leitura do fichário trouxe insígnias novas e a pessoa abriu o fichário: mostra a revelação (uma carta por vez, sem piscar), na thread da tela. Só com o fichário (o seu) ainda aberto, e nunca duas ao mesmo tempo.
    /// Cada carta é marcada como vista quando aparece (<c>POST /conta/insignia/vista</c>).
    /// </summary>
    void AoTerInsigniasNovas(IReadOnlyList<string> novas) => RunOnUiThread(() =>
    {
        if (_revelando || IsFinishing || IsDestroyed || _subtela != Subtela.Fichario || _ficharioDe != null || FicharioDoApp.Meu is not { } dono) return;
        if (!_visivel || !Sessao.TelaVisivel) { _novasGuardadas = novas; return; }   // só com a Activity em primeiro plano: senão a carta seria "vista" sem ninguém ver
        _novasGuardadas = null;
        _revelando = true;
        RevelacaoDeCartas.Mostrar(this, novas, dono, FicharioDoApp.MarcarVista, () => { _revelando = false; Sessao.Avisar(); });
    });

    /// <summary>A tela voltou para a frente (OnResume): mostra a revelação que chegou enquanto estava em segundo plano.</summary>
    void RevelarGuardadas() { if (_novasGuardadas is { } n) AoTerInsigniasNovas(n); }

    /// <summary>Abre o fichário: o seu, ou o de <paramref name="conta"/> (um amigo de um grupo em comum).</summary>
    internal void AbrirFichario(string? conta = null, string? nick = null)
    {
        FicharioDoApp.Garantir(this);
        if (!FicharioDoApp.Liberado) return;   // sem a chave por conta (insignias07) o fichário não existe, nem por atalho
        _ficharioDe = conta; _ficharioNick = nick;
        FicharioDoApp.AoTerNovas = AoTerInsigniasNovas;
        FicharioDoApp.RevelarAoChegar = conta == null;   // as insígnias novas só se revelam no seu fichário, e quando a leitura (que a abertura força) as trouxer
        if (conta == null) { FicharioDoApp.FecharAmigo(); FicharioDoApp.AtualizarMeu(forcar: true); }
        else FicharioDoApp.AbrirAmigo(conta);
        AbrirSubtela(Subtela.Fichario);
    }

    void AoFecharFichario() { _novasGuardadas = null; FicharioDoApp.FecharAmigo(); FicharioDoApp.RevelarAoChegar = false; }

    void AbrirCarta(string id)
    {
        var dono = _ficharioDe == null ? FicharioDoApp.Meu : FicharioDoApp.Amigo;
        if (dono == null) return;
        CartaGrande.Mostrar(this, id, dono, propria: _ficharioDe == null, EscolherInsignia, AlternarDestaque, FicharioDoApp.DefinirMolduraAsync);
    }

    /// <summary>"Usar como insígnia" (ou "Tirar"): o servidor só aceita insígnia que a conta tem. Falha vira o aviso curto com o motivo; a tela segue como estava.</summary>
    async void EscolherInsignia(string? id)
    {
        try
        {
            var (ok, texto) = await Sessao.Conta.EscolherInsigniaAsync(id);
            if (!ok) { Toast.MakeText(this, texto ?? "Não deu certo. Tente de novo.", ToastLength.Short)?.Show(); return; }
            FicharioDoApp.DefinirEmUso(id);
            Toast.MakeText(this, id == null ? "Insígnia tirada." : "Insígnia trocada.", ToastLength.Short)?.Show();
        }
        catch (Exception e) { Streemu.Util.Log.Info("[insignias] escolher: " + e.GetType().Name); }
    }

    /// <summary>"Destacar": põe a insígnia no destaque (até 3, que os amigos veem no cartão) ou a tira. Cheio não troca sozinho: diz para tirar uma antes.</summary>
    async void AlternarDestaque(string id)
    {
        try
        {
            var atual = FicharioDoApp.Meu?.Destaque ?? Array.Empty<string>();
            bool tira = atual.Contains(id);
            if (!tira && atual.Count >= Streemu.Net.ContaLeve.DestaqueMaximo) { Toast.MakeText(this, "Você já tem 3 em destaque. Tire uma antes.", ToastLength.Short)?.Show(); return; }
            var novo = tira ? atual.Where(i => i != id).ToList() : atual.Append(id).ToList();
            var erro = await FicharioDoApp.DefinirDestaqueAsync(novo);
            Toast.MakeText(this, erro ?? (tira ? "Tirada do destaque." : "Em destaque."), ToastLength.Short)?.Show();
        }
        catch (Exception e) { Streemu.Util.Log.Info("[insignias] destaque: " + e.GetType().Name); }
    }

    /// <summary>A caixa de tipo, cor e nome do fichário.</summary>
    void PersonalizarOFichario() => PersonalizarFichario.Mostrar(this, FicharioDoApp.Meu?.Visual, FicharioDoApp.DefinirVisualAsync, Sessao.Avisar);
}
