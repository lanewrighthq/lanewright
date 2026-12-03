import { TextFieldEntry, isTextFieldEntryEdited } from '@bpmn-io/properties-panel';
import { useCallback } from '@bpmn-io/properties-panel/preact/hooks';
import type { VNode } from '@bpmn-io/properties-panel/preact';
import { useService } from 'bpmn-js-properties-panel';
import type Modeling from 'bpmn-js/lib/features/modeling/Modeling';
import type { Element } from 'bpmn-js/lib/model/Types';
import { getBusinessObject } from 'bpmn-js/lib/util/ModelUtil';
import { type IntegerRange, integerRange, requiredAttributes } from '../contract/contract';
import { type ExtProperty, extModdle } from '../contract/moddle';
import { Messages } from '../ui/messages';
import { fieldTextFor } from './fieldText';

const WHOLE_NUMBER = /^\d+$/;

export interface ExtEntryDefinition {
  id: string;
  component: (props: ExtEntryProps) => VNode;
  isEdited: typeof isTextFieldEntryEdited;
  property: ExtProperty;
}

interface ExtEntryProps {
  element: Element;
  id: string;
  property: ExtProperty;
}

/** The id of the panel entry (and so of its input) for an ext property; the moddle name stays in the moddle. */
export function entryIdOf(name: string): string {
  return `${extModdle.prefix}-${name}`;
}

/** Whether the value has any text besides white space. */
function hasText(value: string | undefined): value is string {
  return value !== undefined && value.trim() !== '';
}

function isWholeNumberIn(range: IntegerRange, text: string): boolean {
  return WHOLE_NUMBER.test(text) && Number(text) >= range.min && Number(text) <= range.max;
}

/**
 * The error text for a value, or undefined when it is fine. The engine reads these attributes as text and
 * trims them, so the checks are on the trimmed text. Expressions (`${...}`) are not checked: the engine
 * compiles them at deploy.
 */
export function validateExtValue(qualifiedName: string, value: string | undefined, required: boolean): string | undefined {
  if (!hasText(value)) {
    return required ? Messages.required : undefined;
  }
  const range = integerRange(qualifiedName);
  return range && !isWholeNumberIn(range, value.trim()) ? Messages.wholeNumber(range.min, range.max) : undefined;
}

/** What goes into the attribute: the text as typed, or nothing (the attribute is removed) for a blank value. */
export function toStoredValue(value: string | undefined): string | undefined {
  return hasText(value) ? value : undefined;
}

function ExtEntry({ element, id, property }: ExtEntryProps): VNode {
  const modeling = useService<Modeling>('modeling');
  const debounce = useService<unknown>('debounceInput');
  const businessObject = getBusinessObject(element);
  const { qualifiedName } = property;
  const required = requiredAttributes(businessObject).includes(qualifiedName);

  const getValue = (): string => {
    const stored: unknown = businessObject.get(qualifiedName);
    return typeof stored === 'string' ? stored : '';
  };

  // Stable between renders (H6): the entry re-validates the stored value when `validate` changes, which
  // would clear the error shown for a value that was refused.
  const validate = useCallback((value: string | undefined) => validateExtValue(qualifiedName, value, required), [qualifiedName, required]);

  const setValue = useCallback(
    (value: string | undefined, error: string | null) => {
      // The entry reports an invalid value as well; nothing invalid reaches the diagram (H6).
      if (error) {
        return;
      }
      const stored = toStoredValue(value);
      if (stored !== (businessObject.get(qualifiedName) ?? undefined)) {
        modeling.updateProperties(element, { [qualifiedName]: stored });
      }
    },
    [modeling, element, businessObject, qualifiedName],
  );

  const text = fieldTextFor(property.name);
  return TextFieldEntry({ element, id, label: text.label, description: text.description, debounce, getValue, setValue, validate });
}

/** One text entry per ext property, in moddle order. */
export function extEntriesFor(properties: readonly ExtProperty[]): ExtEntryDefinition[] {
  return properties.map((property) => ({
    id: entryIdOf(property.name),
    component: ExtEntry,
    isEdited: isTextFieldEntryEdited,
    property,
  }));
}
