/** The approval pill. Its clock only starts when the visitor starts it, and only Allow means yes. */
import { $, onStop, stopAll } from './motion';

const pill = $('#pill'), allow = $<HTMLButtonElement>('#pill-allow'), deny = $<HTMLButtonElement>('#pill-deny'), start = $<HTMLButtonElement>('#pill-start'), out = $('#pill-out'), bar = $('#pill-bar');
const ALL = 10; let left = ALL, last = 0, going = false, held = false, frame = 0, shown = -1;
const paint = () => { bar.style.transform = `scaleX(${left / ALL})`; };
function end(text: string) { going = false; cancelAnimationFrame(frame); left = 0; paint(); out.textContent = text; start.textContent = 'Ask again'; allow.disabled = deny.disabled = true; }
function tick(t: number) {
  if (!going) return; if (!held) left -= (t - last) / 1000; last = t;
  if (left <= 0) return end('No answer, so nothing was sent.');
  const s = Math.ceil(left); if (s !== shown || held) { shown = s; out.textContent = held ? `Paused at ${s} s while you look.` : `${s} s left to answer.`; }
  paint(); frame = requestAnimationFrame(tick);
}
start.addEventListener('click', () => { left = ALL; shown = -1; going = true; held = false; allow.disabled = deny.disabled = false; start.textContent = 'Start again'; last = performance.now(); cancelAnimationFrame(frame); frame = requestAnimationFrame(tick); });
allow.addEventListener('click', () => end('You said yes, so it would send now. Nothing left this page.'));
deny.addEventListener('click', () => end('Not sent. The task stops there.'));
for (const k of ['pointerenter', 'focusin']) pill.addEventListener(k, () => { held = true; });
for (const k of ['pointerleave', 'focusout']) pill.addEventListener(k, () => { held = pill.matches(':hover') || pill.contains(document.activeElement); shown = -1; });
onStop(() => { if (going) end('Stopped, so nothing was sent.'); });
$('#stop-all').addEventListener('click', stopAll);
