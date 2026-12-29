/* Sons da revelação de insígnia nova (spec 042, 14.5). Tudo sintetizado com Web Audio: sem arquivo, sem download. Tom cozy: seno, madeira, papel e sino macio.
   Mixer único: teto de volume baixo, compressor leve, agudos cortados em 6 kHz e um eco curto e escuro. Falha de áudio nunca derruba a revelação (cada chamada é protegida).
   Uso (revelacao.js):
     SomRevelacao.comecarAntecipacao() / pararAntecipacao()   brilho que acende durante o clique -> virada (igual para todas as raridades)
     SomRevelacao.virar()                                      "fwip" de papel
     SomRevelacao.planejar(raridade)                           { espera, inicio }: quanto a insignia espera no verso e quando a música começa
     SomRevelacao.revelar(raridade, atraso)                    a progressão da raridade, agendada para resolver no momento da frente
     SomRevelacao.ambiente(atraso) / pararAmbiente()           só na única: "nuvens passando"
     SomRevelacao.buracoNegro(atraso) / pararBuracoNegro()     só a carta em ênfase da Mumu brilhante: o sussurro gravitacional sob a cama (veja o bloco "O buraco negro")
     SomRevelacao.parar()                                      tudo (a janela vai fechar)
   Também usado por web/src/carta-motor.ts (a carta do fichário): GIRO, planejar, ambiente, pararAmbiente, parar, virar e revelar são contrato; não mude a assinatura sem ajustar lá.
   O momento em que a frente aparece vem do motor (MotorInsignia.momentoDaFrente), nunca de um número solto aqui. */
(function (global) {
  "use strict";

  const GIRO = 0.22; // s: o verso gira até o motor assumir (a transição .virando de revelacao.css)
  const hz = (m) => 440 * Math.pow(2, (m - 69) / 12);

  let ac = null, mestre = null, eco = null, antecipacao = null, amb = null, bn = null;

  // o mixer único (mestre, compressor, agudos cortados e o eco): separado para a prova offline montar o mesmo em um OfflineAudioContext
  function montarMixer(a) {
    const m = a.createGain(); m.gain.value = 0.22; // teto baixo: o app nunca grita
    const comp = a.createDynamicsCompressor(); comp.threshold.value = -20; comp.ratio.value = 4;
    const lp = a.createBiquadFilter(); lp.type = "lowpass"; lp.frequency.value = 6000; // tira o brilho agudo
    m.connect(lp).connect(comp).connect(a.destination);
    // eco curto e escuro: dá a "sala aconchegante"
    const e = a.createDelay(); e.delayTime.value = 0.23;
    const fb = a.createGain(); fb.gain.value = 0.28;
    const ef = a.createBiquadFilter(); ef.frequency.value = 2200;
    e.connect(ef).connect(fb).connect(e);
    const ew = a.createGain(); ew.gain.value = 0.35; ef.connect(ew).connect(m);
    return { mestre: m, eco: e };
  }

  function ctx() {
    if (!ac) {
      ac = new (global.AudioContext || global.webkitAudioContext)();
      ({ mestre, eco } = montarMixer(ac));
    }
    if (ac.state === "suspended" && typeof ac.startRendering !== "function") ac.resume(); // o offline da prova não retoma
    return ac;
  }

  function ruido(dur) {
    const b = ac.createBuffer(1, Math.ceil(ac.sampleRate * dur), ac.sampleRate), d = b.getChannelData(0);
    for (let i = 0; i < d.length; i++) d[i] = Math.random() * 2 - 1;
    const s = ac.createBufferSource(); s.buffer = b; return s;
  }

  // piano elétrico de seno: portadora + modulação FM que some rápido (o "tine") + tremolo lento
  function rhodes(f, t, dur, vol) {
    const c = ac.createOscillator(), m = ac.createOscillator(), mg = ac.createGain(), g = ac.createGain();
    c.frequency.value = f; m.frequency.value = f; c.detune.value = (Math.random() - 0.5) * 6;
    mg.gain.setValueAtTime(f * 1.1, t); mg.gain.exponentialRampToValueAtTime(f * 0.02, t + 0.35);
    m.connect(mg).connect(c.frequency);
    g.gain.setValueAtTime(0, t); g.gain.linearRampToValueAtTime(vol, t + 0.012);
    g.gain.setTargetAtTime(vol * 0.45, t + 0.02, 0.35); g.gain.setTargetAtTime(0, t + dur - 0.6, 0.25);
    const trem = ac.createOscillator(), tg = ac.createGain(); trem.frequency.value = 4.2; tg.gain.value = vol * 0.12;
    trem.connect(tg).connect(g.gain);
    c.connect(g); g.connect(mestre); g.connect(eco);
    [c, m, trem].forEach((o) => { o.start(t); o.stop(t + dur + 0.2); });
  }

  // voz de seno pura com deslize e vibrato atrasado, como um "ooh" de R&B: a melodia só sobe
  function lead(notas, t0) {
    const o = ac.createOscillator(), g = ac.createGain(), vib = ac.createOscillator(), vg = ac.createGain();
    o.type = "sine"; vib.frequency.value = 5.2; vg.gain.setValueAtTime(0, t0); vib.connect(vg).connect(o.detune);
    g.gain.setValueAtTime(0, t0); o.connect(g); g.connect(mestre); g.connect(eco);
    let fim = t0;
    notas.forEach(([m, dt, dur]) => {
      const t = t0 + dt;
      o.frequency.setTargetAtTime(hz(m), t, 0.035); // deslize curto entre as notas
      g.gain.setTargetAtTime(0.085, t, 0.03);
      vg.gain.setTargetAtTime(0, t, 0.01); vg.gain.setTargetAtTime(14, t + 0.18, 0.15);
      fim = t + dur;
    });
    o.frequency.setValueAtTime(hz(notas[0][0]), t0);
    g.gain.setTargetAtTime(0, fim, 0.3);
    o.start(t0); vib.start(t0); o.stop(fim + 2); vib.stop(fim + 2);
  }

  // celesta/glockenspiel macio: fundamental + parcial inarmônica 2,76 que some rápido
  function sino(f, t, vol) {
    [[1, vol, 1.6], [2.76, vol * 0.35, 0.35], [5.4, vol * 0.12, 0.15]].forEach(([k, v, d]) => {
      const o = ac.createOscillator(), g = ac.createGain(); o.frequency.value = f * k;
      g.gain.setValueAtTime(0, t); g.gain.linearRampToValueAtTime(v, t + 0.004); g.gain.exponentialRampToValueAtTime(0.0005, t + d);
      o.connect(g); g.connect(mestre); g.connect(eco); o.start(t); o.stop(t + d + 0.05);
    });
  }

  // ---- as progressões (Ré maior, vozes fechadas). Comum 1 acorde, incomum ii-I, rara ii-V-I, ultrarara vi-ii-V-I, única iii-vi-ii-V-I (nunca muda o volume, só a progressão)
  const I = [50, 54, 57, 61, 64], ii = [52, 55, 59, 62, 66], V = [45, 55, 59, 62, 66], vi = [47, 50, 54, 57, 61];
  const Vsus = [45, 55, 59, 62, 66], V7 = [45, 55, 61, 66];
  // final das maiores: D6/9 com baixo grave, sem o Dó# (ele roçava no Ré da melodia)
  const I69 = [38, 50, 54, 57, 59, 64];
  const bVIlid = [46, 58, 62, 64, 69], IVlid = [43, 55, 59, 61, 66]; // Sibmaj7(#11) e Solmaj7(#11): as "duas nuvens" da única
  // a melodia só sobe; quanto maior a raridade, mais "em casa" é a nota final: comum pousa na 9ª (no ar), incomum na 3ª (doce), rara na 5ª (estável), ultrarara na tônica pela sensível
  const PROG = {
    comum: { acordes: [[I, 0]], melodia: [[69, 0.05, 0.2], [76, 0.28, 1]] },
    incomum: { acordes: [[ii, 0.4], [I, 0]], melodia: [[69, 0.05, 0.17], [73, 0.22, 0.2], [78, 0.44, 1.1]] },
    rara: { acordes: [[ii, 0.36], [V, 0.36], [I, 0]], melodia: [[66, 0.05, 0.16], [69, 0.22, 0.16], [73, 0.4, 0.3], [81, 0.74, 1.2]] },
    ultrarara: { acordes: [[vi, 0.34], [ii, 0.34], [Vsus, 0.3], [V7, 0.36], [I69, 0]], cintila: true,
      melodia: [[76, 0.05, 0.16], [78, 0.22, 0.16], [81, 0.4, 0.3], [85, 0.98, 0.36], [86, 1.34, 1.6]] },
  };
  // única: o final "duas nuvens" (escolhido em 2026-12-02 entre 14 versões): ii -> V -> Sibmaj7(#11) -> Solmaj7(#11) -> I6/9, pouso no Fá# agudo (o sino alto faz o Ré)
  const FINAL_UNICA = { acordes: [[ii, 0.34], [V, 0.4], [bVIlid, 0.75], [IVlid, 0.75], [I69, 0]], cintila: true, sinoAlto: true,
    melodia: [[69, 0.05, 0.16], [73, 0.24, 0.24], [76, 0.52, 0.3], [77, 0.86, 0.5], [79, 1.5, 0.3], [81, 1.78, 0.22], [86, 2.0, 0.24], [90, 2.24, 2.6]] }; // o Fá# final cai junto com o D6/9

  const esticar = (p, k) => ({ ...p, acordes: p.acordes.map(([a, d]) => [a, d * k]), melodia: p.melodia.map(([m, t, d]) => [m, t * k, d * k]) });
  // tempo, desde o início da música, até ela resolver (último acorde + última nota da melodia)
  const resolucaoDe = (P) => 0.05 + Math.max(P.acordes.slice(0, -1).reduce((s, [, d]) => s + d, 0), P.melodia ? P.melodia.at(-1)[1] : 0);

  /* A frente da insígnia aparece num momento que o motor sabe (MotorInsignia.momentoDaFrente). Os acordes da música acompanham a abertura: a única é esticada
     (cerca de 1,25 vez) para a progressão inteira preencher o aro, os três pulsos e o selo, e o Fá# final e o D6/9 caírem exatamente no flash. */
  function progressao(r) {
    if (r !== "unica") return PROG[r] || PROG.comum;
    const k = (global.MotorInsignia.momentoDaFrente("unica") + GIRO - 0.05) / resolucaoDe(FINAL_UNICA);
    return esticar(FINAL_UNICA, k);
  }

  // protege cada chamada: um navegador sem áudio (ou um erro de síntese) deixa a revelação muda, nunca quebrada
  const seguro = (fn) => function () { try { return fn.apply(null, arguments); } catch (_) { return undefined; } };

  /* Antecipação (clique -> virada, 1,4 s): "brilho que acende, aberto" (escolhido em 2026-12-02): senos agudos levemente desafinados que cintilam e crescem, com um acorde
     Lá sus2 (Lá, Si, Mi, Si agudo) por baixo que começa abafado e vai clareando (filtro abrindo). Fica no Lá, o V de Ré: a revelação soa como a tensão resolvendo.
     Igual para todas as raridades, para não entregar a raridade. */
  function comecarAntecipacao() {
    ctx();
    const t = ac.currentTime, SUBIDA = 1.6;
    const g = ac.createGain(); g.gain.setValueAtTime(0, t); g.connect(mestre); g.connect(eco);
    const vivos = [];
    const seno = (m, vol, p) => {
      const o = ac.createOscillator(), og = ac.createGain(), pn = ac.createStereoPanner();
      o.frequency.value = hz(m); og.gain.value = vol; pn.pan.value = p || 0; o.connect(og).connect(pn).connect(g); o.start(t); vivos.push(o); return o;
    };
    g.gain.linearRampToValueAtTime(0.045, t + SUBIDA);
    [[93, -6, -0.4], [93, 7, 0.4], [88, 0, 0]].forEach(([m, d, p]) => { seno(m, 0.33, p).detune.value = d; });
    const acorde = [69, 71, 76, 83], cg = ac.createGain(), lp = ac.createBiquadFilter();
    lp.frequency.setValueAtTime(600, t); lp.frequency.exponentialRampToValueAtTime(4000, t + SUBIDA); // o acorde clareia
    cg.gain.setValueAtTime(0, t); cg.gain.linearRampToValueAtTime(0.18, t + SUBIDA); cg.connect(lp).connect(g);
    acorde.forEach((m, i) => {
      const o = ac.createOscillator(), pn = ac.createStereoPanner(); o.frequency.value = hz(m);
      pn.pan.value = (i - (acorde.length - 1) / 2) * 0.3; o.connect(pn).connect(cg); o.start(t); vivos.push(o);
    });
    antecipacao = { g, vivos };
  }

  function pararAntecipacao() {
    if (!antecipacao) return;
    const t = ac.currentTime, a = antecipacao; antecipacao = null;
    a.g.gain.cancelScheduledValues(t); a.g.gain.setTargetAtTime(0, t, 0.06);
    a.vivos.forEach((o) => { try { o.stop(t + 0.4); } catch (_) { /* já parou */ } });
  }

  // "fwip" de papel, igual para todas as raridades
  function virar() {
    ctx();
    const n = ruido(0.25), bp = ac.createBiquadFilter(), g = ac.createGain(), t = ac.currentTime;
    bp.type = "bandpass"; bp.Q.value = 1.2; bp.frequency.setValueAtTime(900, t); bp.frequency.exponentialRampToValueAtTime(3500, t + 0.18);
    g.gain.setValueAtTime(0.0001, t); g.gain.exponentialRampToValueAtTime(0.3, t + 0.03); g.gain.exponentialRampToValueAtTime(0.0001, t + 0.22);
    n.connect(bp).connect(g).connect(mestre); n.start(t);
  }

  /* Sincronia (14.5): a música é agendada para RESOLVER exatamente quando a frente aparece. Progressão mais longa que o caminho até lá: ela começa ainda no verso, que espera
     no brilho máximo (espera > 0). Mais curta: ela começa já dentro da abertura (inicio > 0). Devolve segundos desde agora. */
  function planejar(r) {
    const res = resolucaoDe(progressao(r)), frente = global.MotorInsignia.momentoDaFrente(r);
    const espera = Math.max(0, res - GIRO - frente);
    return { espera, inicio: espera + GIRO + frente - res };
  }

  // R&B: acordes de 9ª num "rhodes" de seno, dedilhado leve; a progressão cresce com a raridade, o volume não
  function revelar(r, atraso) {
    ctx();
    const t = ac.currentTime + 0.05 + Math.max(0, atraso || 0), P = progressao(r);
    let dt = 0;
    P.acordes.forEach(([notas, dur], k) => {
      const ult = k === P.acordes.length - 1;
      notas.forEach((m, i) => rhodes(hz(m), t + dt + i * 0.028, ult ? 3.2 : dur + 0.5, 0.11));
      dt += dur;
    });
    lead(P.melodia, t);
    // celesta uma oitava acima dobrando a melodia: o agudo que complementa o seno
    P.melodia.forEach(([m, d], i) => sino(hz(m + 12), t + d + 0.01, i === P.melodia.length - 1 ? 0.05 : 0.035));
    const [mf, df, durf] = P.melodia.at(-1); // brilhinho final, 5ª acima
    sino(hz(mf + 19), t + df + durf * 0.45, 0.022);
    if (P.cintila) [81, 83, 86, 88, 90].forEach((m, i) => sino(hz(m), t + df + 0.18 + i * 0.09, 0.018)); // nas maiores, a celesta abre o D6/9 em cascata depois do pouso
    if (P.sinoAlto) sino(hz(98), t + df + 0.75, 0.02);
  }

  /* Só na única: ambiente etéreo bem baixo enquanto a insígnia está na tela, "nuvens passando" (escolhido em 2026-12-02): continua o final com os mesmos acordes em seno
     (D6/9 -> Sib#11 -> D6/9 -> Sol#11, 8 s cada, cruzando devagar, abertos no estéreo), com um filtro que respira e brilhos esparsos de celesta (Ré pentatônica). */
  function ambiente(atraso, prova) {
    if (amb) return;
    ctx();
    const t0 = ac.currentTime + (atraso == null ? 4 : atraso);
    const g = ac.createGain(); g.gain.setValueAtTime(0, t0); g.gain.linearRampToValueAtTime(1, t0 + 4);
    const lp = ac.createBiquadFilter(); lp.frequency.value = 1500; lp.Q.value = 0.3;
    const sweep = ac.createOscillator(), sg = ac.createGain(); sweep.frequency.value = 0.04; sg.gain.value = 500; // o filtro abre e fecha devagar
    sweep.connect(sg).connect(lp.frequency); sweep.start(t0);
    g.connect(lp).connect(mestre); lp.connect(eco);
    const vivos = [sweep], timers = [];
    const nuvem = (notas, t, dur, vol) => notas.forEach((m, i) => { // acorde de seno com ataque e saída lentos
      const o = ac.createOscillator(), og = ac.createGain(), p = ac.createStereoPanner();
      o.frequency.value = hz(m); o.detune.value = (i % 2 ? 1 : -1) * (3 + i);
      p.pan.value = ((i / (notas.length - 1)) - 0.5) * 0.7;
      og.gain.setValueAtTime(0, t); og.gain.linearRampToValueAtTime(vol, t + dur * 0.4); og.gain.linearRampToValueAtTime(0, t + dur);
      o.connect(og).connect(p).connect(g); o.start(t); o.stop(t + dur + 0.1); vivos.push(o);
    });
    const D69 = [50, 57, 59, 64, 66, 69], Sib = [46, 58, 62, 64, 69], Sol = [43, 55, 59, 61, 66];
    const PENTA = [74, 76, 78, 81, 83, 86, 88, 90]; // Ré pentatônica: sempre consonante com o D6/9
    const brilho = (vol, t) => sino(hz(PENTA[Math.floor(Math.random() * PENTA.length)]), t == null ? ac.currentTime + 0.02 : t, vol);
    const seq = [D69, Sib, D69, Sol], d = 8; let k = 0;
    if (prova) { // só a prova offline (`renderizarParaProva`): agenda tudo de uma vez, sem relógio
      for (; t0 + k * d * 0.8 < prova.ate; k++) nuvem(seq[k % 4], t0 + k * d * 0.8, d + 2, 0.028);
      for (let s = t0 + 4; s < prova.ate; s += 6) brilho(0.011, s);
      amb = { g, vivos, timers };
      return;
    }
    const laco = () => { nuvem(seq[k % 4], t0 + k * d * 0.8, d + 2, 0.028); k++; timers.push(setTimeout(laco, d * 800)); };
    laco();
    const espalhar = () => { try { brilho(0.011); } catch (_) { /* áudio fechado */ } timers.push(setTimeout(espalhar, (4 + Math.random() * 4) * 1000)); };
    timers.push(setTimeout(espalhar, ((atraso == null ? 4 : atraso) + 4) * 1000));
    amb = { g, vivos, timers };
  }

  function pararAmbiente() {
    try { pararBuracoNegro(); } catch (_) { /* o buraco negro nunca fica sem a cama dele */ }
    if (!amb) return;
    const t = ac.currentTime, a = amb; amb = null;
    a.timers.forEach(clearTimeout);
    a.g.gain.cancelScheduledValues(t); a.g.gain.setValueAtTime(a.g.gain.value, t); a.g.gain.linearRampToValueAtTime(0, t + 1.2);
    a.vivos.forEach((o) => { try { o.stop(t + 1.4); } catch (_) { /* já parou */ } });
  }

  /* ---- O buraco negro da Mumu brilhante (ela o segura no centro da carta): um sussurro gravitacional por baixo das "nuvens passando", nunca por cima delas. Só a carta em ênfase o liga
     (web/src/carta-motor.ts, junto com o ambiente); a revelação de insígnia nova não o usa. Nenhum arquivo: tudo sintetizado, no mesmo mixer e na mesma sala (eco) do ambiente.
     Camadas: (1) um "hum" grave e morno: Ré2 duas vezes, afinadas 0,2 a 0,55 Hz uma da outra (o batimento é a respiração lenta) mais o 2º harmônico baixinho; (2) poeira sendo puxada: ruído
     filtrado em duas faixas (~190 e ~620 Hz) que gira no estéreo em sentidos opostos (~13 s por volta) e pulsa ao passar; (3) o "grão de luz engolido": um seno agudo e tênue que cai num glide
     e fecha o filtro, sumindo no centro, a cada 20 a 45 s (sorteado: nunca em padrão). Os parâmetros derivam sozinhos (faixas, velocidade da órbita, batimento): sem laço perceptível.
     Reage: (a) à cama: um analisador lê a energia do ambiente e o buraco "respira" com ela (ganho e passa-baixas seguem o nível, não acima dela); (b) aos outros sons da carta: `puxar` dá um
     glide curto para baixo, fecha o filtro (sucção) e abaixa um pouco o nível, voltando devagar; (c) ao ponteiro: `perto(p)`, p de 0 a 1 (1 = em cima do buraco): o filtro abre, o grave
     entorta para baixo (mais ainda enquanto se aproxima: doppler), o estéreo estreita e o nível sobe um pouco; parado o mouse, p volta a 0 em ~2,5 s. */
  const D2 = 73.42; // Ré2: a tônica das nuvens (D6/9, Sib e Sol maiores a contêm)
  const NIVEL_BURACO = 0.018; // o buraco todo, em relação ao que a prova mediu: ~10 dB abaixo da cama (ver web/conferir-buraco-negro.mjs)

  function montarBuraco(a, destino, envio, cama, t0, vivo) {
    const R = (x, y) => x + Math.random() * (y - x);
    const lim = (x, lo, hi) => Math.max(lo, Math.min(hi, x));
    const fontes = [];
    const ligar = (o) => { o.start(t0); fontes.push(o); return o; };
    const saida = a.createGain(); saida.gain.setValueAtTime(0, t0); saida.gain.linearRampToValueAtTime(1, t0 + 5); // entra devagar, como a cama
    saida.connect(destino);
    const eco2 = a.createGain(); eco2.gain.value = 0.55; saida.connect(eco2); eco2.connect(envio);
    const duck = a.createGain(), resp = a.createGain(), perto = a.createGain(), geral = a.createBiquadFilter();
    resp.gain.value = 0.7; geral.type = "lowpass"; geral.frequency.value = 420; geral.Q.value = 0.4;
    const nivel = a.createGain(); nivel.gain.value = NIVEL_BURACO;
    geral.connect(resp); resp.connect(perto); perto.connect(duck); duck.connect(nivel); nivel.connect(saida);
    // os deslocamentos (em cents): um do ponteiro, outro da "sucção" dos outros sons; somam nas mesmas entradas de `detune`
    const const_ = () => { const c = a.createConstantSource(); c.offset.value = 0; ligar(c); return c; };
    const bendPerto = const_(), bendPuxa = const_(), abrePerto = const_(), abrePuxa = const_();
    // (1) o hum
    const sub1 = ligar(a.createOscillator()), sub2 = ligar(a.createOscillator()), har = ligar(a.createOscillator());
    sub1.type = sub2.type = "sine"; har.type = "triangle";
    sub1.frequency.value = D2; sub2.frequency.value = D2 + 0.35; har.frequency.value = D2 * 2;
    const humG = a.createGain(); humG.gain.value = 0.5;
    const harLp = a.createBiquadFilter(); harLp.type = "lowpass"; harLp.frequency.value = 200; const harG = a.createGain(); harG.gain.value = 0.18;
    sub1.connect(humG); sub2.connect(humG); humG.connect(geral);
    har.connect(harLp); harLp.connect(harG); harG.connect(geral);
    [sub1, sub2, har].forEach((o) => { bendPerto.connect(o.detune); bendPuxa.connect(o.detune); });
    // (2) a poeira
    const buf = a.createBuffer(1, Math.ceil(a.sampleRate * 3), a.sampleRate), d = buf.getChannelData(0);
    for (let i = 0; i < d.length; i++) d[i] = Math.random() * 2 - 1;
    const poeira = a.createBufferSource(); poeira.buffer = buf; poeira.loop = true; fontes.push(poeira); poeira.start(t0, Math.random() * 2);
    const faixa = (f, q, vol) => {
      const bp = a.createBiquadFilter(); bp.type = "bandpass"; bp.frequency.value = f; bp.Q.value = q;
      const g = a.createGain(), p = a.createStereoPanner(); g.gain.value = vol;
      poeira.connect(bp); bp.connect(g); g.connect(p); p.connect(geral);
      return { bp, g, p };
    };
    const f1 = faixa(190, 2.5, 3.2), f2 = faixa(620, 2, 1.1);
    const orb = ligar(a.createOscillator()); orb.frequency.value = 0.075;
    const larg1 = a.createGain(), larg2 = a.createGain(); larg1.gain.value = 0.55; larg2.gain.value = -0.45;
    orb.connect(larg1); larg1.connect(f1.p.pan); orb.connect(larg2); larg2.connect(f2.p.pan);
    const am = ligar(a.createOscillator()), amG = a.createGain(); am.frequency.value = 0.15; amG.gain.value = 0.7; am.connect(amG); amG.connect(f1.g.gain); // pulsa ao passar
    const escalaAbre = a.createGain(); escalaAbre.gain.value = 0.35;
    abrePerto.connect(geral.detune); abrePuxa.connect(geral.detune);
    abrePerto.connect(escalaAbre); abrePuxa.connect(escalaAbre); escalaAbre.connect(f1.bp.detune); escalaAbre.connect(f2.bp.detune);

    // a deriva: sem laço (faixas, órbita, pulso e batimento andam sozinhos, devagar)
    function derivar(t) {
      f1.bp.frequency.setTargetAtTime(R(150, 260), t, 2.5);
      f2.bp.frequency.setTargetAtTime(R(480, 820), t, 2.5);
      orb.frequency.setTargetAtTime(R(0.055, 0.1), t, 3);
      am.frequency.setTargetAtTime(R(0.1, 0.22), t, 3);
      sub2.frequency.setTargetAtTime(D2 + R(0.2, 0.55), t, 3);
    }
    // respira com a cama: `env` de 0 a 1
    function seguir(env, t) {
      resp.gain.setTargetAtTime(0.55 + 0.5 * env, t, 0.6);
      geral.frequency.setTargetAtTime(300 + 500 * env, t, 0.6);
    }
    // o ponteiro: p de 0 a 1 e a velocidade com que p muda (por segundo; doppler)
    function irPerto(p, dpdt, t) {
      bendPerto.offset.setTargetAtTime(-p * 140 - lim(dpdt, -2, 2) * 45, t, 0.25);
      abrePerto.offset.setTargetAtTime(p * 1000, t, 0.3);
      larg1.gain.setTargetAtTime(0.55 * (1 - 0.65 * p), t, 0.4); larg2.gain.setTargetAtTime(-0.45 * (1 - 0.65 * p), t, 0.4);
      perto.gain.setTargetAtTime(1 + 0.3 * p, t, 0.4);
    }
    // a sucção quando outro som da carta toca: glide curto para baixo, filtro que fecha e um respiro no nível; volta devagar
    function puxar(f, t) {
      bendPuxa.offset.setTargetAtTime(-250 * f, t, 0.1); bendPuxa.offset.setTargetAtTime(0, t + 0.3, 0.45);
      abrePuxa.offset.setTargetAtTime(-500 * f, t, 0.08); abrePuxa.offset.setTargetAtTime(0, t + 0.25, 0.4);
      duck.gain.setTargetAtTime(1 - 0.22 * f, t, 0.06); duck.gain.setTargetAtTime(1, t + 0.25, 0.5);
    }
    // o grão de luz engolido: um seno tênue que desce em glide, fecha o filtro e some no centro, com um sopro de poeira que também cai
    function grao(t) {
      const f0 = [1175, 1319, 1568, 1760][Math.floor(Math.random() * 4)] * R(0.99, 1.01), dur = R(1.5, 2.1);
      const o = a.createOscillator(), g = a.createGain(), lp = a.createBiquadFilter(), p = a.createStereoPanner();
      o.type = "sine"; o.frequency.setValueAtTime(f0, t); o.frequency.exponentialRampToValueAtTime(f0 * 0.17, t + dur);
      lp.type = "lowpass"; lp.frequency.setValueAtTime(3200, t); lp.frequency.exponentialRampToValueAtTime(380, t + dur);
      g.gain.setValueAtTime(0, t); g.gain.linearRampToValueAtTime(0.008, t + 0.04); g.gain.exponentialRampToValueAtTime(0.0002, t + dur);
      const lado = Math.random() < 0.5 ? -1 : 1; p.pan.setValueAtTime(lado * R(0.45, 0.7), t); p.pan.linearRampToValueAtTime(0, t + dur);
      o.connect(lp); lp.connect(g); g.connect(p); p.connect(saida);
      o.start(t); o.stop(t + dur + 0.1);
      const s = a.createBufferSource(), bp = a.createBiquadFilter(), sg = a.createGain();
      s.buffer = buf; bp.type = "bandpass"; bp.Q.value = 4; bp.frequency.setValueAtTime(1300, t); bp.frequency.exponentialRampToValueAtTime(150, t + dur * 0.9);
      sg.gain.setValueAtTime(0, t); sg.gain.linearRampToValueAtTime(0.0035, t + 0.2); sg.gain.exponentialRampToValueAtTime(0.0002, t + dur * 0.9);
      s.connect(bp); bp.connect(sg); sg.connect(p); s.start(t, Math.random() * 2, dur); s.stop(t + dur + 0.1);
    }

    // ao vivo: um relógio de 120 ms lê a cama e o ponteiro (barato: um analisador de 1024 amostras)
    let an = null, buffer = null, ref = 1e-4, pAlvo = 0, pAnt = 0, tPerto = 0, tTick = 0, ultimoP = -1, ultimoEnv = -1;
    if (vivo && cama) { an = a.createAnalyser(); an.fftSize = 1024; cama.connect(an); buffer = new Float32Array(an.fftSize); }
    function tick(ms) {
      const t = a.currentTime, dt = tTick ? Math.max(0.05, (ms - tTick) / 1000) : 0.12; tTick = ms;
      let env = 0.5 + 0.5 * Math.sin(ms / 9000); // sem cama (ainda não nasceu): respira sozinho
      if (an) {
        an.getFloatTimeDomainData(buffer);
        let s = 0; for (let i = 0; i < buffer.length; i++) s += buffer[i] * buffer[i];
        const rms = Math.sqrt(s / buffer.length);
        ref = Math.max(rms, ref * Math.pow(0.98, dt), 1e-4);
        env = lim((rms / ref - 0.5) * 2, 0, 1);
      }
      if (Math.abs(env - ultimoEnv) > 0.02) { seguir(env, t); ultimoEnv = env; } // sem agendar à toa: a linha do tempo do áudio não cresce parada
      if (tPerto && ms - tPerto > 500 && pAlvo > 0.001) pAlvo *= Math.exp(-dt / 2.5); // parou o mouse: volta devagar
      if (pAlvo < 0.001) pAlvo = 0;
      if (Math.abs(pAlvo - ultimoP) > 0.004) { irPerto(pAlvo, (pAlvo - pAnt) / dt, t); ultimoP = pAlvo; }
      pAnt = pAlvo;
    }
    function irAo(p, ms) { pAlvo = lim(p, 0, 1); tPerto = ms; }
    function parar(fade) {
      const t = a.currentTime;
      saida.gain.cancelScheduledValues(t); saida.gain.setValueAtTime(saida.gain.value, t); saida.gain.linearRampToValueAtTime(0, t + fade);
      fontes.forEach((o) => { try { o.stop(t + fade + 0.2); } catch (_) { /* já parou */ } });
      if (an) { try { cama.disconnect(an); } catch (_) { /* a cama já saiu */ } }
    }
    derivar(t0);
    return { derivar, seguir, irPerto, puxar, grao, tick, irAo, parar };
  }

  function buracoNegro(atraso) {
    if (bn) return;
    ctx();
    const t0 = ac.currentTime + (atraso == null ? 4 : atraso);
    const c = montarBuraco(ac, mestre, eco, amb ? amb.g : null, t0, true), timers = [];
    const guardar = (fn, s) => timers.push(setTimeout(() => { try { fn(); } catch (_) { /* áudio fechado */ } }, s * 1000));
    const rodarDeriva = () => { c.derivar(ac.currentTime); guardar(rodarDeriva, R_(3, 7)); };
    const rodarGrao = () => { if (ac.currentTime - bn.ultimaPuxada > 4) c.grao(ac.currentTime + 0.05); guardar(rodarGrao, R_(20, 45)); }; // não no meio de uma sucção
    const iv = setInterval(() => { try { c.tick(performance.now()); } catch (_) { /* áudio fechado */ } }, 120);
    bn = { c, timers, iv, ultimaPuxada: -99 };
    guardar(rodarDeriva, R_(3, 7)); guardar(rodarGrao, R_(12, 25)); // o primeiro grão vem cedo, os outros de 20 a 45 s, sorteados
  }
  const R_ = (x, y) => x + Math.random() * (y - x);

  function pararBuracoNegro() {
    if (!bn) return;
    const b = bn; bn = null;
    b.timers.forEach(clearTimeout); clearInterval(b.iv);
    if (ac) b.c.parar(1.2);
  }
  const buracoNegroPerto = (p) => { if (bn) bn.c.irAo(p, performance.now()); };
  function buracoNegroPuxa(f) { // `f` de 0 a 1: o quanto o som que tocou o puxa; no máximo uma vez a cada 0,7 s
    if (!bn || ac.currentTime - bn.ultimaPuxada < 0.7) return;
    bn.ultimaPuxada = ac.currentTime; bn.c.puxar(lim_(f == null ? 1 : f), ac.currentTime);
  }
  const lim_ = (x) => Math.max(0, Math.min(1, x));
  function buracoNegroGrao() { if (bn) bn.c.grao(ac.currentTime + 0.02); }

  /* Só a prova (web/conferir-buraco-negro.mjs e a página `?tela=fichario&sons=1`): renderiza a cama, com o buraco ou sem, num OfflineAudioContext, sem relógio nem som.
     `perto`: [[segundo, p], ...]; `puxar`: [[segundo, força], ...]; `graos`: [segundo, ...]; `env`: (segundo) => 0..1 no lugar do analisador. Devolve { esq, dir, taxa }. */
  async function renderizarParaProva(seg, opc) {
    opc = opc || {};
    const taxa = 44100, a = new OfflineAudioContext(2, Math.ceil(taxa * seg), taxa);
    const salvo = [ac, mestre, eco, amb];
    try {
      ac = a; ({ mestre, eco } = montarMixer(a)); amb = null;
      if (opc.cama !== false) ambiente(0, { ate: seg });
      if (opc.buraco !== false) {
        const c = montarBuraco(a, mestre, eco, null, 0, false);
        for (let s = 4; s < seg; s += 4) c.derivar(s);
        for (let s = 0; s < seg; s += 0.25) c.seguir(opc.env ? opc.env(s) : 0.5 + 0.5 * Math.sin(s / 3), s);
        (opc.perto || []).forEach(([s, p], i, l) => c.irPerto(p, i > 0 ? (p - l[i - 1][1]) / Math.max(0.05, s - l[i - 1][0]) : 0, s));
        (opc.puxar || []).forEach(([s, f]) => c.puxar(f, s));
        (opc.graos || []).forEach((s) => c.grao(s));
      }
    } finally { [ac, mestre, eco, amb] = salvo; }
    const buffer = await a.startRendering();
    return { esq: buffer.getChannelData(0), dir: buffer.getChannelData(1), taxa };
  }

  // a janela vai fechar (ou a pessoa passou para a grade): corta tudo, inclusive a música da revelação já agendada
  function parar() {
    try { pararAntecipacao(); pararAmbiente(); pararBuracoNegro(); } catch (_) { /* nada a parar */ }
    if (ac) { const velho = ac; ac = mestre = eco = null; try { velho.close(); } catch (_) { /* já fechado */ } }
  }

  global.SomRevelacao = {
    GIRO,
    aquecer: seguro(() => { ctx(); }), // cria o contexto (e o mixer) fora da hora do clique; sem gesto ele nasce suspenso e o clique o retoma
    comecarAntecipacao: seguro(comecarAntecipacao), pararAntecipacao: seguro(pararAntecipacao),
    virar: seguro(virar), revelar: seguro(revelar), ambiente: seguro(ambiente), pararAmbiente: seguro(pararAmbiente), parar,
    planejar: seguro(planejar), resolucao: seguro((r) => resolucaoDe(progressao(r))),
    // o buraco negro da Mumu brilhante (só a carta em ênfase o usa; parar/pararAmbiente o desligam junto)
    buracoNegro: seguro(buracoNegro), pararBuracoNegro: seguro(pararBuracoNegro), buracoNegroPerto: seguro(buracoNegroPerto),
    buracoNegroPuxa: seguro(buracoNegroPuxa), buracoNegroGrao: seguro(buracoNegroGrao), renderizarParaProva,
  };
})(window);
