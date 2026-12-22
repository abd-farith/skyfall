/**
 * The print at the end: the page's own bands turned on their side, midnight left, daybreak right.
 * Across is where on the page something happened, down is when. One line falls through all of it to the download.
 */
import { $, begin, onStart, quiet, still } from './motion';
import { bands, flyTo, follow, say, spot, visits } from './star';
import { deskBusy } from './desk';

const print = $('#print'), strips = $('#strips'), svg = $<SVGSVGElement>('#fall-line'), list = $('#visits'), land = $('#land'), says = $('#chart-says');
const gold = $<SVGPathElement>('.g', svg), ink = $<SVGPathElement>('.k', svg), marks = $<SVGGElement>('.marks', svg);
const DAY = 340; let paleFrom = 0, lit = true, pts: { x: number; y: number }[] = [];
const colour = (el: Element) => getComputedStyle(el).backgroundColor;

function plot() {
  const w = print.clientWidth, small = innerWidth < 768, night = bands.slice(0, -1);
  const heights = night.map((b) => b.getBoundingClientRect().height), total = heights.reduce((a, b) => a + b, 0), room = w - DAY;
  const lefts: number[] = []; let x = 0; for (const h of heights) { lefts.push(x); x += (h / total) * room; } lefts.push(x);
  paleFrom = lefts[night.length - 1]; // the horizon strip is already pale
  const tint = (i: number) => (i === 0 ? 'rgb(8, 12, 30)' : colour(bands[i]));
  strips.replaceChildren(...bands.map((_, i) => { const s = document.createElement('i'); s.style.width = `${i < night.length ? (heights[i] / total) * room : DAY}px`; s.style.background = tint(i); return s; }));

  const all = [{ label: 'Arrived', band: 0, f: 0.4 }, ...visits], acts = all.length > 7 ? [all[0], ...all.slice(-6)] : all;
  if (small) print.style.height = ''; else print.style.height = `${Math.max(440, 243 + 44 * acts.length)}px`; // every act keeps a full row
  const last = bands.length - 1, at = (v: { band: number; f: number }) => (v.band === last ? room + 50 + v.f * 60 : lefts[v.band] + 14 + v.f * ((heights[v.band] / total) * room - 28));
  const box = print.getBoundingClientRect(), l = land.getBoundingClientRect(), end = { x: l.left - box.left + l.width / 2, y: l.top - box.top - 34 };
  const step = Math.min(62, (end.y - 78) / Math.max(1, acts.length)); pts = acts.map((v, i) => ({ x: Math.max(22, at(v)), y: 52 + i * step }));
  list.replaceChildren(...acts.map((v, i) => {
    const li = document.createElement('li'); li.textContent = v.label;
    if (small) { li.style.setProperty('--c', tint(v.band)); li.classList.toggle('pale', v.band >= last - 1); return li; }
    li.style.left = `${pts[i].x}px`; li.style.top = `${pts[i].y}px`; li.classList.toggle('pale', pts[i].x >= paleFrom); return li;
  }));
  if (!small) [...list.children].forEach((li, i) => { // labels stay on their own side of daybreak
    const wide = li.getBoundingClientRect().width + 34, limit = pts[i].x < paleFrom ? paleFrom : w; if (pts[i].x + wide > limit && pts[i].x > wide) li.classList.add('left');
  });
  const d = [...pts, end].reduce((t, q, n, a) => { if (!n) return `M${q.x} ${q.y}`; const p = a[n - 1], k = (q.y - p.y) * 0.9; return `${t}C${p.x} ${p.y + k} ${q.x} ${q.y - k} ${q.x} ${q.y}`; }, '');
  for (const p of [gold, ink]) { p.setAttribute('d', d); p.setAttribute('pathLength', '1'); }
  $('#dark-side rect').setAttribute('width', `${Math.max(0, paleFrom)}`); $('#pale-side rect').setAttribute('x', `${paleFrom}`);
  marks.replaceChildren(...pts.map(({ x: a, y: b }) => {
    const m = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    m.setAttribute('d', `M${a} ${b - 11}l1.900 9.100L${a + 11} ${b}l-9.100 1.900L${a} ${b + 11}l-1.900-9.100L${a - 11} ${b}l9.100-1.900Z`);
    m.setAttribute('class', `mark${a >= paleFrom ? ' pale' : ''}${lit ? ' lit' : ''}`); return m;
  }));
  says.textContent = visits.length ? 'The night you crossed, and what the star did for you along the way.' : 'You only watched, and that’s fine. It works when you ask.';
}

// The star rides the line whenever the print comes into view and it isn't already resting there.
let resting = false, riding = false, inView = false;
if (!still.matches) { lit = false; svg.style.setProperty('--drawn', '1'); }
plot(); addEventListener('skyfall:visit', plot); addEventListener('resize', () => { resting = false; plot(); }); addEventListener('load', plot); document.fonts?.ready.then(plot);
onStart((who) => { if (who !== 'landing') resting = false; });

async function rideHome() {
  if (riding || resting) return; riding = true;
  try {
    while (deskBusy()) await new Promise((r) => setTimeout(r, 250)); // never pull the star off a job
    if (!inView) return;
    const r = begin('landing');
    if (innerWidth < 768) { plot(); say(''); const p = spot(land, 0.5, 0); await flyTo({ x: p.x, y: p.y - 30 }, r, { small: true, trail: false, follow: false }); } else {
      lit = still.matches; if (!lit) svg.style.setProperty('--drawn', '1'); plot();
      const line = ink.cloneNode() as SVGPathElement; line.removeAttribute('pathLength'); line.setAttribute('style', 'visibility:hidden'); svg.append(line);
      const ms = Math.min(2600, Math.max(1400, 1000 + 0.6 * line.getTotalLength()));
      try { await follow(line, ms, r, paleFrom, (y) => pts.forEach((p, i) => { if (y >= p.y - 1) marks.children[i]?.classList.add('lit'); })); lit = true; } finally { line.remove(); }
    }
    resting = true;
  } finally { riding = false; }
}
new IntersectionObserver(([e]) => { inView = e.isIntersecting; if (inView) quiet(rideHome()); }, { threshold: 0.7 }).observe(print);
