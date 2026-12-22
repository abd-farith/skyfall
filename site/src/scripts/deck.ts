import { $, $$, still } from './motion';

// Film: our own first button, then the browser's controls.
const film = $<HTMLVideoElement>('#film'), play = $<HTMLButtonElement>('#film-play');
play.hidden = false; film.controls = false;
play.addEventListener('click', () => { film.controls = true; play.hidden = true; film.play().catch(() => {}); film.focus(); });

// Deck: a tab list. The finished slide wipes over the raw one once, the first time it is seen.
const tabs = $$<HTMLButtonElement>('.rail button'), slides = $$<HTMLImageElement>('.slide'), stage = $('.stage');
function show(i: number, focus = false) {
  tabs.forEach((t, n) => { t.setAttribute('aria-selected', `${n === i}`); t.tabIndex = n === i ? 0 : -1; });
  slides.forEach((s, n) => { s.classList.toggle('on', n === i); s.classList.remove('under', 'wipe'); if (n === i) s.removeAttribute('aria-hidden'); else s.setAttribute('aria-hidden', 'true'); });
  stage.setAttribute('aria-labelledby', tabs[i].id); if (focus) tabs[i].focus();
}
tabs.forEach((t, i) => {
  t.addEventListener('click', () => show(i));
  t.addEventListener('keydown', (e) => {
    const n = { ArrowDown: i + 1, ArrowRight: i + 1, ArrowUp: i - 1, ArrowLeft: i - 1, Home: 0, End: tabs.length - 1 }[e.key];
    if (n !== undefined) { e.preventDefault(); show((n + tabs.length) % tabs.length, true); }
  });
});
if (!still.matches) new IntersectionObserver(([e], o) => {
  if (!e.isIntersecting) return; o.disconnect();
  Promise.all([slides[0].decode(), slides[2].decode()]).then(() => { if (tabs[2].getAttribute('aria-selected') === 'true') { slides[0].classList.add('under'); slides[2].classList.add('wipe'); slides[2].addEventListener('animationend', () => { slides[0].classList.remove('under'); slides[2].classList.remove('wipe'); }, { once: true }); } }).catch(() => {});
}, { threshold: 0.55 }).observe(stage);
