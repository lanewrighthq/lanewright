import { contract } from '../contract/contract';
import { settings } from '../settings';
import { DIAGRAM_MEDIA_TYPE } from '../io/download';
import { isObject, isStringArray } from './json';
import { type DeploymentError, type Problem, readProblem } from './problem';
import { routes, withoutTrailingSlashes } from './routes';
import type { TokenSource } from './token';

export type { DeploymentError } from './problem';

export type FailureReason =
  | 'invalid-token'
  | 'unauthenticated'
  | 'forbidden'
  | 'token-refused'
  | 'identity'
  | 'too-large'
  | 'unavailable'
  | 'network'
  | 'timeout'
  | 'unexpected';

export type DeployOutcome =
  | { kind: 'deployed'; key: string; version: number; isNewVersion: boolean }
  | { kind: 'invalid'; errors: DeploymentError[] }
  | { kind: 'failed'; reason: FailureReason; retryAfterSeconds?: number; traceId?: string };

export type MeOutcome =
  | { kind: 'caller'; userId: string; tenantId: string; roles: string[]; canDeploy: boolean }
  | { kind: 'failed'; reason: FailureReason; retryAfterSeconds?: number; traceId?: string };

/** A call that did not give the answer it was made for. */
export type Failure = Extract<DeployOutcome, { kind: 'failed' }>;

export interface EngineClientOptions {
  /** The path the page reaches the API under, without a trailing slash. */
  baseUrl: string;
  token: TokenSource;
  fetch?: typeof fetch;
  /** Applies to each request. */
  timeoutMs?: number;
}

export interface EngineClient {
  deploy(xml: string, fileName: string): Promise<DeployOutcome>;
  me(): Promise<MeOutcome>;
}

const TIMEOUT_ERROR = 'TimeoutError';
const RETRY_AFTER = 'Retry-After';

/** What a header can carry of a bearer token: the visible ASCII characters. Anything else makes `fetch` throw, and is no token an identity provider issues. */
const TOKEN_CHARACTERS = /^[\x21-\x7e]+$/;

const TIMED_OUT: Failure = { kind: 'failed', reason: 'timeout' };
const INVALID_TOKEN: Failure = { kind: 'failed', reason: 'invalid-token' };

/**
 * The statuses whose meaning does not depend on the body, which a proxy in front may replace with a page of its own (H15).
 * A proxy answers 502 or 504 when the engine behind it is not there, which the user sees as "cannot be reached".
 */
const REASON_BY_STATUS = new Map<number, FailureReason>([
  [401, 'unauthenticated'],
  [403, 'forbidden'],
  [413, 'too-large'],
  [502, 'network'],
  [503, 'unavailable'],
  [504, 'network'],
]);

function retryAfterSeconds(response: Response): number | undefined {
  const value = response.headers.get(RETRY_AFTER) ?? '';
  return /^\d+$/.test(value) ? Number(value) : undefined;
}

/** The failure a response that is not a success stands for: the status decides, the body adds only the trace id and the identity code. */
async function failureOf(response: Response): Promise<Failure> {
  const problem: Problem | undefined = await readProblem(response);
  const byStatus = REASON_BY_STATUS.get(response.status) ?? 'unexpected';
  const reason = byStatus === 'forbidden' && problem?.code === contract.problemCodes.invalidIdentity ? 'identity' : byStatus;
  const retryAfter = reason === 'unavailable' ? retryAfterSeconds(response) : undefined;
  return {
    kind: 'failed',
    reason,
    ...(retryAfter === undefined ? {} : { retryAfterSeconds: retryAfter }),
    ...(problem?.traceId === undefined ? {} : { traceId: problem.traceId }),
  };
}

async function jsonBody(response: Response): Promise<unknown> {
  try {
    return await response.json();
  } catch {
    return undefined;
  }
}

/** A response, and whether the request's timeout has fired since: it also ends the reading of the body. */
interface Answered {
  response: Response;
  timedOut(): boolean;
}

/** The two calls the modeler makes. No outcome carries a response body or exception text, and the token only ever leaves in the header. */
export function createEngineClient(options: EngineClientOptions): EngineClient {
  const baseUrl = withoutTrailingSlashes(options.baseUrl);
  const timeoutMs = options.timeoutMs ?? settings.deployTimeoutMs;
  // `fetch` is called as a plain function: the browser's one throws when called as a member of another object.
  const send = options.fetch ?? ((input: RequestInfo | URL, init?: RequestInit) => fetch(input, init));

  async function call(path: string, init: RequestInit): Promise<Answered | Failure> {
    const token = options.token.get();
    if (token !== undefined && !TOKEN_CHARACTERS.test(token)) {
      return INVALID_TOKEN;
    }
    const signal = AbortSignal.timeout(timeoutMs);
    try {
      const response = await send(`${baseUrl}${path}`, {
        ...init,
        headers: token === undefined ? {} : { Authorization: `Bearer ${token}` },
        // Never the page's cookies: the API takes a bearer token only.
        credentials: 'omit',
        signal,
      });
      return { response, timedOut: () => signal.aborted };
    } catch (failure) {
      return { kind: 'failed', reason: failure instanceof DOMException && failure.name === TIMEOUT_ERROR ? 'timeout' : 'network' };
    }
  }

  const isFailed = (answer: Answered | Failure): answer is Failure => 'kind' in answer;

  /** A body that stopped arriving is read as missing, which ends in "unexpected"; when the timeout is what stopped it, it is a timeout. */
  async function interpret<T extends DeployOutcome | MeOutcome>(answer: Answered, read: (response: Response) => Promise<T>): Promise<T | Failure> {
    const outcome = await read(answer.response);
    return outcome.kind === 'failed' && outcome.reason === 'unexpected' && answer.timedOut() ? TIMED_OUT : outcome;
  }

  async function deploy(xml: string, fileName: string): Promise<DeployOutcome> {
    const form = new FormData();
    form.append(routes.FILE_FIELD, new Blob([xml], { type: DIAGRAM_MEDIA_TYPE }), fileName);
    const answer = await call(routes.DEPLOYMENTS, { method: 'POST', body: form });
    return isFailed(answer) ? answer : interpret(answer, readDeployment);
  }

  async function readDeployment(response: Response): Promise<DeployOutcome> {
    if (response.status === 200 || response.status === 201) {
      const body = await jsonBody(response);
      const names = contract.members.deployment;
      const key = isObject(body) ? body[names.key] : undefined;
      const version = isObject(body) ? body[names.version] : undefined;
      const isNewVersion = isObject(body) ? body[names.isNewVersion] : undefined;
      return typeof key === 'string' && typeof version === 'number' && typeof isNewVersion === 'boolean'
        ? { kind: 'deployed', key, version, isNewVersion }
        : { kind: 'failed', reason: 'unexpected' };
    }

    if (response.status === 422) {
      const problem = await readProblem(response);
      if (problem?.code === contract.problemCodes.invalidDefinition && problem.errors !== undefined && problem.errors.length > 0) {
        return { kind: 'invalid', errors: problem.errors };
      }
    }
    return failureOf(response);
  }

  async function me(): Promise<MeOutcome> {
    const answer = await call(routes.ME, { method: 'GET' });
    return isFailed(answer) ? answer : interpret(answer, readCaller);
  }

  async function readCaller(response: Response): Promise<MeOutcome> {
    if (response.status !== 200) {
      const failure = await failureOf(response);
      // The check needs no role, so "forbidden" here is not about deploying: the engine does not accept the token.
      return failure.reason === 'forbidden' ? { ...failure, reason: 'token-refused' } : failure;
    }
    const body = await jsonBody(response);
    const names = contract.members.caller;
    const userId = isObject(body) ? body[names.userId] : undefined;
    const tenantId = isObject(body) ? body[names.tenantId] : undefined;
    const roles = isObject(body) ? body[names.roles] : undefined;
    if (typeof userId !== 'string' || typeof tenantId !== 'string' || !isStringArray(roles)) {
      return { kind: 'failed', reason: 'unexpected' };
    }
    return { kind: 'caller', userId, tenantId, roles, canDeploy: roles.some((role) => contract.deployRoles.includes(role)) };
  }

  return { deploy, me };
}
