# Skyfall website

One static page, built with Astro, published to https://abd-farith.github.io/skyfall/ by `.github/workflows/site.yml`.

```powershell
npm ci
npm run dev      # http://localhost:4321/skyfall/
npm run check    # types
npm run build    # into dist/
```

- `PRODUCT.md` holds the facts the page may state. Update it first when the app changes.
- `src/pages/index.astro` and `src/components/` are the content; `src/styles/site.css` is the whole look.
- `src/scripts/star.ts` is the companion: it flies, leaves its trail and remembers what it did. `requests.ts` is the command bar, `desk.ts` the four modes, `asks.ts` the approval pill, `chart.ts` the visitor's star chart, `motion.ts` the page-wide stop (Esc twice).
- The page works without JavaScript, with reduced motion and by keyboard. It loads nothing from other hosts and has no trackers. Keep it that way.
- Commissioner is self-hosted under the SIL Open Font License (`src/assets/commissioner-OFL.txt`).
