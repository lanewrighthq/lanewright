import { describe, expect, it } from 'vitest';
import { decodeDiagramBytes } from '../../src/io/decodeDiagramBytes';

// Text with characters outside ASCII, outside the Basic Multilingual Plane included.
const TEXT = '<?xml version="1.0"?><bpmn:definitions name="Siparis Onayi çğıöşü €😀"/>';

const utf8 = (text: string, bom = false): Uint8Array => Uint8Array.from([...(bom ? [0xef, 0xbb, 0xbf] : []), ...new TextEncoder().encode(text)]);

function utf16(text: string, littleEndian: boolean): Uint8Array {
  const units = Array.from({ length: text.length }, (_, index) => text.charCodeAt(index));
  const bytes = units.flatMap((unit) => (littleEndian ? [unit & 0xff, unit >> 8] : [unit >> 8, unit & 0xff]));
  return Uint8Array.from([...(littleEndian ? [0xff, 0xfe] : [0xfe, 0xff]), ...bytes]);
}

// Review Focus 1
describe('decodeDiagramBytes', () => {
  it.each([
    ['UTF-8', utf8(TEXT)],
    ['UTF-8 with BOM', utf8(TEXT, true)],
    ['UTF-16LE with BOM', utf16(TEXT, true)],
    ['UTF-16BE with BOM', utf16(TEXT, false)],
  ])('decodes %s to the same text', (_name, bytes) => {
    expect(decodeDiagramBytes(bytes)).toEqual({ ok: true, text: TEXT });
  });

  it('refuses bytes that are not UTF-8', () => {
    expect(decodeDiagramBytes(Uint8Array.from([0x3c, 0xc3, 0x28]))).toEqual({ ok: false });
  });

  it('refuses a UTF-16 file cut in the middle of a character', () => {
    expect(decodeDiagramBytes(utf16(TEXT, true).slice(0, -1))).toEqual({ ok: false });
  });

  it('decodes an empty file to an empty text', () => {
    expect(decodeDiagramBytes(new Uint8Array())).toEqual({ ok: true, text: '' });
  });
});
