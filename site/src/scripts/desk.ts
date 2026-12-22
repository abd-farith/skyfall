/** One folder, one request, four modes. Each one really behaves the way the mode does in the app. */
import { FILES, FOLDERS, MODES, type Mode } from '../data';
import { $, $$, begin, cancel, ease, onStart, onStop, quiet, still, Stopped, tween, wait, type Run } from './motion';
import { dock, flyTo, remember, ride, ring, say, spot } from './star';

const desk = $('.desk'), run = $<HTMLButtonElement>('#desk-run'), says = $('#desk-says'), status = $('#desk-status'), reset = $<HTMLButtonElement>('#desk-reset');
const files = $$<HTMLButtonElement>('.file'), trays = $$<HTMLButtonElement>('.tray'), pointer = $('#pointer'), note = $<HTMLTextAreaElement>('#note');
const tray = (f: HTMLElement) => trays.find((t) => t.dataset.kind === f.dataset.kind)!;
const name = (f: HTMLElement) => FILES[+f.dataset.i!].name;
const loose = () => files.filter((f) => !f.classList.contains('gone'));
const mode = () => $<HTMLInputElement>('input[name=mode]:checked').value as Mode;
let busy = false, owner: Run | null = null, marks: Element[] = [], picked: HTMLButtonElement | null = null, guiding: HTMLButtonElement | null = null;

const tell = (t: string) => { status.textContent = t; };
const count = (n: number) => (n === 0 ? 'empty' : n === 1 ? '1 file' : `${n} files`);
const clearMarks = () => {
  marks.forEach((m) => m.remove()); marks = []; files.forEach((f) => f.classList.remove('plan', 'held'));
  trays.forEach((t) => { t.classList.remove('plan'); const n = $('b', t); n.textContent = count(+n.dataset.n!); });
};
const free = () => { busy = false; owner = null; desk.classList.remove('driven'); says.classList.remove('now'); says.textContent = MODES.find((x) => x.id === mode())!.says; run.removeAttribute('aria-disabled'); run.textContent = 'Sort this folder'; pointer.style.opacity = '0'; files.forEach((f) => { f.classList.remove('held'); f.style.transform = ''; f.style.zIndex = ''; }); };

function drop(f: HTMLButtonElement) {
  f.classList.add('gone'); f.style.transform = ''; f.setAttribute('aria-pressed', 'false'); f.tabIndex = -1;
  const n = $('b', tray(f)), c = +n.dataset.n! + 1; n.dataset.n = `${c}`; n.textContent = count(c);
  reset.hidden = false;
}
const gap = (f: HTMLElement) => { const a = f.getBoundingClientRect(), b = tray(f).getBoundingClientRect(); return { x: b.left + b.width / 2 - a.left - a.width / 2, y: b.top + b.height / 2 - a.top - a.height / 2 }; };

async function glide(f: HTMLButtonElement, r: Run, ms = 520) {
  const g = gap(f); f.style.zIndex = '3';
  await tween(ms, (u) => { const e = ease(u); f.style.transform = `translate(${g.x * e}px, ${g.y * e}px) scale(${1 - 0.6 * e})`; }, r);
  drop(f);
}

/** The star at the corner of whatever it is working on. */
const perch = (el: Element, r: Run, x = 6, y = -6) => { say(''); const p = spot(el, 1, 0); return flyTo({ x: p.x + x, y: p.y + y }, r, { small: true, brief: true, follow: false }); };
const now = (t: string) => { says.classList.add('now'); says.textContent = t; };
export const deskBusy = () => busy && mode() !== 'guide';

const acts: Record<Mode, (r: Run) => Promise<void>> = {
  // Goes from folder to folder and brings the files to it. Focus and typing are never touched.
  async background(r) {
    await dock(r, 'Sorting. Keep typing, your cursor stays yours.'); tell('Working in the background. Your note is still yours.'); await wait(1100, r);
    for (const folder of FOLDERS) {
      const set = loose().filter((f) => f.dataset.kind === folder.kind); if (!set.length) continue;
      await perch(trays.find((t) => t.dataset.kind === folder.kind)!, r);
      tell(`Moving ${set.length === 1 ? 'a file' : `${set.length} files`} to ${folder.name}. Keep typing.`);
      await Promise.all(set.map((f, i) => glide(f, r, 620 + i * 110))); await wait(240, r);
    }
    await dock(r, ''); say(note.value.trim() ? 'Done while you typed.' : 'Done. Your pointer never moved.', true); tell('Eight files in four folders.'); remember('Sorted the folder in the background');
  },
  // Takes a pointer and drags one file at a time. Moving your own mouse makes it let go.
  async drive(r) {
    const first = loose()[0]; await dock(r, 'Driving. Move your mouse and I let go.'); tell('It has the pointer. Move your mouse, tap or type to take it back.');
    let p = spot(run), aboard = false; const put = (x: number, y: number) => { p = { x, y }; pointer.style.transform = `translate(${x}px, ${y}px)`; if (aboard) ride({ x: x + 40, y: y + 34 }); };
    put(p.x, p.y); pointer.style.opacity = '1'; desk.classList.add('driven');
    const t0 = performance.now(); let sum = 0;
    const take = (e: Event) => {
      if (performance.now() - t0 < 700 || !r.ok()) return;
      if (e instanceof PointerEvent && e.type === 'pointermove') { sum += Math.hypot(e.movementX, e.movementY); if (sum < 90) return; }
      cancel(); free(); clearMarks(); tell(`You took over. ${loose().length} files left.`);
      const back = begin('desk'); quiet((async () => { await dock(back, ''); say('You moved, so I let go.', true); remember('Let go when you moved the mouse'); })());
    };
    const kinds = ['pointermove', 'pointerdown', 'keydown'] as const;
    for (const k of kinds) addEventListener(k, take, { passive: true });
    try {
      await wait(900, r); say(''); aboard = true; await flyTo({ x: p.x + 40, y: p.y + 34 }, r, { small: true, brief: true, follow: false });
      let ms = first ? 640 : 0;
      for (const f of loose()) {
        const a = { ...p }, b = spot(f);
        await tween(ms, (u) => { const e = ease(u); put(a.x + (b.x - a.x) * e, a.y + (b.y - a.y) * e); }, r);
        f.classList.add('held'); f.style.zIndex = '3'; await wait(130, r); const g = gap(f);
        await tween(ms, (u) => { const e = ease(u); f.style.transform = `translate(${g.x * e}px, ${g.y * e}px)`; put(b.x + g.x * e, b.y + g.y * e); }, r);
        f.classList.remove('held'); drop(f); await wait(90, r); ms = Math.max(320, ms * 0.87);
      }
      pointer.style.opacity = '0'; await dock(r, ''); say('Done. The mouse is yours again.', true); tell('Eight files in four folders, one drag at a time.'); remember('Drove the mouse to sort the folder');
    } finally { for (const k of kinds) removeEventListener(k, take); }
  },
  // Rings the next file and its folder, then waits beside it. The visitor does the moving.
  async guide(r) { await guideNext(r, true); },
  // Visits every folder and writes down what it would do. Nothing moves but the star.
  async dry(r) {
    clearMarks(); await dock(r, 'Planning only.'); await wait(500, r); const plan: string[] = [];
    for (const folder of FOLDERS) {
      const set = loose().filter((f) => f.dataset.kind === folder.kind); if (!set.length) continue; const t = trays.find((x) => x.dataset.kind === folder.kind)!;
      await perch(t, r); for (const f of set) f.classList.add('plan');
      t.classList.add('plan'); $('b', t).textContent = `would get ${count(set.length)}`; plan.push(`${set.length} to ${folder.name}`); tell(`Would move ${plan.join(', ')}.`); await wait(320, r);
    }
    await dock(r, ''); say('That’s the plan. Nothing was touched.', true); tell(`Would move ${plan.join(', ')}. Nothing was touched.`); remember('Planned the job without touching it');
  },
};

async function guideNext(r: Run, first = false) {
  clearMarks(); const f = loose()[0]; guiding = f ?? null;
  if (!f) { await dock(r, ''); say('That was all you.', true); tell('Eight files in four folders. You did every move.'); remember('Guided you through the folder'); free(); return; }
  const to = $('span', tray(f)).textContent;
  if (first) { await dock(r, 'I point, you move.'); await wait(700, r); }
  now(`${first ? 'Drag' : 'Now drag'} ${name(f)} to ${to}.`); tell('Your move. Drag the file, or select it and then its folder.');
  await perch(f, r, 14, 2); marks.push(await ring(f, r)); marks.push(await ring(tray(f), r));
}

export async function runDesk(fromAfar = false) {
  if (busy) { cancel(); free(); }
  if (!loose().length) restore();
  clearMarks(); const r = begin('desk'), m = mode(); owner = r; busy = true; guiding = null;
  if (m !== 'guide') { run.setAttribute('aria-disabled', 'true'); run.textContent = m === 'dry' ? 'Planning' : 'Working'; }
  if (fromAfar) desk.scrollIntoView({ block: 'center', behavior: still.matches ? 'auto' : 'smooth' });
  try { await acts[m](r); if (m !== 'guide' && owner === r) free(); } catch (e) { if (!(e instanceof Stopped)) throw e; if (owner === r) { free(); clearMarks(); } }
}

function restore() {
  for (const f of files) { f.classList.remove('gone', 'plan', 'held'); f.style.transform = ''; f.tabIndex = 0; f.setAttribute('aria-pressed', 'false'); }
  for (const t of trays) { const n = $('b', t); n.dataset.n = '0'; }
  clearMarks(); picked = null; reset.hidden = true; tell('Eight files, no order.');
}

run.addEventListener('click', () => { if (run.getAttribute('aria-disabled') !== 'true') quiet(runDesk()); });
reset.addEventListener('click', () => { cancel(); free(); restore(); run.focus(); });
for (const i of $$<HTMLInputElement>('input[name=mode]')) i.addEventListener('change', () => {
  cancel(); free(); clearMarks(); desk.dataset.mode = i.value; guiding = null; const m = MODES.find((x) => x.id === i.value)!; says.textContent = m.says; says.classList.remove('now'); if (!loose().length) restore(); else tell(`${loose().length} files to sort.`);
});
// A request from somewhere else on the page ends whatever the desk was doing.
onStart((who) => { if (who !== 'desk' && owner) { free(); clearMarks(); guiding = null; tell(loose().length ? `Left off. ${loose().length} files still loose.` : 'Eight files in four folders.'); } });
onStop(() => { free(); clearMarks(); guiding = null; tell(`Stopped. ${loose().length} files still loose.`); });

// The visitor can always move files too: drag, or select a file and then a folder.
async function moved(f: HTMLButtonElement, t: HTMLElement, dragged = false) {
  if (t !== tray(f)) { tell(`${name(f)} doesn’t belong in ${$('span', t).textContent}.`); return false; }
  const was = guiding; if (!was) { cancel(); clearMarks(); } const r = begin('desk'); if (was) owner = r;
  if (dragged) drop(f); else await glide(f, r, 320);
  picked = null; tell(loose().length ? `${loose().length} files left.` : 'Eight files in four folders. You did every move.');
  if (was) { const next = begin('desk'); owner = next; await guideNext(next); } return true;
}
for (const f of files) {
  f.setAttribute('aria-pressed', 'false');
  f.addEventListener('click', () => { if (busy && mode() !== 'guide') return; const on = picked !== f; files.forEach((x) => x.setAttribute('aria-pressed', 'false')); picked = on ? f : null; f.setAttribute('aria-pressed', `${on}`); if (on) tell(`${name(f)} selected. Now choose its folder.`); });
  f.addEventListener('pointerdown', (e) => {
    if (e.button || (busy && mode() !== 'guide')) return; const x = e.clientX, y = e.clientY; let far = false, over: HTMLElement | undefined;
    const move = (m: PointerEvent) => {
      const dx = m.clientX - x, dy = m.clientY - y; if (!far && Math.hypot(dx, dy) < 6) return;
      if (!far) { far = true; f.setPointerCapture(e.pointerId); f.classList.add('held'); f.style.zIndex = '4'; }
      f.style.transform = `translate(${dx}px, ${dy}px)`;
      over = trays.find((t) => { const b = t.getBoundingClientRect(); return m.clientX > b.left && m.clientX < b.right && m.clientY > b.top && m.clientY < b.bottom; });
      trays.forEach((t) => t.classList.toggle('over', t === over));
    };
    const up = () => {
      f.removeEventListener('pointermove', move); f.removeEventListener('pointerup', up); f.removeEventListener('pointercancel', up); trays.forEach((t) => t.classList.remove('over')); f.classList.remove('held');
      if (!far) return; f.addEventListener('click', (c) => { c.stopImmediatePropagation(); }, { capture: true, once: true }); setTimeout(() => f.click(), 0);
      if (over) quiet(moved(f, over, over === tray(f)).then((ok) => { if (!ok) { f.style.transform = ''; f.style.zIndex = ''; } })); else { f.style.transform = ''; f.style.zIndex = ''; }
    };
    f.addEventListener('pointermove', move); f.addEventListener('pointerup', up); f.addEventListener('pointercancel', up);
  });
}
for (const t of trays) t.addEventListener('click', () => { if (picked) quiet(moved(picked, t)); else tell(`${$('span', t).textContent}: ${$('b', t).textContent}.`); });
