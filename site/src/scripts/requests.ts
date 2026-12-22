/** The command bar in the hero. It knows a few rehearsed requests and says so when it doesn't know one. */
import { $, $$, begin, onStart, onStop, quiet, still, tween, wait } from './motion';
import { flyTo, goHome, isHome, remember, ring, say, speakLeft, speakRight, spot } from './star';
import { runDesk } from './desk';

const form = $<HTMLFormElement>('#ask'), input = $<HTMLInputElement>('#ask-input'), page = $('#page');
const pill = $('#ask-pill'), gone = $('#gone');
let ringed: SVGPathElement | null = null;
onStart(() => { ringed?.remove(); ringed = null; });

async function pointAtDownload() {
  const r = begin(), b = $('#hero-download');
  say('');
  const g = spot($('.get'), 0, 1), phone = innerWidth < 768, x = phone ? page.clientWidth - 72 : spot(b, 1, 1).x; // just under the button, clear of its details
  await flyTo({ x, y: g.y + 48 }, r, { small: true, trail: !phone }); ringed = await ring(b, r);
  if (innerWidth > 1239) speakLeft(); else if (!phone) speakRight();
  say('There. The click is yours.', true); remember('Pointed at the download', !phone);
}

async function goLook(id: string, words: string, label: string) {
  const r = begin(), h = $(id);
  say(''); const box = document.createRange(); box.selectNodeContents(h);
  const rect = [...box.getClientRects()].pop() ?? h.getBoundingClientRect(), base = spot(h, 0, 0), own = h.getBoundingClientRect();
  await flyTo({ x: base.x + rect.right - own.left + 44, y: base.y + rect.top - own.top + rect.height / 2 }, r, { small: true, drop: true });
  say(words, true); remember(label);
}

async function askToDelete() {
  const r = begin(); if (!isHome()) await goHome(r); say(innerWidth > 1239 ? 'This one needs your Allow.' : '');
  remember('Asked before deleting the page');
  const back = document.activeElement as HTMLElement | null;
  pill.hidden = false; const [allow, deny] = $$<HTMLButtonElement>('button', pill); deny.focus();
  const close = () => { pill.hidden = true; removeEventListener('keydown', key, true); (back && back !== document.body ? back : input).focus(); };
  const no = () => { close(); say('Not deleted.', true); };
  const key = (e: KeyboardEvent) => {
    if (e.key === 'Escape') { no(); }
    if (e.key === 'Tab') { e.preventDefault(); (document.activeElement === deny ? allow : deny).focus(); }
  };
  addEventListener('keydown', key, true);
  deny.onclick = no; stopAsk = no;
  allow.onclick = () => {
    close(); page.hidden = true; gone.hidden = false; const undo = $<HTMLButtonElement>('button', gone); undo.focus();
    undo.onclick = () => { page.hidden = false; gone.hidden = true; input.focus({ preventScroll: true }); scrollTo({ top: 0, behavior: 'auto' }); say('Back, all of it.', true); };
  };
}

let stopAsk = () => {};
onStop(() => { if (!pill.hidden) stopAsk(); });

// Only whole, unmistakable requests. A near miss gets the honest answer, never a guess.
const please = (s: string) => new RegExp(`^(please |can you |could you |now )?(${s})( for me)?( please)?$`);
const KNOWN: [RegExp, () => void][] = [
  [please('(delete|remove|erase) (this|the|the whole|my) (web ?)?page'), () => quiet(askToDelete())],
  [please('(tidy|sort|clean|organi[sz]e)( up)? (that|the|this|my) (messy )?(desk|folder|files|mess|inbox)( up)?'), () => quiet(runDesk(true))],
  [please('(point|show|take|bring)( me)? (to |at )?(the |your )?download( button| link)?|(where is|where\'s|find) the download( button| link)?|download( skyfall| it)?|install( skyfall| it)?'), () => quiet(pointAtDownload())],
  [please('privacy|(show me )?(the )?privacy( table)?|what (leaves|is sent from) my (pc|computer)|what do you send|(is there|do you have) (any )?(telemetry|tracking)'), () => quiet(goLook('#h-leaves', 'It’s all in this table.', 'Found what leaves your PC'))],
  [please('(play|watch|show me|show) (the )?(film|video|movie)|film|video'), () => quiet(goLook('#h-film', 'Here. Press play when you like.', 'Found the film'))],
  [please('is (it|this) safe|safety|what (do|will) you ask( me)?( about)?'), () => quiet(goLook('#h-asks', 'This is what it won’t do alone.', 'Found what it asks about'))],
  [please('set ?up|how do i (start|set (it|this) up|get started|install (it|this))|get started|getting started'), () => quiet(goLook('#h-start', 'Three steps.', 'Found the setup steps'))],
];

function obey(text: string) {
  const q = text.toLowerCase().replace(/[’]/g, "'").replace(/[.!?,]+/g, ' ').replace(/\s+/g, ' ').trim();
  if (!q) { input.focus(); return say('Type something, or pick one of the three.'); }
  const hit = KNOWN.find(([re]) => re.test(q));
  if (hit) return hit[1]();
  const r = begin();
  quiet((async () => { if (!isHome()) await goHome(r); say('I only rehearsed a few things for this page. The app reads your screen and uses a model.'); })());
}

form.addEventListener('submit', (e) => { e.preventDefault(); obey(input.value); });
for (const b of $$<HTMLButtonElement>('[data-try]')) b.addEventListener('click', () => {
  const text = b.dataset.try!, r = begin();
  quiet((async () => {
    await tween(still.matches ? 0 : text.length * 16, (u) => { input.value = text.slice(0, Math.ceil(text.length * u)); }, r);
    await wait(160, r); obey(text);
  })());
});
