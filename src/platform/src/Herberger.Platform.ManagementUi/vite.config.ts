import { readFileSync } from 'node:fs';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The production build is written into the Api's static web root and served by the Platform
// itself (FR-014). During development, Vite proxies /api to the Platform started by Aspire.
const platformUrl = process.env.services__platform__https__0 ?? 'https://localhost:7180';
const certificate = process.env.TLS_CONFIG_PFX;

export default defineConfig(({ command, mode }) => {
  if (
    command === 'serve' &&
    mode !== 'test' &&
    process.env.HERBERGER_REQUIRE_VITE_HTTPS === 'true' &&
    (!certificate || new URL(platformUrl).protocol !== 'https:')
  ) {
    throw new Error('Aspire Vite requires a development certificate and an HTTPS Platform endpoint.');
  }

  return {
    plugins: [react()],
    build: {
      outDir: '../Herberger.Platform.Api/wwwroot',
      emptyOutDir: true,
      assetsDir: 'assets',
    },
    server: {
      port: Number(process.env.PORT ?? 5173),
      https: certificate ? { pfx: readFileSync(certificate), passphrase: process.env.TLS_CONFIG_PASSWORD } : undefined,
      proxy: {
        '/api': { target: platformUrl, changeOrigin: true },
        '/health': { target: platformUrl, changeOrigin: true },
      },
    },
    test: {
      environment: 'jsdom',
      globals: true,
      setupFiles: ['./src/test/setup.ts'],
      include: ['src/**/*.test.{ts,tsx}'],
    },
  };
});
