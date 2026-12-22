/** The companion: it flies over the page, leaves a trail only where it went to act, and remembers what it did. */
import { $, $$, ease, onStop, still, tween, type Run } from './motion';

type Pt = { x: number; y: number };
const NS = 'http://www.w3.org/2000/svg';
const sky = $('#sky'), star = $('#star'), bubble = $('#bubble'), words = $('#bubble p'), trails = $<SVGSVGElement>('#trails'), live = $('#live');
/** Where on the page something happened: which section, and how far down it. */
export type Visit = { label: string; band: number; f: number };
export const bands = $$('[data-band]');
export const visits: Visit[] = [];

let at: Pt | null = null; // null: still hanging at its home in the hero
const home = (): Pt => ({ x: star.offsetLeft, y: star.offsetTop });
const here = () => at ?? home();
const place = (p: Pt) => { const h = home(); at = p; star.style.transform = `translate(${p.x - h.x}px, ${p.y - h.y}px)`; };
export const isHome = () => at === null;
const dawn = () => $('#start').getBoundingClientRect().top + scrollY;

export function spot(el: Element, fx = 0.5, fy = 0.5): Pt {
  const r = el.getBoundingClientRect(), s = sky.getBoundingClientRect();
  return { x: r.left - s.left + r.width * fx, y: r.top - s.top + r.height * fy };
}

function route(a: Pt, b: Pt, drop = false) {
  const dy = b.y - a.y;
  if (Math.abs(dy) < 420) return `M${a.x} ${a.y}Q${a.x * 0.88 + b.x * 0.12} ${b.y + dy * 0.06} ${b.x} ${b.y}`; // a short hop falls first, then slides in level
  const w = sky.clientWidth, g = w - Math.max(10, Math.min(30, (w - 1312) / 4 || 10)), k = Math.sign(dy) * 150; // long trips keep to the right margin, clear of the text
  if (drop) return `M${a.x} ${a.y}C${g} ${a.y} ${g} ${a.y + k * 0.5} ${g} ${a.y + k}L${g} ${b.y - 230}C${g} ${b.y - 90} ${b.x} ${b.y - 150} ${b.x} ${b.y}`; // ends from above, so it never runs behind the words
  return `M${a.x} ${a.y}C${g} ${a.y} ${g} ${a.y + k * 0.5} ${g} ${a.y + k}L${g} ${b.y - k}C${g} ${b.y - k * 0.5} ${g} ${b.y} ${b.x} ${b.y}`;
}

function draw(cls: string, d: string) { const p = document.createElementNS(NS, 'path'); p.setAttribute('d', d); p.setAttribute('class', cls); trails.append(p); return p; }

export async function flyTo(b: Pt, r: Run, o: { small?: boolean; trail?: boolean; follow?: boolean; brief?: boolean; drop?: boolean } = {}) {
  star.classList.remove('docked');
  const a = here(); if (Math.hypot(a.x - b.x, a.y - b.y) < 3) return;
  const d = route(a, b, o.drop), late = b.y > dawn();
  const p = draw(late ? 'ink' : '', d), len = p.getTotalLength();
  if (o.trail === false || o.brief || (a.y > dawn() && !late)) p.remove(); // hops while it works, and climbing back out of daybreak, leave nothing behind
  p.style.strokeDasharray = `${len}`;
  star.classList.toggle('small', !!o.small);
  if (o.follow !== false) {
    const top = b.y + sky.getBoundingClientRect().top;
    if (top < 90 || top > innerHeight - 130) scrollTo({ top: scrollY + top - innerHeight * 0.45, behavior: still.matches ? 'auto' : 'smooth' });
  }
  await tween(o.brief ? Math.min(620, Math.max(260, len * 1.1)) : Math.min(1500, Math.max(450, len * 0.5)), (u) => {
    const e = ease(u), q = p.getPointAtLength(len * e);
    p.style.strokeDashoffset = `${len * (1 - e)}`; place({ x: q.x, y: q.y });
    star.classList.toggle('day', q.y > dawn());
  }, r);
  p.style.strokeDasharray = '';
}

/** Lets something else carry the star, such as the pointer in Drive. */
export const ride = (p: Pt) => { star.classList.remove('docked'); star.classList.add('small'); place(p); };

/** Back to where it first fell. */
export async function goHome(r: Run) { if (at) { say(''); await flyTo(home(), r, { trail: false }); at = null; star.style.transform = ''; } }

/** Rides a drawn line, for the print at the end of the page. */
export async function follow(line: SVGPathElement, ms: number, r: Run, paleFrom: number, passing: (y: number) => void) {
  const s = sky.getBoundingClientRect(), o = line.ownerSVGElement!.getBoundingClientRect(), len = line.getTotalLength();
  star.classList.remove('docked'); star.classList.add('small'); say('');
  await tween(ms, (u) => { const e = ease(u), q = line.getPointAtLength(len * e); line.ownerSVGElement!.style.setProperty('--drawn', `${1 - e}`); star.classList.toggle('day', q.x > paleFrom); place({ x: o.left - s.left + q.x, y: o.top - s.top + q.y }); passing(q.y); }, r);
}

/** Rings something, the way Guide draws on your screen. */
export async function ring(el: Element, r: Run) {
  const c = spot(el), w = el.getBoundingClientRect().width / 2 + 13, h = el.getBoundingClientRect().height / 2 + 12, k = Math.min(w, h) * 0.9;
  const p = draw('draw', `M${c.x - w * 0.2} ${c.y - h - 3}L${c.x + w - k} ${c.y - h}Q${c.x + w} ${c.y - h} ${c.x + w} ${c.y - h + k}V${c.y + h - k}Q${c.x + w} ${c.y + h} ${c.x + w - k} ${c.y + h}H${c.x - w + k}Q${c.x - w} ${c.y + h} ${c.x - w} ${c.y + h - k}V${c.y - h + k}Q${c.x - w} ${c.y - h} ${c.x - w + k} ${c.y - h}L${c.x - w * 0.05} ${c.y - h + 2}`);
  const len = p.getTotalLength(); p.style.strokeDasharray = `${len}`;
  await tween(520, (u) => { p.style.strokeDashoffset = `${len * (1 - ease(u))}`; }, r);
  return p;
}

let leftNext = false, rightNext = false;
/** The next words go on the star's right, on screens where left is the rule. */
export const speakRight = () => { rightNext = true; };
/** The next words go on the star's left. */
export const speakLeft = () => { leftNext = true; };

export function say(text: string, done = false) {
  words.textContent = text; bubble.hidden = !text; live.textContent = text;
  bubble.className = done ? 'done' : ''; if (rightNext) bubble.classList.add('right'); rightNext = false;
  // On wide screens the words sit right of the star unless they'd leave the page or the trail came from there.
  if (innerWidth > 1239 && at && !star.classList.contains('docked') && (here().x + 330 > sky.clientWidth || leftNext)) bubble.classList.add('left');
  leftNext = false;
}

/** Settles at its own place on the desk. */
export async function dock(r: Run, words: string) {
  const top = spot($('.desk'), 0, 0).y, low = spot($('.desk'), 0, 1).y, inside = here().y > top - 20 && here().y < low; // already at the desk: no line across it
  say(''); await flyTo(spot($('#dock'), 1, 0.5), r, { small: true, trail: !inside }); star.classList.add('docked'); say(words);
}

export function remember(label: string, show = true) {
  if (visits.some((v) => v.label === label)) return;
  const p = here(), top = sky.getBoundingClientRect().top;
  const band = Math.max(0, bands.findIndex((b) => { const r = b.getBoundingClientRect(); return p.y < r.bottom - top; })), r = bands[band].getBoundingClientRect();
  visits.push({ label, band, f: Math.min(1, Math.max(0, (p.y - (r.top - top)) / r.height)) });
  if (show) { const m = draw('mark', `M${p.x} ${p.y - 9}l1.700 7.300L${p.x + 9} ${p.y}l-7.300 1.700L${p.x} ${p.y + 9}l-1.700-7.300L${p.x - 9} ${p.y}l7.300-1.700Z`);
  if (p.y > dawn()) m.classList.add('ink'); }
  dispatchEvent(new CustomEvent('skyfall:visit'));
}

onStop(() => say('Stopped. Nothing else will move.'));

// Trails are drawn in page pixels. When the layout changes width they no longer fit, so start clean.
let width = innerWidth;
addEventListener('resize', () => {
  if (innerWidth === width) return; width = innerWidth;
  trails.replaceChildren(); at = null; star.style.transform = ''; star.classList.remove('small', 'day', 'docked'); say('Give me something to do on this page.');
});
