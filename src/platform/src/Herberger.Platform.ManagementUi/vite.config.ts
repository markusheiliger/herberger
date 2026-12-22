import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The production build is written into the Api's static web root and served by the Platform
// itself (FR-014). During development, Vite proxies /api to the Platform started by Aspire.
const platformUrl =
  process.env.services__platform__https__0 ?? process.env.services__platform__http__0 ?? 'https://localhost:7180';

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../Herberger.Platform.Api/wwwroot',
    emptyOutDir: true,
    assetsDir: 'assets',
  },
  server: {
    port: Number(process.env.PORT ?? 5173),
    proxy: {
      '/api': { target: platformUrl, changeOrigin: true, secure: false },
      '/health': { target: platformUrl, changeOrigin: true, secure: false },
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
  },
});
