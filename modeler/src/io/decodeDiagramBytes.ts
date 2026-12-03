export type Decoded = { ok: true; text: string } | { ok: false };

const UTF_8 = 'utf-8';
const UTF_16_LE = 'utf-16le';
const UTF_16_BE = 'utf-16be';

const BYTE_ORDER_MARKS: readonly { bytes: readonly number[]; encoding: string }[] = [
  { bytes: [0xff, 0xfe], encoding: UTF_16_LE },
  { bytes: [0xfe, 0xff], encoding: UTF_16_BE },
];

function encodingOf(bytes: Uint8Array): string {
  return BYTE_ORDER_MARKS.find((mark) => mark.bytes.every((value, index) => bytes[index] === value))?.encoding ?? UTF_8;
}

/**
 * The text of a diagram file, as the API reads it: UTF-8 (a byte-order mark is dropped), or UTF-16 with a mark.
 * Anything that is not valid in that encoding is refused, never guessed at, so the diagram on screen stays.
 */
export function decodeDiagramBytes(bytes: Uint8Array): Decoded {
  try {
    // `fatal` makes an invalid sequence an error; the decoder drops the byte-order mark itself.
    return { ok: true, text: new TextDecoder(encodingOf(bytes), { fatal: true }).decode(bytes) };
  } catch {
    return { ok: false };
  }
}
