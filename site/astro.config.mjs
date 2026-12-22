import { defineConfig } from 'astro/config';

// Published with GitHub Pages at https://abd-farith.github.io/skyfall/
export default defineConfig({
  site: 'https://abd-farith.github.io',
  base: '/skyfall',
  trailingSlash: 'always',
  devToolbar: { enabled: false },
  build: { inlineStylesheets: 'always' },
});
