/** Shared motion helpers and the page-wide stop (Esc twice). */
export const still = matchMedia('(prefers-reduced-motion: reduce)');
export const $ = <T extends Element = HTMLElement>(s: string, root: ParentNode = document) => root.querySelector<T>(s)!;
export const $$ = <T extends Element = HTMLElement>(s: string, root: ParentNode = document) => [...root.querySelectorAll<T>(s)];

export class Stopped extends Error {}
let run = 0;
const starts = new Set<(who: string) => void>();
/** Called whenever a new request starts, so older ones can tidy up after themselves. */
export const onStart = (f: (who: string) => void) => starts.add(f);
const stops = new Set<() => void>();
export const onStop = (f: () => void) => stops.add(f);

/** Starting something new cancels what was running; a stale run throws at its next step. */
export function begin(who = 'page') { const id = ++run; for (const f of starts) f(who); return { ok: () => id === run, check() { if (id !== run) throw new Stopped(); } }; }
export type Run = ReturnType<typeof begin>;
export const cancel = () => { run++; };
export function stopAll() { run++; for (const f of stops) f(); }

export const ease = (u: number) => (u < 0.5 ? 4 * u ** 3 : 1 - (-2 * u + 2) ** 3 / 2);
export function tween(ms: number, step: (u: number) => void, r: Run): Promise<void> {
  if (still.matches || ms <= 0) { step(1); return Promise.resolve(); }
  return new Promise((done, fail) => {
    const t0 = performance.now();
    const tick = (t: number) => {
      if (!r.ok()) return fail(new Stopped());
      const u = Math.min(1, Math.max(0, (t - t0) / ms)); step(u);
      if (u < 1) requestAnimationFrame(tick); else done();
    };
    requestAnimationFrame(tick);
  });
}
export const wait = (ms: number, r: Run) => new Promise<void>((done, fail) => setTimeout(() => (r.ok() ? done() : fail(new Stopped())), still.matches ? Math.min(ms, 350) : ms));
export const quiet = (p: Promise<unknown>) => p.catch((e) => { if (!(e instanceof Stopped)) throw e; });

let last = 0;
addEventListener('keydown', (e) => {
  if (e.key !== 'Escape' || e.repeat) return;
  const now = performance.now();
  if (now - last < 1000) { last = 0; stopAll(); } else last = now;
});
