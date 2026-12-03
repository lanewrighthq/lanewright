import { type IntegerRange, integerRange } from '../contract/contract';
import { qualifiedNameOf } from '../contract/moddle';

/**
 * The texts of the engine's ext fields, keyed by moddle property name: the one file in `src/` that names
 * them (a unit test pins the keys to the moddle). Numbers come from the contract.
 */
export interface FieldText {
  label: string;
  description: string;
}

function requiredRange(name: string): IntegerRange {
  const range = integerRange(qualifiedNameOf(name));
  if (!range) {
    throw new Error(`The contract has no range for '${name}'.`);
  }
  return range;
}

const retriesRange = requiredRange('retries');

export const fieldText: Readonly<Record<string, FieldText>> = {
  assignee: {
    label: 'Assignee',
    description: 'Who works on the task: a user name or an expression such as ${initiator}.',
  },
  candidateGroups: {
    label: 'Candidate groups',
    description: 'Groups whose members may take the task: names separated by commas, or an expression.',
  },
  formKey: {
    label: 'Form key',
    description: 'Names the form the task shows.',
  },
  type: {
    label: 'Handler type',
    description: 'Names the handler that does the work. The engine refuses a service task without it.',
  },
  retries: {
    label: 'Retries',
    description: `How often the job is tried: ${retriesRange.min} to ${retriesRange.max}, ${retriesRange.default} when empty.`,
  },
};

export function fieldTextFor(name: string): FieldText {
  const text = fieldText[name];
  if (!text) {
    throw new Error(`No field text for the ext property '${name}'.`);
  }
  return text;
}
