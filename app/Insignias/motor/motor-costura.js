/* Motor Costura: a moldura de tecido costurado das cartas da Mumu. Uma carta = RECEITA da raridade + o que o JSON da carta troca.
   Carta nova não pede código: escolhe tecido, paleta, estampa, momento e as camadas da arte. Efeito novo entra aqui uma vez e todas passam a poder usar.
   No app, o MotorInsignia.montar entrega a este motor (noApp) a carta cujo manifesto diz "motor": "costura"; as outras seguem no motor de sempre.
   O formato do manifesto está em insignias-pacotes/LEIA-ME.md. A bancada de arte usa montar() direto. */
(function(g){"use strict";
const url=s=>`url('data:image/svg+xml,${encodeURIComponent(s)}')`,q=(a,b)=>b.querySelector(a),lim=(v,a,b)=>Math.max(a,Math.min(b,v)),dorme=ms=>new Promise(r=>setTimeout(r,ms));
const esc=t=>String(t==null?"":t).replace(/[&<>"]/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;"}[c]));
const QUIETO=matchMedia("(prefers-reduced-motion:reduce)").matches;
// --es = quanto o estado A/B desta cópia "sai" aparece (0 a 1). Registrada aqui porque @property não vale dentro do shadow root da carta; sem registro a troca só deixa de ser suave
try{CSS.registerProperty({name:"--es",syntax:"<number>",inherits:false,initialValue:"1"})}catch(e){}
/* ---- Montagem sem travar a tela ----
   O que é pesado (canvas do viés, relevo do matelassê, texturas do paetê) NÃO roda no montar(): vai para uma fila que só anda com a carta já aberta (ou depois de 3 s sem abrir, a qualquer nível, inclusive no econômico:
   fichário, revelação no modo leve e grade "todas" não passam pela abertura). Cada item da fila só anda se a carta dele estiver "livre" (_livre); se nenhuma estiver, a fila DORME até um aviso (carta abriu, 3 s se passaram, aba voltou a ficar visível) em vez de sondar.
   Os passos têm no máximo ~6 ms (P() cede a vez com setTimeout(0) e, se a carta voltou a abrir no meio da tarefa, espera ela ficar livre). Cada foil entra com fade-in (.en), um de cada vez (vez()), para não somar rasterização de várias camadas no mesmo quadro.
   MotorCostura.marcas guarda o custo de cada etapa: {n, d} = trecho síncrono; {n, passo, cpu} = tarefa da fila (passo = maior trecho sem ceder, cpu = soma); {n:"erro=<foil>", erro} = a tarefa falhou (ex.: canvas contaminado). No máximo 200 marcas / measures */
const MARCAS=[],cede=()=>new Promise(r=>setTimeout(r,0));let NM=0;
const poeMarca=o=>{if(MARCAS.length<200)MARCAS.push(o)},mede=(n,ini,dur)=>{if(NM<200){NM++;try{performance.measure("costura:"+n,{start:ini,duration:dur})}catch(e){}}};
const marca=(n,t0)=>{const d=performance.now()-t0;poeMarca({n,d:+d.toFixed(1)});mede(n,t0,d)};
let ACORDA=null;const acordaFila=()=>{const f=ACORDA;ACORDA=null;if(f)f()};
const livreDe=(c,lv)=>!c.isConnected||!!((lv||c._livre)&&(lv||c._livre)()),aguarda=async(c,lv)=>{while(!livreDe(c,lv))await new Promise(r=>{const f=ACORDA;ACORDA=()=>{if(f)f();r()}})}; // dorme até um aviso (acordaFila)
document.addEventListener("visibilitychange",acordaFila);
const novoPasso=(n,c,lv)=>{let t0=performance.now(),mx=0,soma=0;const f=async()=>{const d=performance.now()-t0;if(d>6){if(d>mx)mx=d;soma+=d;await cede();if(!c.isConnected)throw ABORTA;if(!livreDe(c,lv))await aguarda(c,lv);if(!c.isConnected)throw ABORTA;t0=performance.now()}};
 f.fora=async pr=>{const d=performance.now()-t0;if(d>mx)mx=d;soma+=d;try{return await pr}finally{t0=performance.now()}}; // espera de algo assíncrono (decode, toBlob): não conta como tempo de thread
 f.fim=()=>{const d=performance.now()-t0;if(d>mx)mx=d;soma+=d;poeMarca({n,passo:+mx.toFixed(1),cpu:+soma.toFixed(1)});mede(n,performance.now()-soma,soma)};return f};
const ABORTA={abortada:true},FILA=[];let rodando=false;
function agenda(c,n,tarefa,topo,livre){const it={c,n,tarefa,livre};if(topo)FILA.unshift(it);else FILA.push(it);if(!rodando){rodando=true;setTimeout(rodaFila,0)}}
async function rodaFila(){for(;;){
  let i=FILA.findIndex(it=>!it.c.isConnected||livreDe(it.c,it.livre)); // o primeiro livre; a carta que ainda não pode não trava as outras
  if(i<0){if(!FILA.length)break;await new Promise(r=>{ACORDA=r});continue}
  const it=FILA.splice(i,1)[0];if(!it.c.isConnected)continue;
  const P=novoPasso(it.n,it.c,it.livre);try{await it.tarefa(P);P.fim()}catch(e){if(e===ABORTA)continue;poeMarca({n:"erro="+it.n,erro:String(e&&(e.name||e.message)||e).slice(0,60)})}await cede()}
 rodando=false}
// fade-in em sequência: um foil novo só começa a aparecer ~450 ms depois do anterior (várias camadas grandes aparecendo juntas somam rasterização e travam um quadro numa GPU integrada)
let VEZ=0;const vez=()=>{const a=performance.now(),q2=Math.max(a,VEZ);VEZ=q2+450;return q2>a?dorme(q2-a):Promise.resolve()};
// PNG codificado fora da thread principal (toBlob) e lido como data: URL (a CSP do app só deixa data:); 5 s no máximo, para a fila nunca ficar presa
const urlDe=cv=>Promise.race([new Promise(ok=>cv.toBlob(b=>{if(!b)return ok("");const f=new FileReader();f.onload=()=>ok(f.result);f.onerror=()=>ok("");f.readAsDataURL(b)},"image/png")),dorme(5000).then(()=>"")]);
// a página do app proíbe estilo escrito no HTML (Content-Security-Policy): o molde o escreve em data-e e ele entra pelo CSSOM, que a política permite
const desenhar=(e,html)=>{e.innerHTML=html.replaceAll(' style="',' data-e="');for(const x of e.querySelectorAll("[data-e]")){x.style.cssText=x.dataset.e;x.removeAttribute("data-e")}};
const ESTE=(document.currentScript||{}).src||"",FOLHA=/\.js(\?.*)?$/.test(ESTE)?ESTE.replace(/\.js(\?.*)?$/,".css"):"";
const PALETAS={ // a, b = tecido claro e escuro; linha = pesponto; forro = orelha e cantos
 aveia:{a:"#c3bbb4",b:"#9d948d",linha:"#fffaf0",forro:"#8f857f"},mostarda:{a:"#d3a144",b:"#9c6f22",linha:"#fff3d2",forro:"#2f6f7a"},petroleo:{a:"#2f6f7a",b:"#1d4a55",linha:"#ffe2a6",forro:"#e0a03c"},
 indigo:{a:"#4a5cab",b:"#26316a",linha:"#ffe2a6",forro:"#e0a03c"},ametista:{a:"#51398c",b:"#2a1c52",linha:"#ffd9a0",forro:"#f0be5c"},noite:{a:"#26387a",b:"#101a42",linha:"#ffd36e",forro:"#79dcc8"},
 terracota:{a:"#a8553a",b:"#6b2f22",linha:"#ffe3bd",forro:"#f0be5c"},musgo:{a:"#5c7a4e",b:"#35492f",linha:"#f6edc9",forro:"#d9a441"}};
const listra=(g1,c,w,p)=>`repeating-linear-gradient(${g1}deg,${c} 0 ${w}cqw,transparent ${w}cqw ${p}cqw)`;
const TECIDOS={
 moletom:p=>`radial-gradient(ellipse at 50% 20%,rgba(255,255,255,.26) 0 32%,transparent 36%) 0 0/2.4cqw 1.8cqw,${p.a}`,
 la:p=>`radial-gradient(ellipse at 25% 50%,rgba(255,255,255,.28) 0 24%,transparent 30%) 0 0/3.6cqw 2.6cqw,radial-gradient(ellipse at 75% 50%,rgba(0,0,0,.2) 0 24%,transparent 30%) 0 0/3.6cqw 2.6cqw,${p.a}`,
 flanela:p=>[listra(0,"rgba(240,190,92,.85)",.45,6),listra(90,"rgba(240,190,92,.85)",.45,6),listra(0,"rgba(10,22,40,.5)",3,6),listra(90,"rgba(10,22,40,.5)",3,6),p.a].join(","),
 jeans:p=>[listra(45,"rgba(255,255,255,.13)",.3,.9),listra(90,"rgba(0,0,0,.14)",.25,.7),`linear-gradient(160deg,${p.a},${p.b})`].join(","),
 cetim:p=>`linear-gradient(120deg,${p.b},${p.a} 45%,${p.b})`,
 // acetinado noturno do acabamento Prisma: duas dobras de luz, para não confundir com o cetim liso
 acetinado:p=>[listra(115,"rgba(255,255,255,.07)",.35,1.1),`linear-gradient(135deg,${p.b},${p.a} 24%,${p.b} 48%,${p.a} 72%,${p.b})`].join(",")};
const MOTIVOS={
 gato:(c,o)=>`<path d="M-34 30C-46 8-42-18-38-40L-16-26Q0-31 16-26L38-40C42-18 46 8 34 30Q18 43 0 43T-34 30Z" fill="${c}"/><g fill="${o}"><circle cx="-16" cy="4" r="5"/><circle cx="16" cy="4" r="5"/></g><path d="M-8 16q4 7 8 0q4 7 8 0" fill="none" stroke="${o}" stroke-width="3.5" stroke-linecap="round"/>`,
 estrela:c=>`<path d="M0-30Q4-4 30 0Q4 4 0 30Q-4 4-30 0Q-4-4 0-30Z" fill="${c}"/>`,
 controle:c=>`<path d="M-30-18H30C46-18 50 26 36 26 26 26 22 12 12 12H-12C-22 12-26 26-36 26-50 26-46-18-30-18Z" fill="${c}"/>`,
 lua:c=>`<path d="M12-32A32 32 0 1 0 32 16 27 27 0 0 1 12-32Z" fill="${c}"/>`,
 pata:c=>`<g fill="${c}"><ellipse cy="14" rx="23" ry="18"/><circle cx="-26" cy="-9" r="9"/><circle cx="-9" cy="-23" r="10"/><circle cx="10" cy="-23" r="10"/><circle cx="27" cy="-9" r="9"/></g>`,
 trofeu:c=>`<path d="M-20-32H20V-24H33C33-6 25 2 13 5 9 11 5 13 5 20H16V30H-16V20H-5C-5 13-9 11-13 5-25 2-33-6-33-24H-20ZM-20-16H-25Q-24-7-17-4ZM20-16H25Q24-7 17-4Z" fill="${c}" fill-rule="evenodd"/>`,
 nuvem:c=>`<path d="M-30 20A15 15 0 0 1-27-9 20 20 0 0 1 10-17 17 17 0 0 1 32 20Z" fill="${c}"/>`};
const mot=(n,c,o="#2b2744")=>(MOTIVOS[n]||MOTIVOS.estrela)(c,o);
const estampa=(l,cs,o)=>url(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 300 300">${[[75,75,-8,.85],[225,75,0,.6],[75,225,0,.6],[225,225,8,.8]].map(([x,y,r,s],i)=>`<g transform="translate(${x} ${y}) rotate(${r}) scale(${s})">${mot(l[i%l.length],cs[i%cs.length],o)}</g>`).join("")}</svg>`);
// contornos que a constelação costura em volta da carta (fração da carta)
const FORMAS={gato:[[-.062,.543],[-.07,.271],[.06,.029],[.135,-.107],[.345,-.027],[.655,-.027],[.865,-.107],[.94,.029],[1.07,.271],[1.062,.543]],coroa:[[-.06,.5],[-.065,.24],[.02,-.03],[.14,-.085],[.28,-.022],[.5,-.115],[.72,-.022],[.86,-.085],[.98,-.03],[1.065,.24],[1.06,.5]]};
const RECEITAS={
 comum:{tecido:"moletom",paleta:"aveia",aura:"timida",costura:"reto",abertura:"linha"},
 incomum:{tecido:"flanela",paleta:"petroleo",aura:"orelhas",cantos:true,foil:["fio"],costura:"duplo",acabamento:{moldura:{tipo:"moire",forca:.55}},abertura:"linha"},
 rara:{tecido:"cetim",paleta:"indigo",aura:"orelhas",foil:["fio","cetim","jacquard"],patches:["pata","gato"],costura:"zigue",acabamento:{moldura:"moire",mumu:"vies"},abertura:"linha"},
 ultrarara:{tecido:"cetim",paleta:"ametista",aura:"orelhas",foil:["cetim","jacquard"],orelhas:true,patches:[null,null,"gato"],momento:{tipo:"luz-apaga"},costura:"caseado",acabamento:{moldura:"moire",mumu:"vies",frente:"paete",selos:"matelasse"},abertura:"luz"},
 unica:{tecido:"cetim",paleta:"noite",aura:"silhueta",cantos:true,foil:["cetim","jacquard"],bordado:true,momento:{tipo:"constelacao",forma:"gato"},costura:"magico",acabamento:{moldura:"tingido",fundo:"moire",mumu:"vies",frente:"paete",selos:"matelasse"},abertura:"constelacao"}};
const INFO={comum:["Comum","◆"],incomum:["Incomum","◆◆"],rara:["Rara","◆◆◆"],ultrarara:["Ultrarara","★★"],unica:["Única","♛"]};
const full=(x,c="",st="")=>`<div class="${c}" style="pointer-events:none;${st}"><svg viewBox="0 0 1000 1400">${x}</svg></div>`;
const orelhas=(f,d,c)=>["e","d"].map((k,i)=>`<g class="ore ${k}"><g ${i?'transform="translate(1000 0) scale(-1 1)"':""}><path d="M95 60C90-40 110-130 150-158 215-130 310-50 350 50Z" fill="${f}" ${d?'stroke="rgba(10,5,30,.65)" stroke-width="9"':""}/>${d?`<path d="M145 45C142-20 150-75 166-98 210-72 260-20 285 40Z" fill="${d}"/><path d="M116 50C114-35 128-112 155-136 205-110 285-45 320 42" fill="none" stroke="${c}" stroke-width="7" stroke-dasharray="20 13" stroke-linecap="round"/>`:""}</g></g>`).join("");
const patch=(x,y,r,b,i)=>`<g transform="translate(${x} ${y}) rotate(${r})"><circle r="78" cy="9" fill="rgba(10,5,28,.5)"/><circle r="78" fill="${b}"/><circle r="66" fill="none" stroke="#fff3dc" stroke-width="6" stroke-dasharray="15 10"/><g transform="scale(.95)">${i}</g></g>`,
// relevo do selo: elemento HTML próprio (composto à parte). Dentro do SVG da costura, mudar a opacidade a cada quadro repintaria a costura inteira
selo=(x,y)=>`<div class="sel mm" style="left:${x/10}cqw;top:${y/10}cqw">${lvHtml()}</div>`;
const nuvem=(d,c,l)=>`<path d="${d}" fill="rgba(5,8,30,.45)" transform="translate(0 -9)"/><path d="${d}" fill="${c}"/><path d="${d}" fill="none" stroke="${l}" stroke-width="6" stroke-dasharray="20 13" stroke-linecap="round" transform="translate(0 20)"/>`;
const NUV_T="M-80 1500V1010Q10 900 120 960 190 850 320 930 420 860 520 950 640 850 750 940 860 860 960 950 1060 920 1080 1000V1500Z",NUV_F="M-80 1500V1235Q0 1150 95 1200 175 1150 240 1240 330 1235 350 1330 500 1300 650 1330 670 1235 760 1240 825 1150 905 1200 1000 1150 1080 1235V1500Z";
/* ---- Costuras por raridade ----
   O ponto vem da receita (ou de "costura" no JSON da carta). Todos se desenham sobre o mesmo retângulo arredondado da moldura (viewBox 1000x1400),
   amostrado uma vez em pontos com posição, tangente e normal para fora. */
const RX=25,RY=25,RW=950,RH=1350,RR=42,PA=RW-2*RR,PB=RH-2*RR,PQ=RR*Math.PI/2,PERIM=2*PA+2*PB+4*PQ,f1=v=>(+v).toFixed(1),CW=500,CH=700;
const arco=(cx,cy,a0)=>u=>{const a=a0+u*Math.PI/2;return[cx+RR*Math.cos(a),cy+RR*Math.sin(a),-Math.sin(a),Math.cos(a)]};
// sentido horário a partir do topo; cada peça devolve [x,y,tx,ty] para u em 0..1
const PECAS=[[PA,u=>[RX+RR+u*PA,RY,1,0]],[PQ,arco(RX+RW-RR,RY+RR,-Math.PI/2)],[PB,u=>[RX+RW,RY+RR+u*PB,0,1]],[PQ,arco(RX+RW-RR,RY+RH-RR,0)],[PA,u=>[RX+RW-RR-u*PA,RY+RH,-1,0]],[PQ,arco(RX+RR,RY+RH-RR,Math.PI/2)],[PB,u=>[RX,RY+RH-RR-u*PB,0,-1]],[PQ,arco(RX+RR,RY+RR,Math.PI)]];
const em=s=>{s=(s%PERIM+PERIM)%PERIM;for(const[l,f]of PECAS){if(s<=l)return f(s/l);s-=l}return PECAS[0][1](0)};
const TRILHAS={},trilha=n=>TRILHAS[n]||(TRILHAS[n]=Array.from({length:n},(_,i)=>{const[x,y,tx,ty]=em(i*PERIM/n);return{x,y,tx,ty,nx:ty,ny:-tx,f:i/n}}));
// o mesmo retângulo como caminho (começa no topo, sentido horário); o = deslocamento para fora
const dRet=(o=0)=>{const x=RX-o,y=RY-o,w=RW+2*o,h=RH+2*o,r=Math.max(1,RR+o);return`M${x+r} ${y}H${x+w-r}A${r} ${r} 0 0 1 ${x+w} ${y+r}V${y+h-r}A${r} ${r} 0 0 1 ${x+w-r} ${y+h}H${x+r}A${r} ${r} 0 0 1 ${x} ${y+h-r}V${y+r}A${r} ${r} 0 0 1 ${x+r} ${y}Z`};
const SOMB="rgba(10,5,30,.5)";
/* Faixas: a parte reativa da costura (pernas do caseado, fio do mágico) vive em 4 elementos HTML, um por lado da moldura, cada um com um svg do seu trecho (viewBox com as coordenadas da carta).
   Mover o elemento (transform) e esmaecê-lo (opacity) não repinta o svg: por quadro só muda transform/opacity. t, r, b, l = topo, direita, base, esquerda */
const LADOS={t:["0 0 1000 140","left:0;top:0;width:100%;height:10%"],r:["860 0 140 1400","left:86%;top:0;width:14%;height:100%"],b:["0 1260 1000 140","left:0;top:90%;width:100%;height:10%"],l:["0 0 140 1400","left:0;top:0;width:14%;height:100%"]};
const ladoDe=p=>Math.abs(p.nx)>Math.abs(p.ny)?p.nx>0?"r":"l":p.ny<0?"t":"b";
const faixa=(s,cls,x)=>`<div class="sd s-${s} ${cls}" style="${LADOS[s][1]}"><svg viewBox="${LADOS[s][0]}" preserveAspectRatio="none">${x}</svg></div>`;
// cada ponto devolve {defs, corpo (o que a abertura revela), mascara (o que o foil "fio" segue), agulha?}; vivo = a face da frente (reage à luz)
const PONTOS={
 // comum: pesponto de algodão, fosco: um traço mais escuro e fino por dentro dá a fibra
 reto:P=>{const a='fill="none" stroke-dasharray="26 14" stroke-linecap="round"',d=dRet();return{corpo:`<path d="${d}" ${a} stroke="${SOMB}" stroke-width="10" transform="translate(0 5)"/><path d="${d}" ${a} stroke="${P.linha}" stroke-width="10"/><path d="${d}" ${a} stroke="rgba(52,34,16,.38)" stroke-width="2.6"/>`,mascara:`<path d="${d}" ${a} stroke="#000" stroke-width="13"/>`}},
 // incomum: duas fileiras de linha mercerizada; o brilho leve é um gradiente branco parado por cima da cor
 duplo:(P,u)=>{const a='fill="none" stroke-dasharray="24 13" stroke-linecap="round"',ds=[dRet(7),dRet(-7)];
  return{defs:`<linearGradient id="${u}g" gradientUnits="userSpaceOnUse" x1="0" y1="0" x2="1000" y2="1400"><stop offset="0" stop-color="#fff" stop-opacity="0"/><stop offset=".28" stop-color="#fff" stop-opacity=".75"/><stop offset=".5" stop-color="#fff" stop-opacity="0"/><stop offset=".76" stop-color="#fff" stop-opacity=".6"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></linearGradient>`,
  corpo:ds.map(d=>`<path d="${d}" ${a} stroke="${SOMB}" stroke-width="7.5" transform="translate(0 5)"/><path d="${d}" ${a} stroke="${P.linha}" stroke-width="7.5"/><path d="${d}" ${a} stroke="url(#${u}g)" stroke-width="7.5"/>`).join(""),
  mascara:ds.map(d=>`<path d="${d}" ${a} stroke="#000" stroke-width="12"/>`).join("")}},
 // rara: zigue-zague de cetim; um reflexo branco (mesmo caminho, traço curto e vazio longo) corre pela linha com a inclinação
 zigue:(P,u,vivo)=>{const N=2*Math.round(PERIM/44),d="M"+trilha(N).map((p,i)=>{const s=i%2?-9:9;return f1(p.x+p.nx*s)+" "+f1(p.y+p.ny*s)}).join("L")+"Z",a='fill="none" stroke-linejoin="round" stroke-linecap="round"';
  return{corpo:`<path d="${d}" ${a} stroke="${SOMB}" stroke-width="7" transform="translate(0 5)"/><path d="${d}" ${a} stroke="${P.linha}" stroke-width="6.5"/><path d="${d}" ${a} stroke="rgba(255,255,255,.4)" stroke-width="2" transform="translate(0 -1.3)"/>`,mascara:`<path d="${d}" ${a} stroke="#000" stroke-width="13"/>`,
  // o reflexo vive num svg só dele (3 versões do mesmo caminho em fases diferentes) e a inclinação só troca a opacidade entre elas
  lados:vivo?full(`<g class="cm" data-mk="${u}m">${[["r0",0],["rm",.32],["rp",-.32]].map(([k,o])=>`<path class="rf ${k}" d="${d}" pathLength="1" ${a} stroke="#fff" stroke-width="4.5" stroke-dasharray=".03 .22" stroke-dashoffset="${o}"/>`).join("")}</g>`,"cos"):""}},

 // ultrarara: ponto caseado (blanket stitch, o de borda de feltro): linha rente à borda externa e pernas perpendiculares a cada ~30, apontando para dentro (~22).
 // Fio fosco de P.linha com hachura diagonal fina. Reação: cada perna inclina em volta do pé (até ~18 graus) para o lado da inclinação, como grama ao vento, e brilha do lado que pende
 caseado:(P,u,vivo)=>{const N=Math.round(PERIM/30),T=trilha(N),d=dRet(),a='fill="none" stroke-linecap="round"',pernas=T.map(p=>`M${f1(p.x)} ${f1(p.y)}L${f1(p.x-p.nx*22)} ${f1(p.y-p.ny*22)}`).join(""),
  corpoP=p=>`<path d="M0 0H22" ${a} stroke="${P.linha}" stroke-width="6"/><path d="M0 0H22" ${a} stroke="url(#${u}h)" stroke-width="6"/>`,
  perna=(p,x)=>`<g transform="translate(${f1(p.x)} ${f1(p.y)}) rotate(${f1(Math.atan2(-p.ny,-p.nx)*180/Math.PI)})">${x}</g>`;
  return{defs:`<pattern id="${u}h" patternUnits="userSpaceOnUse" width="3.4" height="3.4" patternTransform="rotate(40)"><rect width="1.2" height="3.4" fill="rgba(50,32,16,.3)"/></pattern>`,
  corpo:`<path d="${d}${pernas}" ${a} stroke="${SOMB}" stroke-width="6.5" transform="translate(0 3)"/><path d="${d}" ${a} stroke="${P.linha}" stroke-width="6"/><path d="${d}" ${a} stroke="url(#${u}h)" stroke-width="6"/>`+(vivo?"":T.map(p=>perna(p,corpoP(p))).join("")),
  // frente: as pernas ficam em 4 faixas (uma por lado), cada uma num elemento HTML que inclina por UM skew em volta da linha da borda; o brilho do lado que pende é a opacidade da faixa de brilhos
  lados:vivo?["t","r","b","l"].map(s=>{const L=T.filter(p=>ladoDe(p)==s),cm=g=>`<g class="cm" data-mk="${u}m">${g}</g>`;return faixa(s,"cs",cm(L.map(p=>perna(p,corpoP(p))).join("")))+faixa(s,"cg",cm(L.map(p=>perna(p,`<path d="M2 -1.2H20" ${a} stroke="#fff" stroke-width="1.6"/>`)).join("")))}).join(""):"",
  mascara:`<path d="${d}${pernas}" ${a} stroke="#000" stroke-width="10"/>`}},
 // única: ponto MÁGICO. Base = alinhavo entrelaçado (pontos curtos de P.linha); por eles passa um segundo fio iridescente que entra e sai em ondas (meia onda por ponto, sinal alternado).
 // Sem agulha: a onda de calor corre sozinha no sentido da inclinação (JS, array de calor), o lado que pende LEVITA (translate pela normal, sombra afasta e cresce, brilha mais) e soltam partículas
 magico:(P,u,vivo)=>{const N=126,Pt=PERIM/N,a='fill="none" stroke-linecap="round" stroke-linejoin="round"',d=dRet(),base=`stroke-dasharray="22 ${f1(Pt-22)}" stroke-dashoffset="11"`,
  seg=Array.from({length:N},(_,i)=>{const sg=i%2?-1:1,pts=[];for(let k=0;k<=6;k++){const s=k/6,[x,y,tx,ty]=em((i+s)*Pt),o=sg*9*Math.sin(Math.PI*s);pts.push(f1(x+ty*o)+" "+f1(y-tx*o))}return"M"+pts.join("L")});
  return{corpo:`<path d="${d}" ${a} ${base} stroke="${SOMB}" stroke-width="7" transform="translate(0 4)"/><path d="${d}" ${a} ${base} stroke="${P.linha}" stroke-width="6"/><path d="${d}" ${a} ${base} stroke="rgba(52,34,16,.35)" stroke-width="2"/>`+(vivo?"":seg.map((s,i)=>`<g class="pn" style="--c:${Math.round(i/N*720)%360}"><path class="pa" d="${s}"/></g>`).join("")),
  // frente: o fio sai em 2 faixas por lado (sombra e fio), que levitam por translate pela normal do lado; o brilho que corre é UM facho cônico que gira (.mgh); poucas partículas HTML
  lados:vivo?(()=>{const por={t:[],r:[],b:[],l:[]};seg.forEach((s,i)=>{const[,,tx,ty]=em((i+.5)*Pt);por[ladoDe({nx:ty,ny:-tx})].push([s,Math.round(i/N*720)%360])});
   const cm=g=>`<g class="cm" data-mk="${u}m">${g}</g>`,S=Object.keys(por);
   return S.map(s=>faixa(s,"ms",cm(por[s].map(([p])=>`<path class="ps" d="${p}"/>`).join("")))).join("")+S.map(s=>faixa(s,"mf",cm(por[s].map(([p,c])=>`<g class="pn" style="--c:${c}"><path class="pg" d="${p}"/><path class="pa" d="${p}"/></g>`).join("")))).join("")
   +`<div class="mgh"><div class="in"><div class="pic"><svg viewBox="0 0 1000 1400">${seg.map((s,i)=>{const c=Math.round(i/N*720)%360;return`<path d="${s}" fill="none" stroke="hsl(${c},100%,72%)" stroke-width="12" stroke-linecap="round" opacity=".5"/><path d="${s}" fill="none" stroke="hsl(${(c+160)%360},100%,78%)" stroke-width="5" stroke-linecap="round"/>`}).join("")}</svg></div></div></div><div class="mgp">${Array.from({length:8},()=>'<i class="pq"></i>').join("")}</div>`})():"",
  mascara:`<path d="${d}" ${a} ${base} stroke="#000" stroke-width="11"/><path d="${seg.join("")}" ${a} stroke="#000" stroke-width="11"/>`}}};
/* ponto do acabamento Estelar: o desenho do fio mágico (alinhavo + fio iridescente em ondas), mas parado e em poucos caminhos (um por faixa de cor), sem facho, partículas nem laço por quadro */
PONTOS.estelar=P=>{const N=126,Pt=PERIM/N,a='fill="none" stroke-linecap="round" stroke-linejoin="round"',d=dRet(9),base=`stroke-dasharray="22 ${f1(Pt-22)}" stroke-dashoffset="11"`,faixas=["","",""],CORES=["#ffd36e","#e3b3ff","#9fd4ff"]; // ouro, lilás e azul de céu: a noite, não o arco-íris do Prisma
 for(let i=0;i<N;i++){const sg=i%2?-1:1,pts=[];for(let k=0;k<=6;k++){const s=k/6,[x,y,tx,ty]=em((i+s)*Pt),o=9+sg*7*Math.sin(Math.PI*s);pts.push(f1(x+ty*o)+" "+f1(y-tx*o))}faixas[Math.floor(i/N*21)%3]+="M"+pts.join("L")}
 const todas=faixas.join("");
 return{corpo:`<path d="${d}" ${a} ${base} stroke="${SOMB}" stroke-width="7" transform="translate(0 4)"/><path d="${d}" ${a} ${base} stroke="${P.linha}" stroke-width="6"/>`+faixas.map((c,i)=>`<path d="${c}" ${a} stroke="${CORES[i]}" stroke-width="5.5"/>`).join(""),
  mascara:`<path d="${d}" ${a} ${base} stroke="#000" stroke-width="11"/><path d="${todas}" ${a} stroke="#000" stroke-width="11"/>`}};
const MASC={},pespM=p=>MASC[p]||(MASC[p]=url(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 1400">${PONTOS[p](PALETAS.indigo,"m",false).mascara}</svg>`)+" 0 0/100% 100%");
// u = prefixo dos ids (único por carta e face). A máscara .ln revela o ponto na abertura sem mexer no dasharray, que é o próprio ponto
const costura=(P,p,u,vivo)=>{const f=PONTOS[p](P,u,vivo);return{svg:`<defs>${f.defs||""}${vivo?`<mask id="${u}m" maskUnits="userSpaceOnUse" x="-150" y="-150" width="1300" height="1700"><path class="ln" d="${dRet()}" pathLength="1" fill="none" stroke="#fff" stroke-width="64" stroke-dasharray="1 2"/></mask>`:""}</defs><g class="cm" data-mk="${u}m">${f.corpo}</g>`,lados:f.lados||""}};
/* ---- Foils por camada ----
   "foil":"tipo" ou {"tipo":..., ...opções} na camada. O overlay mora dentro da .cam, acima da arte, recortado pelo alfa da própria camada (--m).
   O que precisa de canvas (contorno, pontinhos, tricô, mapa de altura) é feito uma vez e guardado: a carta só aponta para o resultado. */
const normFoil=f=>!f?null:typeof f=="string"?{tipo:f}:f,lista=f=>!f?[]:(Array.isArray(f)?f:[f]).map(normFoil).filter(Boolean),opaca=c=>c.opaca??/(^|\/)fundo(\.|$)/.test(c.arq);
/* Por quadro só mudam transform e opacity: cada foil é um contêiner de máscara ESTÁTICA (.fo) com filhos (.fb) maiores que se movem por transform, ou com opacidades trocadas.
   Nada de gradiente, background-position, máscara ou filtro mudando a cada quadro (PC fraco, vídeo integrado). m = moldura (sempre sem faixa no tingido) */
const overHtml=(t,m)=>({vies:'<div class="fo f-vi"><i class="fb rb"></i><i class="fb rf"></i></div><div class="fo f-vs"></div>',
 tingido:`<div class="fo f-ti${m?"":" fx"}"><i class="fb"></i></div>`,
 moire:'<div class="fo f-ml"><i class="fb m1"></i><i class="fb m2"></i></div><div class="fo f-ml f-mb fx"><i class="fb"></i></div>',
 paete:`<div class="fo f-pa">${[0,1,2,3].map(n=>`<i class="fb g${n}"></i>`).join("")}</div>`,
 textura:'<div class="fo f-tx"><i class="fb t0"></i><i class="fb t1"></i><i class="fb t2"></i></div>',
 irid:'<div class="fo f-ir"><i class="fb"></i></div>'}[t]||"");
// matelassê: a luz já vem pré-calculada em 5 versões (centro, leste, oeste, norte, sul); a inclinação só mistura a opacidade delas
const LVS=["c","e","w","n","s"],lvHtml=()=>LVS.map(k=>`<i class="fb lv l-${k}"></i>`).join("");
/* Opções que só mudam a montagem de um foil (nada disto roda por quadro):
   tingido com "giro" ([graus por px, por py], ou um número para os dois): em vez da aquarela numa faixa, a cor gira na área inteira em volta de "centro" (mistura color: troca o matiz e guarda a luz da pintura; fraca parada, forte ao inclinar).
   O filho é um quadrado centrado em "centro" com lado = 2x a distância ao canto mais longe da camada (1 x 1,4): cobre a camada em qualquer ângulo, sem pintar mais do que precisa. Só em camada; na moldura vale o tecido tingido de sempre */
const ponto=p=>Array.isArray(p)&&p.length>1&&p.every(Number.isFinite)?[lim(p[0],0,1),lim(p[1],0,1)]:[.5,.5];
function gira(o,f,pp,ar){const[x,y]=ponto(f.centro),g=(Array.isArray(f.giro)?f.giro:[f.giro,f.giro]).map(v=>Number.isFinite(v)?v:0),R=Math.hypot(Math.max(x,1-x),Math.max(y,1-y)*1.4),p=v=>(v*100).toFixed(2)+"%";
 o.classList.replace("fx","f-gi");q(".fb",o).style.cssText=`left:${p(x-R)};top:${p(y-R/1.4)};width:${p(2*R)};height:${p(2*R/1.4)};--gx:${g[0]??0};--gy:${g[1]??0};`;
 o.style.setProperty("--kf",f.forca??1);o.style.setProperty("--pp",pp);o.style.setProperty("--ar",ar)} // força, poupa e area são só deste foil: as da camada são as do último foil da lista, e aqui a cor cairia no rosto
/* moiré com "centro" ([x, y] da camada) e "largura" (passo dos anéis, em cqw): troca o gradiente dos dois jogos de anéis (.m1 e .m2), que continua estático. Sem "largura" são os anéis finos de sempre, só com outro centro; com ela, anéis largos e mais claros, para acompanhar riscos pintados.
   d = quanto cada jogo se afasta do centro (o desencontro é o que faz o moiré); a .fb tem 140% da camada e começa em -20%. A faixa nítida (.f-mb) não muda: ela anda pela carta e não tem centro fixo */
const ANEIS={fino:[{d:[0,-.02],r:[.5,.6,.7,.9],c:["rgba(12,6,34,.55)","rgba(255,255,255,.55)"]},{d:[.02,0],r:[.55,.66,.77,.96],c:["rgba(40,0,50,.45)","rgba(190,230,255,.5)"]}],
 largo:[{d:[-.005,0],r:[1.6,2,2.6,3.4],c:["rgba(12,6,34,.5)","rgba(255,255,255,.9)"]},{d:[.005,.005],r:[1.7,2.1,2.7,3.6],c:["rgba(40,0,50,.45)","rgba(190,255,235,.9)"]}]};
function aneis(o,f){const[x,y]=ponto(f.centro),L=+f.largura>0?lim(+f.largura,.9,20):0,k=L?L/3.4:1,p=v=>((v+.2)/1.4*100).toFixed(2)+"%";
 (L?ANEIS.largo:ANEIS.fino).forEach(({d,r,c},i)=>{const[a,b,e,z]=r.map(v=>(v*k).toFixed(3)+"cqw");q(".m"+(i+1),o).style.background=`repeating-radial-gradient(circle at ${p(x+d[0])} ${p(y+d[1])},transparent 0 ${a},${c[0]} ${a} ${b},${c[1]} ${b} ${e},transparent ${e} ${z})`})}
// cache de resultados de canvas: no máximo 24 chaves (as mais antigas saem) e promessa rejeitada não fica guardada (a próxima carta tenta de novo)
const CACHE=new Map(),unico=(k,f)=>{if(CACHE.has(k)){const v=CACHE.get(k);CACHE.delete(k);CACHE.set(k,v);return v}
 const p=f();CACHE.set(k,p);p.catch(()=>{if(CACHE.get(k)===p)CACHE.delete(k)});while(CACHE.size>24)CACHE.delete(CACHE.keys().next().value);return p};
// canvas SEMPRE em software (willReadFrequently): um canvas acelerado por GPU pagaria uma leitura de volta da placa (dezenas de ms numa GPU integrada) em cada getImageData, drawImage entre canvas e toBlob
// canvas de software enfileira o desenho e só rasteriza na primeira leitura (getImageData/toBlob), tudo de uma vez: sinc() força a rasterização do que já foi pedido, num passo curto, e depois cede a vez
const sinc=async(x,P)=>{x.getImageData(0,0,1,1);await P()};
const tela=(w,h)=>{const c=document.createElement("canvas");c.width=w;c.height=h;return c},ctx=cv=>cv.getContext("2d",{willReadFrequently:true});
// crossOrigin="anonymous": no app a página é about:blank e as camadas vêm de https://insignia.streemu.invalid (outra origem, com Access-Control-Allow-Origin: *); sem isso o canvas fica contaminado e getImageData falha.
// Se a imagem não carrega assim (ex.: file:// na bancada), tenta sem; o canvas contaminado vai falhar quieto na tarefa (marca erro=<foil>) e a carta segue sem o foil. 5 s no máximo
const carrega=u=>unico("i"+u,()=>new Promise((ok,no)=>{const tenta=cors=>{const i=new Image(),t=setTimeout(()=>{i.onload=i.onerror=null;no(new Error("tempo"))},5000);if(cors)i.crossOrigin="anonymous";
  i.onload=()=>{clearTimeout(t);(i.decode?i.decode().catch(()=>{}):Promise.resolve()).then(()=>ok(i))}; // decode() tira a decodificação da thread principal
  i.onerror=()=>{clearTimeout(t);cors?tenta(false):no(new Error("imagem"))};i.src=u};tenta(true)}));
const cobre=(x,i,w,h)=>{const s=Math.max(w/i.naturalWidth,h/i.naturalHeight),a=i.naturalWidth*s,b=i.naturalHeight*s;x.drawImage(i,(w-a)/2,(h-b)/2,a,b)}; // mesmo enquadramento do object-fit:cover da <img>
const rnd=a=>()=>{a|=0;a=a+0x6D2B79F5|0;let t=Math.imul(a^a>>>15,1|a);t=t+Math.imul(t^t>>>7,61|t)^t;return((t^t>>>14)>>>0)/4294967296},hash=s=>{let h=2166136261;for(const c of String(s))h=Math.imul(h^c.charCodeAt(0),16777619);return h>>>0};
// estrelinha de 4 pontas (curvas que passam pelo centro): faísca do viés e brilho da lantejoula
const estrela=(x,X,Y,l)=>{x.beginPath();x.moveTo(X-l,Y);x.quadraticCurveTo(X,Y,X,Y-l);x.quadraticCurveTo(X,Y,X+l,Y);x.quadraticCurveTo(X,Y,X,Y+l);x.quadraticCurveTo(X,Y,X-l,Y);x.fill()};
// viés: só a linha de fora da silhueta (~0,5 cqw, fina e discreta). Dilata o alfa deslocando a camada em 16 direções e 2 distâncias e tira o original; meia resolução basta. Devolve também ~18 microfaíscas sobre a linha
// Resolução 360 px de largura e 8 direções x 2 distâncias (a versão anterior fazia 32 passes em 500 px); cada passo cede a vez (P)
const contorno=(u,P)=>unico("v"+u,async()=>{const W=360,H=504,i=await P.fora(carrega(u)),a=tela(W,H),b=tela(W,H),x=ctx(a),y=ctx(b),r=W*.0056;
 try{const s=Math.max(W/i.naturalWidth,H/i.naturalHeight),sw=W/s,sh=H/s,bm=await P.fora(createImageBitmap(i,(i.naturalWidth-sw)/2,(i.naturalHeight-sh)/2,sw,sh,{resizeWidth:W,resizeHeight:H,resizeQuality:"medium"}));x.drawImage(bm,0,0)}catch(e){cobre(x,i,W,H)} // reduz fora da thread principal; sem createImageBitmap, o caminho de sempre
 await P();
 await sinc(x,P);for(const k of[1,.6]){for(let n=0;n<8;n++){const t=n/8*2*Math.PI;y.drawImage(a,Math.cos(t)*r*k,Math.sin(t)*r*k);if(n&1)await sinc(y,P)}}y.globalCompositeOperation="destination-out";y.drawImage(a,0,0);await sinc(y,P);
 const d=new Uint8Array(W*H*4);for(let by=0;by<H;by+=126){const g=y.getImageData(0,by,W,Math.min(126,H-by)).data;d.set(g,by*W*4);await P()}const s=tela(W,H),z=ctx(s),R=rnd(hash(u.length+u.slice(-24))),e=W/CW;z.fillStyle="#fff";await P.fora(cede());
 for(let n=0,k=0;n<18&&k<4000;k++){const X=R()*W|0,Y=R()*H|0;if(d[(Y*W+X)*4+3]<200)continue;n++;estrela(z,X,Y,(1.6+R()*2.6)*e*1.4)}
 return{ring:await P.fora(urlDe(b)),spk:await P.fora(urlDe(s))}});
// paetê: 8 grupos de ângulo (cada um pisca numa janela estreita da inclinação) + 1 textura fraca com todas as lantejoulas, que é o repouso.
// Lantejoula = disco plano elíptico com facetas e aro de luz; o grupo aceso ganha bloom e estrela. Poucas (36 por grupo), para não ler como chuvisco
const lant=(x,X,Y,rx,ry,rot,h,flash)=>{x.save();x.translate(X,Y);x.rotate(rot);
 if(flash){const g=x.createRadialGradient(0,0,0,0,0,rx*5);g.addColorStop(0,"rgba(255,255,255,.7)");g.addColorStop(1,"rgba(255,255,255,0)");x.fillStyle=g;x.fillRect(-rx*5,-rx*5,rx*10,rx*10)}
 x.fillStyle=`hsl(${h} 70% 80%)`;x.beginPath();x.ellipse(0,0,rx,ry,0,0,6.2832);x.fill();x.strokeStyle="rgba(255,255,255,.95)";x.lineWidth=.7;x.stroke();
 x.fillStyle="rgba(255,255,255,.9)";x.beginPath();x.ellipse(-rx*.22,-ry*.2,rx*.42,ry*.38,0,0,6.2832);x.fill();x.restore();if(flash){x.fillStyle="#fff";estrela(x,X,Y,rx*3)}};
// Os 8 grupos de ângulo viraram 4 pares opostos (0/4, 1/5, 2/6, 3/7): uma textura por par. Cada textura é um TILE de 50 x 70 cqw (um quarto da carta) repetido pelo CSS, com 18 lantejoulas (a mesma densidade de antes).
// w x h = pixels do tile (já com o dpr limitado a 1,5). O moiré não usa canvas: são gradientes CSS estáticos que só deslizam por transform
const paeteTex=(s,w,h,P)=>unico(`p${s}|${w}|${h}`,async()=>{const R=rnd(s*7+1),k=w/200,out=[];
 for(let g=0;g<4;g++){const cv=tela(w,h),x=ctx(cv);for(let n=0;n<18;n++){const X=8*k+R()*(w-16*k),Y=8*k+R()*(h-16*k),rx=(1.5+R()*1.3)*k,kk=.55+R()*.3,rot=R()*3.1416,hu=R()<.3?R()*360:40;lant(x,X,Y,rx,rx*kk,rot,hu,true)}await P();out.push(await P.fora(urlDe(cv)))}
 return out});
// matelassê: mapa de altura no alfa = camada borrada (borda estofada) x losangos macios afundados nas costuras, com botão nos cruzamentos. op: true = tecido liso, "c" = disco (selo)
// W x H = pixels do mapa (no tamanho em que aparece na tela, não maior); s = W / tamanho de referência, que escala o espaçamento dos losangos e os borrões. Cada etapa cede a vez (P)
const alturaMat=(u,op,esp,W,H,s,P)=>unico(`h${u}|${op}|${esp}|${W}|${H}`,async()=>{const E=esp*s,k=E/72,a=tela(W,H),x=ctx(a),q2=tela(W,H),y=ctx(q2);
 if(op=="c"){x.filter=`blur(${3*s}px)`;x.beginPath();x.arc(W/2,H/2,W*.46,0,6.2832);x.fill();x.filter="none"}else if(op){x.fillRect(0,0,W,H)}else{x.filter=`blur(${8*s}px)`;cobre(x,await P.fora(carrega(u)),W,H);x.filter="none"}
 await sinc(x,P);y.fillStyle="#fff";y.fillRect(0,0,W,H);y.filter=`blur(${8*k}px)`;y.strokeStyle=y.fillStyle="#000";y.lineWidth=11*k;
 for(let n=-H;n<W+H;n+=E){y.beginPath();y.moveTo(n,0);y.lineTo(n+H,H);y.moveTo(n,H);y.lineTo(n+H,0);y.stroke()}
 await sinc(y,P);y.filter=`blur(${3*k}px)`;for(let i=0;i*E/2<=W+E;i++)for(let j=0;j*E/2<=H+E;j++)if((i+j)%2==0){y.beginPath();y.arc(i*E/2,j*E/2,4.5*k,0,6.2832);y.fill()}
 await sinc(y,P);const da=x.getImageData(0,0,W,H).data;await P();const dq=y.getImageData(0,0,W,H).data,h=new Float32Array(W*H); // devolve só a altura (alfa/255): nada de ler um canvas de volta depois
 for(let i=0;i<h.length;i++){h[i]=da[i*4+3]*(.3+.7*dq[i*4]/255)/255;if(!(i&16383))await P()}
 return h});
// relevo iluminado em canvas (no lugar do filtro de iluminação ao vivo): difuso + especular a partir do mapa de altura (alfa), como o feDiffuseLighting/feSpecularLighting, para 5 posições da luz.
// Cinza ~.5 dentro da forma ("c" = disco do selo, "r" = retângulo), que o CSS mistura em soft-light. Cada versão é um canvas; entre elas, só a opacidade muda
// A normal de cada pixel não depende da luz: calcula-se uma vez (em faixas de linhas, cedendo a vez) e as 5 luzes só fazem o sombreamento
const LUZ=[[.38,.3],[.83,.3],[-.07,.3],[.38,-.1],[.38,.7]];
const luzes=(hk,h,W,H,o,P)=>unico(`lz|${hk}|${W}|${H}|${o.forma}|${o.ss}|${o.kd}|${o.ks}|${o.cor}|${o.alt}`,async()=>{
 const cor=/^#([0-9a-f]{6})$/i.test(o.cor)?[0,2,4].map(i=>parseInt(o.cor.substr(1+i,2),16)/255):[1,.96,.88],cx=W/2,cy=H/2,R2=(W*.4875)**2,out=[],NX=new Float32Array(W*H),NY=new Float32Array(W*H),NZ=new Float32Array(W*H);
 for(let y=0;y<H;y++){if(!(y&7))await P();const ym=y?y-1:y,yp=y<H-1?y+1:y;
  for(let xx=0;xx<W;xx++){const i=y*W+xx,xm=xx?xx-1:xx,xp=xx<W-1?xx+1:xx,
   gx=(h[ym*W+xp]+2*h[y*W+xp]+h[yp*W+xp]-h[ym*W+xm]-2*h[y*W+xm]-h[yp*W+xm])/4,gy=(h[yp*W+xm]+2*h[yp*W+xx]+h[yp*W+xp]-h[ym*W+xm]-2*h[ym*W+xx]-h[ym*W+xp])/4,
   nx=-o.ss*gx,ny=-o.ss*gy,nl=Math.hypot(nx,ny,1);NX[i]=nx/nl;NY[i]=ny/nl;NZ[i]=1/nl}}
 for(const[lx,ly]of LUZ){await P();const cv=tela(W,H),x=ctx(cv),im=x.createImageData(W,H),p=im.data,LX=lx*W,LY=ly*H;
  for(let y=0;y<H;y++){if(!(y&7))await P();
   for(let xx=0;xx<W;xx++){const i=y*W+xx;if(o.forma=="c"&&(xx-cx)**2+(y-cy)**2>R2)continue;
    const nx=NX[i],ny=NY[i],nz=NZ[i],lxv=LX-xx,lyv=LY-y,lzv=o.alt-o.ss*h[i],ll=Math.hypot(lxv,lyv,lzv),Lx=lxv/ll,Ly=lyv/ll,Lz=lzv/ll,
     df=o.kd*Math.max(0,nx*Lx+ny*Ly+nz*Lz),hx=Lx,hy=Ly,hz=Lz+1,hl=Math.hypot(hx,hy,hz),sp=o.ks*Math.pow(Math.max(0,(nx*hx+ny*hy+nz*hz)/hl),16),v=df+.7*sp;
    p[i*4]=lim(v*cor[0],0,1)*255;p[i*4+1]=lim(v*cor[1],0,1)*255;p[i*4+2]=lim(v*cor[2],0,1)*255;p[i*4+3]=255}}
  x.putImageData(im,0,0);await P();out.push(await P.fora(urlDe(cv)))}
 return out});
// fio mágico da única: vive no rAF do motor (quadro). Um pulso de calor corre pela borda para onde a carta está inclinada (esquenta os pontos, que esfriam devagar) e solta partículas; parada, assenta
// Agora: UM facho cônico estático (.mgh) que GIRA por transform para onde a carta está inclinada (o JS só calcula o ângulo, com giro limitado para não pular) e poucas partículas HTML (só transform e opacity, só no nível completo)
function fio(c){const h=q(".frente .mgh",c);if(!h)return null;
 const pt=[...c.querySelectorAll(".frente .pq")].map(el=>({el,l:0,x:0,y:0,vx:0,vy:0}));let rot=0;
 return{quadro(x,y,part){const d=Math.hypot(x,y);let mexe=false;
  if(d>.08){const a=Math.atan2(y,x),alvo=a*180/Math.PI+90;let df=alvo-rot;df-=360*Math.round(df/360);
   if(Math.abs(df)>.4){rot+=lim(df*.25,-14,14);h.style.setProperty("--rot",f1(rot)+"deg");mexe=true;
    if(part&&Math.random()<.45){const o=pt.find(o=>o.l<=0);if(o){const dx=Math.cos(a),dy=Math.sin(a),t=Math.min(475/Math.max(Math.abs(dx),1e-6),675/Math.max(Math.abs(dy),1e-6));o.l=1;o.x=500+dx*t;o.y=700+dy*t;o.vx=dx*(.4+Math.random()*1.1)+(Math.random()-.5)*.8;o.vy=dy*(.4+Math.random()*1.1)+(Math.random()-.5)*.8-.2;o.el.style.background=`hsl(${Math.round((a/Math.PI+1)*360)%360},100%,78%)`}}}}
  let at=false;for(const o of pt){if(o.l>0){o.l-=.022;o.x+=o.vx;o.y+=o.vy;o.vx*=.98;o.vy*=.98;o.el.style.transform=`translate(${f1(o.x/10)}cqw,${f1(o.y/10)}cqw)`;o.el.style.opacity=Math.max(0,o.l).toFixed(2);at=true;if(o.l<=0)o.el.style.opacity="0"}}
  return at||mexe}}}
// o que o HTML sozinho não faz: máscara da camada (--m), áreas poupadas (--pp) e limite (--ar), texturas de canvas, luzes do matelassê e o fio mágico. Devolve o que o rAF do motor precisa chamar.
// A moldura (o tecido, .mold) entra como mais um alvo, sempre opaca (sem viés: não há silhueta); selos (.sel, HTML fora do SVG da costura) e etiqueta têm o relevo pré-iluminado próprio
// Tudo o que usa canvas vai para a fila (agenda): a carta aparece e abre antes, e cada foil entra com fade-in (.en) quando fica pronto. Falha ou taint: o foil fica de fora e a carta segue
// o elemento nasce escondido (display:none até ter .en) e já recebe as imagens antes de aparecer: nunca se troca imagem de uma camada que já está composta
const aplicaLuz=(ov,us)=>{if(!us||!us[0]||!us.every(Boolean))throw new Error("sem imagem");ov.querySelectorAll("i.lv").forEach((e,i)=>{e.style.backgroundImage=`url(${us[i]})`});ov.classList.add("en")};
// O tamanho da carta na tela só é lido dentro da tarefa (ler offsetWidth no montar() forçaria o layout da carta inteira antes do primeiro quadro)
const tamanho=c=>({cw:c.offsetWidth||440,sc:Math.min(devicePixelRatio||1,1.5)});
// c._rv conta os relevos desta carta ainda por fazer: relevoPronto (na carta) resolve quando todos acabaram (ou falharam). c._aq = a carta está "aquecendo" (noApp.abrir, escondida): os relevos andam já, sem esperar a abertura nem a vez dos foils (nada aparece ainda), para a ênfase trocar a imagem parada por uma carta COMPLETA, moldura junto com a arte
const relevo=(c,nome,ovs,hk,u,op,esp,bw,bh,fr,mk)=>{const R=c._rv||(c._rv={n:0,pr:null,ok:null});if(!R.n)R.pr=new Promise(r=>{R.ok=r});R.n++;
 agenda(c,nome,async P=>{try{const{cw,sc}=tamanho(c),s=fr(cw,sc),W=Math.round(bw*s),H=Math.round(bh*s),hc=await P.fora(alturaMat(u,op,esp,W,H,s,P)),us=await P.fora(luzes(hk,hc,W,H,mk(s,W),P));if(!c._aq)await P.fora(vez());ovs.forEach(ov=>aplicaLuz(ov,us))}finally{if(!--R.n)R.ok()}},false,()=>!document.hidden&&!!(c._aq||(c._livre&&c._livre())))};
/* Foil "textura": uma imagem de brilhos desenhada à mão (arquivo da própria carta) repetida em 3 camadas de tamanho e profundidade diferentes, que só andam por transform com a inclinação e trocam de opacidade (cintilam).
   Sem canvas e sem luz que segue o mouse. "arquivo" = a textura (PNG/WebP com alfa); "mascara" = arquivo opcional em luminância (branco recebe o foil; sem ele vale o alfa da camada, e camada opaca recebe tudo);
   Na camada "fundo" a máscara não é preciso: a Mumu é outra camada, por cima, e já tapa o foil. Use "mascara" quando o foil fica na mesma camada da arte e precisa de buraco próprio (a luminância só vale na 1ª máscara do contêiner).
   "camadas" = [{tile (fração da largura da carta), desloc [x, y] (fração do tile), opacidade, espelho, mov (cqw de parallax)}]; "forca", "area" e "poupa" como nos outros foils.
   A imagem é pré-carregada (decode fora da thread) na fila do motor e o foil entra com fade-in, um de cada vez, como os de canvas */
const TEX_CAMADAS=[{tile:.8,desloc:[0,0],opacidade:.75,mov:-1.6},{tile:.5,desloc:[.37,.21],opacidade:.85,espelho:true,mov:1},{tile:.32,desloc:[.71,.63],opacidade:.9,espelho:true,mov:2.6}];
function textura(c,el,f,u,op,resolver){const o=q(".f-tx",el);if(!o||!f.arquivo)return;
 const img=resolver(f.arquivo),pd=f.poupa||[],ar=f.area;
 o.style.setProperty("--m",f.mascara?`url("${resolver(f.mascara)}")`:op?"linear-gradient(#000,#000)":`url("${u}")`);
 o.style.setProperty("--pp",pd.length?pd.map(([x,y,w,h])=>`radial-gradient(ellipse ${w*100}% ${h*100}% at ${x*100}% ${y*100}%,rgba(0,0,0,.25) 55%,#000)`).join(","):"linear-gradient(#000,#000)");
 o.style.setProperty("--ar",ar?`radial-gradient(ellipse ${ar[2]*100}% ${ar[3]*100}% at ${ar[0]*100}% ${ar[1]*100}%,#000 55%,transparent 100%)`:"linear-gradient(#000,#000)");
 if(f.forca!=null)o.style.setProperty("--kf",f.forca);if(f.mascara)o.classList.add("lum");
 const fbs=[...o.querySelectorAll(".fb")],cf=(Array.isArray(f.camadas)&&f.camadas.length?f.camadas:TEX_CAMADAS).slice(0,3);
 fbs.forEach((b,i)=>{const k=cf[i]||TEX_CAMADAS[i],d=k.desloc||[0,0];b.style.cssText=`--t:${lim(+k.tile||.5,.1,3)*100};--ox:${+d[0]||0};--oy:${+d[1]||0};--fo:${lim(k.opacidade==null?.8:+k.opacidade,0,1)};--pm:${+k.mov||0};${k.espelho?"scale:-1 1;":""}`});
 agenda(c,"textura",async P=>{await P.fora(carrega(img));await P.fora(vez());fbs.forEach(b=>b.style.backgroundImage=`url("${img}")`);o.classList.add("en")})}
/* foil "irid" (iridescente): troca só o MATIZ da arte e guarda a luz da pintura (mix-blend-mode:color; modo "hue" é mais sutil). É a exceção à regra de que foil nunca muda a cor: serve à ultrarara.
   Uma textura de FASE (arquivo) maior que a camada, com o centro em "centro" (fração da camada) e o lado "tam" (cqw); a inclinação só a desloca (mov [x,y], cqw) e a gira (giro [por px, por py], graus): só transform.
   mascara (luminância) limita a região (faces ou dobras); sem ela vale o alfa da própria camada. base = opacidade parada, forca = intensidade. fino:true = opcional: o nível econômico/leve o corta (as demais seguem). */
function irid(c,el,f,u,resolver,n){const o=el.querySelectorAll(".f-ir")[n];if(!o||!f.arquivo)return;const img=resolver(f.arquivo),fb=q(".fb",o);
 o.style.setProperty("--m",f.mascara?`url("${resolver(f.mascara)}")`:`url("${u}")`);o.style.setProperty("--pp","linear-gradient(#000,#000)");o.style.setProperty("--ar","linear-gradient(#000,#000)");
 if(f.forca!=null)o.style.setProperty("--kf",f.forca);if(f.mascara)o.classList.add("lum");if(f.modo=="hue")o.classList.add("m-hue");if(f.fino)o.classList.add("fn");
 const ct=f.centro||[.5,.5],mv=f.mov||[0,0],gi=f.giro||[0,0];
 fb.style.cssText=`--cx:${+ct[0]*100};--cy:${+ct[1]*140};--s:${+f.tam||200};--pm:${+mv[0]||0};--pn:${+mv[1]||0};--rx:${+gi[0]||0};--ry:${+gi[1]||0};--fo:${f.base??.7}`;
 // As faces (sem "fino") são a cor da carta: vão para a frente da fila e entram sem esperar a vez() dos outros foils (cada um custava ~450 ms; com 11 foils o anel só ganhava cor depois de ~2,7 s). São poucas, então entram juntas; só as "fino" (e os demais foils) seguem a fila de sempre
 agenda(c,"irid",async P=>{await P.fora(carrega(img));if(f.fino)await P.fora(vez());fb.style.backgroundImage=`url("${img}")`;o.classList.add("en");if(!f.fino)VEZ=Math.max(VEZ,performance.now()+450)},!f.fino)}
function prep(c,C,cams,resolver,M,mf,sfm){
 const X={pena:fio(c)},alvos=[...c.querySelectorAll(".cam[data-k]")].map(el=>({el,cm:cams[+el.dataset.k]})),mo=q(".frente .mold[data-mf]",c),foco=M.foco||[.5,.42];
 if(mo)alvos.push({el:mo,cm:{arq:"@moldura",opaca:true,moldura:true,foil:mf}});
 for(const{el,cm}of alvos)for(const f of lista(cm.foil)){const u=cm.moldura?"":resolver(cm.arq),op=opaca(cm),T=f.tipo;
  if(T=="textura"){textura(c,el,f,u,op,resolver);continue} // tem máscara e variáveis próprias (a camada pode ter outros foils)
  if(T=="irid"){irid(c,el,f,u,resolver,lista(cm.foil).filter(x=>x.tipo=="irid").indexOf(f));continue} // idem; n = o índice entre os irid desta camada (pode ter dois: faces e dobras)
  // poupa: [[x,y,w,h]] elipses (como momento.limpo) onde a intensidade cai para 25% (rosto e pele); o preset poupa o foco da carta. area: [x,y,w,h] limita o foil a uma elipse de borda suave
  const pd=f.poupa??(op||cm.moldura||T=="vies"?[]:[[foco[0],foco[1]-.04,.2,.17]]),pp=pd.map(([x,y,w,h])=>`radial-gradient(ellipse ${w*100}% ${h*100}% at ${x*100}% ${y*100}%,rgba(0,0,0,${f.poupaTotal?0:".25"}) 55%,#000)`),ar=f.area?`radial-gradient(ellipse ${f.area[2]*100}% ${f.area[3]*100}% at ${f.area[0]*100}% ${f.area[1]*100}%,#000 55%,transparent 100%)`:"linear-gradient(#000,#000)";
  el.style.setProperty("--pp",pp.length?pp.join(","):"linear-gradient(#000,#000)");el.style.setProperty("--ar",ar);el.style.setProperty("--m",op?"linear-gradient(#000,#000)":`url("${u}")`);if(f.forca!=null)el.style.setProperty("--kf",f.forca);
  if(T=="tingido"&&(Array.isArray(f.giro)||Number.isFinite(f.giro))&&!cm.moldura)gira(q(".f-ti",el),f,pp.length?pp.join(","):"linear-gradient(#000,#000)",ar);
  if(T=="moire"&&(f.centro||f.largura))aneis(q(".f-ml",el),f);
  if(T=="vies"&&!op)agenda(c,"vies",async P=>{const m=await P.fora(contorno(u,P)),o=q(".f-vi",el),s=q(".f-vs",el);if(!m.ring||!m.spk)throw new Error("sem imagem");await P.fora(vez());o.style.setProperty("--mc",`url(${m.ring})`);o.classList.add("pr","en");s.style.setProperty("--ms2",`url(${m.spk})`);s.classList.add("pr","en")});
  else if(T=="paete"){const ar=f.area,r=ar?[lim(ar[0]-ar[2],0,1),lim(ar[1]-ar[3],0,1),lim(ar[0]+ar[2],0,1),lim(ar[1]+ar[3],0,1)]:[0,0,1,1],fw=r[2]-r[0],fh=r[3]-r[1], // o foil ocupa só o retângulo da area (ou da camada)
    fbs=[...el.querySelectorAll(".f-pa>.fb")];
   fbs.forEach(o=>{o.style.cssText=`left:${r[0]*100}%;top:${r[1]*100}%;width:${fw*100}%;height:${fh*100}%;background-size:50cqw 70cqw;background-repeat:repeat`});
   agenda(c,"paete",async P=>{const{cw,sc}=tamanho(c),tw=Math.max(96,Math.min(360,Math.round(cw*.5*sc))),th=Math.round(tw*1.4),t=await P.fora(paeteTex(hash(cm.arq.length+cm.arq.slice(-30))+(f.semente|0),tw,th,P));if(!t.every(Boolean))throw new Error("sem imagem");await P.fora(vez());fbs.forEach((o,i)=>o.style.backgroundImage=`url(${t[i]})`);q(".f-pa",el).classList.add("en")})}
  else if(T=="matelasse"){const esp=f.espaco||(cm.moldura?30:72);relevo(c,"matelasse",[q(".f-mm",el)],`${u}|${op}|${esp}`,u,op,esp,CW,CH,(cw,sc)=>lim(cw*sc/CW,.3,.72),(s,W)=>({ss:(cm.moldura?20:12)*s,kd:.7,ks:f.brilho??.45,cor:f.luz||"#fff6e0",alt:f.altura?f.altura*s:Math.round(W*.46),forma:"r"}))}}
 // selos (discos 160x160) e etiqueta do nome (300x80): o mesmo relevo, com a luz pré-calculada, no tamanho em que aparecem (não maior)
 if(sfm){const o={kd:.7,ks:sfm.brilho??.45,cor:sfm.luz||"#fff6e0"};
  relevo(c,"selos",[...c.querySelectorAll(".sel")],"selo c","selo c","c",26,160,160,(cw,sc)=>lim(cw*sc*.16/160,.3,1),(s,W)=>({...o,ss:12*s,forma:"c",alt:sfm.altura?sfm.altura*s:Math.round(W*.46)}));
  const e=q(".et .f-mm",c);if(e)relevo(c,"etiqueta",[e],"selo t","selo t",true,20,300,80,(cw,sc)=>lim(cw*sc*.5/300,.3,1),(s,W)=>({...o,ss:12*s,forma:"r",alt:sfm.altura?sfm.altura*s:Math.round(W*.46)}))}
 // a luz do relevo e a faixa dos foils não passam mais pelo JS: só --cs-px/--cs-py/--cs-d no CSS. O JS cuida só do facho do fio mágico
 X.quadro=(x,y,pa,part)=>pa||!X.pena?false:X.pena.quadro(x,y,part);
 X.ativo=!!X.pena; // carta sem fio mágico não paga nada por quadro
 return X}
/* ---- Saída da moldura (protótipo; cada ideia liga por campo no manifesto) ----
   A janela da arte (.jan) é o retângulo arredondado em 5,2% / 3,9% / 89,6% da carta; a arte só aparece dentro dela. Aqui a Mumu passa um trecho pequeno da borda, como momento, sem esconder a costura.
   1) "sai" na camada (true ou {alcance (cqw que a cópia anda), escala (quanto cresce), forca (opacidade máxima), acima}): uma CÓPIA da camada, não recortada, num contêiner de máscara FIXA que só deixa ver
      o anel de fora da janela, por baixo da costura (acima:true a põe por cima de TODA a costura: pontos, reflexos, lados e o fio mágico, logo depois do fio e do fosfN; só as camadas soltas, as nuvens da frente e a etiqueta ficam acima dela; os selos redondos ficam abaixo). Parada a cópia some (opacidade 0); ao inclinar ela anda para o lado OPOSTO à inclinação e cresce um pouco, e o que passa da janela aparece
      sobre o tecido. Só transform/opacity por quadro (--cs-px, --cs-py, --cs-d), a mesma <img> já decodificada, nada de canvas */
const JAN={x:52,y:54.6,w:896,h:1254.4,r:34};
const ANEL=url(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="-180 -180 1360 1760" preserveAspectRatio="none"><path fill-rule="evenodd" d="M-180-180H1180V1580H-180Z M${JAN.x+JAN.r} ${JAN.y}H${JAN.x+JAN.w-JAN.r}A${JAN.r} ${JAN.r} 0 0 1 ${JAN.x+JAN.w} ${JAN.y+JAN.r}V${JAN.y+JAN.h-JAN.r}A${JAN.r} ${JAN.r} 0 0 1 ${JAN.x+JAN.w-JAN.r} ${JAN.y+JAN.h}H${JAN.x+JAN.r}A${JAN.r} ${JAN.r} 0 0 1 ${JAN.x} ${JAN.y+JAN.h-JAN.r}V${JAN.y+JAN.r}A${JAN.r} ${JAN.r} 0 0 1 ${JAN.x+JAN.r} ${JAN.y}Z"/></svg>`);
// O avanço (translate/scale) é o MESMO na camada de dentro (classe .av) e na cópia de fora (.sai .cam): as duas são uma imagem só, cortada pela janela (dentro) e pelo anel (fora), sem borda dupla.
// A cópia mora num contêiner 18 cqw maior que a carta em cada lado (o que sai passa da borda da carta); .sai-f devolve o referencial da carta para a janela
// kd / ku (camada): fração do deslocamento que a camada faz para a DIREITA (kd) e para CIMA (ku) ao inclinar; (vale com z>0 e sai.alcance<0; com o sinal invertido o limite age do lado oposto); 1 = inteiro, 0 = não anda nesse lado. Os outros lados ficam inteiros; um sem o outro vale, e o que faltar é 1. Evita o anel cobrir a bola do cajado
const temLimite=c=>c.kd!=null||c.ku!=null,limite=c=>temLimite(c)?`--kd:${c.kd==null?1:+c.kd};--ku:${c.ku==null?1:+c.ku};`:""; // um sem o outro vale: o que faltar é 1 (anda inteiro)
const avanco=c=>{const o=typeof c.sai=="object"?c.sai:(c.sai={});return`--ax:${+o.alcance||8};--bs:${o.escala??.1};`};
// tamanho e ponto de crescimento da camada: um lugar só, porque a camada de dentro e a cópia de fora precisam crescer em volta do MESMO ponto. A cópia já ignorou "origem" e, com a carta grande, o pedaço de fora desencontrava do de dentro
const cresce=c=>c.escala?`--e:${c.escala};${Array.isArray(c.origem)?`--ox:${f1(c.origem[0]*100)}%;--oy:${f1(c.origem[1]*100)}%`:"--oy:100%"}`:"";
const saida=(c,resolver,fil="")=>{const o=typeof c.sai=="object"?c.sai:(c.sai={}),m=`${ANEL} 0 0/100% 100% no-repeat`;
 // por cima da costura só saem topete, cabelo, mão e ombros: a máscara some aos poucos entre 70% e 78% da altura da janela (63,2% a 68,9% do contêiner), e abaixo disso o corpo é cortado só pela borda da janela, como na carta parada. Sem isso a manga cobriria a moldura e terminaria num corte reto
 // a camada do degradê leva tamanho, posição e sem-repetição explícitos: com o padrão (auto + repeat) a composição por interseção cortava o topete reto na borda de cima da carta quando ela estava inclinada
 const mm=o.acima?`${m},linear-gradient(#000 63.2%,transparent 68.9%) 0 0/100% 100% no-repeat`:m,mc=o.acima?"-webkit-mask-composite:source-in;mask-composite:intersect;":"";
 return`<div class="sai${o.acima?" ac":""}"${c.estado?` data-estado="${esc(c.estado)}"`:""} style="${avanco(c)}--ks:${o.forca??1};-webkit-mask:${mm};mask:${mm};${mc}"><div class="sai-f"><div class="jan sai-j"><div class="cam av${temLimite(c)?" kd":""}" style="--z:${c.z};${limite(c)}${cresce(c)}"><img alt="" src="${resolver(c.arq)}">${fil}</div></div></div></div>`};
/* 2) "escapam" na raiz ({qtd, cor, alcance}): poucas estrelinhas que nascem na borda da janela e sobem para fora da carta, em laço de CSS (transform/opacity), sem seguir o mouse, por baixo da costura.
      Só textura (sem mistura, pequenas, esparsas). Econômico: nenhuma; leve e movimento reduzido: o laço para e elas ficam invisíveis */
const faiscas=C=>{const o=typeof C.escapam=="object"?C.escapam:{},R=rnd(hash(C.id||"carta")),n=lim(Math.round(o.qtd??12),1,16),cor=/^#[0-9a-f]{6}$/i.test(o.cor)?o.cor:"#fffbe0",al=+o.alcance||10;
 const itens=Array.from({length:n},()=>{ // nasce num ponto do contorno da janela (sem a base, onde fica a etiqueta) e sobe para fora, com uma sobra de ângulo
  const lado=R(),t=R();let x,y,nx,ny;
  if(lado<.34){x=5.2+t*89.6;y=3.9;nx=0;ny=-1}else if(lado<.67){x=5.2;y=3.9+t*70;nx=-1;ny=0}else{x=94.8;y=3.9+t*70;nx=1;ny=0}
  const a=Math.atan2(ny,nx)+(R()-.5)*1.1,d=al*(.6+R()*.7),tam=3.2+R()*3.4,dur=4.5+R()*3;
  return`<div class="pf" style="left:${f1(x)}%;top:${f1(y)}%;width:${f1(tam)}cqw;height:${f1(tam)}cqw;--dx:${f1(Math.cos(a)*d)}cqw;--dy:${f1(Math.sin(a)*d*1.2)}cqw;--du:${f1(dur)}s;--dl:${f1(-R()*dur)}s"><svg viewBox="-34 -34 68 68">${mot("estrela",cor)}</svg></div>`}).join("");
 return`<div class="escapam"${o.estado?` data-estado="${esc(o.estado)}"`:""}>${itens}</div>`}; // estado: só aparecem nesse estado do momento "continua"
/* Inclinação sem recalcular o estilo da carta inteira. --cs-px/--cs-py/--cs-d/--cs-sx/--cs-sy mudam a cada quadro com o ponteiro: herdadas, cada uma refazia o estilo dos ~1.200 elementos
   da carta (~8 a 13 ms por quadro, com picos de 40 a 70 ms na troca de pose). Registradas com inherits:false (CSS.registerProperty: @property não vale dentro de shadow root), o valor passa a ser
   escrito direto só nos elementos que o consomem (o sujeito, o último composto, de cada regra do CSS que usa var(--cs-...), lido da folha), e a mudança invalida só eles. O mesmo vale em qualquer
   página que carregue este motor (nomes próprios: o motor antigo usa --px e companhia). Sem registerProperty, ou com a folha ilegível, volta ao comportamento antigo (a herança). */
const VARS_INCL=new Set(["--cs-px","--cs-py","--cs-d","--cs-sx","--cs-sy"]),
 NEUTRALIZAM=".fo,.acf,.fio,.cos,.sd,.mgh,.sai,.av,.poco", // as mesmas da regra ".leve :is(...)" do CSS: no modo leve e no movimento reduzido tudo o que está dentro delas vê 0
 SEM_HERANCA=(()=>{try{if(typeof CSS=="undefined"||!CSS.registerProperty)return false;for(const n of VARS_INCL){try{CSS.registerProperty({name:n,syntax:"*",inherits:false,initialValue:"0"})}catch(e){if(!e||e.name!=="InvalidModificationError")return false}}return true}catch(e){return false}})();
let SUJEITOS=null; // o seletor dos consumidores, lido uma vez da folha do motor; "*" = não deu para ler: todos os elementos
function sujeitoDe(sel){ // o último composto do seletor, sem pseudo e sem atributo (o sujeito é o mesmo em qualquer estado da carta)
 let p=0,ini=0;for(let i=0;i<sel.length;i++){const ch=sel[i];if(ch=="("||ch=="[")p++;else if(ch==")"||ch=="]")p--;else if(!p&&(ch==" "||ch==">"||ch=="+"||ch=="~"))ini=i+1}
 return sel.slice(ini).trim().replace(/::?[a-zA-Z-]+(\((?:[^()]|\([^()]*\))*\))?/g,m=>/^:(is|where)\(/.test(m)?m:"").replace(/\[[^\]]*\]/g,"")}
function lerSujeitos(raiz){
 const folhas=[...(raiz.styleSheets||[])];if(!folhas.length)return null; // a folha ainda está chegando
 const sels=new Set(),usa=st=>{for(let i=0;i<st.length;i++)if(st.getPropertyValue(st[i]).includes("var(--cs-"))return true;return false},
  parte=s=>{const o=[];let p=0,a=0;for(let i=0;i<=s.length;i++){const ch=s[i];if(ch=="("||ch=="[")p++;else if(ch==")"||ch=="]")p--;else if((ch==","&&!p)||i==s.length){o.push(s.slice(a,i).trim());a=i+1}}return o},
  anda=rs=>{for(const r of rs){if(r.selectorText!==undefined&&r.style){if(usa(r.style))for(const s of parte(r.selectorText)){if(s.startsWith(":host"))continue;const j=sujeitoDe(s);if(j)sels.add(j)}}else if(r.cssRules&&!(r.name!==undefined))anda(r.cssRules)}};
 try{for(const f of folhas)anda(f.cssRules)}catch(e){return"*"}
 return sels.size?[...sels].join(","):"*"}
// as escritas de uma carta: set(nome, valor) no lugar de c.style.setProperty
function criaHerdadas(c,neutro){
 if(!SEM_HERANCA)return{set:(n,v)=>c.style.setProperty(n,v.toFixed(3)),desliga(){}};
 const V={},itens=new Map();let sujo=true,ne=null;
 const poe=(it,n)=>{if(it.nt&&ne)return;it.el.style.setProperty(n,V[n])},
  reaplica=()=>{for(const it of itens.values())if(it.nt)for(const n in V)it.el.style.setProperty(n,ne?"0":V[n])},
  refaz=()=>{if(SUJEITOS===null){SUJEITOS=lerSujeitos(c.getRootNode());if(SUJEITOS===null)return}
   let els;try{els=SUJEITOS=="*"?c.querySelectorAll("*"):c.querySelectorAll(SUJEITOS)}catch(e){SUJEITOS="*";els=c.querySelectorAll("*")}
   const novo=new Map();for(const el of els){let it=itens.get(el);if(!it){it={el,nt:!!el.closest(NEUTRALIZAM)};for(const n in V)poe(it,n)}novo.set(el,it)}
   itens.clear();for(const[k,v]of novo)itens.set(k,v);sujo=false},
  sincroniza=()=>{const nt=neutro();if(nt!==ne){ne=nt;reaplica()}},
  mo=new MutationObserver(()=>{sujo=true;refaz();sincroniza()}),mc=new MutationObserver(sincroniza);
 mo.observe(c,{childList:true,subtree:true});mc.observe(c,{attributes:true,attributeFilter:["class"]});
 return{set(n,v){const s=v.toFixed(3);if(!VARS_INCL.has(n)){c.style.setProperty(n,s);return}
   if(ne===null||sujo)sincroniza();if(sujo)refaz();
   if(V[n]===s)return;V[n]=s;c.style.setProperty(n,s);for(const it of itens.values())poe(it,n)},
  desliga(){mo.disconnect();mc.disconnect()}}}
/* ---- Acabamentos (spec 057, 3.1): Especial (1), Prisma (2) e Estelar (3) ----
   A carta repetida evolui sem arte nova: o degrau entra por cima da receita e do manifesto (bloco "alt" opcional). 0 = o desenho de sempre, sem nada a mais.
   Cada degrau carrega o que o anterior tinha e soma um sinal que se lê no bolso (140 px): 1 = fio dourado-pérola, filete em volta da arte e estrela de 4 pontas; 2 = tecido noturno, filete e fio iridescentes e estrela com viés;
   3 = moldura noite com constelação, fio mágico, pontos de luz e estrela grande de 6 pontas. Só as raridades com escada (comum, incomum, rara) usam. Tudo parado é SVG estático; o que anda é transform e opacity (CSS). */
const ESCADA={comum:1,incomum:1,rara:1},PEROLA="#ffe7a8";
// foil por papel em cada raridade, somado ao da receita. "rosto" do manifesto vira uma poupa total (0% do foil ali): a arte da Mumu não muda de cor nem de contraste
const ACABAMENTOS={
 comum:p=>({moldura:{tipo:"moire",forca:.6},fundo:{tipo:"moire",forca:.45,poupa:p,poupaTotal:true}}),
 incomum:p=>({fundo:{tipo:"paete",semente:7,forca:.7,poupa:p,poupaTotal:true}}),
 rara:p=>({moldura:{tipo:"matelasse",espaco:36},fundo:{tipo:"tingido",giro:[26,26],forca:.32,poupa:p,poupaTotal:true}})};
const hsl=h=>{const m=/^#([0-9a-f]{6})$/i.exec(h||"");if(!m)return null;const[r,g,b]=[0,2,4].map(i=>parseInt(m[1].substr(i,2),16)/255),x=Math.max(r,g,b),n=Math.min(r,g,b),l=(x+n)/2,d=x-n;if(!d)return[0,0,l];
  const s=d/(1-Math.abs(2*l-1)),t=x==r?((g-b)/d+6)%6:x==g?(b-r)/d+2:(r-g)/d+4;return[t*60,s,l]},
 cor=(h,s,l)=>{const k=n=>(n+h/30)%12,a=s*Math.min(l,1-l),f=n=>Math.round(255*(l-a*Math.max(-1,Math.min(k(n)-3,9-k(n),1)))).toString(16).padStart(2,"0");return"#"+f(0)+f(8)+f(4)},
 rico=h=>{const v=hsl(h);return v?cor(v[0],Math.min(.72,v[1]*1.5+.14),Math.max(.12,v[2]*.84)):h};
const ponta=(n,R,r,a0=-Math.PI/2)=>Array.from({length:n*2},(_,i)=>{const a=a0+i*Math.PI/n,k=i%2?r:R;return(i?"L":"M")+f1(k*Math.cos(a))+" "+f1(k*Math.sin(a))}).join("")+"Z";
// filete em volta da janela da arte, afastado o para fora (a costura fica por fora dele)
const dJan=o=>{const x=52-o,y=54.6-o,w=896+2*o,h=1254.4+2*o,r=34+o;return`M${x+r} ${y}H${x+w-r}A${r} ${r} 0 0 1 ${x+w} ${y+r}V${y+h-r}A${r} ${r} 0 0 1 ${x+w-r} ${y+h}H${x+r}A${r} ${r} 0 0 1 ${x} ${y+h-r}V${y+r}A${r} ${r} 0 0 1 ${x+r} ${y}Z`};
const arcoIris=[["#ff9ecb",0],["#ffd98f",.2],["#b8ffd6",.4],["#a8dcff",.6],["#cdb4ff",.8],["#ff9ecb",1]];
// a estrela bordada: forma diferente em cada degrau, para se reconhecer sem cor
function selinho(n,x,y,id){
 const g=(d,i)=>`<g transform="translate(${x} ${y}) rotate(${n==3?0:-10})"><path d="${d}" fill="rgba(10,5,28,.55)" transform="translate(0 10)"/>${i}</g>`,linha=(d,c,w,da="13 9")=>`<path d="${d}" fill="none" stroke="${c}" stroke-width="${w}" stroke-dasharray="${da}" stroke-linejoin="round" stroke-linecap="round"/>`;
 if(n==1){const d=ponta(4,74,27);return g(d,`<path d="${d}" fill="#f3c14f" stroke="#fff6dc" stroke-width="12" stroke-linejoin="round"/>${linha(ponta(4,48,19),"#9a6a14",6)}<circle r="9" fill="#fff6dc"/>`)}
 if(n==2){const d=ponta(5,88,40);return g(d,`<defs><linearGradient id="${id}s" x1="0" y1="0" x2="1" y2="1">${arcoIris.map(([c,o])=>`<stop offset="${o}" stop-color="${c}"/>`).join("")}</linearGradient></defs><path d="${d}" fill="url(#${id}s)" stroke="#fff" stroke-width="9" stroke-linejoin="round"/>${linha(ponta(5,54,26),"#4b2a78",7)}<circle r="13" fill="#fff" />`)}
 const d=ponta(6,118,54);return g(d,`<path d="${d}" fill="#ffd36e" stroke="#fff8e0" stroke-width="11" stroke-linejoin="round"/>${linha(ponta(6,80,38),"#8a5a10",7)}<path d="${ponta(6,42,20,0)}" fill="#fff8e0"/>`)}
// constelação bordada nas laterais da moldura (entre a borda e a janela), de ponta a ponta sem passar pelos cantos dos selos
const constelacaoSvg=()=>{const esq=[[30,250],[50,350],[30,455],[48,560],[28,690],[50,800],[32,900],[48,1010],[30,1120]],dir=esq.map(([x,y])=>[1000-x,y+40]),topo=[[250,30],[350,50],[450,28],[560,48],[660,30],[750,46]];
 return[esq,dir,topo].map(pts=>`<path d="M${pts.map(p=>p.join(" ")).join("L")}" fill="none" stroke="#ffd36e" stroke-width="6" stroke-linecap="round" opacity=".95"/>${pts.map(([x,y],i)=>`<path transform="translate(${x} ${y})" d="${ponta(4,i%2?27:38,9)}" fill="${i%2?"#fff8e0":"#ffd36e"}" stroke="#2a1c52" stroke-width="3"/>`).join("")}`).join("")};
// pontos de luz: 8 na moldura e até 6 na arte, fora do rosto
function luzesHtml(rosto){const[rx,ry]=rosto,fora=([x,y])=>((x/100-rx)/.3)**2+((y/100-ry)/.25)**2>1;
 const pos=[[2.8,14],[97.2,22],[2.8,44],[97.2,52],[2.8,70],[97.2,78],[30,1.8],[72,98],[14,11],[84,12],[11,62],[89,66],[18,80],[80,38]].filter((p,i)=>i<8||fora(p)).slice(0,14);
 return`<div class="aclz">${pos.map(([x,y],i)=>`<i style="left:${x}%;top:${y}%;--s:${i%3?3.4:5.2}cqw;animation-delay:-${(i*1.37%5).toFixed(2)}s;animation-duration:${(3.6+i%4*.6).toFixed(1)}s"></i>`).join("")}</div>`}
/* aplica o degrau na carta já montada (receita + manifesto). Devolve o que o montar() encaixa: foil por papel, ajuste das camadas, SVG e HTML a mais */
function acabar(C,json,rar,n,id){
 const alt=json.alt&&typeof json.alt=="object"?json.alt:null,o={...alt,...(alt&&alt[n])};for(const k of["1","2","3"])delete o[k];
 const rosto=Array.isArray(C.rosto)&&C.rosto.every(Number.isFinite)?C.rosto:[.5,.4],poupa=[[rosto[0],rosto[1]+.02,.3,.24]];
 const base=typeof C.paleta=="object"?{...PALETAS.indigo,...C.paleta}:PALETAS[C.paleta]||PALETAS.indigo;
 if(n==1){C.paleta={...base,a:rico(base.a),b:rico(base.b),linha:PEROLA};}
 else if(n==2){const h=hsl(C.cor),indigo=h&&h[1]>.15&&h[0]>=90&&h[0]<255;C.paleta={...PALETAS[indigo?"indigo":"ametista"],linha:"#fff3cf"};C.tecido="acetinado";C.foil=[...new Set([...C.foil,"cetim"])]}
 else{C.paleta={...PALETAS.noite,linha:PEROLA,forro:"#e8b352"};C.tecido="cetim";C.costura="estelar";C.foil=[...new Set([...C.foil,"cetim"])]}
 for(const k of["paleta","tecido","estampa","costura","patches"])if(o[k]!==undefined)C[k]=o[k];
 if(Array.isArray(o.camadas))C.camadas=o.camadas.map(c=>({...c,arq:c.arq??c.arquivo}));
 const papeis={...ACABAMENTOS[rar](poupa),...o.acabamento};
 // o degrau 3 não põe o fio de brilho corrido da receita por cima do fio mágico
 if(n==3)C.foil=C.foil.filter(f=>f!="fio");
 const vestir=cams=>{const papel=c=>String(c.arq).split("/").pop().replace(/\.[^.]*$/,""),fundo=cams.find(c=>papel(c)=="fundo")||cams[0];
  return cams.map(c=>{const extra=lista(papeis[c===fundo?"fundo":papel(c)]).filter(f=>!lista(c.foil).some(x=>x.tipo==f.tipo));
   const vies=papel(c)=="mumu"&&n>1&&!lista(c.foil).some(x=>x.tipo=="vies");if(vies)extra.push({tipo:"vies"});
   return extra.length?{...c,foil:[...lista(c.foil),...extra],vies}:c})};
 // o selo vai no canto livre: sem selo redondo no canto de cima à direita, ali; senão embaixo, do lado oposto ao nome
 const pats=C.patches||[],onde=!pats[1]?[905,100]:[C.etiqueta=="dir"?95:905,n==3?1190:1235]; // acima da etiqueta do nome
 const anel=n==2?"#f4ecff":PEROLA,filete=`<path d="${dJan(5)}" fill="none" stroke="rgba(20,10,30,.55)" stroke-width="17"/><path d="${dJan(5)}" fill="none" stroke="${anel}" stroke-width="10"/><path d="${dJan(7)}" fill="none" stroke="rgba(255,255,255,.75)" stroke-width="2.5"/>`;
 const svg=`<g class="acs">${filete}${n==3?constelacaoSvg():""}</g>`,selo=selinho(n,onde[0],onde[1],id);
 let html="";
 // o que muda de cor ao inclinar: no Prisma, o viés (filete e borda) e o pesponto; no Estelar, só o fio mágico (o filete fica dourado)
 if(n>1){const fio=(PONTOS[C.costura]||PONTOS.reto)(C.paleta,"m",false).mascara,m=url(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 1400" preserveAspectRatio="none">${n==2?`<g fill="none" stroke="#000"><path d="${dJan(5)}" stroke-width="9"/><path d="${dRet(19)}" stroke-width="7"/></g>`:""}${fio}</svg>`);
  html+=`<div class="acf" style="-webkit-mask:${m} 0 0/100% 100%;mask:${m} 0 0/100% 100%"><i class="fb"></i></div>`}
 if(n==3)html+=luzesHtml(rosto);
 return{n,papeis,vestir,svg,selo,html}}
let serie=0;
// op: { acabamento (0 a 3), leve, sempre (anima mesmo com as animações do Windows desligadas), acende (ms até a luz acender na abertura "luz"), qualidade (força "completo", "economico" ou "leve") }
function montar(host,json,resolver,op={}){
 const T0=performance.now();
 const rar=(json.raridade||"comum").normalize("NFD").replace(/[\u0300-\u036f]/g,""),C={estampa:["gato","estrela","lua","controle"],...(RECEITAS[rar]||RECEITAS.comum),...json};
 // as cartas já publicadas guardam no manifesto os campos do motor antigo, e "foil" lá é um objeto (a textura de estrelas): aqui "foil" é a lista da receita (fio, cetim, jacquard). Objeto não é lista: vale a da receita
 if(!Array.isArray(C.foil))C.foil=(RECEITAS[rar]||RECEITAS.comum).foil||[];
 C.momento=json.momento?{...(RECEITAS[rar]||{}).momento,...json.momento}:C.momento;
 const degrau=Object.hasOwn(ESCADA,rar)?lim(Math.round(+op.acabamento||0),0,3):0,AB=degrau?acabar(C,json,rar,degrau,"ac"+(serie+1)):null;
 const P=typeof C.paleta=="object"?{...PALETAS.indigo,...C.paleta}:PALETAS[C.paleta]||PALETAS.indigo,F=C.foil||[],M=C.momento||{},luz=M.tipo=="luz-apaga",con=M.tipo=="constelacao",id="mc"+ ++serie;
 const AC={...(RECEITAS[rar]||{}).acabamento,...json.acabamento,...(AB&&AB.papeis.moldura?{moldura:AB.papeis.moldura}:{})}, // acabamento: foil por papel (fundo, mumu, frente, moldura, selos); o "foil" da própria camada vence
  cams0=C.camadas.map(c=>({z:0,...c,foil:c.foil??AC[String(c.arq).split("/").pop().replace(/\.[^.]*$/,"")]})),cams=AB?AB.vestir(cams0):cams0,salta=cams.filter(c=>c.salta),acesa=cams.filter(c=>c.aceso&&!c.salta),resto=cams.filter(c=>!c.salta&&!c.em&&!(luz&&c.aceso));
 // lente gravitacional (momento "continua"): a camada "camada" do campo "lente" ganha um <canvas> WebGL (pronto só depois de aberta a carta) e a imagem do modo leve; o resto da carta não distorce
 const LC=C.lente&&typeof C.lente=="object"?C.lente:null,camL=LC&&cams.find(c=>c.nome==LC.camada&&!c.salta)||null,lenteHtml=camL?`<canvas class="lente-gl"></canvas>${LC.leve?`<img class="lente-leve" alt="" src="${resolver(LC.leve)}">`:""}`:"";
 // matelassê troca a <img> por um <svg> com o filtro de luz; os ids do filtro levam o serial da carta (a carta mora num shadow root, sem getElementById)
 const mf=normFoil((C.moldura&&C.moldura.foil)??AC.moldura),sf=normFoil((C.selos&&C.selos.foil)??AC.selos),sfm=sf&&sf.tipo=="matelasse"?sf:null;
 // matelassê: sem filtro ao vivo. A <img> fica como está e por cima vai um .f-mm com 5 versões do relevo já iluminado (canvas, feitas uma vez em prep); a inclinação só mistura a opacidade delas
 const molOv=mf?mf.tipo=="matelasse"?`<div class="fo f-mm">${lvHtml()}</div>`:overHtml(mf.tipo,true):"";
 const etOv=sfm?`<div class="fo f-mm">${lvHtml()}</div>`:"";
 // a camada pode ter mais de um foil ("foil": [...]): cada tipo tem o seu contêiner (as classes não se repetem dentro da camada)
 // em: nome da camada que carrega esta (vai DENTRO do .cam dela e herda toda a transformação: parallax, avanço do sai, escala; o mini buraco nas mãos da Mumu B). estado ("a" | "b"): a camada só aparece nesse estado do momento "continua" (ver "Lente"); origem [x, y] (fração): ponto em volta do qual "escala" cresce (sem ela, a base da camada)
 const fils=c=>cams.filter(k=>k.em===c.nome).map(k=>{const o=Array.isArray(k.origem)?k.origem:[.5,.5];return`<img class="fil" alt="" src="${resolver(k.arq)}" style="transform:scale(${k.escala||1});transform-origin:${f1(o[0]*100)}% ${f1(o[1]*100)}%">`}).join(""); // camadas "em" outra: vão dentro dela (e da cópia "sai" dela, para o mini buraco não ser cortado nas mãos)
 const cam=(c,x="")=>{const fs=lista(c.foil),fil=fils(c);return`<div class="cam${c.segredo?" seg":""}${c.respira?" res":""}${c.sai?" av":""}${temLimite(c)?" kd":""}${c.vies===true?" vac":""}"${fs.length?` data-k="${cams.indexOf(c)}"`:""}${c.estado?` data-estado="${esc(c.estado)}"`:""}${c.nome?` data-n="${esc(c.nome)}"`:""} style="--z:${c.z};${limite(c)}${c.sai?avanco(c):""}${cresce(c)}"><img alt="" src="${resolver(c.arq)}">${c===camL?lenteHtml:""}${fs.map(f=>f.tipo=="matelasse"?`<div class="fo f-mm">${lvHtml()}</div>`:overHtml(f.tipo,false)).join("")}${fil}${x}</div>`};
 const chat=T=>T?`<div class="cam" style="--z:${T.z??3.4};pointer-events:none"><div class="chat" style="left:${T.x*100}%;top:${T.y*100}%;width:${T.l*100}%"><b>${esc(T.titulo||"ao vivo")}</b>${T.linhas.map(([n,cor,t,q],i)=>`<p class="${q||""}" style="--i:${i}"><i style="color:${cor}">${esc(n)}</i> ${esc(t)}</p>`).join("")}</div></div>`:"";
 const jac=F.includes("jacquard")&&cams.length>1?`<div class="jac" style="${C.foilAte?`-webkit-mask:linear-gradient(#000 ${C.foilAte*100-14}%,transparent ${C.foilAte*100}%);mask:linear-gradient(#000 ${C.foilAte*100-14}%,transparent ${C.foilAte*100}%);`:""}background-image:${estampa(C.estampa,["#f3d9ff","#ffe9b8"],P.b)}"></div>`:"";
 const brasa=(M.brasa||[]).length?`<svg viewBox="0 0 1000 1400" class="brasa">${M.brasa.map(([x,y,s=.8])=>`<g transform="translate(${x*1000} ${y*1400}) scale(${s})">${s>1?'<circle r="46" fill="#ffd76a" opacity=".35"/>':""}${mot("estrela","#fffbe0")}</g>`).join("")}</svg>`:"";
 const foco=M.foco||[.5,.5],res=M.reserva||[.5,.47,.47,.42];
 // momento.limpo: [x, y, larg, alt] de lugares sem adesivo (um rosto ou o chat no escuro), além da reserva
 const furos=[res,...(M.limpo||[])].map(([x,y,w,h],i)=>`radial-gradient(ellipse ${w*100}% ${h*100}% at ${x*100}% ${y*100}%,transparent 82%,#000)`).join(),limpo=M.limpo?`-webkit-mask:${furos};mask:${furos};-webkit-mask-composite:source-in;mask-composite:intersect;`:"";
 let escuro="",fosfN="",sombra="",conS="";
 if(luz){const olhos=(M.olhos||[]).map(([x,y])=>`<ellipse cx="${x*1000}" cy="${y*1400+22}" rx="36" ry="20" fill="#bfe8ff" opacity=".5"/><circle cx="${x*1000-16}" cy="${y*1400-18}" r="12" fill="#fff"/>`).join("");
  // momento.adesivos:false tira os adesivos das paredes; momento.brilho troca o verde da borda que brilha no escuro. Os dois se resolvem aqui, na montagem
  const cB=/^#([0-9a-f]{3}|[0-9a-f]{6})$/i.test(M.brilho||"")?M.brilho:null;
  escuro=`<div class="esc q"></div>${M.adesivos===false?"":`<div class="fos j" style="${limpo}background-image:${estampa(C.estampa,["#b8ffc4","#d9ffb8"],"#0a1a2a")}"></div>`}<div class="acesa h"></div><div class="cam" style="--z:.6"><svg viewBox="0 0 1000 1400" class="acesa">${olhos}</svg></div>${acesa.map(c=>cam(c)).join("")}`;
  fosfN=`<div class="fos" style="filter:drop-shadow(0 0 1.1cqw ${cB||"#7dff9a"})"><svg viewBox="0 0 1000 1400"><rect class="tr" x="25" y="25" width="950" height="1350" rx="42" fill="none" stroke="${cB||"#c9ffb8"}" stroke-width="11" stroke-dasharray="26 14" stroke-linecap="round"/></svg></div>`}
 if(con){const pts=(FORMAS[M.forma]||FORMAS.gato).map(([x,y])=>[x*1000,y*1400]),d="M"+pts.map(p=>p.join(" ")).join("L"),cp=pts.map((p,i)=>i?Math.hypot(p[0]-pts[i-1][0],p[1]-pts[i-1][1]):0),tot=cp.reduce((a,b)=>a+b);let ac=0;
  conS=full(`<defs><mask id="${id}" maskUnits="userSpaceOnUse" x="-200" y="-300" width="1400" height="1500"><path class="l1" pathLength="1" d="${d}" fill="none" stroke="#fff" stroke-width="40"/></mask></defs><g mask="url(#${id})"><path d="${d}" fill="none" stroke="rgba(8,12,40,.75)" stroke-width="18" stroke-dasharray="28 15" stroke-linecap="round" transform="translate(0 5)"/><path d="${d}" fill="none" stroke="#ffd36e" stroke-width="11" stroke-dasharray="28 15" stroke-linecap="round"/></g>${pts.map(([x,y],i)=>{ac+=cp[i];return`<g transform="translate(${x} ${y}) scale(${y<-110?1.6:1.15})"><g class="pt" style="--em:${(ac/tot*.94).toFixed(3)}"><g transform="scale(1.35)">${mot("estrela","#141c48")}</g>${mot("estrela","#ffe08a")}</g></g>`}).join("")}`,"ct const")}
 if(C.aura=="lisa")C.semOrelhas=true;const sil=C.aura=="silhueta"&&salta[0];
 sombra=sil?`<div class="som vivo"><div class="sil" style="position:absolute;--m:url('${resolver(sil.arq)}')"></div></div>`:`<div class="som ${C.aura=="timida"?"timida":""}">${full(`<g>${con||C.semOrelhas?"":orelhas("var(--sombra)")}<rect x="-16" y="-16" width="1032" height="1432" rx="75" fill="var(--sombra)"/></g>`)}</div>`;
 const cantos=C.cantos?[[0,0,0],[1000,0,90],[1000,1400,180],[0,1400,270]].map(([x,y,r])=>`<g transform="translate(${x} ${y}) rotate(${r})"><path d="M0 0H165Q60 60 0 165Z" fill="${P.forro}"/><path d="M0 150Q55 55 150 0M0 118Q42 42 118 0M0 86Q30 30 86 0" fill="none" stroke="rgba(10,25,45,.35)" stroke-width="7"/></g>`).join(""):"";
 const pos=[[92,98,-12],[908,98,10],[905,1295,10]],pats=(C.patches||[]).map((n,i)=>n?patch(...pos[i],i%2?"#2f6f7a":i?"#2f6f7a":"#c98a2c",mot(n,"#fff6e6")):"").join(""),sels=sfm?(C.patches||[]).map((n,i)=>n?selo(pos[i][0],pos[i][1]):"").join(""):"";
 const nv=c=>C.nuvens?c:"",NC=C.nuvens||[],pt=PONTOS[C.costura]?C.costura:"reto",cf=costura(P,pt,id+"f",true),cv=costura(P,pt,id+"v",false); // costura: do JSON da carta ou da receita da raridade
 const cor=C.estampa,cuid=(C.icones||cor.slice(0,3)).map(i=>`<svg viewBox="-50 -50 100 100">${mot(i,"#2b2744","#fff6e6")}</svg>`).join("");
 // protótipo "sai ao inclinar" (camada com "sai"): ver o bloco "Saída da moldura" abaixo; liga pelo manifesto
 // (uma cópia por camada com "sai": a Mumu A e a B têm a sua, cada uma só no seu estado)
 const sais=cams.filter(c=>c.sai&&!c.salta),sai=sais[0],saiAc=sais.some(c=>c.sai.acima),saiBaixo=sais.filter(c=>!c.sai.acima).map(c=>saida(c,resolver,fils(c))).join(""),saiCima=sais.filter(c=>c.sai.acima).map(c=>saida(c,resolver,fils(c))).join(""),esc2=C.escapam?faiscas(C):""; // "escapam" na raiz: partículas fora
 marca("montar.molde",T0);const T1=performance.now();
 desenhar(host,`<div class="cena${sai?" tem-sai":""}${saiAc?" sai-ac":""}${AB?` ac ac${AB.n}`:""}" style="--pano:${(TECIDOS[C.tecido]||TECIDOS.cetim)(P)};--fx:${foco[0]*100}%;--fy:${foco[1]*100}%;--rx:${res[0]*100}%;--ry:${res[1]*100}%;--rw:${res[2]*100}%;--rh:${res[3]*100}%;${C.brilhoDeFundo?`--poca:${C.brilhoDeFundo}`:""}"><div class="aura"><div class="luz"></div>${sombra}</div><div class="giro"><div class="face frente">
${C.orelhas?full(orelhas(P.a,P.forro,P.linha),"ors"):""}${conS}<div class="mold"${mf?" data-mf":""}>${F.includes("cetim")?'<div class="cet ca" style="position:absolute;inset:0"></div><div class="cet cb" style="position:absolute;inset:0"></div>':""}${C.bordado?`<div style="position:absolute;inset:0;background-image:${estampa(C.estampa,[P.linha],P.b)};background-size:22cqw 22cqw;opacity:.5"></div>`:""}${molOv}</div>${luz?'<div class="esc p"></div>':""}
<div class="jan">${resto.map((c,i)=>cam(c)+(i==0?jac+nv(`<div class="cam" style="--z:-1.6"><svg viewBox="0 0 1000 1400">${cams.length>1?nuvem(NUV_T,NC[0],NC[2]):""}</svg></div>`):"")).join("")}${escuro}<div class="poco"></div>${chat(C.chat)}${luz&&M.cordinha!==false?`<button class="cord" style="left:${(M.cordinha||.82)*100}%!important" aria-label="Puxar a cordinha da luz"><svg viewBox="0 0 130 380"><path d="M65-20V300" stroke="#fff3dc" stroke-width="7" stroke-dasharray="15 6"/><g transform="translate(65 325) scale(1.15)">${mot("gato","#f0be5c")}</g></svg></button>`:""}</div>
<div class="cantos" style="pointer-events:none"><svg viewBox="0 0 1000 1400">${cantos}</svg></div>${saiBaixo}${esc2}${full(cf.svg+(AB?AB.svg:"")+pats+(AB?AB.selo:""),"cos")}${sels}${cf.lados}${F.includes("fio")?`<div class="fio" style="border-radius:5.5cqw;-webkit-mask:${pespM(pt)};mask:${pespM(pt)}"><i class="fb"></i></div>`:""}${AB?AB.html:""}${fosfN}${saiCima}
${salta.length?`<div class="jan solta ${C.corte||""}">${salta.map(c=>cam(c,brasa)).join("")}</div>`:brasa?`<div class="jan" style="pointer-events:none"><div class="cam">${brasa}</div></div>`:""}${nv(`<div class="jan" style="pointer-events:none"><div class="cam" style="--z:3"><svg viewBox="0 0 1000 1400">${nuvem(NUV_F,NC[1],NC[2])}</svg></div></div>`)}
<div class="et ${C.etiqueta||""}">${esc(C.nome)}<i>${INFO[rar][1]}</i>${etOv}</div></div>
<div class="face verso"><div class="mold"></div><div class="forro" style="background-image:${estampa(C.estampa,["#fff"],P.b)}"></div>${full(cv.svg,"cos")}<div class="tag"><b>${esc(C.nome)}</b><small>${INFO[rar][0]}</small><p>${esc(C.frase)}</p><div>${cuid}</div>${C.cuidado?`<em>${esc(C.cuidado)}</em>`:""}</div></div></div></div>`);
 marca("montar.desenhar",T1);const cena=q(".cena",host),T2=performance.now(),X=prep(cena,C,cams,resolver,M,mf,sfm);marca("montar.prep",T2);return ligar(host,cena,C,{luz,con,X,len:camL?{cfg:LC,cam:camL,ctr:cams.find(c=>c.nome==LC.centroCamada)||camL,url:resolver(camL.arq)}:null},op)}
/* ---- Níveis de qualidade (PC fraco) ----
   Nos primeiros quadros de inclinação mede-se o intervalo entre quadros, mas SÓ quando a medida é limpa: aba visível e com foco, carta fora do modo leve, fora da abertura, fila de canvas parada e depois de 500 ms de movimento (o início paga compilação de shader e camadas novas).
   Janela de 40 amostras (as 3 primeiras caem). Janela ruim = p90 acima de 36 ms (economia de energia do Windows limita a 30 fps = ~33 ms por quadro; isso sozinho NÃO rebaixa) no completo, acima de 50 ms no econômico.
   Rebaixa (completo -> econômico -> leve) só com DUAS janelas ruins separadas por pelo menos 10 s; janela boa zera a conta. Janela boa do completo grava "completo". O nível vai para o localStorage como {v, n, ate}: vale 7 dias, depois mede de novo (vale para qualquer nível, inclusive completo).
   Sem localStorage (SecurityError em about:blank): a decisão fica só na memória da página, e a medição se repete a cada abertura do app. Nunca sobe sozinho dentro da sessão. */
const NIVEIS=["completo","economico","leve"],QK="streemu.costura.qualidade",QV=2,VALE=7*864e5,QG={nivel:null,medindo:false,amostras:[],janelas:[],cenas:new Set(),mau:0,t0:0};
const lerQ=()=>{try{const j=JSON.parse(localStorage.getItem(QK)||"null");if(j&&j.v===QV&&NIVEIS.includes(j.n)&&j.ate>Date.now())return j.n}catch(e){}return null};
const gravarQ=n=>{try{localStorage.setItem(QK,JSON.stringify({v:QV,n,ate:Date.now()+VALE}))}catch(e){}};
const qualidadeGlobal=()=>{if(!QG.nivel){const n=lerQ();QG.nivel=n||"completo";QG.medindo=n!="completo"&&n!="leve";QG.guardado=n}return QG.nivel};
const p90=a=>{const s=[...a].sort((x,y)=>x-y);return s[Math.min(s.length-1,Math.floor(s.length*.9))]};
const medeAgora=c=>!document.hidden&&document.hasFocus()&&!c.classList.contains("leve")&&!(FILA.length||rodando);
function amostra(dt,c,S,t){if(!QG.medindo)return;
 if(!medeAgora(c)||S.abrindo||t-S.tmv<500||dt>250||dt<=0){QG.amostras.length=0;return}
 QG.amostras.push(dt);if(QG.amostras.length<43)return;
 const m=QG.amostras.slice(3),v=p90(m),de=QG.nivel,ruim=v>(de=="completo"?36:50),agora=Date.now();QG.amostras=[];
 let para=de;
 if(!ruim){QG.mau=0;if(de=="completo"){QG.medindo=false;gravarQ("completo")}}
 else if(!QG.mau||agora-QG.mau>12e4)QG.mau=agora; // primeira janela ruim (ou a anterior ficou velha demais)
 else if(agora-QG.mau>=1e4){para=de=="completo"?"economico":"leve";QG.mau=0}
 QG.janelas.push({de,para,p90:Math.round(v*10)/10,n:m.length,ruim});if(QG.janelas.length>20)QG.janelas.shift();
 if(para!=de){QG.nivel=para;gravarQ(para);QG.medindo=para=="economico";for(const r of QG.cenas)if(r.c.isConnected)r.aplica(); else QG.cenas.delete(r)}
 else if(de=="economico"&&!ruim){QG.medindo=false;gravarQ("economico")}}
const medidasDe=f=>({nivel:f||QG.nivel||qualidadeGlobal(),forcado:!!f,medindo:QG.medindo,amostras:QG.amostras.map(v=>Math.round(v*10)/10),janelas:QG.janelas.slice()});
/* ---- Lente gravitacional e momento "continua" (carta única "Mumu brilhante") ----
   Só o fundo distorce (shader WebGL num <canvas> sobre a <img> do fundo; a Mumu e o resto não). A lente é a de uma massa pontual com núcleo suave: cada ponto da tela mostra o céu de
   src = d·(1 − E²/(|d|² + S²)), d = distância ao centro em unidades de largura (y × 1,4). Dentro do raio E o céu aparece espelhado (o anel de Einstein); fora da imagem some para o escuro.
   A MESMA fórmula gerou o fundo-leve.webp (_local/cartas/lente-estatica.py): mude uma, mude a outra.
   A força não é a posição do mouse, é o movimento: parada = 0; cada mexida da inclinação soma energia (acima de uma zona morta) e, quando para, a energia volta a 0 em "volta" ms. A força que se vê
   segue a energia com inércia (~140 ms) por uma curva suave e vai até "pico" (fração da largura). O centro acompanha o parallax da camada "centroCamada" (o mini buraco, que está nas mãos).
   O estado B (classe est-b na cena: a Mumu B, o mini buraco e as partículas "estado":"b") liga quando a força passa de "limiar" do pico e desliga um pouco abaixo (histerese).
   Parada = pose A (mãos fechadas) e lente reta; mexer (inclinar, hover, bordas, arrastar o dedo) vai à pose B com a lente distorcendo de forma progressiva até o pico; parada por OCIOSO ms a energia cai a 0 em VOLTA ms e a carta volta à A (o laço para em e=0).
   PC fraco (nível econômico ou leve por desempenho): a lente segue viva, a ~30 fps e com o canvas a 75%. Sem WebGL (ou GPU só por software), com contexto perdido, no modo leve da live e com movimento reduzido: sem laço; mexer liga a pose B
   com o fundo-leve.webp (a lente estática) e, parada, volta à A (nada de clique). Por quadro só redesenha um quadrado, e só quando a força ou o centro mudaram. */
const LENTE_VS="attribute vec2 a;varying vec2 v;void main(){v=vec2(a.x*.5+.5,.5-a.y*.5);gl_Position=vec4(a,0.,1.);}",
 LENTE_FS="#ifdef GL_FRAGMENT_PRECISION_HIGH\nprecision highp float;\n#else\nprecision mediump float;\n#endif\nvarying vec2 v;uniform sampler2D T;uniform vec2 C;uniform float E,S,W,B;void main(){vec2 d=(v-C)*vec2(1.,1.4);float r2=dot(d,d);vec2 s=d*(1.-E*E/(r2+S*S));if(W!=0.){float a=W*exp(-r2*9.),cs=cos(a),sn=sin(a);s=vec2(cs*s.x-sn*s.y,sn*s.x+cs*s.y);}vec2 u=C+s*vec2(1.,1./1.4);vec3 c=texture2D(T,u).rgb;float b=min(min(u.x,1.-u.x),min(u.y,1.-u.y));c=mix(vec3(.02,.02,.06),c,smoothstep(-.06,0.,b));c*=mix(1.,smoothstep(S*.5,S*1.6,sqrt(r2)),smoothstep(0.,.02,E));if(B!=1.)c*=B;gl_FragColor=vec4(c,1.);}",
 CQX=.01/.896,CQY=.01/(.896*1.4),sua=t=>{t=lim(t,0,1);return t*t*(3-2*t)}; // 1 cqw em fração da largura e da altura da janela (89,6% da carta)
// compila e liga o shader da lente (chamadas assíncronas para a GPU: nada espera aqui) e depois espera ficar pronto. Com KHR_parallel_shader_compile a espera é em timers curtos; sem ela, o primeiro getProgramParameter trava até a GPU acabar.
// fora(promessa) = a espera que não conta como tempo de thread (P.fora na fila)
const LENTE_GL={alpha:false,antialias:false,depth:false,stencil:false,powerPreference:"low-power",failIfMajorPerformanceCaveat:true};
function compilaLente(gl){const sh=(tp,src)=>{const o=gl.createShader(tp);gl.shaderSource(o,src);gl.compileShader(o);return o},pg=gl.createProgram(),vs=sh(gl.VERTEX_SHADER,LENTE_VS),fs=sh(gl.FRAGMENT_SHADER,LENTE_FS);gl.attachShader(pg,vs);gl.attachShader(pg,fs);gl.linkProgram(pg);return{pg,vs,fs}}
async function esperaLente(gl,{pg,vs,fs},fora=x=>x){const pc=gl.getExtension("KHR_parallel_shader_compile");if(pc){const e0=performance.now();while(!gl.getProgramParameter(pg,pc.COMPLETION_STATUS_KHR)&&performance.now()-e0<4000)await fora(dorme(6))}
 if(!gl.getShaderParameter(fs,gl.COMPILE_STATUS)||!gl.getShaderParameter(vs,gl.COMPILE_STATUS))throw new Error("shader");if(!gl.getProgramParameter(pg,gl.LINK_STATUS))throw new Error("programa")}
/* Aquecimento da lente: a primeira lente da página custava de 0,4 a 0,9 s numa thread só (a GPU sobe o processo, cria o contexto e compila o shader), e caía justo na abertura da carta ou na antecipação da revelação.
   aquecerLente() faz isso uma vez, com a página parada e em etapas curtas (um contexto de 1 pixel com o MESMO shader, liberado em seguida); quem abre a carta depois só paga a textura. Quem chama (a página do fichário, a da revelação) só chama fora do modo leve e fora do movimento reduzido;
   a grade não monta cartas por causa disso (só sobe o processo da GPU e compila o shader). Sem WebGL, falha quieto */
let AQUECIDA=null,RESERVA=null,RESERVA_T=0;
// a reserva é o contexto WebGL do aquecimento, com o shader já ligado, à espera da primeira carta (que o adota no lugar do seu canvas). Sem uso em 2 min, é liberada. Criar o contexto ao abrir a carta custava 0,3 a 0,6 s (a GPU está ocupada com a própria carta); adotar um já pronto, ~0
const pegaReserva=()=>{const r=RESERVA;RESERVA=null;clearTimeout(RESERVA_T);return r&&!r.gl.isContextLost()?r:null},
 soltaReserva=()=>{const r=RESERVA;RESERVA=null;AQUECIDA=null;try{if(r){const x=r.gl.getExtension("WEBGL_lose_context");if(x)x.loseContext();r.cv.remove()}}catch(e){}};
const aquecerLente=()=>AQUECIDA||(AQUECIDA=(async()=>{let gl=null,cv=null;try{let t=performance.now();const et=async n=>{poeMarca({n:"lente.aquece."+n,d:+(performance.now()-t).toFixed(1)});await cede();t=performance.now()};
 await cede();cv=tela(16,16);cv.style.cssText="position:fixed;left:-99px;top:0;width:16px;height:16px;pointer-events:none";document.body.append(cv);gl=cv.getContext("webgl",LENTE_GL);if(!gl)return;await et("contexto");const pr=compilaLente(gl);await et("compila");await esperaLente(gl,pr);gl.useProgram(pr.pg);await et("liga");cv.remove();cv.style.cssText="";RESERVA={cv,gl,pr};RESERVA_T=setTimeout(soltaReserva,12e4);gl=null}catch(e){poeMarca({n:"erro=lente.aquece",erro:String(e&&(e.name||e.message)||e).slice(0,60)})}finally{try{if(gl){const x=gl.getExtension("WEBGL_lose_context");if(x)x.loseContext()}if(cv&&!RESERVA)cv.remove()}catch(e){}}})());
function lente(c,len,M,gl0){let cv=q(".lente-gl",c);if(!cv)return null;
 const cfg=len.cfg,PICO=lim(+cfg.pico||.3,.02,.6),SOMBRA=lim(+cfg.sombra||.03,.005,.2),LIM=lim(+M.limiar||.35,.05,.95),VOLTA=lim(+M.volta||3000,500,20000),OCIOSO=lim(cfg.ocioso==null?1500:+cfg.ocioso,0,20000),MORTA=.002,GANHO=lim(+M.ganho||.3,.05,2),ZM=lim(M.morta==null?.05:+M.morta,0,.5),
  // onde o ponto p (fração da imagem da camada) cai na tela (fração da janela), com a MESMA conta do CSS: o parallax da camada, a escala dela e, se tem "sai", o avanço (.av, ancorado na base com acima:true).
  // p' = O + avanço + escalaAv * (escala * (p - O) + parallax). O mini buraco vive dentro da camada da Mumu B (campo "em"), então colado nas mãos; o centro da lente é este ponto
  geo=cm=>{const z=+cm.z||0,sB=(1+Math.abs(z)*.022)*(cm.escala||1),O=Array.isArray(cm.origem)?cm.origem:[.5,cm.escala?1:.5],sa=cm.sai,ax=sa?+sa.alcance||8:0,bs=sa?sa.escala??.1:0,ac=!!(sa&&sa.acima);
   return(p,x,y)=>{const d=Math.min(1,Math.hypot(x,y));let sA=1,tx=0,ty=0;
    if(sa){sA=1+d*bs;tx=-x*ax*CQX;if(ac){ty=(Math.max(0,-y*ax)+Math.max(y,0))*CQY;sA+=Math.max(y,0)*ax*.008}else ty=-y*ax*CQY}
    return[O[0]+tx+sA*(sB*(p[0]-O[0])+x*z*CQX),O[1]+ty+sA*(sB*(p[1]-O[1])+y*z*CQY)]}},
  gc=geo(len.ctr),gf=len.cam,zf=+gf.z||0,sf=(1+Math.abs(zf)*.022)*(gf.escala||1),c0=Array.isArray(cfg.centro)?cfg.centro:[.5,.58],
  // de volta, onde fica na imagem do fundo (que tem só parallax e escala)
  centro=(x,y)=>{const[sx,sy]=gc(c0,x,y);return[.5+(sx-.5-x*zf*CQX)/sf,.5+(sy-.5-y*zf*CQY)/sf]},
  L={pronto:false,oc:0,reta:false,e:0,f:0,p:0,t:0,fix:null,dE:-1,dx:0,dy:0,gl:null,desenha:null};
 // O que custava ~0,55 s num passo só (GPU fria): criar o contexto, compilar/ligar o shader (a chamada de status espera a GPU) e subir a textura. Agora cada etapa é um passo (cede a vez entre elas, marca "lente.<etapa>")
 // e a compilação usa KHR_parallel_shader_compile quando existe: o status só é lido depois de pronto, esperando em timers curtos em vez de travar a thread. Sem a extensão, o status trava como antes
 L.espera=new Promise(r=>{L.fimEspera=r}); // resolve quando a lente ficou pronta ou desistiu (a revelação espera por ela antes de deixar clicar)
 L.inicia=()=>{if(L.iniciou)return;L.iniciou=true;agenda(c,"lente",async P=>{try{if(AQUECIDA)await P.fora(AQUECIDA); // o aquecimento já em andamento termina primeiro (shader no cache da GPU); sem ele este é o primeiro
  let t=performance.now();const et=async n=>{poeMarca({n:"lente."+n,d:+(performance.now()-t).toFixed(1)});await P();if(!c.isConnected)throw ABORTA;t=performance.now()};
  const img=await P.fora(carrega(len.url));if(!c.isConnected)throw ABORTA;t=performance.now();const {cw,sc:dpr}=tamanho(c),w=lim(Math.round(cw*.896*dpr*(c.classList.contains("q-eco")||c.classList.contains("q-leve")?.75:1)),256,1000),sp=pegaReserva() /* PC fraco: canvas a 75% (a lente é suave, o custo cai a ~56%) */;let gl,pr;
  if(sp){cv.replaceWith(sp.cv);cv=sp.cv;cv.className="lente-gl";cv.style.cssText="";cv.width=w;cv.height=Math.round(w*1.4);gl=sp.gl;pr=sp.pr;L.gl=gl;gl.useProgram(pr.pg);await et("reserva")} // o contexto e o shader do aquecimento: nada de GPU fria neste passo
  else{cv.width=w;cv.height=Math.round(w*1.4);gl=cv.getContext("webgl",LENTE_GL);if(!gl)throw new Error("sem webgl");L.gl=gl;await et("contexto");
   pr=compilaLente(gl);await et("compila");await esperaLente(gl,pr,P.fora);if(!c.isConnected)throw ABORTA;t=performance.now();gl.useProgram(pr.pg);await et("liga")}
  const{pg}=pr;
  gl.bindBuffer(gl.ARRAY_BUFFER,gl.createBuffer());gl.bufferData(gl.ARRAY_BUFFER,new Float32Array([-1,-1,1,-1,-1,1,1,1]),gl.STATIC_DRAW);const la=gl.getAttribLocation(pg,"a");gl.enableVertexAttribArray(la);gl.vertexAttribPointer(la,2,gl.FLOAT,false,0,0);
  gl.bindTexture(gl.TEXTURE_2D,gl.createTexture());for(const[k,v]of[[gl.TEXTURE_WRAP_S,gl.CLAMP_TO_EDGE],[gl.TEXTURE_WRAP_T,gl.CLAMP_TO_EDGE],[gl.TEXTURE_MIN_FILTER,gl.LINEAR],[gl.TEXTURE_MAG_FILTER,gl.LINEAR]])gl.texParameteri(gl.TEXTURE_2D,k,v);await et("buffers");
  gl.texImage2D(gl.TEXTURE_2D,0,gl.RGB,gl.RGB,gl.UNSIGNED_BYTE,img); // sem CORS (imagem de outra origem sem o cabeçalho) isto lança SecurityError: a carta cai para o modo estático
  await et("textura");
  const uC=gl.getUniformLocation(pg,"C"),uE=gl.getUniformLocation(pg,"E"),uW=gl.getUniformLocation(pg,"W"),uB=gl.getUniformLocation(pg,"B");gl.uniform1f(gl.getUniformLocation(pg,"S"),SOMBRA);gl.viewport(0,0,w,cv.height);
  L.desenha=(E,x,y,W=0,B=1)=>{gl.uniform2f(uC,x,y);gl.uniform1f(uE,E);gl.uniform1f(uW,W);gl.uniform1f(uB,B);gl.drawArrays(gl.TRIANGLE_STRIP,0,4)};
  cv.addEventListener("webglcontextlost",e=>{e.preventDefault();L.pronto=false;c.classList.add("sem-gl")});
  L.desenha(0,.5,.5);cv.classList.add("pr");L.pronto=true;await et("1o-desenho")}catch(e){L.pronto=false;if(e===ABORTA)L.solta();else c.classList.add("sem-gl");throw e}finally{L.fimEspera()}},true,gl0?()=>true:null)}; // na frente da fila: é a graça da carta
 L.solta=()=>{try{L.pronto=false;if(L.gl){const x=L.gl.getExtension("WEBGL_lose_context");if(x)x.loseContext()}}catch(e){}};
 // um quadro da lente. dyn = a lente está viva (não é modo leve nem movimento reduzido, e o WebGL está pronto); fora = o mouse saiu da carta (a volta da inclinação ao centro não conta como mexida)
 L.centro=centro;L.passo=(x,y,ant,t,dyn,fora,abre)=>{if(L.roteiro){L.t=t;return false}const dt=L.t?lim(t-L.t,1,100):16;L.t=t;let p;
  if(L.fix!=null){p=L.fix;L.e=L.f=0}
  else{if(!dyn||abre){L.e=L.f=0}
   else{const mov=Math.hypot(x-ant[0],y-ant[1]);L.reta=fora&&Math.hypot(x,y)<.03; // reta e ociosa = o ponteiro saiu e a inclinação voltou ao centro
    if(!fora&&mov>MORTA){L.e=Math.min(1,L.e+(mov-MORTA)*GANHO);L.oc=0}else{L.oc+=dt;if(L.oc>OCIOSO)L.e=Math.max(0,L.e-dt/VOLTA)} // parada (com o ponteiro dentro ou fora da carta): passado o OCIOSO a energia cai a 0 em VOLTA ms e a carta volta à pose A;
    L.f+=(L.e-L.f)*(1-Math.exp(-dt/140));if(!L.e&&L.f<.002)L.f=0}
   p=L.f<=ZM?0:sua((L.f-ZM)/(1-ZM))}
  L.p=p;
  if(dyn){const b=c.classList.contains("est-b");if(!b&&p>LIM)c.classList.add("est-b");else if(b&&p<LIM*.85)c.classList.remove("est-b");
   const E=PICO*p,[cx,cy]=centro(x,y);if(Math.abs(E-L.dE)>.0006||(E>0&&(Math.abs(cx-L.dx)>.0003||Math.abs(cy-L.dy)>.0003))){L.desenha(E,cx,cy);L.dE=E;L.dx=cx;L.dy=cy}}
  else L.dE=-1;
  return dyn&&L.fix==null&&(Math.abs(L.f-L.e)>.002||L.e>0)}; // o laço roda enquanto há energia (esperando o OCIOSO ou caindo); com e=0 e f=0 ele para
 // para a abertura "buraco-negro": o roteiro desenha a lente com a própria força, giro (W) e brilho (B); roteiro=true cala o passo() normal. sustenta() entrega a lente no pico, já relaxando como se o ponteiro tivesse saído
 L.PICO=PICO;L.OCIOSO=OCIOSO;L.VOLTA=VOLTA;L.ZM=ZM;L.pos=()=>gc(c0,0,0); // onde o centro cai na janela (fração)
 L.quadro=(E,W,B)=>{const[cx,cy]=centro(0,0);L.desenha(E,cx,cy,W,B);L.dE=-1};
 L.sustenta=()=>{L.roteiro=false;L.e=L.f=1;L.oc=Math.max(0,OCIOSO-300);L.dE=-1};
 return L}
/* ---- Aberturas ----
   O campo "abertura" da carta (ou da receita da raridade) escolhe uma entrada daqui. Carta única com abertura própria é uma entrada nova, sem mexer no abrir():
   corre(k) toca a abertura e só devolve quando ela termina (true), ou false se foi cancelada no meio (outra abertura começou). k = o contexto do abrir():
   c (a cena), C (a carta), S (o estado da carta), Ln (a lente, se tem), A (anima por seletor: WAAPI com fill both), aura(atraso, duração), vivo(), set(nome, número) (variável CSS), mk(ligado) (máscara da costura),
   puxa() (a cordinha), ACENDE (ms até a música resolver, vem do app), op (as opções do montar), nivel() (qualidade em uso), estatica() (carta sem lente animada).
   Cada entrada pode trazer gl:true (a abertura precisa da lente WebGL; ela sobe já no montar, na frente da fila, em vez de esperar a carta abrir). */
const ABERTURAS={
 luz:{async corre({c,S,A,aura,vivo,puxa,ACENDE}){S.corda=true;c.classList.add("ap");aura(ACENDE+30);A(".frente",[{opacity:0,transform:"translateY(5%) scale(.93)"},{opacity:1,transform:"none"}],{duration:900});A(".tr",[{strokeDasharray:"0 4600"},{strokeDasharray:"4600 0"}],{duration:1500,easing:"ease-in-out"});A(".fos.j",[{opacity:0},{opacity:1}],{delay:900,duration:700,fill:"backwards"});
  await dorme(ACENDE-120);if(!vivo())return false;puxa();await dorme(120);if(!vivo())return false;S.corda=false;c.classList.remove("ap");c.querySelectorAll(".tr").forEach(e=>e.getAnimations().forEach(a=>a.cancel()));A(".giro",[{scale:1},{scale:1.04},{scale:1}],{duration:600,fill:"none"});await dorme(1100);return true}},
 constelacao:{async corre({c,S,A,aura,vivo,set}){S.k=0;set("--k",0);A(".frente>:not(.ct):not(.sai)",[{opacity:0},{opacity:1}],{delay:1500,duration:650});A(".solta .cam",[{translate:"0 34%"},{translate:"0 -2.5%",offset:.7},{translate:"0 0"}],{delay:1750,duration:1000,easing:"ease-out"});aura(2500,1200);
  const t0=performance.now();await new Promise(r=>{const l=n=>{if(!vivo())return r();const p=lim((n-t0)/1500,0,1);S.k=p<.5?2*p*p:1-(2-2*p)**2/2;set("--k",S.k);p<1?requestAnimationFrame(l):r()};requestAnimationFrame(l)});if(!vivo())return false;c.classList.add("ok");await dorme(2100);return true}},
 linha:{async corre({A,aura,mk}){mk(true);A(".frente>:not(.sai)",[{opacity:0},{opacity:1}],{delay:500,duration:450});A(".frente",[{transform:"translateY(5%) scale(.94)"},{transform:"none"}],{delay:300,duration:800});A(".ln",[{strokeDashoffset:"1"},{strokeDashoffset:"0"}],{delay:350,duration:900,easing:"ease-in-out"});aura(900);await dorme(1900);return true}},
 /* "Horizonte de eventos" (Mumu brilhante). Tempo em ms de uma linha de 2900 ms, esticada para DUR (= ACENDE - 90: o pouso cai no acorde final da música; o app só passa ACENDE, a trilha não muda):
    0-400 o escuro (céu a 6%, Mumu e frente invisíveis, uma luz dourada no lugar das mãos); 400-1400 a lente cresce e o céu gira em espiral para o centro (uniform W do shader);
    1400-2200 passa do pico (x1,5): quase só o anel em volta da sombra, e a moldura e o fio se costuram pelo traço .ln; 2200-2900 o estalo: o espaço solta como elástico (overshoot curto, giro volta a 0),
    a Mumu sai do centro já no estado B (est-b) e a lente fica no pico. O resto (aura no pouso, o relaxamento lento, a volta ao A) é a regra normal da lente: fim() entrega a lente no pico com o ponteiro "fora".
    Sem WebGL ou com a lente parada: o fundo-leve (curvado) dissolve para o céu reto, a Mumu aparece em B e, no fim, volta ao A (regra estática). op.pausa (só teste, Debug) congela a abertura em t ms */
 "buraco-negro":{gl:true,
  async corre(k){const{c,C,Ln,A,aura,vivo,mk,ACENDE,op,nivel,estatica}=k;
   // o escuro vem ANTES da espera pela lente: a carta já está pintada e piscaria inteira antes de escurecer. Opacidade 0 em tudo (a espera é descontada do DUR, para o pouso seguir no acorde)
   mk(true);const nat=[...c.querySelectorAll(".jac,.jan .fo")].map(e=>[e,+getComputedStyle(e).opacity]),
    pre=A(".frente>.mold,.frente>.cantos,.frente>.et,.jan .cam,.jan .fo,.jac",[{opacity:0},{opacity:0}],{duration:1e7}),e0=performance.now();
   if(Ln&&Ln.iniciou&&!Ln.pronto&&!c.classList.contains("sem-gl")){while(!Ln.pronto&&!c.classList.contains("sem-gl")&&performance.now()-e0<1200){await dorme(25);if(!vivo())return false}} // a lente já subiu no montar (na frente da fila); na revelação ela já está pronta (a antecipação dura 1,4 s). No máximo 1,2 s de espera, depois cai no estático
   const espera=performance.now()-e0,gl=!!Ln&&Ln.pronto&&!estatica(),pausa=op.pausa!=null&&isFinite(+op.pausa)?Math.max(0,+op.pausa):null,DUR=lim(ACENDE-90-(pausa==null?espera:0),1400,5000),X=DUR/2900,T=ms=>ms*X,FIM=k.FIM=DUR+700,PICO=Ln?Ln.PICO:.3,ct=C.lente&&Array.isArray(C.lente.centro)?C.lente.centro:[.5,.58]; // com op.pausa a linha do tempo não encolhe com a espera: os quadros de teste ficam comparáveis
   if(gl)Ln.quadro(0,0,.06); // o céu já escuro por baixo antes de soltar o escuro de cima
   pre.forEach(a=>a.cancel());nat.forEach(([e,o])=>e.animate([{opacity:0},{opacity:o}],{delay:T(2250),duration:T(450),fill:"both",easing:"ease-out"}));
   poeMarca({n:"abertura:buraco-negro:"+(gl?"gl":"estatica")}); // em MotorCostura.marcas: qual caminho a abertura tomou
   const curva=t=>{if(t<400)return[0,0,.06];if(t<1400){const u=sua((t-400)/1000);return[PICO*u,3.2*u,.06+.7*u]}
    if(t<2200){const u=sua((t-1400)/800);return[PICO*(1+.5*u),3.2+2.4*u,.76+.04*u]}
    if(t>=2900)return[PICO,0,1];const u=(t-2200)/700,f=Math.exp(-3*u)*Math.cos(1.8*Math.PI*u);return[PICO*(1+.5*f),5.6*f,.8+.2*sua(u)]};
   const jan=q(".jan",c),[px,py]=Ln?Ln.pos():ct;
   if(jan){const d=document.createElement("div");d.className="pto";d.style.left=f1(px*100)+"%";d.style.top=f1(py*100)+"%";jan.append(d)}
   A(".pto",[{opacity:0,scale:.3},{opacity:1,scale:1,offset:.14},{opacity:.95,scale:1.15}],{duration:T(2300)});
   A(".pto",[{opacity:.95,scale:1.15},{opacity:0,scale:3.4}],{delay:T(2300),duration:T(500),easing:"ease-out",fill:"forwards"}); // fill forwards (e não both) nas animações que vêm depois de outra no mesmo elemento: o backwards delas taparia a anterior
   A(".jan .cam[data-n=frente]",[{opacity:0},{opacity:1}],{delay:T(2250),duration:T(450)});
   A(".frente>.mold,.frente>.cantos,.frente>.et",[{opacity:0},{opacity:1}],{delay:T(1400),duration:T(700)});
   A(".ln",[{strokeDashoffset:"1"},{strokeDashoffset:"0"}],{delay:T(1400),duration:T(800),easing:"ease-in-out"});
   const mA=".jan .cam[data-estado=a]",mB=".jan .cam[data-estado=b]"; // a Mumu sai do centro (a posição do mini buraco): escala e translate em volta da base da camada, a conta fecha com origem [.5, 1]
   A(mB,[{opacity:0,scale:.35,translate:`${f1(.65*(ct[0]-.5)*100)}% ${f1(.65*(ct[1]-1)*100)}%`},{opacity:1,scale:1,translate:"0% 0%"}],{delay:T(2200),duration:T(600),easing:"cubic-bezier(.2,1.25,.4,1)"});
   if(gl)A(mA,[{opacity:0},{opacity:0}],{duration:FIM});
   else{A(".jan .cam[data-n=fundo]",[{opacity:.1},{opacity:.1,offset:.25},{opacity:1}],{duration:T(1500)});A(".lente-leve",[{opacity:1},{opacity:1,offset:.4},{opacity:0}],{duration:T(2200)});
    A(mA,[{opacity:0},{opacity:0,offset:(FIM-260)/FIM},{opacity:1}],{duration:FIM});A(mB,[{opacity:1},{opacity:0}],{delay:FIM-260,duration:260,easing:"linear",fill:"forwards"})}
   aura(DUR-250,1000);
   if(gl)Ln.roteiro=true;
   if(pausa!=null){const tp=Math.min(pausa,FIM-1);for(const a of c.getAnimations({subtree:true}))if(!(a instanceof CSSAnimation)&&!(a instanceof CSSTransition)){a.pause();a.currentTime=tp}
    if(gl){const[E,W,B]=curva(tp/X);Ln.quadro(E,W,B)}
    if(gl&&(tp>=T(2200)||pausa>=FIM))c.classList.add("est-b");
    return pausa<FIM?"pausa":true}
   if(!gl){await dorme(FIM);return vivo()}
   let b=false,fin=false,ult=0;const t0=performance.now();
   await Promise.race([new Promise(r=>{const l=n=>{if(!vivo())return r();const ms=n-t0;
     if(nivel()!="completo"&&n-ult<25&&ms<FIM){requestAnimationFrame(l);return}ult=n;
     if(!b&&ms>=T(2200)){b=true;c.classList.add("est-b")}
     if(!fin){const[E,W,B]=curva(ms/X);Ln.quadro(E,W,B);fin=ms>=T(2900)}
     ms<FIM?requestAnimationFrame(l):r()};requestAnimationFrame(l)}),dorme(FIM+400)]); // rAF não roda com a janela escondida: o prazo evita esperar para sempre
   if(!vivo())return false;c.classList.add("est-b");if(!fin)Ln.quadro(PICO,0,1);return true},
  // depois de limpa(): a lente fica no pico e relaxa pela regra normal (o ponteiro conta como fora até mexer: se ele já estava na carta e mexe, a força segura). Com op.pausa além do fim, a foto pega a lente já relaxando
  fim({c,S,Ln,op,FIM,inclinar}){if(!Ln||!Ln.roteiro)return;Ln.sustenta();S.fp=true;inclinar(0,0);
   if(op.pausa!=null&&+op.pausa>FIM&&c.lenteTeste){const e=lim(1-Math.max(0,+op.pausa-FIM-300)/Ln.VOLTA,0,1);c.lenteTeste(e<=Ln.ZM?0:sua((e-Ln.ZM)/(1-Ln.ZM)))}}},};
function ligar(host,c,C,{luz:u,con,X,len},op){
 const ACENDE=op.acende||2220;c.classList.toggle("leve",!!op.leve);c.classList.toggle("sempre",!!op.sempre);
 // nível de qualidade (PC fraco, medido sozinho; NÃO é o modo leve, que só a pessoa liga): "completo", "economico" ou "leve" (os dois últimos: sem partículas, relevo com luz fixa, metade do paetê, ~30 fps, canvas da lente a 75%; foil, costura, paralaxe e lente seguem vivos).
 // op.qualidade força o nível desta carta (teste e bancada); sem ele vale o da sessão, medido nos primeiros quadros da primeira carta e guardado no localStorage
 const forca=NIVEIS.includes(op.qualidade)?op.qualidade:null,nivel=()=>forca||qualidadeGlobal(),
  aplica=()=>{const n=nivel();c.classList.toggle("q-eco",n!="completo");c.classList.toggle("q-leve",n=="leve")},reg={aplica,c};
 aplica();if(!forca){for(const r of QG.cenas)if(!r.c.isConnected)QG.cenas.delete(r);QG.cenas.add(reg)}
 const parado=()=>c.classList.contains("leve")||(QUIETO&&!op.sempre), // modo leve (a pessoa ligou) e movimento reduzido do Windows (só a revelação passa sempre e o ignora): foil e costura ficam no estado neutro, sem facho nem luz; é acessibilidade e não liga o botão do app
  S={a:[0,0],v:[0,0],s:[0,0],k:0,raf:0,fora:0,corda:false,abrindo:false,desfaz:false,tok:0,t0:0,ult:0,mv:0,tmv:0,abriu:false,espera:false},herdadas=criaHerdadas(c,()=>parado()),set=herdadas.set;
 // Estelar: o brilho lento dos pontos de luz só corre com a carta à vista (a classe .vista; sem IntersectionObserver, ficam parados)
 const vista=c.classList.contains("ac3")&&typeof IntersectionObserver!="undefined"?new IntersectionObserver(es=>c.classList.toggle("vista",es[es.length-1].isIntersecting)):null;if(vista)vista.observe(c);
 // fila de foils de canvas: só anda com a carta fora da abertura, e depois que ela abriu ou ficou 3 s montada (em qualquer nível: fichário, modo leve e grade "todas" nunca abrem); aba escondida segura a fila
 c._livre=()=>!S.abrindo&&!document.hidden&&(S.abriu||S.espera);const espera=setTimeout(()=>{S.espera=true;acordaFila()},3000);
 // lente (momento "continua"): o WebGL sobe na fila, depois da abertura; ate la a carta e a de sempre (fundo reto, estado A). Exceção: a abertura "buraco-negro" (gl:true) o põe na frente da fila já no montar
 const Ln=len?lente(c,len,C.momento||{},!!(ABERTURAS[C.abertura]||{}).gl):null;
 // o contexto WebGL só nasce com a lente viva: nada de GPU no modo leve (que só a pessoa liga; no WinForms também a live no ar), com movimento reduzido do Windows (salvo na revelação, que passa sempre) nem na grade "virar todas"; o nível de qualidade (PC fraco) NÃO desliga a lente. Quando o leve desliga, c.religa() (e o 1º quadro de inclinação) abrem
 // A lente fica viva no nível leve por desempenho (PC fraco: ~30 fps, canvas menor, efeitos mantidos); só o modo leve da live (classe .leve) e o movimento reduzido a trocam pela imagem estática
 const lenteViva=()=>!(c.classList.contains("leve")||(QUIETO&&!op.sempre)),
  liga=()=>{if(Ln&&!Ln.iniciou&&lenteViva())Ln.inicia()};c.religa=liga;liga();
 const estatica=()=>!!Ln&&(!lenteViva()||c.classList.contains("sem-gl"));
 // lente estática (live, movimento reduzido, sem WebGL): sem laço contínuo; mexer na carta liga a pose B (e o fundo curvo do fundo-leve) e, parada por OCIOSO + 60% de VOLTA, volta à A
 const mexeu=()=>{if(!Ln||S.abrindo||!estatica())return;c.classList.add("est-b");clearTimeout(S.tb);S.tb=setTimeout(()=>c.classList.remove("est-b"),Ln.OCIOSO+Ln.VOLTA*.6)};
 if(Ln)c.lenteTeste=v=>{Ln.fix=v==null||v<0?null:lim(+v,0,1);inclinar(S.a[0],S.a[1]);return `centro-x-buraco(px)=${(()=>{const h=q(".fil",c),k=q(".lente-gl",c);if(!h||!k)return"-";const r=h.getBoundingClientRect(),b=k.getBoundingClientRect(),[u,v]=Ln.centro(S.v[0],S.v[1]);return(b.left+u*b.width-(r.left+.499*r.width)).toFixed(1)+","+(b.top+v*b.height-(r.top+.578*r.height)).toFixed(1)+" larg="+Math.round(r.width)})()} pronto=${Ln.pronto} semgl=${c.classList.contains("sem-gl")} fila=${g.MotorCostura.fila()} marcas=${JSON.stringify(MARCAS.filter(m=>m.erro))} lente=${JSON.stringify(MARCAS.filter(m=>m.n=="lente"))}`}; // só teste (vitrine, STREEMU_TEST_INSIGNIA_LENTE): segura a força da lente (0 a 1 do pico), sem depender do movimento
 const luz=()=>c.classList.toggle("ap",S.corda||(!S.abrindo&&S.v[0]<(c.classList.contains("ap")?-.3:-.5)));
 function quadro(t){S.raf=0;
  if(t){if(S.t0&&!forca)amostra(t-S.t0,c,S,t);S.t0=t; // mede o intervalo entre quadros de inclinação (independe do corte de quadros do econômico)
   if(nivel()!="completo"&&t-S.ult<25){S.raf=requestAnimationFrame(quadro);return}S.ult=t} // econômico e leve por desempenho: ~30 fps
  liga();const ant=[...S.v];S.v=S.v.map((n,i)=>n+(S.a[i]-n)*.14);S.s=S.s.map((n,i)=>n+(S.v[i]-n)*.06);const [x,y]=S.v;set("--cs-px",x);set("--cs-py",y);set("--cs-d",Math.min(1,Math.hypot(x,y)));set("--cs-sx",S.s[0]);set("--cs-sy",S.s[1]);
  const mais=X&&X.ativo?X.quadro(x,y,parado(),nivel()=="completo"):false,lm=Ln?Ln.passo(x,y,ant,t||performance.now(),Ln.pronto&&!estatica(),S.fp,S.abrindo):false;if(u)luz();if(con&&!S.abrindo){if(S.desfaz){S.k=Math.max(0,S.k-.012);if(!S.k)S.desfaz=false}else if(S.k<1)S.k=Math.min(1,S.k+Math.hypot(x-ant[0],y-ant[1])*.24);set("--k",S.k);c.classList.toggle("ok",S.k>=1)}
  if(mais||lm||S.desfaz||Math.hypot(S.a[0]-x,S.a[1]-y)>.002||Math.hypot(x-S.s[0],y-S.s[1])>.004)S.raf=requestAnimationFrame(quadro);else{S.t0=0;clearTimeout(S.mv);S.mv=setTimeout(()=>{if(!S.raf)c.classList.remove("mv")},500)}}
 // .mv = movimento em curso: só aí os poucos elementos que se movem ganham will-change (camada demais estoura a memória de uma GPU integrada)
 const inclinar=(x,y)=>{const ant=S.a;S.a=[x,y];if(!S.fp&&Math.hypot(x-ant[0],y-ant[1])>.004)mexeu();if(!S.raf){clearTimeout(S.mv);if(!c.classList.contains("mv"))S.tmv=performance.now();c.classList.add("mv");S.t0=0;S.raf=requestAnimationFrame(quadro)}};
 c.onpointermove=e=>{if(S.abrindo)return;clearTimeout(S.fora);S.desfaz=false;S.fp=false;const b=c.getBoundingClientRect();inclinar(lim((e.clientX-b.left)/b.width*2-1,-1,1),lim((e.clientY-b.top)/b.height*2-1,-1,1))};
 c.onpointerleave=()=>{S.fp=true;inclinar(0,0);if(con)S.fora=setTimeout(()=>{S.desfaz=true;inclinar(0,0)},5000)};
 const virar=()=>{if(S.abrindo)return;c.classList.add("virando");c.classList.toggle("virada");setTimeout(()=>c.classList.remove("virando"),720)};
 c.onclick=()=>virar(); // a pose não depende de clique: vem do movimento (lente viva ou estática)
 const puxa=()=>{const e=q(".cord svg",c);if(e)e.animate([{transform:"translateY(0)"},{transform:"translateY(9%)"},{transform:"translateY(-2%)"},{transform:"none"}],{duration:420,easing:"ease-out"})};
 if(u&&q(".cord",c))q(".cord",c).onclick=e=>{e.stopPropagation();if(S.abrindo)return;puxa();setTimeout(()=>{S.corda=!S.corda;luz()},110)};
 const mk=on=>c.querySelectorAll(".cm").forEach(g=>on?g.setAttribute("mask",`url(#${g.dataset.mk})`):g.removeAttribute("mask")), // a máscara da abertura só existe durante a abertura (depois só custaria raster)
  limpa=()=>{c.querySelectorAll(".pto").forEach(e=>e.remove());c.getAnimations({subtree:true}).filter(a=>!(a instanceof CSSAnimation)&&!(a instanceof CSSTransition)).forEach(a=>a.cancel());mk(false)};
 // pular: monta a carta já pronta, sem a entrada (a ênfase do fichário a usa ao pular a entrada): o finally ainda libera a fila dos foils na hora, em vez de esperar os 3 s sem abrir
 async function abrir(pular){try{await abrir2(pular)}finally{S.abriu=true;acordaFila()}}
 async function abrir2(pular){const t=++S.tok,vivo=()=>t==S.tok;limpa();c.classList.remove("virada","ok","est-b");clearTimeout(S.tb);if(Ln){Ln.e=Ln.f=0;Ln.dE=-1;Ln.roteiro=false}S.corda=false;c.classList.remove("ap");if(QUIETO&&!op.sempre||pular)return;
  if(c.classList.contains("leve")){c.animate([{opacity:0},{opacity:1}],{duration:220});return}
  S.abrindo=true;S.a=S.v=[0,0];inclinar(0,0);
  const A=(s,k,o)=>[...c.querySelectorAll(s)].map(e=>e.animate(k,{fill:"both",easing:"cubic-bezier(.2,.9,.25,1)",...o})),aura=(d,f=1100)=>A(".aura",[{opacity:0,transform:"scale(.8)"},{opacity:1,transform:"none"}],{delay:d,duration:f});
  // a abertura vem do registro ABERTURAS (nome do campo "abertura"; nome que não existe vale "linha"). corre devolve false se a abertura foi cancelada no meio
  const ab=ABERTURAS[C.abertura]||ABERTURAS.linha;
  const k={c,C,S,Ln,A,aura,vivo,set,mk,puxa,ACENDE,op,nivel,estatica,inclinar},fim=await ab.corre(k);
  if(!fim||fim=="pausa")return; // pausa: só teste, a abertura fica congelada (op.pausa)
  if(!vivo())return;S.abrindo=false;limpa();acordaFila();if(ab.fim)ab.fim(k)}
 return{abrir,virar,inclinar,S,elemento:c,carta:C,get relevoPronto(){return c._rv&&c._rv.n?c._rv.pr:Promise.resolve()},get qualidade(){return nivel()},get medidas(){return medidasDe(forca)},get lentePronta(){return Ln&&Ln.iniciou&&!Ln.pronto?Ln.espera:Promise.resolve()},desligar(){if(vista)vista.disconnect();herdadas.desliga();clearTimeout(espera);clearTimeout(S.tb);QG.cenas.delete(reg);if(Ln)Ln.solta();acordaFila()}}}
/* A mesma porta do MotorInsignia: montar(host, manifest, base, {leve, animarSempre}) -> {abrir, destruir, definirLeve, elemento}.
   A carta mora num shadow root: os dois motores e as páginas do app usam classes com o mesmo nome (frente, verso, luz). */
function noApp(host,m,base,o={}){
 const casa=document.createElement("div"),raiz=casa.attachShadow({mode:"open"}),palco=document.createElement("div"),b=base?base.replace(/\/?$/,"/"):"";
 const folha=FOLHA?new Promise(r=>{const l=document.createElement("link");l.rel="stylesheet";l.onload=l.onerror=r;l.href=FOLHA;raiz.append(l)}):g.MotorCostura.folhaInline?(raiz.append(Object.assign(document.createElement("style"),{textContent:g.MotorCostura.folhaInline})),Promise.resolve()):Promise.resolve(); // folhaInline: só para a bancada (página única, sem arquivo .css)
 let morta=false,abrindo=false;palco.style.visibility="hidden";palco.style.transform="translateY(2.5%)"; // as orelhas passam do topo: sem descer, a janela do cartão corta a ponta ao inclinar
 raiz.append(palco);host.append(casa);
 const frente=g.MotorInsignia?g.MotorInsignia.momentoDaFrente(m.raridade)*1000:0; // a música da revelação resolve neste instante: é quando a luz acende
 // "camadasCostura": as camadas só do Costura (estados A e B, mini buraco); "camadas" fica para o motor antigo, que não sabe de estado e empilharia tudo
 const carta=montar(palco,{...m,camadas:(m.camadasCostura||m.camadas).map(c=>({...c,arq:c.arquivo}))},a=>b+a,{acabamento:o.acabamento,leve:o.leve,sempre:o.animarSempre,acende:frente,qualidade:o.qualidade,pausa:o.pausa});
 const mostrar=()=>{palco.style.visibility=""},imgs=()=>Promise.all([...palco.querySelectorAll("img")].map(i=>i.decode().catch(()=>{})));
 folha.then(()=>{if(!abrindo)mostrar()});
 return{
  // aquece escondida: a folha, as imagens e o relevo (matelassê da moldura, selos, etiqueta) ficam prontos ANTES de a carta aparecer; no máximo 2,5 s
  async abrir(p={}){abrindo=true;if(!p.semAquecer){const e=carta.elemento;e._aq=true;acordaFila();try{await Promise.race([Promise.all([folha,imgs(),carta.relevoPronto]),dorme(2500)])}finally{e._aq=false}}if(morta)return;mostrar();await carta.abrir(p.pular)},
  definirLeve(v){carta.elemento.classList.toggle("leve",!!v);if(v)carta.elemento.classList.remove("est-b");if(!v&&carta.elemento.religa)carta.elemento.religa()}, // virou leve no meio do gesto: volta à pose A (a lente viva parou de mandar nela)
  // a ênfase do fichário vira a carta e a inclina pelas bordas (a mão no lugar do mouse): as mesmas contas do pointermove/pointerleave, com x e y já em -1..1
  virar(){carta.virar()},
  inclinar(x,y){const S=carta.S;if(S.abrindo)return;clearTimeout(S.fora);S.desfaz=false;S.fp=false;carta.inclinar(x,y)},
  solta(){carta.S.fp=true;carta.inclinar(0,0)},
  destruir(){morta=true;carta.S.tok++;cancelAnimationFrame(carta.S.raf);clearTimeout(carta.S.fora);clearTimeout(carta.S.mv);casa.remove();carta.desligar()},
  get elemento(){return carta.elemento},
  get relevoPronto(){return carta.relevoPronto}, // o relevo e o tecido já aplicados (a ênfase só troca a imagem parada por esta carta depois disto)
  get pronta(){return carta.lentePronta}, // a lente WebGL (se a carta tem e subiu): a revelação espera por ela, no máximo 1,5 s, antes de deixar clicar
  get qualidade(){return carta.qualidade}, // nível em uso: "completo", "economico" ou "leve" (op.qualidade força)
  get medidas(){return carta.medidas}}} // {nivel, forcado, medindo, amostras (ms entre quadros da janela em curso), janelas: decisões já tomadas}
g.MotorCostura={montar,noApp,aquecerLente,PALETAS,TECIDOS,MOTIVOS,FORMAS,RECEITAS,marcas:MARCAS,fila:()=>FILA.length+(rodando?1:0)}; // marcas: custo de cada etapa (ver "Montagem sem travar a tela")
})(window);
