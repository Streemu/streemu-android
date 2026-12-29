/* O núcleo da revelação de uma insígnia (spec 042, seções 14 e 15.5): o verso, a antecipação, a virada, a frente pré-montada e a música presa ao relógio do som.
   Quem mostra uma insígnia nova usa este mesmo código: a janela de revelação (revelacao.js) e o fichário (fichario.js, passo 4 da spec 043), para a animação ser uma só.
   Uso: const n = RevelacaoInsignia.criar({ verso, frente, leve, enviar, aoComecar, aoFrente, aoFalhar, aoPouso });
        n.apresentar(it)  deixa a insígnia `it` de costas e já decodifica e pré-monta a frente, escondida atrás do verso
        n.pronta()        promessa: a frente de `it` está montada e pintada (ou ao menos as imagens decodificadas)
        n.clicar()        a antecipação sobe em 1,4 s e a insígnia vira (no modo leve, vira na hora)
        n.parar()         corta antecipação e virada em andamento;  n.destruirInsignia()  desmonta a frente;  n.zerar()  esquece a insígnia de agora
   O `it` é { id, nome, frase, raridade, cor?, base, manifest }. O verso e a frente moram dentro de um elemento com a classe "rc" (revelacao-insignia.css).
   Ganchos (todos opcionais): aoComecar() a antecipação começou; aoFrente(it, r) a frente apareceu (é aqui que a página avisa o app que a insígnia virou);
   aoFalhar(it, r) a frente não montou; aoPouso(it, r) a abertura terminou.
   Animações só com transform e opacity; nada de filter, mask ou blend mudando durante a antecipação e a virada. */
(function (global) {
  "use strict";
  const ORDEM = ["comum", "incomum", "rara", "ultrarara", "unica"];
  const NOME = { comum: "Comum", incomum: "Incomum", rara: "Rara", ultrarara: "Ultrarara", unica: "Única" };
  const COR = { comum: "#d8dde6", incomum: "#7fe39a", rara: "#6fb6ff", ultrarara: "#d58bff", unica: "#7dffd6" };
  // até onde a dica de antecipação chega, por raridade (14.2): comum e incomum iguais de propósito, para o verso não entregar o que vem
  const TETO = {
    comum: { brilho: 0, tremor: 0, ceu: 0 },
    incomum: { brilho: 0, tremor: 0, ceu: 0 },
    rara: { brilho: 0.35, tremor: 0, ceu: 0 },
    ultrarara: { brilho: 0.8, tremor: 0.6, ceu: 0 },
    unica: { brilho: 1, tremor: 1, ceu: 0.95 },
  };
  const ANTECIPA = 1400; // ms de antecipação entre o clique e a virada
  /* Com o efeito novo (revelacao-efeito.js, aprovado em 2026-12-18) a antecipação é IGUAL para todas as raridades que passam por ele (todas menos a única): a mesma duração, o verso num branco quente e o mesmo
     teto de brilho e tremor, para o verso não entregar o que vem; a raridade só aparece no pico. A duração é a do efeito (1,5 s), o tempo de subida do som. */
  const TETO_IGUAL = { brilho: 0.6, tremor: 0.8, ceu: 0 };
  const COR_DA_TENSAO = "#fff1dc";

  // a raridade vem de fora como `única` (com acento) ou como a chave interna `unica`; a normalização é a do motor (um ponto só)
  const raridadeDe = (it) => { const r = global.MotorInsignia.chaveDaRaridade(it.raridade); return ORDEM.includes(r) ? r : "comum"; };
  const corDe = (it) => (it.cor && /^#[0-9a-f]{6}$/i.test(it.cor) ? it.cor : COR[raridadeDe(it)]);
  const dormir = (ms) => new Promise((r) => setTimeout(r, ms));
  // tremor contínuo (duas senoides): um número aleatório a cada quadro fazia a insígnia pular e parecia engasgo
  const tremorEm = (ts) => (Math.sin(ts * 0.09) * 2.2 + Math.sin(ts * 0.23) * 0.8).toFixed(2) + "px";
  const quadros = (n) => new Promise((ok) => { const passo = () => (--n <= 0 ? ok() : requestAnimationFrame(passo)); requestAnimationFrame(passo); });

  function manifestDe(it) {
    if (!it.manifest) return null;
    return Object.assign({}, it.manifest, { raridade: raridadeDe(it), cor: corDe(it) });
  }

  /* Tudo que o manifesto usa como imagem: camadas, insígnia, a textura do foil, a do relevo e as máscaras (spec 042, 15.5). Antes só as camadas e a insígnia eram
     decodificadas; foil, relevo e máscara eram decodificados na hora da virada, e a primeira abertura com o navegador frio engasgava aí. */
  function urlsDe(it) {
    const m = it && it.manifest;
    if (!m) return [];
    const b = it.base ? it.base.replace(/\/?$/, "/") : "";
    const us = (m.camadas || []).map((c) => c && c.arquivo).filter(Boolean);
    if (m.insignia) us.push(m.insignia);
    if (m.foil && m.foil.arquivo) us.push(m.foil.arquivo);
    if (m.relevo && m.relevo.arquivo) us.push(m.relevo.arquivo);
    // foil de camada que usa imagem (textura, irid): o arquivo e a máscara (motor Costura; `foil` pode ser objeto ou lista)
    for (const c of m.camadasCostura || m.camadas || []) for (const f of Array.isArray(c && c.foil) ? c.foil : [c && c.foil]) if (f && typeof f === "object") for (const a of [f.arquivo, f.mascara]) if (typeof a === "string" && a) us.push(a);
    if (m.mascaras && typeof m.mascaras === "object") for (const v of Object.values(m.mascaras)) if (typeof v === "string" && v) us.push(v);
    return [...new Set(us.filter((a) => typeof a === "string"))].map((a) => (/^(data:|blob:|https?:)/i.test(a) ? a : b + a));
  }

  // o "céu" que vaza pela borda do verso da única: a camada de fundo da própria insígnia
  function ceuDe(it) {
    const m = it.manifest;
    const c = m && m.camadas && (m.camadas.find((x) => x.nome === "fundo") || m.camadas[0]);
    if (!c || !c.arquivo) return "none";
    const b = it.base ? it.base.replace(/\/?$/, "/") : "";
    const u = /^(data:|blob:|https?:)/i.test(c.arquivo) ? c.arquivo : b + c.arquivo;
    return 'url("' + u + '")';
  }

  function criar(o) {
    const verso = o.verso, frente = o.frente;
    const enviar = (msg) => { try { if (o.enviar) o.enviar(msg); } catch (_) { /* a página já fechou */ } };
    const gancho = (nome, ...args) => { try { if (o[nome]) o[nome](...args); } catch (e) { enviar({ tipo: "erro", texto: String((e && e.message) || e) }); } };
    const som = global.SomRevelacao;
    const tocar = (fn, ...args) => { try { return som && som[fn] ? som[fn](...args) : undefined; } catch (_) { return undefined; } };

    let atual = null, insignia = null, leve = !!o.leve, rodada = 0, raf = 0;
    /* O efeito novo (o.efeito, só a janela de revelação o passa) vale para toda raridade menos a única, que segue no caminho de antes (aro, selo, chuva e o ambiente). */
    const usaEfeito = () => !!o.efeito && !!atual && raridadeDe(atual) !== "unica";
    // esperas que o clique adianta: `esp` dorme `ms` (ou nada, depois de `adiantar`); `adiantar` acorda todas e as próximas passam direto, até a próxima carta
    let saltar = false, emSequencia = false;
    const pendentes = new Set();
    const esp = (ms) => (saltar || ms <= 0 ? Promise.resolve() : new Promise((ok) => { const fim = () => { clearTimeout(t); pendentes.delete(fim); ok(); }; const t = setTimeout(fim, ms); pendentes.add(fim); }));
    let pre = null; // a pré-montagem da frente da insígnia de agora: { it, espera }; nula se não há (ou se foi descartada)

    /* As camadas da insígnia são imagens grandes; decodificá-las só na hora da virada travava a abertura bem no meio. Enquanto a insígnia está de costas, a página já
       baixa e decodifica as imagens dela e da próxima; as Image ficam guardadas para o navegador manter a decodificação. */
    const preparos = new Map();
    function preparar(it) {
      if (!it) return Promise.resolve();
      if (preparos.has(it)) return preparos.get(it).p;
      const imgs = urlsDe(it).map((u) => { const i = new Image(); i.decoding = "async"; i.src = u; return i; });
      const p = Promise.all(imgs.map((i) => i.decode().catch(() => {}))).then(() => {});
      preparos.set(it, { p, imgs });
      return p;
    }

    function destruirInsignia() {
      pre = null; // uma pré-montagem em andamento vê isto e desiste
      if (insignia) { try { insignia.destruir(); } catch (_) { /* já destruída */ } insignia = null; }
      frente.textContent = ""; frente.classList.remove("on", "prep");
    }

    /* À prova de engasgo (spec 042, 15.5). Medido: na primeira abertura com o navegador frio, montar e virar a frente na hora do clique custava quadros de 158 a 415 ms
       (decodificar, rasterizar máscaras e misturas, subir texturas para a GPU). A frente é montada com a insígnia ainda de costas, escondida atrás do verso (classe "prep":
       quase transparente, sem clique, animações em pausa), e espera dois quadros para o navegador pintá-la. Todo o custo de primeira vez acontece com a insígnia parada; a virada só
       troca a classe (opacidade e ordem de empilhamento). Nada toca som aqui: o motor não tem som, e os efeitos contínuos (CSS e o canvas) só começam quando a classe "prep" sai
       e o abrir() roda. */
    function premontar(it) {
      const m = it && manifestDe(it);
      if (!m || !global.MotorInsignia) return;
      const eu = (pre = { it, espera: null });
      eu.espera = (async () => {
        await Promise.race([preparar(it), dormir(2500)]); // imagens decodificadas (no máximo 2,5 s: sem elas a montagem só adianta o que dá)
        if (pre !== eu) return; // pulou para outra, ou fechou
        frente.textContent = ""; frente.classList.add("prep");
        try {
          insignia = global.MotorInsignia.montar(frente, m, it.base || "", { leve, animarSempre: true });
        } catch (e) {
          insignia = null; frente.textContent = ""; frente.classList.remove("prep");
          enviar({ tipo: "erro", texto: String((e && e.message) || e) });
          return; // na hora de virar o caminho de sempre tenta de novo e mostra o aviso se falhar
        }
        await Promise.race([quadros(2), dormir(400)]); // rAF não roda com a página escondida: o prazo evita esperar para sempre
        if (insignia && insignia.pronta) await Promise.race([insignia.pronta, dormir(1500)]); // a lente WebGL do Costura (se tem) sobe antes do clique, não na antecipação
      })();
    }
    // a frente de `it` pronta (pré-montada e pintada), ou ao menos as imagens decodificadas
    const frenteProntaDe = (it) => (pre && pre.it === it ? pre.espera : preparar(it));

    function parar() {
      rodada++; cancelAnimationFrame(raf); raf = 0;
      verso.classList.remove("segurando");
      tocar("pararAntecipacao"); tocar("pararAmbiente");
      if (o.efeito) o.efeito.cancelar();
      emSequencia = false; saltar = false; for (const f of [...pendentes]) f();
    }

    /* O clique adianta (só no efeito novo): a antecipação, o silêncio e a virada passam direto e o efeito vai ao estado final; a música segue e resolve sozinha. */
    function adiantar() {
      if (!emSequencia || !usaEfeito()) return;
      saltar = true; for (const f of [...pendentes]) f();
      o.efeito.terminar();
    }

    function definir(p) {
      const novo = usaEfeito();
      const t = leve ? TETO.comum : novo ? TETO_IGUAL : TETO[raridadeDe(atual)];
      verso.style.setProperty("--p", leve ? 0 : p);
      verso.style.setProperty("--brilho", t.brilho * p);
      verso.style.setProperty("--tremor", t.tremor * p);
      verso.style.setProperty("--ceu", (t.ceu * Math.max(0, p - 0.35)) / 0.65);
      verso.style.setProperty("--cor", novo ? COR_DA_TENSAO : corDe(atual));
    }

    // deixa `it` de costas, pronta para o clique: o verso volta ao começo e a frente é decodificada e pré-montada
    function apresentar(it) {
      if (atual) preparos.delete(atual); // a anterior já foi mostrada: solta as imagens guardadas
      atual = it;
      if (o.efeito) { o.efeito.cancelar(); o.efeito.definirLeve(leve); }
      emSequencia = false; saltar = false;
      preparar(it);
      tocar("aquecer"); // o contexto de áudio nasce antes do clique, não no primeiro quadro da antecipação
      verso.classList.remove("virando", "segurando"); verso.style.display = ""; verso.style.opacity = "";
      definir(0);
      const t = TETO[raridadeDe(it)];
      verso.style.setProperty("--ceu-img", t.ceu ? ceuDe(it) : "none");
      // o céu (imagem grande com filter) é pintado desde já, com opacidade mínima: o raster da primeira vez acontece com a insígnia parada, não no meio da antecipação (15.5)
      verso.style.setProperty("--ceu-min", t.ceu && !leve ? "0.004" : "0");
      premontar(it); // a frente, escondida atrás do verso
    }

    // um clique: a antecipação sobe sozinha em 1,4 s até o teto da raridade e a insígnia vira (sem segurar)
    function clicar() {
      if (!atual || verso.classList.contains("virando") || verso.classList.contains("segurando") || frente.classList.contains("on")) return false;
      const novo = usaEfeito();
      emSequencia = novo; saltar = false;
      if (leve) { virar(); return true; }
      const tok = ++rodada, t0 = performance.now();
      const duracao = novo ? global.RevelacaoEfeito.TENSAO : ANTECIPA;
      verso.classList.add("segurando");
      gancho("aoComecar");
      tocar("comecarAntecipacao");
      if (novo) o.efeito.tensao(duracao);
      const passo = (ts) => {
        if (tok !== rodada) return;
        const p = saltar ? 1 : Math.min(1, (ts - t0) / duracao);
        definir(p);
        verso.style.setProperty("--tx", tremorEm(ts));
        if (p >= 1) { tocar("pararAntecipacao"); virar(tok); return; }
        raf = requestAnimationFrame(passo);
      };
      raf = requestAnimationFrame(passo);
      return true;
    }

    /* A música é agendada para RESOLVER exatamente quando a frente aparece (14.5). A abertura do motor tem o seu "momento da frente" por raridade; se a progressão é mais
       longa que o caminho até lá, a insígnia espera no verso, no brilho máximo e tremendo de leve, com a música já tocando; se é mais curta, a música começa depois do início da abertura. */
    async function virar(tokDado) {
      const it = atual;
      if (!it || frente.classList.contains("on")) return;
      const tok = tokDado || ++rodada, ativo = () => tok === rodada;
      const r = raridadeDe(it);
      const novo = usaEfeito();
      const GIRO = (som && som.GIRO) || 0.22;
      const plano = (!leve && tocar("planejar", r)) || { espera: 0, inicio: 0 };
      tocar("revelar", r, leve ? 0 : plano.inicio);
      const tRevelar = performance.now(); // o relógio da música: o flash cai em tRevelar + espera + virada, sem somar a deriva dos timers
      if (plano.espera > 0) {
        if (novo) o.efeito.silencio(plano.espera * 1000); // a sala escurece um pouco até a música resolver
        const tremer = (ts) => {
          if (!ativo()) return;
          definir(1); verso.style.setProperty("--tx", tremorEm(ts || performance.now())); raf = requestAnimationFrame(tremer);
        };
        verso.classList.add("segurando"); raf = requestAnimationFrame(tremer);
        await esp(plano.espera * 1000);
        cancelAnimationFrame(raf);
        if (!ativo()) return;
      }
      verso.classList.remove("segurando");
      verso.classList.add("virando");
      if (!leve) tocar("virar");
      await esp(leve ? 0 : GIRO * 1000);
      if (!ativo()) return;
      // quase sempre a frente já está montada e pintada atrás do verso (premontar, durante a antecipação); se não, espera um pouco, nunca mais que 300 ms
      await Promise.race([frenteProntaDe(it), esp(300)]);
      if (!ativo()) return;
      verso.style.display = "none";
      const m = manifestDe(it);
      try {
        if (insignia && pre && pre.it === it) {
          // pré-montada: só sai o "prep" (opacidade e ordem de empilhamento); nada é montado de novo aqui
          frente.classList.remove("prep"); frente.classList.add("on");
        } else {
          pre = null; // a pré-montagem não chegou a tempo (ou falhou): monta na hora, como antes, e a que está em andamento desiste
          frente.textContent = ""; frente.classList.remove("prep"); frente.classList.add("on");
          if (m) {
            insignia = global.MotorInsignia.montar(frente, m, it.base || "", { leve, animarSempre: true });
          } else {
            insignia = null; // sem arte alguma: só o nome embaixo
          }
        }
      } catch (e) {
        enviar({ tipo: "erro", texto: String((e && e.message) || e) });
        frente.classList.remove("on");
        gancho("aoFalhar", it, r);
        return;
      }
      // o efeito novo: a frente gira até o flash (a mesma duração que o momentoDaFrente informa à música) e o pico acontece ali; adiantado, vai direto ao fim
      let flip = 0;
      if (novo) {
        flip = leve ? 300 : Math.max(1, tRevelar + (plano.espera * 1000) + global.RevelacaoEfeito.VIRADA(r) - performance.now());
        if (saltar) flip = 1;
        o.efeito.virarFrente(r, flip); o.efeito.pico(r, flip);
        if (saltar) o.efeito.terminar();
      }
      gancho("aoFrente", it, r); // virou: a página avisa o app e mostra o nome
      if (r === "unica" && !leve) tocar("ambiente", global.MotorInsignia.momentoDaFrente("unica") + 2); // o ambiente entra depois que o pouso respira
      if (insignia && !leve) { try { await insignia.abrir({ semAquecer: true, semEntrada: novo }); } catch (_) { /* a abertura é só enfeite */ } } // a frente já foi pintada na pré-montagem; o aquecimento atrasaria a frente em relação à música
      if (!ativo()) return;
      if (novo) { await esp(flip + (leve ? Math.min(global.RevelacaoEfeito.RESTO(r), 700) : global.RevelacaoEfeito.RESTO(r))); if (!ativo()) return; emSequencia = false; }
      gancho("aoPouso", it, r);
    }

    return {
      apresentar, clicar, parar, adiantar, destruirInsignia, preparar,
      pronta: () => (atual ? frenteProntaDe(atual) : Promise.resolve()),
      zerar() { if (atual) preparos.delete(atual); atual = null; },
      definirLeve(b) { leve = !!b; },
      get atual() { return atual; },
      get virada() { return frente.classList.contains("on"); },
    };
  }

  global.RevelacaoInsignia = { criar, ORDEM, NOME, COR, raridadeDe, corDe, manifestDe, dormir };
})(window);
