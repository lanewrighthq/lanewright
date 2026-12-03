import { describe, expect, it } from 'vitest';
import { ENGINE_API_BASE_DEFAULT, engineApiBase } from '../../src/deploy/routes';

describe('engine API base', () => {
  it.each([undefined, '', '   ', '\t'])('is the default when the setting is %j', (configured) => {
    expect(engineApiBase(configured)).toBe(ENGINE_API_BASE_DEFAULT);
  });

  it('is the setting, without the spaces around it', () => {
    expect(engineApiBase(' /engine ')).toBe('/engine');
  });
});
