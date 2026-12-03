import { TextAreaEntry, isTextAreaEntryEdited } from '@bpmn-io/properties-panel';
import type { VNode } from '@bpmn-io/properties-panel/preact';
import { useService } from 'bpmn-js-properties-panel';
import type BpmnFactory from 'bpmn-js/lib/features/modeling/BpmnFactory';
import type Modeling from 'bpmn-js/lib/features/modeling/Modeling';
import type { Element, ModdleElement } from 'bpmn-js/lib/model/Types';
import { getBusinessObject } from 'bpmn-js/lib/util/ModelUtil';
import { BpmnTypes, isSequenceFlow, mayHaveCondition } from '../contract/contract';
import { Messages } from '../ui/messages';
import { toStoredValue } from './extEntries';

export const CONDITION_ENTRY_ID = 'condition';

/**
 * Whether the panel shows the flow's condition: the flow can carry one (its source type allows it and it is not
 * the source's default flow), or it already has one, which an imported file can give it. The second case lets
 * the user read a condition the engine refuses or ignores, and clear it.
 */
export function conditionApplies(flow: ModdleElement): boolean {
  return isSequenceFlow(flow) && (flow.conditionExpression !== undefined || (mayHaveCondition(flow) && flow.sourceRef.default !== flow));
}

function ConditionEntry({ element, id }: { element: Element; id: string }): VNode {
  const modeling = useService<Modeling>('modeling');
  const bpmnFactory = useService<BpmnFactory>('bpmnFactory');
  const debounce = useService<unknown>('debounceInput');
  const flow = getBusinessObject(element);

  const bodyOf = (): string | undefined => flow.conditionExpression?.body;
  const getValue = (): string => bodyOf() ?? '';

  const setValue = (value: string | undefined): void => {
    const body = toStoredValue(value);
    if (body === bodyOf()) {
      return;
    }
    const expression = body === undefined ? undefined : bpmnFactory.create(BpmnTypes.formalExpression, { body });
    if (expression) {
      expression.$parent = flow;
    }
    modeling.updateProperties(element, { conditionExpression: expression });
  };

  return TextAreaEntry({
    element,
    id,
    label: Messages.conditionLabel,
    description: Messages.conditionDescription,
    debounce,
    getValue,
    setValue,
  });
}

export function conditionEntries(): { id: string; component: typeof ConditionEntry; isEdited: typeof isTextAreaEntryEdited }[] {
  return [{ id: CONDITION_ENTRY_ID, component: ConditionEntry, isEdited: isTextAreaEntryEdited }];
}
