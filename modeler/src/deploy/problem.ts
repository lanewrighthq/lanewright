import { contract } from '../contract/contract';
import { type JsonObject, isObject } from './json';

export interface DeploymentError {
  /** The element at fault, or the one that contains it; null when none can be named. */
  elementId: string | null;
  code: string;
  message: string;
}

/** The members of an `application/problem+json` body the page reads; every other member is dropped. */
export interface Problem {
  code?: string;
  traceId?: string;
  errors?: DeploymentError[];
}

export const PROBLEM_MEDIA_TYPE = 'application/problem+json';

/** One item of `errors`, read under the names of the contract; undefined when a member is missing or of the wrong type. */
function readDeploymentError(value: unknown): DeploymentError | undefined {
  if (!isObject(value)) {
    return undefined;
  }
  const names = contract.members.deploymentError;
  const elementId = value[names.elementId];
  const code = value[names.code];
  const message = value[names.message];
  return (elementId === null || typeof elementId === 'string') && typeof code === 'string' && typeof message === 'string' ? { elementId, code, message } : undefined;
}

/** Copies the text member when it is there; `false` when it is there and not text. */
function textMember(body: JsonObject, name: string): string | undefined | false {
  const value = body[name];
  return value === undefined ? undefined : typeof value === 'string' ? value : false;
}

/**
 * What the response says as a problem, or undefined when it is not one: another content type (a proxy's page),
 * a body that does not parse, or a member of the wrong type. Never throws; never returns the body itself.
 */
export async function readProblem(response: Response): Promise<Problem | undefined> {
  if (!(response.headers.get('Content-Type') ?? '').toLowerCase().startsWith(PROBLEM_MEDIA_TYPE)) {
    return undefined;
  }
  let body: unknown;
  try {
    body = await response.json();
  } catch {
    return undefined;
  }
  if (!isObject(body)) {
    return undefined;
  }

  const names = contract.members.problem;
  const code = textMember(body, names.code);
  const traceId = textMember(body, names.traceId);
  const listed = body[names.errors];
  if (code === false || traceId === false) {
    return undefined;
  }
  const errors = Array.isArray(listed) ? listed.map(readDeploymentError) : undefined;
  if (listed !== undefined && (errors === undefined || errors.includes(undefined))) {
    return undefined;
  }

  return {
    ...(code === undefined ? {} : { code }),
    ...(traceId === undefined ? {} : { traceId }),
    ...(errors === undefined ? {} : { errors: errors as DeploymentError[] }),
  };
}
