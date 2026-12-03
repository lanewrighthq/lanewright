import { fileURLToPath } from 'node:url';
import { defineConfig, loadEnv } from 'vite';
import { ENGINE_API_URL_DEFAULT, engineProxy } from './src/deploy/proxy';
import { engineApiBase } from './src/deploy/routes';

const configFolder = fileURLToPath(new URL('.', import.meta.url));

export default defineConfig(({ mode }) => {
  // Vite loads .env files only through `loadEnv`; the empty prefix reads every variable, ENGINE_API_URL included.
  const env = loadEnv(mode, configFolder, '');
  const base = engineApiBase(env['VITE_ENGINE_API_BASE']);
  const target = env['ENGINE_API_URL'] ?? ENGINE_API_URL_DEFAULT;
  return {
    build: { target: 'es2022' },
    server: { proxy: engineProxy(base, target) },
  };
});
