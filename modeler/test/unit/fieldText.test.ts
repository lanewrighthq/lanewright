import { describe, expect, it } from 'vitest';
import { integerRange } from '../../src/contract/contract';
import { extModdle, qualifiedNameOf } from '../../src/contract/moddle';
import { fieldText } from '../../src/properties/fieldText';
import { Messages } from '../../src/ui/messages';

const moddleNames = extModdle.types.flatMap((type) => type.properties.map((property) => property.name));
const retriesRange = integerRange(qualifiedNameOf('retries'))!;

describe('field texts', () => {
  it('has a label and description for every ext property and for no other name', () => {
    expect(Object.keys(fieldText).sort()).toEqual([...moddleNames].sort());
    for (const [name, text] of Object.entries(fieldText)) {
      expect(text.label.trim(), name).not.toBe('');
      expect(text.description.trim(), name).not.toBe('');
    }
  });

  it('builds the retries description from the contract', () => {
    const description = fieldText['retries']!.description;
    for (const number of [retriesRange.min, retriesRange.max, retriesRange.default]) {
      expect(description).toContain(String(number));
    }
  });

  it('builds the range error from the contract', () => {
    expect(Messages.wholeNumber(retriesRange.min, retriesRange.max)).toContain(`${retriesRange.min} to ${retriesRange.max}`);
  });
});
