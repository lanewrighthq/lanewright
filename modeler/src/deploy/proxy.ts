// Free of Node and browser APIs: `vite.config.ts` builds the dev server's proxy with it, and a unit test pins it.
import { withoutTrailingSlashes } from './routes';

/** The engine host's launch profile (Engine.Host), where `dotnet run` listens: the dev server's proxy target when none is set. */
export const ENGINE_API_URL_DEFAULT = 'http://localhost:5080';

/** The slash that ends the proxy key, so a path that only starts with the base is not taken for one below it. */
const KEY_END = '/';

export interface ProxyRule {
  target: string;
  changeOrigin: true;
  rewrite(path: string): string;
}

/** Forwards `{base}/...` to the engine API as `/...`; the page and the proxy use the same base. */
export function engineProxy(base: string, target: string): Record<string, ProxyRule> {
  const trimmed = withoutTrailingSlashes(base);
  if (trimmed === '') {
    // A key of `/` would forward the page itself to the engine.
    throw new Error(`The engine API base '${base}' has no path.`);
  }
  return {
    [`${trimmed}${KEY_END}`]: { target, changeOrigin: true, rewrite: (path) => path.slice(trimmed.length) },
  };
}
