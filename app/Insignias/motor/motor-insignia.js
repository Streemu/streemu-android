/* Motor de insígnia multicamada da Mumu (Streemu).
   Sem dependências, sem rede. Uso:
     const insignia = MotorInsignia.montar(elemento, manifest, baseUrl, {leve:false, animarSempre:false});
     await insignia.abrir();          // toca a abertura da raridade
     insignia.definir(outroManifest); // atualiza ao vivo, sem refazer a abertura
     insignia.destruir();
   Formato do manifest: ver LEIA-ME.md. */
(function (global) {
  "use strict";

  const K_PADRAO = 28; // px de deslocamento por 1,0 de profundidade com a insígnia inclinada ao máximo
  const NIVEIS = ["comum", "incomum", "rara", "ultrarara", "unica"];
  const INFO = {
    comum:     { nome: "Comum",     pips: "◆",   cor: "#c9c2d8" },
    incomum:   { nome: "Incomum",   pips: "◆◆",  cor: "#8fd3ff" },
    rara:      { nome: "Rara",      pips: "◆◆◆", cor: "#ffd36e" },
    ultrarara: { nome: "Ultrarara", pips: "★★",  cor: "#7dffd6" },
    unica:     { nome: "Única",     pips: "♛",   cor: "#ff7ad9" },
  };
  const CORES_ABERTURA = ["#ff7ad9", "#ffd36e", "#7dffd6", "#8fd3ff", "#b79cff", "#ffffff"];
  // Aquecimento antes da abertura (ver aquecer): quadros seguidos "rápidos" (em ms) que mostram que a GPU assentou, o mínimo de espera e o teto
  const AQUECER_RAPIDO_MS = 28, AQUECER_QUADROS = 6, AQUECER_MIN_MS = 120, AQUECER_MAX_MS = 2500;
  const NS_PADRAO = { janela: [0.05, 0.035, 0.9, 0.645], tamanho: [1000, 1400] };
  /* Durações (ms) das aberturas. A abertura (abrir) e o momentoDaFrente leem esta mesma tabela: quem sincroniza algo com o instante em que a frente da insígnia
     aparece (a música da revelação de insígnia nova) não tem número solto, e mudar a abertura muda o momento junto. */
  const ABERTURA = {
    circulo: { aro: 300, rostoApos: 60, abre: 520, saiAro: 420, entrada: 380 }, // comum e incomum; rostoApos = o rosto já aparece 60 ms depois de o círculo começar a abrir
    rara: { entra: 400, giro: 700 },
    ultrarara: { entra: 450, treme: 700, giro: 900 },
    unica: { aro: 600, pulso: 380, pulsos: 3, selo: 450, pausa: 500, giro: 1300 },
  };
  /* Quanto tempo, em segundos, depois do início de abrir() a frente da insígnia aparece: o aro abre no rosto (comum, incomum), a insígnia chega ao meio do giro (rara, ultrarara)
     ou o flash estoura com a insignia surgindo girando (única). */
  function momentoDaFrente(raridade) {
    const a = ABERTURA, n = Math.max(0, NIVEIS.indexOf(raridade));
    const ms = n >= 4 ? a.unica.aro + a.unica.pulsos * a.unica.pulso + a.unica.selo + a.unica.pausa
      : n === 3 ? a.ultrarara.entra + a.ultrarara.treme + a.ultrarara.giro / 2
      : n === 2 ? a.rara.entra + a.rara.giro / 2
      : a.circulo.aro + a.circulo.rostoApos;
    return ms / 1000;
  }

  const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
  const esperar = (ms) => new Promise((r) => setTimeout(r, ms));
  // a raridade chega de fora (catálogo e manifesto dos pacotes) escrita como `única`, com acento (decisão de 2026-12-02); por dentro as chaves, as classes CSS e o INFO
  // seguem em ASCII (`unica`). Este é o ÚNICO ponto de entrada: tira acento e caixa, então `única`, `Única` e `unica` valem o mesmo e nada compara com a forma errada.
  const chaveDaRaridade = (r) => (typeof r === "string" ? r.normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase() : r);
  const normalizar = (m) => (m && typeof m.raridade === "string" ? Object.assign({}, m, { raridade: chaveDaRaridade(m.raridade) }) : m);
  const nivelDe = (m) => Math.max(0, NIVEIS.indexOf(m && m.raridade));

  function criar(tag, cls, pai) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (pai) pai.append(e);
    return e;
  }
  // gerador pseudoaleatório com semente: o mesmo manifest dá sempre o mesmo desenho de sprites
  function semente(txt) {
    let h = 1779033703 ^ txt.length;
    for (let i = 0; i < txt.length; i++) { h = Math.imul(h ^ txt.charCodeAt(i), 3432918353); h = (h << 13) | (h >>> 19); }
    let a = h >>> 0;
    return function () {
      a = (a + 0x6d2b79f5) >>> 0;
      let t = Math.imul(a ^ (a >>> 15), 1 | a);
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }
  function anim(e, kf, op) {
    return e.animate(kf, Object.assign({ fill: "forwards", easing: "cubic-bezier(.2,.8,.2,1)" }, op)).finished.catch(() => {});
  }
  /**
   * A entrada em fade da insígnia de COSTAS (rara e ultrarara) vai no pai, nunca na própria `.mc-insignia`: uma animação de opacidade nela achata o `preserve-3d` e o `backface-visibility: hidden`
   * deixa de valer, então no giro de 180 graus a FRENTE aparecia espelhada ("etnedac alertsE") no lugar do verso. Sem `fill`: acabou, volta à opacidade de sempre.
   */
  function aparecer(e, ms) {
    return e.animate([{ opacity: 0 }, { opacity: 1 }], { duration: ms, easing: "cubic-bezier(.2,.8,.2,1)" }).finished.catch(() => {});
  }
  const listaCores = (c, padrao) => (Array.isArray(c) && c.length ? c : [c || padrao]);
  // foil de textura (manifest.foil.tipo = "textura"): a mesma imagem em camadas com tamanho e profundidade próprios;
  // "tile" é o lado da imagem em fração da largura da insígnia, "deslocamento" é o ponto de partida dentro dela (fração do lado)
  const FOIL_CAMADAS = [
    { tile: 0.8, profundidade: -0.35, opacidade: 0.75, deslocamento: [0, 0] },
    { tile: 0.5, profundidade: 0.15, opacidade: 0.85, deslocamento: [0.37, 0.21], espelho: true },
    { tile: 0.32, profundidade: 0.55, opacidade: 0.9, deslocamento: [0.71, 0.63], espelho: true },
  ];
  const foilTextura = (f) => (f && f.tipo === "textura" && f.arquivo ? f : null);
  const camadasFoil = (f) => (Array.isArray(f.camadas) && f.camadas.length ? f.camadas.slice(0, 4) : FOIL_CAMADAS);
  // relevo de estrelas sobre uma camada (manifest.relevo): microestrelas "gravadas" na Mumu; o motor só usa a silhueta delas como máscara
  const relevoDe = (r) => (r && r.arquivo && r.camada ? r : null);

  /* assinatura da parte "estrutural" do manifest: se mudar, a insígnia é reconstruída;
     profundidade, ocultar, cor, janela e textos são aplicados direto, sem reconstruir */
  function assinatura(m, leve) {
    return JSON.stringify({
      id: m.id, r: m.raridade, leve: !!leve, mascaras: m.mascaras || null,
      relevo: relevoDe(m.relevo),
      foil: foilTextura(m.foil) ? Object.assign({}, m.foil, { camadas: camadasFoil(m.foil).map((c) => Object.assign({}, c, { profundidade: 0 })) }) : null,
      cam: (m.camadas || []).map((c) => [c.nome, c.arquivo, !!c.acimaDaMoldura]),
      ef: (m.efeitos || []).map((e) => Object.assign({}, e, { profundidade: 0, oculto: 0 })),
    });
  }

  function montar(host, manifest, baseUrl, opcoes) {
    // a carta escolhe o motor: "costura" (motor-costura.js) ou, sem o campo, este
    if (manifest && manifest.motor === "costura" && global.MotorCostura) return global.MotorCostura.noApp(host, normalizar(manifest), baseUrl, opcoes);
    const o = Object.assign({ leve: false, k: K_PADRAO, resolver: null, animarSempre: false }, opcoes || {});
    const S = {
      host, m: null, base: baseUrl || "", resolver: o.resolver, leve: !!o.leve, k: o.k,
      rx: 0, ry: 0, vx: 0, vy: 0, alvoX: 0, alvoY: 0, arr: false, lx: 0, ly: 0, hover: false,
      animarSempre: !!o.animarSempre, raf: 0, pausado: false, visivel: true, destruido: false, abrindo: false, tokenAbr: 0, tokenBuild: 0,
      itens: [], sig: "", w: 300, h: 420, fx: null, ult: { px: 9, py: 9 },
      conteudo: null, refs: {}, extras: [],
    };

    host.classList.add("mc-raiz");
    const cena = criar("div", "mc-cena", host);
    const insignia = criar("div", "mc-insignia", cena);
    const frente = criar("div", "mc-face mc-frente", insignia);
    const verso = criar("div", "mc-face mc-verso", insignia);
    criar("div", "mc-logo", verso).textContent = "Streemu";
    S.cena = cena; S.insignia = insignia; S.frente = frente;

    function urlDe(arq) {
      if (!arq) return "";
      if (S.resolver) { const u = S.resolver(arq); if (u) return u; }
      if (/^(blob:|data:|https?:|file:)/i.test(arq)) return arq;
      const b = S.base ? S.base.replace(/\/?$/, "/") : "";
      return b + arq;
    }

    /* ---------- construção ---------- */
    function construir(m) {
      const nivel = nivelDe(m), leve = S.leve;
      const conteudo = criar("div", "mc-conteudo");
      const itens = [], imgs = [], refs = {};
      const janela = criar("div", "mc-janela", conteudo);
      const planoJ = criar("div", "mc-plano", janela);
      const moldura = criar("div", "mc-plano mc-acima-moldura");
      const planos = { j: planoJ, a: moldura };
      const porNome = {}; // nome -> {el, plano}
      // com animação reduzida (ou modo leve) o foil de textura e o relevo ficam parados: sem profundidade e sem a luz que cintila
      const quieto = leve || (!S.animarSempre && !!(global.matchMedia && matchMedia("(prefers-reduced-motion: reduce)").matches)); // a revelação (animarSempre) anima sempre (14.4)
      const rel = relevoDe(m.relevo);

      for (const c of m.camadas || []) {
        const d = criar("div", "mc-camada");
        const img = new Image();
        img.alt = ""; img.draggable = false; img.decoding = "async";
        img.onerror = () => { d.remove(); const i = itens.indexOf(it); if (i >= 0) itens.splice(i, 1); };
        img.src = urlDe(c.arquivo);
        d.append(img); imgs.push(img);
        // "sombra": separa a camada do fundo (a Mumu parece descolar da insígnia); "holo": foil recortado pelo próprio alfa da camada
        if (c.sombra && !leve) d.classList.add("mc-sombra");
        if (c.holo > 0 && nivel >= 3 && !leve) {
          const h = criar("div", "mc-holo-camada", d);
          const u = 'url("' + urlDe(c.arquivo) + '")';
          h.style.webkitMaskImage = u; h.style.maskImage = u;
          h.style.setProperty("--ho", c.holo);
        }
        // relevo: só nas raras para cima e nunca no modo leve; recortado pelo alfa da própria camada (e poupando o rosto)
        if (rel && rel.camada === c.nome && nivel >= 3 && !leve) {
          const r = criar("div", "mc-relevo" + (quieto ? " mc-rel-quieto" : ""), d);
          r.style.setProperty("--mc-rel", 'url("' + urlDe(rel.arquivo) + '")');
          r.style.setProperty("--mc-rel-camada", 'url("' + urlDe(c.arquivo) + '")');
          r.style.setProperty("--ri", clamp(rel.intensidade == null ? 0.6 : +rel.intensidade, 0, 1));
          r.style.setProperty("--tile", clamp(+rel.tile || 0.5, 0.1, 3));
          // "cor" (#rrggbb): tinge realce e reflexo (a sombra segue preta); sem ela o relevo é neutro em soft-light
          if (typeof rel.cor === "string" && /^#[0-9a-f]{6}$/i.test(rel.cor)) { r.style.setProperty("--rc", rel.cor); r.style.setProperty("--rbm", "hard-light"); }
          // "rosto": [x, y, raio x, raio y, intensidade lá dentro], tudo em fração da camada
          const ro = Array.isArray(rel.rosto) && rel.rosto.length >= 4 ? rel.rosto.map(Number) : null;
          if (ro && ro.every((n) => isFinite(n))) {
            const pc = (n) => (clamp(n, 0, 2) * 100).toFixed(1) + "%";
            const fr = clamp(ro[4] == null ? 0.12 : ro[4], 0, 1);
            r.style.setProperty("--mc-rel-rosto", "radial-gradient(ellipse " + pc(ro[2]) + " " + pc(ro[3]) + " at " + pc(ro[0]) + " " + pc(ro[1]) +
              ", rgba(0,0,0," + fr + ") 55%, #000 100%)");
          }
          criar("div", "mc-rel-l", r); criar("div", "mc-rel-s", r);
          if (!quieto) criar("div", "mc-rel-r", r);
        }
        const plano = c.acimaDaMoldura ? planos.a : planos.j;
        plano.append(d);
        const it = { el: d, nome: c.nome, tipo: "camada", prof: 0, oculta: false, ref: c };
        itens.push(it); porNome[c.nome] = { el: d, plano: plano };
      }

      // efeitos entram logo depois da camada indicada em "acima" (ou no topo da janela)
      (m.efeitos || []).forEach((e, idx) => {
        const d = criar("div", "mc-camada mc-fxwrap");
        const ok = nivel >= 4 || (e.raridadeMin && nivel >= NIVEIS.indexOf(e.raridadeMin));
        if (!ok || leve) { d.classList.add("mc-oculta"); }
        else construirEfeito(d, e, m, idx);
        const alvo = e.acima && porNome[e.acima];
        if (alvo) alvo.el.after(d);
        else { if (e.acima) console.warn("MotorInsignia: camada '" + e.acima + "' não existe; efeito vai para o topo da janela."); planoJ.append(d); }
        const it = { el: d, nome: "fx" + idx, tipo: "efeito", prof: 0, oculta: false, ref: e, indice: idx, semEscala: true, desligado: !ok || leve };
        itens.push(it);
      });

      // foil: RGB por padrão (ultrarara); "foil.tipo": "textura" troca por um desenho próprio da insígnia (a única nunca repete o foil de outra)
      const ft = foilTextura(m.foil);
      function foilDeTextura(cls) {
        const f = criar("div", "mc-ftex " + cls, conteudo);
        f.style.setProperty("--mc-tex", 'url("' + urlDe(ft.arquivo) + '")');
        camadasFoil(ft).forEach((c, i) => {
          const d = criar("div", "mc-ftex-c", f);
          const des = Array.isArray(c.deslocamento) ? c.deslocamento : [0, 0];
          d.style.setProperty("--tile", clamp(+c.tile || 0.6, 0.1, 3));
          d.style.setProperty("--fo", clamp(c.opacidade == null ? 0.8 : +c.opacidade, 0, 1));
          d.style.setProperty("--ox", +des[0] || 0); d.style.setProperty("--oy", +des[1] || 0);
          if (c.espelho) d.style.scale = "-1 1"; // espelhada, a mesma imagem não repete o desenho da camada de baixo
          if (!quieto) itens.push({ el: d, nome: "foil" + i, tipo: "foil", prof: 0, oculta: false, ref: c, indice: i, semEscala: true });
        });
        return f;
      }
      if (nivel >= 2 && ft) foilDeTextura("mc-foil-moldura");
      else if (nivel >= 2 && !leve) criar("div", "mc-foil mc-foil-moldura", conteudo);

      // texto da moldura
      const texto = criar("div", "mc-texto", conteudo);
      const linha = criar("div", "mc-linha", texto);
      refs.nome = criar("b", "mc-nome", linha);
      refs.pips = criar("span", "mc-pips", linha);
      refs.tier = criar("span", "mc-tier", texto);
      refs.frase = criar("p", "mc-frase", texto);

      if (nivel >= 3 && (ft || !leve)) {
        const f = ft ? foilDeTextura("mc-ftex-total") : criar("div", "mc-foil mc-foil-total", conteudo);
        const mascara = m.mascaras && m.mascaras.foil;
        if (mascara) {
          const u = 'url("' + urlDe(mascara) + '")';
          f.classList.add("mc-com-mascara");
          f.style.webkitMaskImage = u; f.style.maskImage = u;
        }
        refs.foilTotal = f;
      }
      // ordem: borda brilhante, camadas "acimaDaMoldura" (cobrem moldura e borda), texto por cima delas, reflexo por último
      if (nivel >= 1) criar("div", "mc-borda", conteudo);
      conteudo.append(moldura);
      conteudo.append(texto);
      criar("div", "mc-brilho", conteudo);
      return { conteudo, itens, imgs, refs };
    }

    function construirEfeito(d, e, m, idx) {
      const rnd = semente((m.id || "") + "|" + e.tipo + "|" + idx);
      const area = e.area || [0, 0, 1, 1];
      const cores = listaCores(e.cor, "#ffffff");
      const qtd = clamp(Math.round(e.qtd == null ? 12 : e.qtd), 0, 200);
      const cor = () => cores[Math.floor(rnd() * cores.length)];
      const caixa = () => {
        const b = criar("div", "mc-fxbox", d);
        b.style.left = area[0] * 100 + "%"; b.style.top = area[1] * 100 + "%";
        b.style.width = area[2] * 100 + "%"; b.style.height = area[3] * 100 + "%";
        return b;
      };
      if (e.tipo === "cintilar") {
        const b = caixa();
        for (let i = 0; i < qtd; i++) {
          const s = criar("span", "mc-estrela", b);
          s.style.left = rnd() * 96 + "%"; s.style.top = rnd() * 96 + "%";
          s.style.setProperty("--t", (1.6 + rnd() * 3.6).toFixed(2));
          s.style.setProperty("--c", cor());
          s.style.setProperty("--dur", (1.8 + rnd() * 3.2).toFixed(2) + "s");
          s.style.setProperty("--atr", (-rnd() * 5).toFixed(2) + "s");
          criar("i", "", s);
        }
      } else if (e.tipo === "bokeh") {
        const b = caixa();
        for (let i = 0; i < qtd; i++) {
          const s = criar("span", "mc-bokeh", b);
          s.style.left = rnd() * 90 + "%"; s.style.top = rnd() * 90 + "%";
          s.style.setProperty("--t", (4 + rnd() * 11).toFixed(2));
          s.style.setProperty("--b", (0.3 + rnd() * 0.9).toFixed(2));
          s.style.setProperty("--o", (0.25 + rnd() * 0.45).toFixed(2));
          s.style.setProperty("--c", cor());
          s.style.setProperty("--sx", ((rnd() - 0.5) * 8).toFixed(2));
          s.style.setProperty("--sy", (-2 - rnd() * 9).toFixed(2));
          s.style.setProperty("--dur", (7 + rnd() * 9).toFixed(2) + "s");
          s.style.setProperty("--atr", (-rnd() * 10).toFixed(2) + "s");
        }
      } else if (e.tipo === "raios") {
        const r = criar("div", "mc-raios", d);
        const n = clamp(Math.round(e.qtd == null ? 12 : e.qtd), 3, 40), per = 360 / n;
        r.style.left = (area[0] + area[2] / 2) * 100 + "%"; r.style.top = (area[1] + area[3] / 2) * 100 + "%";
        r.style.background = "repeating-conic-gradient(from 0deg at 50% 50%," + cores[0] + " 0deg " + (per * 0.28).toFixed(2) + "deg,transparent " + (per * 0.28).toFixed(2) + "deg " + per.toFixed(2) + "deg)";
        if (e.opacidade != null) r.style.setProperty("--o", e.opacidade);
        if (e.duracao) r.style.setProperty("--dur", e.duracao + "s");
      } else if (e.tipo === "particulas") {
        const b = caixa(); b.classList.add("mc-particulas");
        for (let i = 0; i < qtd; i++) {
          const s = criar("span", "mc-ponto", b);
          s.style.left = rnd() * 100 + "%"; s.style.top = (30 + rnd() * 70) + "%";
          s.style.setProperty("--t", (0.5 + rnd() * 1.1).toFixed(2));
          s.style.setProperty("--c", cor());
          s.style.setProperty("--sx", ((rnd() - 0.5) * 8).toFixed(2));
          s.style.setProperty("--ah", (area[3] * (0.45 + rnd() * 0.5)).toFixed(3));
          s.style.setProperty("--dur", (4 + rnd() * 6).toFixed(2) + "s");
          s.style.setProperty("--atr", (-rnd() * 10).toFixed(2) + "s");
        }
      } else {
        console.warn("MotorInsignia: tipo de efeito desconhecido: " + e.tipo);
      }
    }

    /* ---------- aplicação das partes dinâmicas ---------- */
    function dinamico() {
      const m = S.m, info = INFO[m.raridade] || INFO.comum;
      const tam = m.tamanho || NS_PADRAO.tamanho, jan = m.janela || NS_PADRAO.janela;
      cena.style.aspectRatio = tam[0] + " / " + tam[1];
      cena.style.setProperty("--cor", m.cor || info.cor);
      cena.style.setProperty("--jx", jan[0]); cena.style.setProperty("--jy", jan[1]);
      cena.style.setProperty("--jw", jan[2]); cena.style.setProperty("--jh", jan[3]);
      cena.classList.toggle("mc-leve", S.leve);
      cena.classList.toggle("mc-anima-sempre", S.animarSempre);
      if (m.parallax != null && !S.kManual) S.k = +m.parallax;
      // arte inteira: a janela ocupa a insígnia e o texto vira uma faixa no rodapé, por cima da arte (insígnias de personagem grande)
      cena.classList.toggle("mc-arte-inteira", m.layout === "arte-inteira");
      for (const n of NIVEIS) cena.classList.toggle("mc-r-" + n, m.raridade === n);
      const r = S.refs;
      if (r.nome) {
        r.nome.textContent = m.nome || "";
        r.pips.textContent = info.pips;
        r.tier.textContent = info.nome + " · Insígnia Streemu";
        r.frase.textContent = m.frase || "";
      }
      for (const it of S.itens) {
        if (it.tipo === "camada") {
          const c = (m.camadas || []).find((x) => x.nome === it.nome);
          if (c) { it.prof = +c.profundidade || 0; it.oculta = !!c.oculta; it.ref = c; }
        } else if (it.tipo === "foil") {
          const c = foilTextura(m.foil) && camadasFoil(m.foil)[it.indice];
          if (c) { it.prof = +c.profundidade || 0; it.ref = c; }
        } else {
          const e = (m.efeitos || [])[it.indice];
          if (e) { it.prof = +e.profundidade || 0; it.oculta = !!e.oculto; it.ref = e; }
        }
        it.el.classList.toggle("mc-oculta", it.oculta || !!it.desligado);
      }
      S.ult = { px: 9, py: 9 };
      tamanho();
      aplicar();
    }

    function tamanho() {
      const b = cena.getBoundingClientRect();
      if (!b.width) return;
      S.w = b.width; S.h = b.height;
      cena.style.setProperty("--u", (b.width / 100).toFixed(3) + "px");
      cena.style.setProperty("--mc-h", b.height.toFixed(1) + "px");
      S.ult = { px: 9, py: 9 };
      aplicar();
    }

    async function reconstruir() {
      const eu = ++S.tokenBuild;
      const novo = construir(S.m);
      if (S.conteudo) {
        // espera as imagens para trocar sem piscar (no máximo 400 ms)
        await Promise.race([Promise.all(novo.imgs.map((i) => i.decode().catch(() => {}))), esperar(400)]);
        if (eu !== S.tokenBuild || S.destruido) return;
        S.conteudo.remove();
      }
      S.conteudo = novo.conteudo; S.itens = novo.itens; S.refs = novo.refs; S.imgs = novo.imgs;
      frente.append(novo.conteudo);
      dinamico();
    }

    function definir(m) {
      m = normalizar(m);
      S.m = m;
      const sig = assinatura(m, S.leve);
      if (sig !== S.sig) { S.sig = sig; reconstruir(); } else dinamico();
    }

    /* ---------- parallax, brilho e foil ---------- */
    function aplicar() {
      if (S.destruido) return;
      insignia.style.transform = "rotateX(" + S.rx.toFixed(2) + "deg) rotateY(" + S.ry.toFixed(2) + "deg)";
      const ry = (((S.ry % 360) + 540) % 360) - 180;
      const px = clamp(ry / 35, -1, 1), py = clamp(-S.rx / 35, -1, 1);
      cena.style.setProperty("--gx", 50 + px * 40 + "%"); cena.style.setProperty("--gy", 50 + py * 40 + "%");
      cena.style.setProperty("--fx", 50 + px * 50 + "%"); cena.style.setProperty("--fy", 50 + py * 50 + "%");
      cena.style.setProperty("--d", Math.min(1, Math.hypot(px, py)).toFixed(3));
      // inclinação normalizada, sem unidade: a luz do foil de textura calcula a própria posição com ela
      cena.style.setProperty("--px", px.toFixed(3)); cena.style.setProperty("--py", py.toFixed(3));
      // mexendo a insígnia, o texto some para a arte aparecer inteira; volta quando ela assenta
      const movendo = S.arr || Math.hypot(px, py) > 0.22 || Math.abs(ry) > 60;
      if (movendo !== S.movendo) { S.movendo = movendo; cena.classList.toggle("mc-movendo", movendo); }
      if (Math.abs(px - S.ult.px) < 0.001 && Math.abs(py - S.ult.py) < 0.001) return;
      S.ult = { px, py };
      for (const it of S.itens) {
        if (it.oculta || it.desligado) continue;
        const dx = it.prof * px * S.k, dy = it.prof * py * S.k;
        // overscan: a camada cresce o suficiente para o deslocamento máximo nunca mostrar a borda
        // "escala" encolhe a camada presa pela base (Mumu inteira por cima da moldura, sem tocar a borda da insígnia)
        const esc = (it.semEscala ? 1 : 1 + (2 * Math.abs(it.prof) * S.k) / S.w) * ((it.ref && it.ref.escala) || 1);
        if (it.ref && it.ref.escala) it.el.style.transformOrigin = "50% 100%";
        it.el.style.transform = "translate3d(" + dx.toFixed(2) + "px," + dy.toFixed(2) + "px,0) scale(" + esc.toFixed(4) + ")";
      }
    }

    /* ---------- laço único de animação ---------- */
    function tick() {
      S.raf = 0;
      if (S.destruido || S.pausado) return;
      let seguir = false;
      if (!S.arr) {
        let alvoY = S.alvoY;
        if (!S.hover) alvoY = Math.round(S.ry / 180) * 180;
        S.vy += (alvoY - S.ry) * 0.08; S.vx += (S.alvoX - S.rx) * 0.08;
        S.vy *= 0.78; S.vx *= 0.78; S.ry += S.vy; S.rx += S.vx;
        if (Math.abs(S.vx) < 0.01 && Math.abs(S.vy) < 0.01 && Math.abs(alvoY - S.ry) < 0.02 && Math.abs(S.alvoX - S.rx) < 0.02) {
          S.ry = alvoY; S.rx = S.alvoX; S.vx = S.vy = 0;
        } else seguir = true;
      } else seguir = true;
      aplicar();
      if (S.fx) { quadroFx(); seguir = true; }
      if (seguir) S.raf = requestAnimationFrame(tick);
    }
    function acordar() { if (!S.raf && !S.pausado && !S.destruido) S.raf = requestAnimationFrame(tick); }

    function atualizarPausa() {
      const p = document.hidden || !S.visivel;
      if (p === S.pausado) return;
      S.pausado = p;
      cena.classList.toggle("mc-pausado", p);
      if (!p) acordar();
    }

    /* ---------- ponteiro ---------- */
    cena.addEventListener("pointerdown", (e) => {
      if (S.abrindo) return;
      S.arr = true; S.lx = e.clientX; S.ly = e.clientY;
      try { cena.setPointerCapture(e.pointerId); } catch (_) {}
      cena.classList.add("mc-arrastando"); acordar();
    });
    cena.addEventListener("pointermove", (e) => {
      if (S.abrindo) return;
      if (S.arr) {
        S.ry += (e.clientX - S.lx) * 0.6;
        S.rx = clamp(S.rx - (e.clientY - S.ly) * 0.4, -40, 40);
        S.lx = e.clientX; S.ly = e.clientY; acordar(); return;
      }
      const b = cena.getBoundingClientRect();
      const nx = (e.clientX - b.left) / b.width - 0.5, ny = (e.clientY - b.top) / b.height - 0.5;
      S.hover = true;
      const base = Math.round(S.ry / 180) * 180;
      S.alvoY = base + nx * 30 * (Math.abs(base / 180) % 2 ? -1 : 1); S.alvoX = -ny * 26;
      acordar();
    });
    const solta = () => {
      S.arr = false; cena.classList.remove("mc-arrastando");
      S.alvoY = Math.round(S.ry / 180) * 180; acordar();
    };
    cena.addEventListener("pointerup", solta);
    cena.addEventListener("pointercancel", solta);
    cena.addEventListener("pointerleave", () => { if (!S.arr) { S.hover = false; S.alvoX = 0; acordar(); } });
    cena.addEventListener("dragstart", (e) => e.preventDefault());

    const ro = typeof ResizeObserver !== "undefined" ? new ResizeObserver(() => { tamanho(); if (S.fx) dimFx(); }) : null;
    if (ro) ro.observe(cena);
    const io = typeof IntersectionObserver !== "undefined"
      ? new IntersectionObserver((es) => { S.visivel = es[es.length - 1].isIntersecting; atualizarPausa(); }) : null;
    if (io) io.observe(cena);
    const aoVisibilidade = () => atualizarPausa();
    document.addEventListener("visibilitychange", aoVisibilidade);

    /* ---------- partículas da abertura (canvas temporário, desenhado pelo mesmo laço) ---------- */
    function criarFx() {
      if (S.fx || S.leve) return;
      const c = criar("canvas", "mc-fx", document.body);
      S.fx = { c, x: c.getContext("2d"), parts: [], raios: 0, cor: "#fff", dpr: global.devicePixelRatio || 1 };
      dimFx();
    }
    function dimFx() {
      const f = S.fx; if (!f) return;
      f.dpr = global.devicePixelRatio || 1;
      f.c.width = Math.round(innerWidth * f.dpr); f.c.height = Math.round(innerHeight * f.dpr);
    }
    function centroFx() {
      const f = S.fx, b = cena.getBoundingClientRect();
      return { x: (b.left + b.width / 2) * f.dpr, y: (b.top + b.height / 2) * f.dpr };
    }
    function explosao(n, vel, cores) {
      const f = S.fx; if (!f) return;
      const c = centroFx();
      for (let i = 0; i < n; i++) {
        const a = Math.random() * Math.PI * 2, v = (Math.random() * 0.8 + 0.2) * vel * f.dpr;
        f.parts.push({ x: c.x, y: c.y, vx: Math.cos(a) * v, vy: Math.sin(a) * v, v: 1, s: (Math.random() * 3 + 1.5) * f.dpr, c: cores[i % cores.length], star: Math.random() < 0.35 });
      }
      acordar();
    }
    function chuva(n, cores) {
      const f = S.fx; if (!f) return;
      for (let i = 0; i < n; i++) f.parts.push({ x: Math.random() * f.c.width, y: -20, vx: (Math.random() - 0.5) * 1.5, vy: (Math.random() * 2 + 1) * f.dpr, v: 1.6, s: (Math.random() * 3 + 2) * f.dpr, c: cores[i % cores.length], star: true, lento: true });
      acordar();
    }
    function estrela8(x, c, px, py, r) {
      x.beginPath();
      for (let i = 0; i < 8; i++) { const rr = i % 2 ? r * 0.4 : r, a = (i * Math.PI) / 4; x.lineTo(px + Math.cos(a) * rr, py + Math.sin(a) * rr); }
      x.closePath(); x.fill();
    }
    function quadroFx() {
      const f = S.fx, x = f.x, W = f.c.width, H = f.c.height;
      x.clearRect(0, 0, W, H);
      if (f.raios > 0) {
        const c = centroFx(), n = 14, comp = Math.max(W, H);
        x.save(); x.translate(c.x, c.y); x.rotate(performance.now() / 1400);
        x.globalAlpha = Math.min(1, f.raios) * 0.35; x.fillStyle = f.cor;
        for (let i = 0; i < n; i++) { x.rotate((Math.PI * 2) / n); x.beginPath(); x.moveTo(0, 0); x.lineTo(-40 * f.dpr, -comp); x.lineTo(40 * f.dpr, -comp); x.fill(); }
        x.restore();
      }
      for (const p of f.parts) {
        p.x += p.vx; p.y += p.vy;
        if (!p.lento) { p.vx *= 0.97; p.vy = p.vy * 0.97 + 0.05; }
        p.v -= p.lento ? 0.004 : 0.012;
        x.globalAlpha = clamp(p.v, 0, 1); x.fillStyle = p.c;
        if (p.star) estrela8(x, null, p.x, p.y, p.s * 1.6); else { x.beginPath(); x.arc(p.x, p.y, p.s, 0, 7); x.fill(); }
      }
      x.globalAlpha = 1;
      f.parts = f.parts.filter((p) => p.v > 0 && p.y < H + 30);
      if (!S.abrindo && !f.parts.length && f.raios <= 0) { f.c.remove(); S.fx = null; }
    }
    function removerFx() { if (S.fx) { S.fx.c.remove(); S.fx = null; } }

    /* ---------- aberturas (uma por raridade) ---------- */
    function aroImagem(aro) {
      const m = S.m;
      if (m.insignia) { aro.style.backgroundImage = 'url("' + urlDe(m.insignia) + '")'; aro.style.backgroundSize = "cover"; return; }
      const cams = m.camadas || [];
      const c = cams.find((x) => x.nome === "arte") || cams.find((x) => x.nome === "mumu") || cams[0];
      if (!c) return;
      const rosto = m.rosto || [0.5, 0.38], imgW = 2.857, imgH = imgW * ((m.tamanho || NS_PADRAO.tamanho)[1] / (m.tamanho || NS_PADRAO.tamanho)[0]);
      const pos = (f, img) => ((0.5 - f * img) / (1 - img)) * 100;
      aro.style.backgroundImage = 'url("' + urlDe(c.arquivo) + '")';
      aro.style.backgroundSize = imgW * 100 + "% auto";
      aro.style.backgroundPosition = pos(rosto[0], imgW).toFixed(1) + "% " + pos(rosto[1], imgH).toFixed(1) + "%";
    }

    /* O primeiro desenho da insígnia (todas as camadas, foil, relevo, sombras e misturas) é o que travava a abertura: a GPU compila os sombreadores e sobe as texturas nesse quadro,
       de 0,2 a 1 s numa WebView2 recém-aberta, e o quadro caía no meio da animação (medido em 2026-12-02: 700 a 800 ms no quadro em que a frente aparece). Aqui a insígnia é desenhada
       uma vez, de frente e quase transparente (2 %), antes de a abertura começar: a pessoa ainda vê só o fundo, e quando a animação roda tudo já está pronto.
       Espera as imagens decodificarem e a GPU assentar (quadros seguidos rápidos). Com o cache de sombreadores quente isso leva ~0,15 s. */
    async function aquecer(vivo) {
      const t0 = performance.now();
      insignia.style.opacity = "0.02";
      await Promise.race([Promise.all((S.imgs || []).map((i) => i.decode().catch(() => {}))), esperar(AQUECER_MAX_MS)]);
      let rapidos = 0, ult = 0;
      await Promise.race([esperar(AQUECER_MAX_MS), new Promise((fim) => {
        const laco = (t) => {
          if (!vivo()) return fim();
          if (ult) rapidos = t - ult < AQUECER_RAPIDO_MS ? rapidos + 1 : 0;
          ult = t;
          if (rapidos >= AQUECER_QUADROS && performance.now() - t0 >= AQUECER_MIN_MS) fim(); else requestAnimationFrame(laco);
        };
        requestAnimationFrame(laco);
      })]);
      if (o.marca) o.marca("aquecido");
    }

    /* semAquecer: quem chama já pintou a insígnia antes (a revelação a pré-monta escondida atrás do verso) e sincroniza a música com momentoDaFrente, que conta
       do início de abrir(): o aquecimento empurraria a frente para depois da música. */
    async function abrir(opcoes) {
      if (S.destruido || !S.m) return;
      const fase = o.marca || (() => {});
      const token = ++S.tokenAbr, vivo = () => token === S.tokenAbr && !S.destruido;
      const nivel = nivelDe(S.m);
      const base = (S.m.cor || (INFO[S.m.raridade] || INFO.comum).cor);
      // animarSempre: a revelação de uma insígnia nova só começa com o clique da pessoa e toca mesmo com as animações do Windows desligadas (spec 042, 14.4)
      const reduz = !S.animarSempre && global.matchMedia && matchMedia("(prefers-reduced-motion: reduce)").matches;
      S.abrindo = true; S.arr = false; S.hover = false;
      S.rx = S.ry = S.vx = S.vy = S.alvoX = S.alvoY = 0; aplicar();
      const extras = [];
      const limpar = () => {
        insignia.getAnimations().forEach((a) => a.cancel());
        insignia.style.opacity = "";
        extras.forEach((e) => e.remove());
        if (token === S.tokenAbr) { S.abrindo = false; if (S.fx) S.fx.raios = 0; acordar(); }
      };
      if (reduz) { limpar(); return; }
      // semEntrada: a revelação nova (revelacao-efeito.js) faz a entrada, o giro e a luz por fora; aqui só sobe o ambiente da insígnia (a única segue na abertura de sempre)
      if (opcoes && opcoes.semEntrada && nivel < 4) { limpar(); return; }
      if (S.leve) { // modo leve: só uma entrada suave, sem canvas nem flash
        insignia.style.opacity = "0";
        await anim(insignia, [{ opacity: 0, transform: "scale(.88)" }, { opacity: 1, transform: "scale(1)" }], { duration: ABERTURA.circulo.entrada });
        limpar(); return;
      }
      if (!(opcoes && opcoes.semAquecer)) {
        await aquecer(vivo);
        if (!vivo()) return;
      }
      criarFx(); S.fx.cor = base; S.fx.raios = 0; S.fx.parts = [];
      acordar();
      const flash = criar("div", "mc-flash", document.body); extras.push(flash);
      insignia.style.opacity = "0";

      const ab = ABERTURA;
      if (nivel >= 4) { // única: aro pulsa, raios, selo, chuva, insígnia gira
        fase("unica:aro");
        const aro = criar("div", "mc-aro", cena); extras.push(aro); aroImagem(aro); aro.style.opacity = "0";
        const selo = criar("div", "mc-selo", cena); extras.push(selo); selo.textContent = "ÚNICA";
        await anim(aro, [{ opacity: 0, transform: "scale(.2) rotate(-90deg)" }, { opacity: 1, transform: "scale(.6) rotate(0)" }], { duration: ab.unica.aro });
        for (let i = 0; i < ab.unica.pulsos && vivo(); i++) { fase("unica:pulso" + i); explosao(26, 5 + i * 2, CORES_ABERTURA); await anim(aro, [{ transform: "scale(.6)" }, { transform: "scale(.78)" }, { transform: "scale(.6)" }], { duration: ab.unica.pulso }); }
        if (vivo()) {
          fase("unica:selo"); S.fx.raios = 1;
          await anim(selo, [{ opacity: 0, transform: "scale(3)" }, { opacity: 1, transform: "scale(1)" }], { duration: ab.unica.selo, easing: "cubic-bezier(.3,1.6,.5,1)" });
          await esperar(ab.unica.pausa);
          anim(selo, [{ opacity: 1 }, { opacity: 0, transform: "scale(.8)" }], { duration: 300 });
        }
        if (vivo()) {
          fase("unica:giro"); anim(flash, [{ opacity: 0.9 }, { opacity: 0 }], { duration: 700 });
          explosao(140, 14, CORES_ABERTURA); chuva(90, CORES_ABERTURA); aro.remove();
          insignia.style.opacity = "1";
          await anim(insignia, [{ transform: "rotateY(-540deg) scale(.3)" }, { transform: "rotateY(0) scale(1)" }], { duration: ab.unica.giro });
          if (S.fx) setTimeout(() => { if (S.fx) S.fx.raios = 0; }, 900);
        }
      } else if (nivel === 3) { // ultrarara: costas, treme, flash, vira
        insignia.style.opacity = "1";
        await Promise.all([anim(insignia, [{ transform: "rotateY(180deg) scale(.6)" }, { transform: "rotateY(180deg) scale(1)" }], { duration: ab.ultrarara.entra }), aparecer(cena, ab.ultrarara.entra)]);
        if (vivo()) { S.fx.raios = 0.5; await anim(insignia, [0, 1, 2, 3, 4, 5, 6, 7].map((i) => ({ transform: "rotateY(180deg) translateX(" + (i % 2 ? 6 : -6) + "px) rotateZ(" + (i % 2 ? 2 : -2) + "deg)" })), { duration: ab.ultrarara.treme, easing: "linear" }); }
        if (vivo()) {
          anim(flash, [{ opacity: 0.85 }, { opacity: 0 }], { duration: 500 }); explosao(90, 11, [base, "#fff", "#ffd36e"]);
          await anim(insignia, [{ transform: "rotateY(180deg)" }, { transform: "rotateY(0deg) scale(1.08)" }, { transform: "rotateY(0deg) scale(1)" }], { duration: ab.ultrarara.giro });
          if (S.fx) S.fx.raios = 0;
        }
      } else if (nivel === 2) { // rara: costas, brilho, vira com explosão
        insignia.style.opacity = "1";
        await Promise.all([anim(insignia, [{ transform: "rotateY(180deg) translateY(40px)" }, { transform: "rotateY(180deg)" }], { duration: ab.rara.entra }), aparecer(cena, ab.rara.entra)]);
        if (vivo()) { explosao(50, 8, [base, "#fff"]); await anim(insignia, [{ transform: "rotateY(180deg)" }, { transform: "rotateY(0deg)" }], { duration: ab.rara.giro }); }
      } else { // comum e incomum: o círculo do rosto abre até a insígnia
        const aro = criar("div", "mc-aro", cena); extras.push(aro); aroImagem(aro);
        await anim(aro, [{ opacity: 0, transform: "scale(.4)" }, { opacity: 1, transform: "scale(1)" }], { duration: ab.circulo.aro });
        if (vivo()) {
          insignia.style.opacity = "1";
          await Promise.all([
            anim(aro, [{ opacity: 1, transform: "scale(1)" }, { opacity: 0, transform: "scale(1.6)" }], { duration: ab.circulo.saiAro }),
            anim(insignia, [{ clipPath: "circle(23% at 50% 33%)" }, { clipPath: "circle(80% at 50% 50%)" }], { duration: ab.circulo.abre }),
          ]);
          if (nivel === 1) explosao(24, 5, [base, "#fff"]);
        }
      }
      fase("limpar"); limpar();
    }

    function destruir() {
      S.destruido = true; S.tokenAbr++; S.tokenBuild++;
      cancelAnimationFrame(S.raf);
      if (ro) ro.disconnect(); if (io) io.disconnect();
      document.removeEventListener("visibilitychange", aoVisibilidade);
      removerFx();
      document.querySelectorAll(".mc-flash").forEach((e) => { if (e.isConnected && !host.contains(e)) e.remove(); });
      cena.remove(); host.classList.remove("mc-raiz");
    }

    manifest = normalizar(manifest);
    S.m = manifest; S.sig = assinatura(manifest, S.leve);
    const inicial = construir(manifest);
    S.conteudo = inicial.conteudo; S.itens = inicial.itens; S.refs = inicial.refs; S.imgs = inicial.imgs;
    frente.append(inicial.conteudo);
    dinamico();
    atualizarPausa();
    acordar();

    return {
      abrir, definir, destruir,
      definirLeve(b) { S.leve = !!b; S.sig = ""; definir(S.m); },
      definirK(px) { S.k = +px || 0; S.kManual = true; S.ult = { px: 9, py: 9 }; tamanho(); },
      get elemento() { return cena; },
    };
  }

  global.MotorInsignia = { montar, momentoDaFrente, chaveDaRaridade, K_PADRAO, NIVEIS, INFO };
})(window);
