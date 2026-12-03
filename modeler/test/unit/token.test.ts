import { describe, expect, it } from 'vitest';
import { memoryToken } from '../../src/deploy/token';

// That nothing reaches browser storage is checked in the browser project (test/browser/token.test.ts):
// in Node the storage objects do not exist, so a check here would pass whatever the code does (H13).
describe('memory token', () => {
  it('holds a token until it is cleared', () => {
    expect(memoryToken.get()).toBeUndefined();
    memoryToken.set('t');
    expect(memoryToken.get()).toBe('t');
    memoryToken.clear();
    expect(memoryToken.get()).toBeUndefined();
  });

  it('treats an empty token as none', () => {
    memoryToken.set('t');
    memoryToken.set('');
    expect(memoryToken.get()).toBeUndefined();
    memoryToken.clear();
  });
});
