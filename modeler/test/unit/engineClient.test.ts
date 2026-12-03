import { describe, expect, it } from 'vitest';
import { contract } from '../../src/contract/contract';
import { type DeployOutcome, type FailureReason, createEngineClient } from '../../src/deploy/engineClient';
import { PROBLEM_MEDIA_TYPE } from '../../src/deploy/problem';
import { ENGINE_API_BASE_DEFAULT, routes } from '../../src/deploy/routes';
import type { TokenSource } from '../../src/deploy/token';

const BASE = ENGINE_API_BASE_DEFAULT;
const XML = '<definitions/>';
const FILE_NAME = 'order-42.bpmn';
const TOKEN = 'secret-token-value';
const TRACE = 'trace-1';
const RETRY_SECONDS = 5;
const SHORT_TIMEOUT_MS = 20;

interface Recorded {
  url: string;
  init: RequestInit;
}

interface Stub {
  fetch: typeof fetch;
  requests: Recorded[];
}

/** A fetch that records each request and answers with the given response, or rejects. */
function stub(answer: Response | Error | ((init: RequestInit) => Promise<Response>)): Stub {
  const requests: Recorded[] = [];
  const stubbed = (input: RequestInfo | URL, init: RequestInit = {}): Promise<Response> => {
    requests.push({ url: String(input), init });
    if (answer instanceof Error) {
      return Promise.reject(answer);
    }
    return typeof answer === 'function' ? answer(init) : Promise.resolve(answer);
  };
  return { fetch: stubbed as typeof fetch, requests };
}

const tokenOf = (value: string | undefined): TokenSource => ({ get: () => value });

const html = (status: number, body: string): Response => new Response(body, { status, headers: { 'Content-Type': 'text/html' } });
const json = (status: number, body: unknown): Response => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function problem(status: number, body: Record<string, unknown> = {}, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': PROBLEM_MEDIA_TYPE, ...headers } });
}

const deployment = (isNewVersion: boolean): Record<string, unknown> => ({ id: 'a', key: 'order', version: 3, isNewVersion, timerStarts: [] });

/** `token` null is no token (undefined would take the default). */
function clientWith(answered: Stub, token: string | null = TOKEN, timeoutMs?: number): ReturnType<typeof createEngineClient> {
  return createEngineClient({ baseUrl: BASE, token: tokenOf(token ?? undefined), fetch: answered.fetch, ...(timeoutMs === undefined ? {} : { timeoutMs }) });
}

describe('engine client: deploy', () => {
  it('posts one file part with the bearer token and no token in the URL', async () => {
    const answered = stub(json(201, deployment(true)));
    await clientWith(answered).deploy(XML, FILE_NAME);

    const [request] = answered.requests;
    expect(request?.url).toBe(`${BASE}${routes.DEPLOYMENTS}`);
    expect(request?.url).not.toContain(TOKEN);
    expect(request?.init.method).toBe('POST');
    expect(new Headers(request?.init.headers).get('Authorization')).toBe(`Bearer ${TOKEN}`);
    const form = request?.init.body as FormData;
    expect([...form.keys()]).toEqual([routes.FILE_FIELD]);
    const file = form.get(routes.FILE_FIELD) as File;
    expect(file.name).toBe(FILE_NAME);
    expect(await file.text()).toBe(XML);
    expect(request?.init.credentials).toBe('omit');
  });

  it('sends no Authorization header without a token', async () => {
    const answered = stub(json(201, deployment(true)));
    await clientWith(answered, null).deploy(XML, FILE_NAME);
    expect(new Headers(answered.requests[0]?.init.headers).has('Authorization')).toBe(false);
  });

  it('does not double the slash when the base ends with one', async () => {
    const answered = stub(json(201, deployment(true)));
    await createEngineClient({ baseUrl: `${BASE}/`, token: tokenOf(undefined), fetch: answered.fetch }).deploy(XML, FILE_NAME);
    expect(answered.requests[0]?.url).toBe(`${BASE}${routes.DEPLOYMENTS}`);
  });

  // Engine order is kept: a refusal lists its errors as the engine gave them.
  const refusal = {
    code: contract.problemCodes.invalidDefinition,
    errors: [
      { elementId: 'b', code: 'X', message: 'listed first' },
      { elementId: null, code: 'Y', message: 'listed second' },
    ],
  };

  it.each<[string, Response, DeployOutcome]>([
    ['201', json(201, deployment(true)), { kind: 'deployed', key: 'order', version: 3, isNewVersion: true }],
    ['200', json(200, deployment(false)), { kind: 'deployed', key: 'order', version: 3, isNewVersion: false }],
    ['422 invalid-definition', problem(422, refusal), { kind: 'invalid', errors: refusal.errors }],
    ['401 problem', problem(401, { code: 'unauthenticated', traceId: TRACE }), { kind: 'failed', reason: 'unauthenticated', traceId: TRACE }],
    ['401 with an html body (a proxy)', html(401, '<html>'), { kind: 'failed', reason: 'unauthenticated' }],
    ['403 problem', problem(403, { code: 'forbidden' }), { kind: 'failed', reason: 'forbidden' }],
    ['403 invalid-identity', problem(403, { code: contract.problemCodes.invalidIdentity, traceId: TRACE }), { kind: 'failed', reason: 'identity', traceId: TRACE }],
    ['413 problem', problem(413, { code: 'request-too-large' }), { kind: 'failed', reason: 'too-large' }],
    ['413 with an html body (a proxy)', html(413, '<html>Request Entity Too Large</html>'), { kind: 'failed', reason: 'too-large' }],
    ['503 with Retry-After', problem(503, { code: 'database-unavailable' }, { 'Retry-After': String(RETRY_SECONDS) }), { kind: 'failed', reason: 'unavailable', retryAfterSeconds: RETRY_SECONDS }],
    ['503 without Retry-After', problem(503, { code: 'database-unavailable' }), { kind: 'failed', reason: 'unavailable' }],
    ['503 with a Retry-After that is a date', problem(503, {}, { 'Retry-After': 'Wed, 21 Oct 2026 07:28:00 GMT' }), { kind: 'failed', reason: 'unavailable' }],
    ['400 invalid-request', problem(400, { code: 'invalid-request', traceId: TRACE }), { kind: 'failed', reason: 'unexpected', traceId: TRACE }],
    ['415', problem(415, { code: 'unsupported-media-type' }), { kind: 'failed', reason: 'unexpected' }],
    ['422 with another code', problem(422, { code: 'invalid-input' }), { kind: 'failed', reason: 'unexpected' }],
    ['422 invalid-definition without errors', problem(422, { code: contract.problemCodes.invalidDefinition }), { kind: 'failed', reason: 'unexpected' }],
    ['422 invalid-definition with an empty errors list', problem(422, { code: contract.problemCodes.invalidDefinition, errors: [] }), { kind: 'failed', reason: 'unexpected' }],
    ['422 invalid-definition with a malformed error', problem(422, { code: contract.problemCodes.invalidDefinition, errors: [{ code: 'X' }] }), { kind: 'failed', reason: 'unexpected' }],
    ['500 problem with a trace id', problem(500, { code: 'internal-error', traceId: TRACE }), { kind: 'failed', reason: 'unexpected', traceId: TRACE }],
    // The dev proxy and a production proxy answer 502 or 504 when the engine is not there: that is "cannot be reached" (owner, 2026-12-02).
    ['502 html (a proxy)', html(502, '<html>Bad Gateway</html>'), { kind: 'failed', reason: 'network' }],
    ['504 html (a proxy)', html(504, '<html>Gateway Timeout</html>'), { kind: 'failed', reason: 'network' }],
    ['200 whose body is not a deployment', json(200, { hello: 'world' }), { kind: 'failed', reason: 'unexpected' }],
    ['201 with an html body', html(201, '<html>'), { kind: 'failed', reason: 'unexpected' }],
  ])('maps %s', async (_name, response, expected) => {
    expect(await clientWith(stub(response)).deploy(XML, FILE_NAME)).toEqual(expected);
  });

  it('carries nothing of the response body in a failure', async () => {
    const outcome = await clientWith(stub(problem(500, { code: 'internal-error', detail: 'SELECT secret FROM x', stack: 'at Secret.Method' }))).deploy(XML, FILE_NAME);
    expect(JSON.stringify(outcome)).not.toMatch(/secret|SELECT/i);
  });

  it.each<[string, Error, FailureReason]>([
    ['a network failure', new TypeError('Failed to fetch'), 'network'],
    ['a timeout', new DOMException('The operation timed out.', 'TimeoutError'), 'timeout'],
    ['an abort', new DOMException('aborted', 'AbortError'), 'network'],
  ])('maps %s', async (_name, failure, reason) => {
    expect(await clientWith(stub(failure)).deploy(XML, FILE_NAME)).toEqual({ kind: 'failed', reason });
  });

  it.each([
    ['a line break', 'abc\ndef'],
    ['a letter beyond Latin-1', 'tok\u0101n'],
    ['a space', 'abc def'],
    ['a control character', 'abc\u0007def'],
  ])('does not send a token with %s, and says the token is not valid', async (_name, token) => {
    const answered = stub(json(201, deployment(true)));
    expect(await clientWith(answered, token).deploy(XML, FILE_NAME)).toEqual({ kind: 'failed', reason: 'invalid-token' });
    expect(await clientWith(answered, token).me()).toEqual({ kind: 'failed', reason: 'invalid-token' });
    expect(answered.requests).toHaveLength(0);
  });

  it('sends a token made of the characters of a signed token', async () => {
    const answered = stub(json(201, deployment(true)));
    const token = 'eyJhbGciOi.eyJzdWIiOiIx-_~+/.sig=';
    expect((await clientWith(answered, token).deploy(XML, FILE_NAME)).kind).toBe('deployed');
    expect(new Headers(answered.requests[0]?.init.headers).get('Authorization')).toBe(`Bearer ${token}`);
  });

  // The body is read after the headers came, and the timeout still runs: a stream that stops is a timeout, not a surprise.
  const stalledBody = (status: number, contentType: string): ((init: RequestInit) => Promise<Response>) => (init) =>
    Promise.resolve(
      new Response(
        new ReadableStream({
          start(controller) {
            init.signal?.addEventListener('abort', () => controller.error(init.signal?.reason));
          },
        }),
        { status, headers: { 'Content-Type': contentType } },
      ),
    );

  it.each([
    ['a deployment', 201, 'application/json'],
    ['a refusal', 422, PROBLEM_MEDIA_TYPE],
    ['an unreadable problem', 500, PROBLEM_MEDIA_TYPE],
  ])('is a timeout when the body of %s does not arrive in time', async (_name, status, contentType) => {
    const answered = stub(stalledBody(status, contentType));
    expect(await clientWith(answered, TOKEN, SHORT_TIMEOUT_MS).deploy(XML, FILE_NAME)).toEqual({ kind: 'failed', reason: 'timeout' });
  });

  it('keeps the reason of the status when the body that would add a trace id does not arrive', async () => {
    const answered = stub(stalledBody(503, PROBLEM_MEDIA_TYPE));
    expect(await clientWith(answered, TOKEN, SHORT_TIMEOUT_MS).deploy(XML, FILE_NAME)).toEqual({ kind: 'failed', reason: 'unavailable' });
  });

  it('is a timeout when the body of the caller does not arrive in time', async () => {
    const answered = stub(stalledBody(200, 'application/json'));
    expect(await clientWith(answered, TOKEN, SHORT_TIMEOUT_MS).me()).toEqual({ kind: 'failed', reason: 'timeout' });
  });

  it('carries no exception text in a network failure', async () => {
    const outcome = await clientWith(stub(new TypeError(`connect to ${BASE} with ${TOKEN}`))).deploy(XML, FILE_NAME);
    expect(JSON.stringify(outcome)).not.toContain(TOKEN);
  });

  it('gives the request a signal that fires after the timeout', async () => {
    const answered = stub(
      (init) =>
        new Promise<Response>((_resolve, reject) => {
          init.signal?.addEventListener('abort', () => reject(init.signal?.reason));
        }),
    );
    expect(await clientWith(answered, TOKEN, SHORT_TIMEOUT_MS).deploy(XML, FILE_NAME)).toEqual({ kind: 'failed', reason: 'timeout' });
  });
});

// The client reads the response members under the names of the contract, looked up when it reads (final review I3).
describe('engine client: response members', () => {
  const { deployment, caller, deploymentError, problem: problemMembers } = contract.members;

  /** Renames a member in the contract for one test; the contract is restored afterwards. */
  async function withRenamed<T extends Record<string, string>>(section: T, member: keyof T & string, name: string, run: () => Promise<void>): Promise<void> {
    const original = section[member];
    Object.assign(section, { [member]: name });
    try {
      await run();
    } finally {
      Object.assign(section, { [member]: original });
    }
  }

  it('reads a deployment under the names of the contract', async () => {
    const body = { [deployment.key]: 'order', [deployment.version]: 4, [deployment.isNewVersion]: false };
    expect(await clientWith(stub(json(200, body))).deploy(XML, FILE_NAME)).toEqual({ kind: 'deployed', key: 'order', version: 4, isNewVersion: false });
  });

  it('follows a name the contract changes', async () => {
    await withRenamed(deployment, 'isNewVersion', 'created', async () => {
      const outcome = await clientWith(stub(json(201, { key: 'order', version: 4, created: true }))).deploy(XML, FILE_NAME);
      expect(outcome).toEqual({ kind: 'deployed', key: 'order', version: 4, isNewVersion: true });
    });
  });

  it('reads the caller under the names of the contract', async () => {
    const body = { [caller.userId]: 'u1', [caller.tenantId]: 't1', [caller.roles]: ['engine-admin'] };
    expect(await clientWith(stub(json(200, body))).me()).toEqual({ kind: 'caller', userId: 'u1', tenantId: 't1', roles: ['engine-admin'], canDeploy: true });
  });

  it('reads a refusal, a code and a trace id under the names of the contract', async () => {
    const error = { [deploymentError.elementId]: 'task', [deploymentError.code]: 'MissingAttribute', [deploymentError.message]: 'It needs a type.' };
    const refusal = problem(422, { [problemMembers.code]: contract.problemCodes.invalidDefinition, [problemMembers.errors]: [error] });
    expect(await clientWith(stub(refusal)).deploy(XML, FILE_NAME)).toEqual({ kind: 'invalid', errors: [{ elementId: 'task', code: 'MissingAttribute', message: 'It needs a type.' }] });

    const failed = problem(500, { [problemMembers.code]: 'internal-error', [problemMembers.traceId]: TRACE });
    expect(await clientWith(stub(failed)).deploy(XML, FILE_NAME)).toEqual({ kind: 'failed', reason: 'unexpected', traceId: TRACE });
  });
});

describe('engine client: me', () => {
  const caller = (roles: string[]): Response => json(200, { tenantId: 't1', userId: 'u1', groups: ['g'], roles });

  it('asks GET me with the bearer token', async () => {
    const answered = stub(caller([]));
    await clientWith(answered).me();
    const [request] = answered.requests;
    expect(request?.url).toBe(`${BASE}${routes.ME}`);
    expect(request?.init.method ?? 'GET').toBe('GET');
    expect(new Headers(request?.init.headers).get('Authorization')).toBe(`Bearer ${TOKEN}`);
    expect(request?.init.credentials).toBe('omit');
  });

  it.each([
    [['engine-deployer'], true],
    [['engine-admin'], true],
    [['engine-service'], false],
    [[], false],
  ])('reads the caller and whether %j may deploy', async (roles, canDeploy) => {
    expect(await clientWith(stub(caller(roles))).me()).toEqual({ kind: 'caller', userId: 'u1', tenantId: 't1', roles, canDeploy });
  });

  it.each<[string, Response, FailureReason]>([
    ['401', problem(401, { code: 'unauthenticated' }), 'unauthenticated'],
    ['403 invalid-identity', problem(403, { code: contract.problemCodes.invalidIdentity }), 'identity'],
    // The check needs no role, so a 403 is never "may not deploy": the engine does not accept the token.
    ['403 without the identity code', problem(403, { code: 'forbidden' }), 'token-refused'],
    ['403 html (a proxy)', html(403, '<html>'), 'token-refused'],
    ['503', problem(503, {}, { 'Retry-After': '5' }), 'unavailable'],
    ['a body that is not a caller', json(200, { userId: 5 }), 'unexpected'],
    ['502 html', html(502, '<html>'), 'network'],
    ['504 html', html(504, '<html>'), 'network'],
  ])('maps %s', async (_name, response, reason) => {
    expect(await clientWith(stub(response)).me()).toMatchObject({ kind: 'failed', reason });
  });
});
