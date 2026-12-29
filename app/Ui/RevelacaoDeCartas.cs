using Android.App;
using Android.OS;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Streemu.Net;
using Streemu.Proto.Insignias;

namespace Streemu.Proto.Ui;

/// <summary>
/// A revelação das insígnias novas, em tela cheia: cada uma chega de costas e a pessoa toca para virar (ou vira todas de uma vez), da mais comum para a melhor. Só conta como vista (<c>aoVirar</c>, uma vez)
/// quando aparece de frente; fechar no meio deixa as outras como novas. Sem piscada no palco (há relato de sensibilidade a luz que pisca); com live tocando a virada vira um fade, e com
/// "remover animações" a troca é direta. O toque nunca espera rede nem imagem: a arte é pedida com a insígnia ainda de costas e, se não chegou, entra depois.
/// Depois da virada, o motor do Windows (<see cref="MotorNoPalco"/>) assume o lugar da arte parada, como na insígnia grande; fora disso (live, animações removidas, WebView antiga, grade) fica a parada.
/// Ex.: <c>RevelacaoDeCartas.Mostrar(this, novas, FicharioDoApp.Meu!, FicharioDoApp.MarcarVista, usar: EscolherInsignia)</c>
/// </summary>
static class RevelacaoDeCartas
{
    // um toque duplo num botão não pode cair no botão que entrou no lugar dele ("Próxima" para "Virar todas", que para "Pronto")
    const long GuardaDoToqueMs = 500;
    // o motor só começa com a virada, o halo e os textos parados: criar a WebView ocupa a thread da tela, e antes da virada ele apareceria por trás do verso
    const long EsperaDoMotorMs = 320;

    public static void Mostrar(Activity tela, IReadOnlyList<string> ids, FicharioDaConta dono, Action<string> aoVirar, Action? aoFechar = null, Func<string, Task<bool>>? usar = null)
    {
        if (ids.Count == 0) return;
        _ = new Revelacao(tela, ContasDaInsignia.Ordenar(ids, id => FicharioDoApp.Da(id)?.Raridade), dono, aoVirar, aoFechar, usar);
    }

    sealed record Frente(string Id, FrameLayout Vista, ImageView Imagem);

    sealed class Revelacao
    {
        readonly Activity _tela;
        readonly List<string> _ids;
        readonly FicharioDaConta _dono;
        readonly Action<string> _aoVirar;
        readonly Action? _aoFechar;
        readonly Func<string, Task<bool>>? _usar;
        readonly HashSet<string> _vistas = new(StringComparer.Ordinal), _pondoEmUso = new(StringComparer.Ordinal);

        readonly PalcoDaInsignia.TelaCheia _dialogo;
        readonly FrameLayout _raiz, _carta, _verso, _textos, _rodape;
        readonly PalcoDaInsignia.Luzes _luzes;
        readonly MotorNoPalco _motor;
        readonly TextView _normal;
        readonly bool _temMotor;
        readonly ScrollView _rolagem;
        readonly LinearLayout _coluna, _botoes;
        readonly TextView _contador, _nome, _selo, _frase, _toque, _proxima, _emUso, _virarTodas;

        Frente? _frente, _seguinte;
        ArranjoDaInsignia _arranjo;
        View? _grade;
        int _atual = -1, _largura, _altura;
        bool _virando, _deFrente, _fechada, _ampliada;
        long _apareceu;

        public Revelacao(Activity tela, List<string> ids, FicharioDaConta dono, Action<string> aoVirar, Action? aoFechar, Func<string, Task<bool>>? usar)
        {
            _tela = tela; _ids = ids; _dono = dono; _aoVirar = aoVirar; _aoFechar = aoFechar; _usar = usar;
            _dialogo = new PalcoDaInsignia.TelaCheia(tela, () => { if (!_ampliada) return false; _motor!.Normal(); return true; });
            _raiz = PalcoDaInsignia.Raiz(tela, out _luzes);
            _temMotor = CartaDoMotor.Disponivel(tela);
            // embaixo de tudo: textos e botões ficam por cima da WebView e continuam recebendo o toque; sem PedeFechar, o toque fora da insígnia não fecha a revelação
            _motor = new MotorNoPalco(tela) { SemAbertura = true, SoltarEmSegundoPlano = true, Zoom = AoZoom };
            _raiz.AddView(_motor, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));

            _carta = new FrameLayout(tela) { Visibility = ViewStates.Invisible };
            _carta.SetClipChildren(false);
            _raiz.SetClipChildren(false);
            _verso = PalcoDaInsignia.Verso(tela);
            _verso.ContentDescription = "Insígnia nova. Toque para virar";
            _verso.Clickable = true; _verso.Focusable = true;
            _verso.SetCameraDistance(tela.Resources!.DisplayMetrics!.Density * 8000);
            _verso.Click += (_, _) => Virar();
            Tema.Responder(_verso);
            _carta.AddView(_verso, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            _carta.Touch += (_, e) => e.Handled = _motor.Carregando;   // o toque não passa para o motor que ainda está atrás da parada
            _raiz.AddView(_carta, new FrameLayout.LayoutParams(0, 0));

            _nome = Centrado(22, null, negrito: true);
            _selo = PalcoDaInsignia.Selo(tela);
            _frase = Centrado(14, Tema.TextoApagado);
            _coluna = Tema.Coluna(tela);
            _coluna.SetGravity(GravityFlags.CenterHorizontal);
            _coluna.SetPadding(Tema.Dp(tela, 20), Tema.Dp(tela, 8), Tema.Dp(tela, 20), Tema.Dp(tela, 8));
            _coluna.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;   // o leitor de tela diz o nome quando ele aparece
            _coluna.AddView(_nome);
            _coluna.AddView(_selo, Margem(Tema.Ajusta, 8));
            _coluna.AddView(_frase, Margem(Tema.Cheio, 8));
            _toque = Centrado(14, Tema.TextoApagado);
            _toque.Text = "Toque para virar";
            _toque.SetPadding(0, Tema.Dp(tela, 12), 0, 0);
            _textos = new FrameLayout(tela);
            _textos.AddView(_coluna, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta));
            _textos.AddView(_toque, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta));
            _rolagem = new ScrollView(tela) { VerticalScrollBarEnabled = false, FillViewport = true, Visibility = ViewStates.Invisible };
            _rolagem.AddView(_textos);
            _raiz.AddView(_rolagem, new FrameLayout.LayoutParams(0, 0));

            _proxima = Tema.Botao(tela, "Próxima");
            _proxima.Click += (_, _) => Proxima();
            _emUso = Tema.Botao(tela, "Usar", principal: false);
            _emUso.Click += (_, _) => Usar();
            _botoes = Tema.Coluna(tela);
            _virarTodas = Tema.Texto(tela, "Virar todas", 16, Tema.TextoApagado, negrito: true);
            _virarTodas.Gravity = GravityFlags.Center;
            _virarTodas.SetMinHeight(Tema.Dp(tela, 48));
            _virarTodas.SetPadding(Tema.Dp(tela, 20), 0, Tema.Dp(tela, 20), 0);
            _virarTodas.Background = Tema.Tocavel(tela, Android.Graphics.Color.Transparent, Tema.RaioBotao);
            _virarTodas.Clickable = true; _virarTodas.Focusable = true;
            _virarTodas.Click += (_, _) => { if (SystemClock.ElapsedRealtime() - _apareceu >= GuardaDoToqueMs) Todas(); };
            _rodape = new FrameLayout(tela) { Visibility = ViewStates.Invisible };
            _rodape.SetPadding(Tema.Dp(tela, 16), Tema.Dp(tela, 8), Tema.Dp(tela, 16), Tema.Dp(tela, 16));
            _rodape.AddView(_botoes, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, GravityFlags.Bottom));
            _rodape.AddView(_virarTodas, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Ajusta, GravityFlags.Center));
            _raiz.AddView(_rodape, new FrameLayout.LayoutParams(0, 0));

            _contador = Tema.Texto(tela, "", 14, Tema.TextoApagado);
            _contador.Gravity = GravityFlags.CenterVertical;
            _contador.Visibility = ids.Count > 1 ? ViewStates.Visible : ViewStates.Gone;
            _raiz.AddView(_contador, new FrameLayout.LayoutParams(Tema.Ajusta, Tema.Dp(tela, 48), GravityFlags.Top | GravityFlags.Left) { TopMargin = Tema.Dp(tela, 8), LeftMargin = Tema.Dp(tela, 16) });
            PalcoDaInsignia.BotaoDeFechar(tela, _raiz, _dialogo.Dismiss);
            _normal = PalcoDaInsignia.BotaoDeTamanhoNormal(tela, _raiz, _motor.Normal);

            // o tamanho de verdade só é conhecido depois de a janela medir (barras do sistema, tela dividida)
            _raiz.LayoutChange += (_, _) => { var (l, a) = PalcoDaInsignia.Area(_raiz); if (l != _largura || a != _altura) _raiz.Post(Arranjar); };
            // girar a tela destrói a Activity sem fechar a caixa: a saída das vistas também encerra
            _raiz.ViewDetachedFromWindow += (_, _) => Encerrar();
            _dialogo.DismissEvent += (_, _) => Encerrar();
#if DEBUG && STREEMU_DEV
            PalcoDaInsignia.DoSandbox = _sandbox = new("revelacao", () => (_ids[Math.Max(0, _atual)], _deFrente || _grade != null, _atual + 1, _ids.Count, _atual < 0 || _grade != null ? null : PalcoDaInsignia.NaTela(_raiz, _arranjo.Carta)),
                () => _motor.Estado, _dialogo.Dismiss, Virar, Proxima, Todas);
#endif
            PalcoDaInsignia.Exibir(_dialogo, _raiz, _temMotor && !FicharioDoApp.EmLive);
        }

#if DEBUG && STREEMU_DEV
        readonly PalcoDaInsignia.Aberta _sandbox;
#endif

        TextView Centrado(float sp, Android.Graphics.Color? cor, bool negrito = false)
        {
            var t = Tema.Texto(_tela, "", sp, cor, negrito);
            t.Gravity = GravityFlags.Center;
            return t;
        }

        LinearLayout.LayoutParams Margem(int largura, int deCima)
        {
            var lp = Tema.Lp(largura, Tema.Ajusta);
            lp.TopMargin = Tema.Dp(_tela, deCima);
            return lp;
        }

        void Preencher(string id)
        {
            var c = FicharioDoApp.Da(id);
            _nome.Text = c?.Nome ?? "Insígnia";
            _selo.Visibility = c == null ? ViewStates.Gone : ViewStates.Visible;
            if (c != null) PalcoDaInsignia.VestirSelo(_selo, c.Raridade);
            _frase.Text = c?.Frase ?? "";
            _frase.Visibility = string.IsNullOrWhiteSpace(c?.Frase) ? ViewStates.Gone : ViewStates.Visible;
        }

        /// <summary>Reserva o lugar dos textos e dos botões pelo maior de todos, para a insígnia não mudar de lugar de uma para a outra nem na virada.</summary>
        void Arranjar()
        {
            var (largura, altura) = PalcoDaInsignia.Area(_raiz);
            if (_fechada || _grade != null || largura <= 0 || altura <= 0 || (largura == _largura && altura == _altura)) return;
            _largura = largura; _altura = altura;

            int coluna = PalcoDaInsignia.Coluna(_tela, largura, altura);
            int painel = coluna > 0 ? coluna : Math.Min(Tema.Dp(_tela, PalcoDaInsignia.LarguraDoPainelDp), largura);

            var botoes = _usar == null ? new View[] { _proxima } : new View[] { _emUso, _proxima };
            (_proxima.Parent as ViewGroup)?.RemoveAllViews();   // numa nova medida os botões saem da linha velha antes de entrar na nova
            _botoes.RemoveAllViews();
            bool empilhar = PalcoDaInsignia.Empilhar(_tela, _proxima, painel - Tema.Dp(_tela, 32), "Próxima", "Em uso");
            _botoes.AddView(CaixaDoApp.LinhaDeBotoes(_tela, botoes, empilhar), Tema.Lp(Tema.Cheio, Tema.Ajusta));
            int rodape = PalcoDaInsignia.AlturaNatural(_rodape, painel);

            int texto = 0;
            foreach (var id in _ids) { Preencher(id); texto = Math.Max(texto, PalcoDaInsignia.AlturaNatural(_coluna, painel)); }
            if (_atual >= 0) Preencher(_ids[_atual]);

            _arranjo = PalcoDaInsignia.Arranjar(_tela, largura, altura, texto, rodape);
            var (t, r) = (_arranjo.Texto, _arranjo.Rodape);
            PalcoDaInsignia.Posicionar(_carta, _arranjo.Carta);
            _motor.LayoutParameters = new FrameLayout.LayoutParams(coluna > 0 ? largura - coluna : Tema.Cheio, Tema.Cheio);
            PalcoDaInsignia.MedirVerso(_verso, _arranjo.Carta.W);
            PalcoDaInsignia.Posicionar(_rolagem, t with { X = t.X + (t.W - painel) / 2, W = painel });
            PalcoDaInsignia.Posicionar(_rodape, r with { X = r.X + (r.W - painel) / 2, W = painel });
            // deitado o texto fica no meio da coluna; em pé, logo abaixo da insígnia
            var g = coluna > 0 ? GravityFlags.CenterVertical : GravityFlags.Top;
            _coluna.LayoutParameters = new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, g);
            _toque.LayoutParameters = new FrameLayout.LayoutParams(Tema.Cheio, Tema.Ajusta, g);
            _luzes.Centrar(_raiz, _arranjo.Carta);
            // deitado o contador vai para a coluna: no canto esquerdo ele cairia em cima da insígnia numa tela baixa
            ((FrameLayout.LayoutParams)_contador.LayoutParameters!).LeftMargin = (coluna > 0 ? t.X : 0) + Tema.Dp(_tela, 16);
            _contador.RequestLayout();

            if (_atual >= 0)
            {
                // a área mudou com o motor no ar: ele recomeça no tamanho e no centro novos
                if (_motor.Ativo && _frente != null) { _motor.Parar(); LigarMotor(_frente); }
                return;
            }
            _carta.Visibility = _rolagem.Visibility = _rodape.Visibility = ViewStates.Visible;
            Preparar(0);
        }

        void LigarMotor(Frente f)
        {
            if (!_temMotor || _fechada || _grade != null || !_deFrente || !ReferenceEquals(f, _frente) || FicharioDoApp.EmLive) return;
            if (_dialogo.Window is { } janela) PalcoDaInsignia.CadenciaDoMotor(janela);   // aberta durante uma live, a janela ainda não pediu
            int acabamento = (FicharioDoApp.Meu ?? _dono).AcabamentoDe(f.Id);
            _motor.Ligar(f.Id, _dono, f.Vista, f.Imagem, _arranjo.Carta.W, MotorNoPalco.Rodape(_arranjo.Carta, _altura), acabamento);
        }

        void AoZoom(bool com)
        {
            _ampliada = com;
            _normal.Visibility = com ? ViewStates.Visible : ViewStates.Gone;
            _rolagem.Visibility = _rodape.Visibility = com ? ViewStates.Invisible : ViewStates.Visible;
            _contador.Visibility = _ids.Count <= 1 ? ViewStates.Gone : com ? ViewStates.Invisible : ViewStates.Visible;
        }

        /// <summary>A frente fica montada (escondida) antes da virada: a arte já vem a caminho. Fora de live, em alta.</summary>
        Frente Criar(string id)
        {
            ImageView? imagem = null;
            var vista = CartaGrande.Arte(_tela, id, _dono, _arranjo.Carta.W, arteEmAlta: !FicharioDoApp.EmLive,
                aoAparecer: () => { if (_deFrente && _grade == null && _frente?.Id == id) Marcar(id); if (imagem is { Alpha: < 1f }) imagem.Animate()!.Alpha(1f).SetDuration(200)!.Start(); });
            imagem = (ImageView)vista.GetChildAt(0)!;
            vista.Visibility = ViewStates.Invisible;
            vista.SetCameraDistance(_tela.Resources!.DisplayMetrics!.Density * 8000);
            _carta.AddView(vista, 0, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            return new Frente(id, vista, imagem);
        }

        void Soltar(Frente? f)
        {
            if (f == null) return;
            f.Vista.Animate()!.Cancel();
            FicharioDoApp.SoltarGrande(f.Imagem);
            _carta.RemoveView(f.Vista);
        }

        void PararAnimacoes()
        {
            _verso.Animate()!.Cancel(); _carta.Animate()!.Cancel(); _coluna.Animate()!.Cancel(); _botoes.Animate()!.Cancel();
            _frente?.Vista.Animate()!.Cancel();
        }

        void Preparar(int i)
        {
            PararAnimacoes();
            _atual = i; _virando = _deFrente = false;
            var id = _ids[i];
            _motor.Desligar();
            Soltar(_frente);
            _frente = _seguinte?.Id == id ? _seguinte : Criar(id);
            _seguinte = i + 1 < _ids.Count ? Criar(_ids[i + 1]) : null;   // no máximo duas artes em alta na memória

            Preencher(id);
            _coluna.Visibility = _botoes.Visibility = ViewStates.Invisible;
            _toque.Visibility = ViewStates.Visible;
            _virarTodas.Visibility = _ids.Count - i >= 2 ? ViewStates.Visible : ViewStates.Invisible;
            _contador.Text = $"{i + 1} de {_ids.Count}";
            _proxima.Text = i + 1 < _ids.Count ? "Próxima" : "Pronto";
            _rolagem.ScrollTo(0, 0);
            _luzes.SemHalo();
            _apareceu = SystemClock.ElapsedRealtime();

            _carta.ScaleX = _carta.ScaleY = 1;
            _verso.RotationY = 0; _verso.Alpha = 1; _verso.TranslationY = 0;
            _verso.Visibility = ViewStates.Visible;
            if (!Tema.AnimacoesLigadas(_tela)) return;
            _verso.Alpha = 0; _verso.TranslationY = Tema.Dp(_tela, 24);
            _verso.Animate()!.Alpha(1f).TranslationY(0).SetDuration(220)!.SetInterpolator(new DecelerateInterpolator())!.Start();
        }

        bool Virar()
        {
            if (_fechada || _grade != null || _virando || _deFrente || _frente == null) return false;
            _virando = true;
            Tema.Vibrar(_verso, confirmar: true);
            _verso.Animate()!.Cancel(); _verso.Alpha = 1; _verso.TranslationY = 0;
            var frente = _frente.Vista;
            if (!Tema.AnimacoesLigadas(_tela))
            {
                _verso.Visibility = ViewStates.Gone; frente.Visibility = ViewStates.Visible;
                Mostrada(animar: false);
            }
            else if (FicharioDoApp.EmLive)   // com live tocando, nada de 3D
            {
                frente.Alpha = 0; frente.Visibility = ViewStates.Visible;
                frente.Animate()!.Alpha(1f).SetDuration(150)!.Start();
                _verso.Animate()!.Alpha(0f).SetDuration(150)!.WithEndAction(new Java.Lang.Runnable(() => _verso.Visibility = ViewStates.Gone))!.Start();
                Mostrada(animar: true);
            }
            else
            {
                _carta.Animate()!.ScaleX(1.04f).ScaleY(1.04f).SetDuration(170)!.SetInterpolator(new AccelerateInterpolator())!.Start();
                _verso.Animate()!.RotationY(90).SetDuration(170)!.SetInterpolator(new AccelerateInterpolator())!.WithEndAction(new Java.Lang.Runnable(() =>
                {
                    if (_fechada) return;
                    _verso.Visibility = ViewStates.Gone;
                    frente.RotationY = -90; frente.Visibility = ViewStates.Visible;
                    frente.Animate()!.RotationY(0).SetDuration(230)!.SetInterpolator(new DecelerateInterpolator())!.Start();
                    _carta.Animate()!.ScaleX(1f).ScaleY(1f).SetDuration(230)!.SetInterpolator(new DecelerateInterpolator())!.Start();
                    Mostrada(animar: true);
                    var virada = _frente!;
                    _raiz.PostDelayed(() => LigarMotor(virada), EsperaDoMotorMs);
                }))!.Start();
            }
            return true;
        }

        /// <summary>A insígnia está de frente: entram o halo, o nome e os botões, e ela conta como vista. Sem a arte ainda, só conta quando ela aparecer ou no "Próxima": fechar antes não gasta a revelação.</summary>
        void Mostrada(bool animar)
        {
            _virando = false; _deFrente = true;
            var id = _ids[_atual];
            if (_frente!.Imagem.Drawable != null) Marcar(id);
            else if (animar) _frente.Imagem.Alpha = 0;   // a arte ainda não chegou: entra em fade quando vier
            _luzes.Halo(FicharioDoApp.Da(id)?.Raridade, animar);
            _toque.Visibility = _virarTodas.Visibility = ViewStates.Invisible;
            AtualizarUsar();
            _coluna.Visibility = _botoes.Visibility = ViewStates.Visible;
            foreach (var v in new View[] { _coluna, _botoes })
            {
                v.Alpha = animar ? 0 : 1;
                if (animar) v.Animate()!.Alpha(1f).SetDuration(200)!.Start();
            }
        }

        void Marcar(string id) { if (_vistas.Add(id)) _aoVirar(id); }

        bool Proxima()
        {
            if (_fechada || _grade != null || !_deFrente) return false;
            Marcar(_ids[_atual]);
            if (_atual + 1 >= _ids.Count) _dialogo.Dismiss();
            else Preparar(_atual + 1);
            return true;
        }

        bool EmUso(string id) => _pondoEmUso.Contains(id) || FicharioDoApp.Meu?.EmUso == id;

        void AtualizarUsar()
        {
            if (_atual < 0) return;
            bool emUso = EmUso(_ids[_atual]);
            _emUso.Text = emUso ? "Em uso" : "Usar";
            _emUso.Enabled = !emUso;
            _emUso.Alpha = emUso ? 0.6f : 1f;
        }

        Task _usoAnterior = Task.CompletedTask;

        // um pedido por vez, na ordem dos toques: dois "Usar" seguidos juntos valiam na ordem em que as respostas chegavam.
        // responde na hora; se o servidor recusar, o botão volta (o motivo sai num aviso curto de quem escolhe)
        async void Usar()
        {
            if (_usar == null || _fechada || !_deFrente) return;
            var id = _ids[_atual];
            if (EmUso(id)) return;
            _pondoEmUso.Add(id);
            AtualizarUsar();
            var anterior = _usoAnterior;
            var vez = new TaskCompletionSource();
            _usoAnterior = vez.Task;
            try { await anterior; await _usar(id); }
            catch (Exception e) { Streemu.Util.Log.Info("[insignias] usar na revelação: " + e.GetType().Name); }
            finally { vez.SetResult(); }
            _pondoEmUso.Remove(id);
            if (!_fechada) AtualizarUsar();
        }

        /// <summary>"Virar todas": as que faltam (a da vez inclusive) numa grade, virando em cascata.</summary>
        bool Todas()
        {
            if (_fechada || _grade != null || _virando || _deFrente || _atual < 0 || _ids.Count - _atual < 2) return false;
            PararAnimacoes();
            Tema.Vibrar(_verso, confirmar: true);
            var faltam = _ids.Skip(_atual).ToList();
            _motor.Desligar();
            Soltar(_frente); Soltar(_seguinte); _frente = _seguinte = null;
            _carta.Visibility = _rolagem.Visibility = _rodape.Visibility = _contador.Visibility = ViewStates.Gone;
            _luzes.SemHalo();

            float densidade = _tela.Resources!.DisplayMetrics!.Density;
            int colunas = ContasDaInsignia.Colunas((int)(_largura / densidade)), vao = Tema.Dp(_tela, 12);
            int celula = Math.Min(Tema.Dp(_tela, 160), (_largura - Tema.Dp(_tela, 32) - vao * (colunas - 1)) / colunas);
            var lista = Tema.Coluna(_tela);
            lista.SetPadding(Tema.Dp(_tela, 16), 0, Tema.Dp(_tela, 16), Tema.Dp(_tela, 8));
            LinearLayout? linha = null;
            var viradas = new List<Action>();
            for (int i = 0; i < faltam.Count; i++)
            {
                if (i % colunas == 0) { linha = Tema.Linha(_tela, GravityFlags.CenterHorizontal); lista.AddView(linha, Margem(Tema.Cheio, i == 0 ? 0 : 12)); }
                var lp = Tema.Lp(celula, Tema.Ajusta);
                if (i % colunas > 0) lp.LeftMargin = vao;
                linha!.AddView(Celula(faltam[i], celula, viradas), lp);
            }
            var rolagem = new ScrollView(_tela) { VerticalScrollBarEnabled = false };
            rolagem.AddView(lista);
            var pronto = Tema.Botao(_tela, "Pronto");
            long desde = SystemClock.ElapsedRealtime();
            pronto.Click += (_, _) => { if (SystemClock.ElapsedRealtime() - desde < GuardaDoToqueMs) return; foreach (var id in faltam) Marcar(id); _dialogo.Dismiss(); };
            var tudo = Tema.Coluna(_tela);
            tudo.AddView(rolagem, Tema.Lp(Tema.Cheio, 0, 1));
            var lpPronto = Tema.Lp(Math.Min(Tema.Dp(_tela, PalcoDaInsignia.LarguraDoPainelDp), _largura) - Tema.Dp(_tela, 32), Tema.Ajusta);
            lpPronto.Gravity = GravityFlags.CenterHorizontal;
            lpPronto.TopMargin = Tema.Dp(_tela, 8); lpPronto.BottomMargin = Tema.Dp(_tela, 16);
            tudo.AddView(pronto, lpPronto);
            _grade = tudo;
            _raiz.AddView(tudo, 0, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio) { TopMargin = Tema.Dp(_tela, 64) });

            for (int i = 0; i < viradas.Count; i++) _raiz.PostDelayed(viradas[i], ContasDaInsignia.AtrasoDaCascata(i, viradas.Count));
            return true;
        }

        View Celula(string id, int largura, List<Action> viradas)
        {
            var nome = FicharioDoApp.Da(id)?.Nome ?? "Insígnia";
            var celula = Tema.Coluna(_tela);
            var carta = new FrameLayout(_tela);
            var frente = new FrameLayout(_tela) { Background = Tema.Forma(_tela, Tema.Campo, 10), Visibility = ViewStates.Invisible, ContentDescription = nome };
            var img = new ImageView(_tela);
            img.SetScaleType(ImageView.ScaleType.FitCenter);
            frente.AddView(img, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            var verso = PalcoDaInsignia.Verso(_tela);
            PalcoDaInsignia.MedirVerso(verso, largura);
            carta.AddView(frente, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            carta.AddView(verso, new FrameLayout.LayoutParams(Tema.Cheio, Tema.Cheio));
            celula.AddView(carta, Tema.Lp(largura, largura * 7 / 5));
            var rotulo = Tema.Texto(_tela, nome, 12, Tema.TextoApagado);
            rotulo.Gravity = GravityFlags.Center;
            rotulo.SetMaxLines(2); rotulo.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
            rotulo.SetPadding(0, Tema.Dp(_tela, 4), 0, 0);
            rotulo.Visibility = ViewStates.Invisible;
            celula.AddView(rotulo, Tema.Lp(Tema.Cheio, Tema.Ajusta));
            bool virada = false;   // como na virada uma a uma: sem a arte, só conta como vista quando ela chegar ou no "Pronto"
            FicharioDoApp.Mostrar(img, id, _dono, largura, () => { if (virada) Marcar(id); }, comMoldura: true);

            void Aparecer() { frente.Visibility = rotulo.Visibility = ViewStates.Visible; virada = true; if (img.Drawable != null) Marcar(id); }
            viradas.Add(() =>
            {
                if (_fechada) return;
                if (!Tema.AnimacoesLigadas(_tela)) { verso.Visibility = ViewStates.Gone; Aparecer(); }
                else if (FicharioDoApp.EmLive)
                {
                    Aparecer();
                    verso.Animate()!.Alpha(0f).SetDuration(150)!.WithEndAction(new Java.Lang.Runnable(() => verso.Visibility = ViewStates.Gone))!.Start();
                }
                else
                    verso.Animate()!.RotationY(90).SetDuration(90)!.SetInterpolator(new AccelerateInterpolator())!.WithEndAction(new Java.Lang.Runnable(() =>
                    {
                        if (_fechada) return;
                        verso.Visibility = ViewStates.Gone;
                        frente.RotationY = -90;
                        Aparecer();
                        frente.Animate()!.RotationY(0).SetDuration(110)!.SetInterpolator(new DecelerateInterpolator())!.Start();
                    }))!.Start();
            });
            return celula;
        }

        void Encerrar()
        {
            if (_fechada) return;
            _fechada = true;
            PararAnimacoes();
            _motor.Desligar();
            _luzes.SemHalo();
            FicharioDoApp.SoltarGrande(_frente?.Imagem);
            FicharioDoApp.SoltarGrande(_seguinte?.Imagem);
#if DEBUG && STREEMU_DEV
            if (PalcoDaInsignia.DoSandbox == _sandbox) PalcoDaInsignia.DoSandbox = null;
#endif
            _aoFechar?.Invoke();
        }
    }
}
