/* A insígnia grande no celular: monta o motor (motor/, o mesmo do Windows, sem mudança) e traduz o toque.
   Um dedo inclina a insígnia para onde ele está e ela volta suave ao soltar; toque curto vira (ou puxa a cordinha da luz); dois dedos dão zoom de 1 a 3x no ponto entre eles;
   com zoom, um dedo arrasta, e o toque duplo ou o voltar do app devolvem ao tamanho normal. Toque fora da insígnia fecha.
   O app fala por Carta.* (evaluateJavascript) e ouve por uma WebMessagePort: { tipo: "iniciada" | "pronta" | "aberta" | "zoom" | "fechar" | "erro" | "medida" }.
   Parada, a página não tem laço: só a pinça e a volta ao normal pedem quadros, e o motor para o dele sozinho. */
(function () {
  "use strict";
  const ZOOM_MAX = 3, TOQUE_MS = 260, TOQUE_PX = 10, DUPLO_MS = 300;
  const $ = (id) => document.getElementById(id), lupa = $("lupa"), casa = $("insignia"), toque = $("toque"), palco = $("palco");
  const lim = (v, a, b) => Math.max(a, Math.min(b, v));
  const folga = Number(new URLSearchParams(location.search).get("folga"));
  if (folga > 1) document.documentElement.style.setProperty("--folga", String(folga)); // a sobra embaixo da página (carta.css)
  let porta = null, fila = [], carta = null, z = 1, px = 0, py = 0, volta = 0, avisouZoom = false, sensorOk = true, escala = 1;
  const enviar = (m) => { const t = JSON.stringify(m); if (porta) porta.postMessage(t); else fila.push(t); };
  window.addEventListener("message", (e) => { if (!e.ports || !e.ports[0]) return; porta = e.ports[0]; for (const t of fila) porta.postMessage(t); fila = []; });
  window.addEventListener("error", (e) => { const t = String(e.message || "erro"); if (!t.startsWith("ResizeObserver")) enviar({ tipo: "erro", texto: t }); }); // esse aviso do navegador é inofensivo

  /* ---- inclinação: pela porta do motor Costura (inclinar/solta) ou, no motor antigo, com o ponteiro que ele já ouve */
  function inclinar(x, y) {
    if (!carta) return;
    if (carta.inclinar) { carta.inclinar(x, y); return; }
    const b = casa.getBoundingClientRect();
    carta.elemento.dispatchEvent(new PointerEvent("pointermove", { clientX: b.left + (x + 1) / 2 * b.width, clientY: b.top + (y + 1) / 2 * b.height, bubbles: true }));
  }
  function soltar() { if (!carta) return; if (carta.solta) carta.solta(); else carta.elemento.dispatchEvent(new PointerEvent("pointerleave")); }
  /* no celular o dedo cobre a insígnia inteira só com o braço todo (teste no celular, 2026-12-20): com o ganho, meio caminho do centro à borda já inclina tudo */
  const GANHO = 1.8;
  function noDedo(t) { const b = casa.getBoundingClientRect(); inclinar(lim(((t.clientX - b.left) / b.width * 2 - 1) * GANHO, -1, 1), lim(((t.clientY - b.top) / b.height * 2 - 1) * GANHO, -1, 1)); }
  const dentro = (t) => { const b = casa.getBoundingClientRect(); return t.clientX >= b.left && t.clientX <= b.right && t.clientY >= b.top && t.clientY <= b.bottom; };

  /* ---- zoom */
  function aplicar() {
    const w = casa.offsetWidth * z, h = casa.offsetHeight * z, mx = Math.max(0, (w - innerWidth * escala) / 2 + 24), my = Math.max(0, (h - document.body.clientHeight * escala) / 2 + 24);
    if (z > 1) { px = lim(px, -mx, mx); py = lim(py, -my, my); }
    lupa.style.transform = z === 1 && !px && !py ? "" : "translate(" + px.toFixed(1) + "px," + py.toFixed(1) + "px) scale(" + z.toFixed(3) + ")";
    const com = z > 1.02;
    if (com !== avisouZoom) { avisouZoom = com; enviar({ tipo: "zoom", ligado: com }); }
  }
  function normal() {
    cancelAnimationFrame(volta);
    const z0 = z, x0 = px, y0 = py, t0 = performance.now();
    (function passo() {
      const k = Math.min(1, (performance.now() - t0) / 200), e = 1 - Math.pow(1 - k, 3);
      z = z0 + (1 - z0) * e; px = x0 * (1 - e); py = y0 * (1 - e);
      if (k === 1) { z = 1; px = py = 0; }
      aplicar();
      if (k < 1) volta = requestAnimationFrame(passo);
    })();
  }

  /* ---- gestos */
  let g = null, ultimoToque = 0;
  const meio = (a, b) => { const p = palco.getBoundingClientRect(); return [(a.clientX + b.clientX) / 2 - (p.left + p.width / 2), (a.clientY + b.clientY) / 2 - (p.top + p.height / 2)]; };
  const vao = (a, b) => Math.max(1, Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY));
  toque.addEventListener("touchstart", (e) => {
    e.preventDefault(); cancelAnimationFrame(volta);
    const t = e.touches;
    if (t.length >= 2) { soltar(); const [mx, my] = meio(t[0], t[1]); g = { modo: "pinca", d: vao(t[0], t[1]), z, ax: (mx - px) / z, ay: (my - py) / z }; return; }
    g = { modo: z > 1.02 ? "arrasta" : dentro(t[0]) ? "inclina" : "fora", x: t[0].clientX, y: t[0].clientY, px, py, t: performance.now(), andou: false };
    if (g.modo === "inclina") noDedo(t[0]);
  }, { passive: false });
  toque.addEventListener("touchmove", (e) => {
    e.preventDefault();
    const t = e.touches;
    if (!g) return;
    if (g.modo === "pinca" && t.length >= 2) { const [mx, my] = meio(t[0], t[1]); z = lim(g.z * vao(t[0], t[1]) / g.d, 1, ZOOM_MAX); px = mx - g.ax * z; py = my - g.ay * z; aplicar(); return; }
    if (Math.hypot(t[0].clientX - g.x, t[0].clientY - g.y) > TOQUE_PX) g.andou = true;
    if (g.modo === "inclina") noDedo(t[0]);
    else if (g.modo === "arrasta") { px = g.px + t[0].clientX - g.x; py = g.py + t[0].clientY - g.y; aplicar(); }
  }, { passive: false });
  function fim(e) {
    e.preventDefault();
    if (!g) return;
    if (g.modo === "pinca") {
      if (e.touches.length >= 2) return;
      if (z < 1.08) { g = null; normal(); return; }
      if (e.touches.length === 1) { const t = e.touches[0]; g = { modo: "arrasta", x: t.clientX, y: t.clientY, px, py, t: 0, andou: true }; return; } // sobrou um dedo: continua arrastando, sem salto
      g = null; return;
    }
    if (e.touches.length) return;
    const curto = e.type === "touchend" && !g.andou && performance.now() - g.t < TOQUE_MS, modo = g.modo, x = g.x, y = g.y;
    g = null;
    if (modo === "inclina") { soltar(); if (curto) tocar(x, y); }
    else if (modo === "fora" && curto) enviar({ tipo: "fechar" });
    else if (modo === "arrasta" && curto) { const agora = performance.now(); if (agora - ultimoToque < DUPLO_MS) { ultimoToque = 0; normal(); } else ultimoToque = agora; }
  }
  toque.addEventListener("touchend", fim, { passive: false });
  toque.addEventListener("touchcancel", fim, { passive: false });

  /* toque curto: o clique que o motor já entende, no elemento que está debaixo do dedo (a cordinha da luz tem o clique dela; o resto vira a insígnia) */
  function tocar(x, y) {
    toque.style.pointerEvents = "none";
    let el = document.elementFromPoint(x, y);
    if (el && el.shadowRoot) el = el.shadowRoot.elementFromPoint(x, y) || el;
    toque.style.pointerEvents = "";
    if (el) el.dispatchEvent(new MouseEvent("click", { bubbles: true, composed: true, clientX: x, clientY: y }));
  }
  for (const nome of ["contextmenu", "dragstart", "selectstart"]) document.addEventListener(nome, (e) => e.preventDefault());

  /* ---- o app */
  window.Carta = {
    /* d = { manifest, base, larg (px css da insígnia), rodape (px css do painel), escala (quanto da página está na tela), acabamento (0 a 3, spec 057) } */
    async montar(d) {
      let esta = null; // trocar o acabamento monta outra por cima desta: a que ficou para trás não avisa nem abre a nova
      try {
        if (carta) { carta.destruir(); carta = null; }
        escala = d.escala || 1; // o app amplia a página: só esta parte dela está na tela
        document.documentElement.style.setProperty("--larg", d.larg + "px");
        document.documentElement.style.setProperty("--base", d.rodape + "px");
        const t0 = performance.now();
        esta = carta = window.MotorInsignia.montar(casa, d.manifest, d.base, { leve: false, acabamento: d.acabamento });
        const imgs = [...document.images, ...((carta.elemento.getRootNode().querySelectorAll && carta.elemento.getRootNode().querySelectorAll("img")) || [])];
        await Promise.race([Promise.all(imgs.map((i) => i.decode().catch(() => {}))), new Promise((r) => setTimeout(r, 2500))]);
        if (carta !== esta) return;
        enviar({ tipo: "pronta", ms: Math.round(performance.now() - t0), pagina: Math.round(t0) });
        await esta.abrir();
        if (carta !== esta) return;
        enviar({ tipo: "aberta", ms: Math.round(performance.now() - t0), qualidade: carta.qualidade || "" });
      } catch (e) { if (!esta || carta === esta) enviar({ tipo: "erro", texto: String(e && e.message || e) }); }
    },
    normal,
    /* o painel do app some com o zoom e volta depois: a insígnia não pode pular, então só a folga muda */
    sensor(x, y) { if (!g && z === 1 && sensorOk) inclinar(x, y); },
    /* só medição (build de teste): balança a insígnia por ms e devolve o tempo entre quadros */
    medir(ms) {
      const q = []; let ant = 0; const t0 = performance.now(); sensorOk = false;
      requestAnimationFrame(function passo(t) {
        if (ant) q.push(t - ant); ant = t;
        const k = (performance.now() - t0) / 1000; inclinar(Math.sin(k * 3) * .9, Math.cos(k * 2.3) * .9);
        if (performance.now() - t0 < ms) return void requestAnimationFrame(passo);
        soltar(); sensorOk = true; q.sort((a, b) => a - b);
        enviar({ tipo: "medida", quadros: q.length, fps: Math.round(q.length * 1000 / (performance.now() - t0)), p50: Math.round(q[q.length >> 1]), p95: Math.round(q[Math.floor(q.length * .95)]), qualidade: (carta && carta.qualidade) || "" });
      });
    },
  };
  enviar({ tipo: "iniciada" });
})();
