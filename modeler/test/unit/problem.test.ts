import { describe, expect, it } from 'vitest';
import { PROBLEM_MEDIA_TYPE, readProblem } from '../../src/deploy/problem';

function reply(status: number, body: unknown, contentType: string | null = PROBLEM_MEDIA_TYPE): Response {
  const text = typeof body === 'string' ? body : JSON.stringify(body);
  return new Response(text, { status, headers: contentType === null ? {} : { 'Content-Type': contentType } });
}

describe('readProblem', () => {
  it('reads code, trace id and errors from application/problem+json', async () => {
    const errors = [
      { elementId: 'task', code: 'MissingAttribute', message: 'The service task needs ext:type.' },
      { elementId: null, code: 'InvalidXml', message: 'The document is not valid XML.' },
    ];
    const problem = await readProblem(reply(422, { title: 'Invalid', code: 'invalid-definition', traceId: 'abc', errors }));
    expect(problem).toEqual({ code: 'invalid-definition', traceId: 'abc', errors });
  });

  it('accepts a content type with parameters and any case', async () => {
    const problem = await readProblem(reply(403, { code: 'forbidden' }, 'Application/Problem+JSON; charset=utf-8'));
    expect(problem).toEqual({ code: 'forbidden' });
  });

  it.each([
    ['another content type', reply(500, { code: 'x' }, 'application/json')],
    ['no content type', reply(500, { code: 'x' }, null)],
    ['an html page', reply(502, '<html>Bad gateway</html>', 'text/html')],
    ['a body that is not json', reply(500, 'not json')],
    ['a body that is not an object', reply(500, [1, 2])],
    ['an empty body', reply(500, '')],
  ])('reads nothing from %s', async (_name, response) => {
    expect(await readProblem(response)).toBeUndefined();
  });

  it.each([
    ['errors that is not a list', { errors: 'x' }],
    ['an error without a message', { errors: [{ elementId: 'a', code: 'c' }] }],
    ['an error whose element id is a number', { errors: [{ elementId: 1, code: 'c', message: 'm' }] }],
    ['an error that is not an object', { errors: ['x'] }],
    ['a code that is not text', { code: 5 }],
    ['a trace id that is not text', { traceId: {} }],
  ])('reads nothing when the shape is wrong: %s', async (_name, body) => {
    expect(await readProblem(reply(422, body))).toBeUndefined();
  });

  it('keeps no member it does not know', async () => {
    const problem = await readProblem(reply(500, { code: 'internal-error', stack: 'at secret', detail: 'secret' }));
    expect(problem).toEqual({ code: 'internal-error' });
  });
});
