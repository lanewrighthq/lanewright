import { describe, expect, it, vi } from 'vitest';
import { downloadDiagram, fileNameFor } from '../../src/io/download';

describe('fileNameFor', () => {
  it.each([
    ['order-42', 'order-42.bpmn'],
    ['Process_1.v2', 'Process_1.v2.bpmn'],
    ['a b/c\\d:e', 'a_b_c_d_e.bpmn'],
    ['../../etc/passwd', '.._.._etc_passwd.bpmn'],
    ['siparis-çğ', 'siparis-__.bpmn'],
    ['', 'diagram.bpmn'],
    [undefined, 'diagram.bpmn'],
  ])('names %j as %s', (processId, expected) => {
    expect(fileNameFor(processId)).toBe(expected);
  });
});

describe('downloadDiagram', () => {
  it('hands the trigger the address of the content and the name, then releases the address', async () => {
    const revoke = vi.spyOn(URL, 'revokeObjectURL');
    const create = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:test');
    const trigger = vi.fn();

    downloadDiagram('<x/>', 'order-42', trigger);

    expect(trigger).toHaveBeenCalledWith('blob:test', 'order-42.bpmn');
    expect((create.mock.calls[0]?.[0] as Blob).type).toBe('application/xml');
    expect(await (create.mock.calls[0]?.[0] as Blob).text()).toBe('<x/>');
    expect(revoke).toHaveBeenCalledWith('blob:test');
    vi.restoreAllMocks();
  });

  it('releases the address even when the trigger fails', () => {
    const revoke = vi.spyOn(URL, 'revokeObjectURL');
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:test');

    expect(() =>
      downloadDiagram('<x/>', 'p', () => {
        throw new Error('blocked');
      }),
    ).toThrow('blocked');

    expect(revoke).toHaveBeenCalledWith('blob:test');
    vi.restoreAllMocks();
  });
});
