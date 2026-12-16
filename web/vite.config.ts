import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

const endpoint = process.env.LAPLACE_API_URL ?? 'http://localhost:5187';

export default defineConfig({
  cacheDir: process.env.LAPLACE_VITE_CACHE ?? 'node_modules/.vite',
  plugins: [react()],
  resolve: {
    alias: {
      '@writer-host': fileURLToPath(new URL('./src/WriterHost.tsx', import.meta.url)),
      '@ui': fileURLToPath(new URL('./src/ui', import.meta.url)),
    },
    // One Matrix4 prototype across R3F + force-graph (avoids determinantAffine crashes).
    dedupe: ['three'],
  },
  optimizeDeps: {
    include: ['three', 'react-force-graph-3d', 'react-force-graph-2d'],
  },
  server: {
    port: 5173,
    proxy: {
      '/v1': endpoint,
      '/health': endpoint,
      '/openapi': endpoint,
      // `/chess` is BOTH an API prefix and the Chess DB route in the SPA. A
      // blanket '/chess' proxy handed the router's own URLs to the endpoint,
      // which answered with the deployed index.html; its hashed dist asset
      // paths then 404 against the dev server and the page renders blank.
      // Only the real API segments are proxied — /chess and /chess/players/*
      // stay with the router. Production is unaffected: one host serves both.
      '^/chess/(bestmove|db|eval|explore|legal|move|new|lab|play|train|lichess)(/|$)': {
        target: endpoint,
        changeOrigin: false,
      },
    },
  },
  build: {
    outDir: 'dist',
    sourcemap: true,
    // three.js alone minifies to ~698 kB (gzip 180 kB) and is a single package —
    // it cannot be split below Vite's 500 kB default. Every first-party chunk is
    // well under 200 kB (see manualChunks below); budget sized to three + margin.
    chunkSizeWarningLimit: 750,
    rollupOptions: {
      output: {
        // Split the heavyweight visualization stacks out of the app chunk so no
        // chunk crosses Vite's 500 kB budget (the app chunk was 1.49 MB monolithic).
        manualChunks: {
          three: ['three'],
          r3f: ['@react-three/fiber', '@react-three/drei'],
          'force-graph-2d': ['react-force-graph-2d'],
          'force-graph-3d': ['react-force-graph-3d'],
          react: ['react', 'react-dom', 'react-router-dom'],
        },
      },
    },
  },
});
