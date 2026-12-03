import type { Failure } from '../deploy/engineClient';
import { Messages } from './messages';

/** The one text for a failed call: the fixed message of its reason, a retry hint when the engine gave one, the trace id when there is one. */
export function failureText(failed: Failure): string {
  const base = Messages.failure[failed.reason];
  const withRetry = failed.retryAfterSeconds === undefined ? base : `${base} ${Messages.retryAfter(failed.retryAfterSeconds)}`;
  return failed.traceId === undefined ? withRetry : Messages.withTrace(withRetry, failed.traceId);
}
