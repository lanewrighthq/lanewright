import { describe, expect, it } from 'vitest';
import { ENGINE_API_URL_DEFAULT, engineProxy } from '../../src/deploy/proxy';
import { ENGINE_API_BASE_DEFAULT } from '../../src/deploy/routes';

const TARGET = ENGINE_API_URL_DEFAULT;

interface ProxyRule {
  target: string;
  changeOrigin: boolean;
  rewrite(path: string): string;
}

// H12: Vite matches the proxy key as a prefix of the request path.
describe('engine proxy', () => {
  const [[key, rule]] = Object.entries(engineProxy(ENGINE_API_BASE_DEFAULT, TARGET)) as [[string, ProxyRule]];
  const caught = (path: string): boolean => path.startsWith(key);

  it('keys the base with a trailing slash, so a path that only starts with the base is not caught', () => {
    expect(key).toBe(`${ENGINE_API_BASE_DEFAULT}/`);
    expect(caught(`${ENGINE_API_BASE_DEFAULT}/deployments`)).toBe(true);
    expect(caught(`${ENGINE_API_BASE_DEFAULT}-other/x`)).toBe(false);
    expect(caught(`${ENGINE_API_BASE_DEFAULT}other`)).toBe(false);
  });

  it('strips exactly the base and keeps the rest, the query included', () => {
    expect(rule.rewrite(`${ENGINE_API_BASE_DEFAULT}/deployments`)).toBe('/deployments');
    expect(rule.rewrite(`${ENGINE_API_BASE_DEFAULT}/definitions/a?x=1`)).toBe('/definitions/a?x=1');
  });

  it('forwards to the target and changes the origin', () => {
    expect(rule.target).toBe(TARGET);
    expect(rule.changeOrigin).toBe(true);
  });

  it('accepts a base that already ends with a slash', () => {
    expect(Object.keys(engineProxy(`${ENGINE_API_BASE_DEFAULT}/`, TARGET))).toEqual([key]);
  });

  // A key of `/` would forward the page itself to the engine (final review M4).
  it.each(['', '/', '//'])('refuses the base %j, which has no path', (base) => {
    expect(() => engineProxy(base, TARGET)).toThrow();
  });
});
