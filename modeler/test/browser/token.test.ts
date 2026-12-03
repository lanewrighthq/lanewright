import { describe, expect, it } from 'vitest';
import { createEngineClient } from '../../src/deploy/engineClient';
import { ENGINE_API_BASE_DEFAULT } from '../../src/deploy/routes';
import { memoryToken } from '../../src/deploy/token';
import { Messages } from '../../src/ui/messages';
import { buttonNamed, mountTestApp, statusOf, tokenField } from './support/mountApp';

const TOKEN = 'header.payload-secret.signature';

/** The page's own Storage, cookie and address: where a token must never turn up. */
function leaks(): string[] {
  const storages = [localStorage, sessionStorage];
  const stored = storages.flatMap((storage) => Object.keys(storage).flatMap((key) => [key, storage.getItem(key) ?? '']));
  return [...stored, document.cookie, location.href].filter((text) => text.includes(TOKEN));
}

// H13: the Node project has no Storage objects, so this check lives in the browser project.
describe('token in the page', () => {
  it('is held in memory only and never reaches storage, a cookie or the address', async () => {
    memoryToken.clear();
    const requests: { url: string; authorization: string | null }[] = [];
    const client = createEngineClient({
      baseUrl: ENGINE_API_BASE_DEFAULT,
      token: memoryToken,
      fetch: ((url: RequestInfo | URL, init?: RequestInit) => {
        requests.push({ url: String(url), authorization: new Headers(init?.headers).get('Authorization') });
        return Promise.resolve(new Response(JSON.stringify({ tenantId: 't', userId: 'u', groups: [], roles: ['engine-deployer'] }), { status: 200, headers: { 'Content-Type': 'application/json' } }));
      }) as typeof fetch,
    });
    const { host } = await mountTestApp({ client, token: memoryToken });
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);

    const field = tokenField(host);
    field.value = TOKEN;
    buttonNamed(host, Messages.checkToken).click();
    await expect.poll(() => requests.length).toBe(1);
    await expect.poll(() => statusOf(host).textContent).toContain('u');

    expect(memoryToken.get()).toBe(TOKEN);
    expect(field.value).toBe('');
    expect(requests[0]?.authorization).toBe(`Bearer ${TOKEN}`);
    expect(requests[0]?.url).not.toContain(TOKEN);
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
    expect(leaks()).toEqual([]);
    expect(host.textContent).not.toContain(TOKEN);

    buttonNamed(host, Messages.forgetToken).click();
    expect(memoryToken.get()).toBeUndefined();
  });

  it('does not reach storage, a cookie or the address when a deployment is made with it', async () => {
    memoryToken.clear();
    const requests: { url: string; authorization: string | null }[] = [];
    const client = createEngineClient({
      baseUrl: ENGINE_API_BASE_DEFAULT,
      token: memoryToken,
      fetch: ((url: RequestInfo | URL, init?: RequestInit) => {
        requests.push({ url: String(url), authorization: new Headers(init?.headers).get('Authorization') });
        return Promise.resolve(new Response(JSON.stringify({ id: 'a', key: 'order', version: 1, isNewVersion: true, timerStarts: [] }), { status: 201, headers: { 'Content-Type': 'application/json' } }));
      }) as typeof fetch,
    });
    const { host } = await mountTestApp({ client, token: memoryToken });
    tokenField(host).value = TOKEN;

    buttonNamed(host, Messages.deploy).click();
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.deployed(1, true));

    expect(requests).toHaveLength(1);
    expect(requests[0]?.authorization).toBe(`Bearer ${TOKEN}`);
    expect(requests[0]?.url).not.toContain(TOKEN);
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
    expect(leaks()).toEqual([]);
    expect(host.textContent).not.toContain(TOKEN);
    memoryToken.clear();
  });

  it('is taken from the field when a deployment starts, then the field is emptied', async () => {
    memoryToken.clear();
    const { host, client } = await mountTestApp({ token: memoryToken });
    client.deploy.mockResolvedValue({ kind: 'failed', reason: 'unauthenticated' });
    tokenField(host).value = TOKEN;

    buttonNamed(host, Messages.deploy).click();

    await expect.poll(() => statusOf(host).textContent).toBe(Messages.failure.unauthenticated);
    expect(memoryToken.get()).toBe(TOKEN);
    expect(tokenField(host).value).toBe('');
    memoryToken.clear();
  });

  it('has a field the browser does not offer to save', async () => {
    const { host } = await mountTestApp();
    const field = tokenField(host);

    expect(field.type).toBe('password');
    expect(field.getAttribute('autocomplete')).toBe('off');
    expect(field.hasAttribute('name')).toBe(false);
    expect(field.closest('form')).toBeNull();
    expect(host.querySelector('form')).toBeNull();
  });

  it('shows who the token is and whether it may deploy', async () => {
    const { host, client } = await mountTestApp();
    client.me.mockResolvedValue({ kind: 'caller', userId: 'alice', tenantId: 'acme', roles: ['engine-service'], canDeploy: false });

    buttonNamed(host, Messages.checkToken).click();

    await expect.poll(() => statusOf(host).textContent).toBe(Messages.caller('alice', 'acme', ['engine-service'], false));
  });

  it('shows one fixed message when the check fails', async () => {
    const { host, client } = await mountTestApp();
    client.me.mockResolvedValue({ kind: 'failed', reason: 'forbidden' });

    buttonNamed(host, Messages.checkToken).click();

    await expect.poll(() => statusOf(host).textContent).toBe(Messages.failure.forbidden);
  });

  it('forgets the token and empties the field when asked', async () => {
    memoryToken.set(TOKEN);
    const { host } = await mountTestApp({ token: memoryToken });
    tokenField(host).value = TOKEN;

    buttonNamed(host, Messages.forgetToken).click();

    await expect.poll(() => memoryToken.get()).toBeUndefined();
    expect(tokenField(host).value).toBe('');
  });
});
