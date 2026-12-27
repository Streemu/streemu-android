using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;
using Streemu.Proto.Ui;

namespace Streemu.Proto;

/// <summary>O Ateliê na tela principal (spec 057): a subtela que abre de dentro do fichário, o lugar escolhido, os enfeites novos e os pedidos de usar e costurar.</summary>
public partial class MainActivity
{
    string _lugarDoAtelie = "capa";
    readonly HashSet<string> _novosDoAtelie = new(StringComparer.Ordinal); // o "Novo" fica à vista enquanto o Ateliê está aberto, mesmo depois de o servidor saber
    bool _perguntandoNoAtelie;

    void AbrirAtelie()
    {
        if (FicharioDoApp.Meu?.Atelie is not { } atelie) return;
        _lugarDoAtelie = EnfeitesConhecidos.Lugares.FirstOrDefault(l => atelie.Novos.Any(n => EnfeitesConhecidos.Partes(n)?.Lugar == l)) ?? "capa";
        _novosDoAtelie.Clear();
        AbrirSubtela(Subtela.Atelie);
    }

    ScrollView TelaDoAtelie()
    {
        var vendo = FicharioDoApp.Meu?.Atelie?.Novos.Where(n => EnfeitesConhecidos.Partes(n)?.Lugar == _lugarDoAtelie).ToList();
        if (vendo is { Count: > 0 } && _visivel)
        {
            foreach (var id in vendo) _novosDoAtelie.Add(id);
            FicharioDoApp.MarcarEnfeitesVistos(vendo);
        }
        return Telas.Atelie(this, FecharSubtela, _lugarDoAtelie, _novosDoAtelie,
            lugar => { if (lugar == _lugarDoAtelie) return; _lugarDoAtelie = lugar; MostrarAba(); }, UsarNoAtelie, CosturarNoAtelie);
    }

    async void UsarNoAtelie(ItemDoAtelie item)
    {
        try
        {
            if (EnfeitesConhecidos.Partes(item.Id) is not { } p) return;
            var erro = p.Lugar is "fonte" or "efeito" or "placa" ? await FicharioDoApp.EnfeitarNomeAsync(p.Lugar, p.Valor) : await FicharioDoApp.VestirAsync(p.Lugar, p.Valor);
            if (!string.IsNullOrEmpty(erro)) Toast.MakeText(this, erro, ToastLength.Long)?.Show();
        }
        catch (Exception e) { Streemu.Util.Log.Info("[atelie] usar: " + e.GetType().Name); }
    }

    void CosturarNoAtelie(ItemDoAtelie item)
    {
        if (_perguntandoNoAtelie || FicharioDoApp.AtelieOcupado || item.Preco is not { } preco || FicharioDoApp.Meu?.Atelie is not { } atelie) return;
        _perguntandoNoAtelie = true;
        var nome = EnfeitesConhecidos.Nome(item.Id);
        var caixa = CaixaDoApp.Confirmar(this, $"Costurar {nome}?", $"Custa {AtelieDaConta.FraseDosRetalhos(preco)}. Você tem {atelie.Retalhos}.", "Costurar", async () =>
        {
            try
            {
                var aviso = await FicharioDoApp.CosturarAsync(item.Id) ?? "Costurado.";
                if (aviso.Length > 0) Toast.MakeText(this, aviso, ToastLength.Short)?.Show();
            }
            catch (Exception e) { Streemu.Util.Log.Info("[atelie] costurar: " + e.GetType().Name); }
        });
        caixa.DismissEvent += (_, _) => _perguntandoNoAtelie = false;
    }
}
