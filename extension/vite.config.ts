import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// Builds an unpacked Manifest V3 extension into dist/. public/manifest.json is copied as is.
// MV3 forbids remote code and eval, so everything is bundled.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    // The preload polyfill touches `document`, which the service worker doesn't have.
    modulePreload: { polyfill: false },
    rollupOptions: {
      input: {
        sidepanel: 'sidepanel.html',
        offscreen: 'offscreen.html',
        review: 'review.html',
        background: 'src/background/index.ts',
      },
      output: {
        // The manifest refers to the service worker by a fixed name.
        entryFileNames: (chunk) => (chunk.name === 'background' ? 'background.js' : 'assets/[name]-[hash].js'),
      },
    },
  },
});
