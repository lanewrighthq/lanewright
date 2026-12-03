import { afterEach, describe, expect, it, vi } from 'vitest';
import { FailedActions, reportFailure } from '../../src/ui/failureLog';

const SECRET = 'secret detail: token abc and <bpmn:definitions>';

describe('reportFailure', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('logs once, with the fixed text of the action and the error name', () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    reportFailure('save', new TypeError(SECRET));

    expect(log).toHaveBeenCalledTimes(1);
    expect(log).toHaveBeenCalledWith(FailedActions.save, 'TypeError');
  });

  it('never logs the message, the stack or the error itself', () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const error = new Error(SECRET);

    reportFailure('deploy', error);

    const logged = JSON.stringify(log.mock.calls);
    expect(logged).not.toContain('secret');
    expect(logged).not.toContain('token');
    expect(log.mock.calls.flat()).not.toContain(error);
  });

  it('names the type of a thrown value that is not an error', () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    reportFailure('open', SECRET);

    expect(log).toHaveBeenCalledWith(FailedActions.open, 'string');
  });

  it('has a text of its own for each action', () => {
    const texts = Object.values(FailedActions);
    expect(texts.length).toBeGreaterThan(1);
    expect(new Set(texts).size).toBe(texts.length);
    expect(texts.every((text) => text.trim() !== '')).toBe(true);
  });
});
