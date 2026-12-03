import type Modeler from 'bpmn-js/lib/Modeler';
import type CommandStack from 'diagram-js/lib/command/CommandStack';
import type EventBus from 'diagram-js/lib/core/EventBus';
import type Selection from 'diagram-js/lib/features/selection/Selection';
import { describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import { BpmnTypes, integerRange, mayBeDefault, mayHaveCondition } from '../../src/contract/contract';
import { extModdle, extPropertiesFor, qualifiedNameOf } from '../../src/contract/moddle';
import { CONDITION_ENTRY_ID, conditionApplies } from '../../src/properties/conditionEntry';
import { entryIdOf, toStoredValue, validateExtValue } from '../../src/properties/extEntries';
import { GroupIds, KEPT_BASE_GROUPS } from '../../src/properties';
import { Messages } from '../../src/ui/messages';
import { conditionMarkup, diagramXml, type FlowSpec, type NodeSpec } from './support/diagramXml';
import { businessObjectOf, elementOf, savedXml } from './support/elements';
import { mountModeler } from './support/mountModeler';

const MARKUP = '<img src=x onerror=alert(1)>';
const BPMN_NAMESPACE = 'http://www.omg.org/spec/BPMN/20100524/MODEL';
const ID_ENTRY = 'id';
const ERROR_MESSAGE = '.bio-properties-panel-error-message';

const nodes: NodeSpec[] = [
  { id: 'start', markup: '<bpmn:startEvent id="start" />' },
  {
    id: 'user',
    markup: `<bpmn:userTask id="user" ${qualifiedNameOf('assignee')}="\${manager}" ${qualifiedNameOf('candidateGroups')}="hr" ${qualifiedNameOf('formKey')}="form" />`,
  },
  { id: 'gateway', markup: '<bpmn:exclusiveGateway id="gateway" default="f-default" />' },
  { id: 'service', markup: `<bpmn:serviceTask id="service" ${qualifiedNameOf('type')}="mail" ${qualifiedNameOf('retries')}="3" />` },
  {
    id: 'wait',
    markup:
      '<bpmn:intermediateCatchEvent id="wait"><bpmn:timerEventDefinition><bpmn:timeDuration>PT5M</bpmn:timeDuration></bpmn:timerEventDefinition></bpmn:intermediateCatchEvent>',
  },
  { id: 'fork', markup: '<bpmn:parallelGateway id="fork" />' },
  { id: 'bare', markup: '<bpmn:serviceTask id="bare" />' },
  // Standard groups the engine does not use: a message and a multi-instance marker.
  { id: 'message', markup: '<bpmn:intermediateCatchEvent id="message"><bpmn:messageEventDefinition /></bpmn:intermediateCatchEvent>' },
  { id: 'looped', markup: `<bpmn:userTask id="looped"><bpmn:multiInstanceLoopCharacteristics /></bpmn:userTask>` },
];

const flows: FlowSpec[] = [
  { id: 'f-task', from: 'user', to: 'gateway' },
  { id: 'f-xor', from: 'gateway', to: 'service' },
  { id: 'f-default', from: 'gateway', to: 'wait' },
  { id: 'f-par', from: 'fork', to: 'bare' },
];

type Field = HTMLInputElement | HTMLTextAreaElement;

function groupIds(): string[] {
  return [...document.querySelectorAll<HTMLElement>('[data-group-id]')].map((group) =>
    (group.dataset['groupId'] ?? '').replace(/^group-/, ''),
  );
}

function entryIds(groupId: string): string[] {
  const group = document.querySelector(`[data-group-id="group-${groupId}"]`);
  return [...(group?.querySelectorAll<HTMLElement>('[data-entry-id]') ?? [])].map((entry) => entry.dataset['entryId'] ?? '');
}

function entry(entryId: string): Element | null {
  return document.querySelector(`[data-entry-id="${entryId}"]`);
}

function errorOf(entryId: string): string | null | undefined {
  return entry(entryId)?.querySelector(ERROR_MESSAGE)?.textContent;
}

async function field(entryId: string): Promise<Field> {
  await expect.poll(() => entry(entryId)?.querySelector('input, textarea') ?? null).not.toBeNull();
  return entry(entryId)!.querySelector<Field>('input, textarea')!;
}

async function mountSample(): Promise<Modeler> {
  return mountModeler(diagramXml(nodes, flows));
}

/** Selects the element and waits until the panel shows it. */
async function select(modeler: Modeler, id: string): Promise<void> {
  modeler.get<Selection>('selection').select(elementOf(modeler, id));
  await expect.poll(() => entry(ID_ENTRY)?.querySelector('input')?.value).toBe(id);
}

function extValue(modeler: Modeler, id: string, name: string): unknown {
  return businessObjectOf(modeler, id).get(qualifiedNameOf(name));
}

const canUndo = (modeler: Modeler): boolean => modeler.get<CommandStack>('commandStack').canUndo();

const nextFrame = (): Promise<unknown> => new Promise((resolve) => requestAnimationFrame(resolve));

describe('ext value rules', () => {
  it.each([
    ['7', undefined],
    [' 7 ', undefined],
    ['1', undefined],
    ['100', undefined],
    ['0', 'range'],
    ['101', 'range'],
    ['2.5', 'range'],
    ['-1', 'range'],
    ['1e2', 'range'],
    ['x', 'range'],
    ['', undefined],
    [undefined, undefined],
  ])('checks retries %j', (value, expected) => {
    const range = integerRange(qualifiedNameOf('retries'))!;
    const error = validateExtValue(qualifiedNameOf('retries'), value, false);
    expect(error === undefined ? undefined : 'range').toBe(expected);
    if (error !== undefined) {
      expect(error).toContain(`${range.min} to ${range.max}`);
    }
  });

  it.each(['', '   ', undefined])('refuses %j for a required attribute', (value) => {
    expect(validateExtValue(qualifiedNameOf('type'), value, true)).toBe(Messages.required);
  });

  it('accepts any text for an attribute without a range', () => {
    expect(validateExtValue(qualifiedNameOf('assignee'), MARKUP, false)).toBeUndefined();
    expect(validateExtValue(qualifiedNameOf('type'), 'mail', true)).toBeUndefined();
  });

  it.each([
    ['${manager}', '${manager}'],
    [' a ', ' a '],
    ['', undefined],
    ['  ', undefined],
    [undefined, undefined],
  ])('stores %j as %j', (value, expected) => {
    expect(toStoredValue(value)).toBe(expected);
  });
});

describe('sequence-flow rules', () => {
  // The sample's flows leave a user task, an exclusive gateway and a parallel gateway.
  it.each([
    ['f-task', true, false],
    ['f-xor', true, true],
    ['f-par', false, false],
  ])('answers for flow %s: condition %s, default %s', async (flowId, condition, isDefaultAllowed) => {
    const modeler = await mountSample();
    expect(mayHaveCondition(businessObjectOf(modeler, flowId))).toBe(condition);
    expect(mayBeDefault(businessObjectOf(modeler, flowId))).toBe(isDefaultAllowed);
  });

  it('answers false for an element that is not a sequence flow', async () => {
    const modeler = await mountSample();
    expect(mayHaveCondition(businessObjectOf(modeler, 'user'))).toBe(false);
    expect(mayBeDefault(businessObjectOf(modeler, 'user'))).toBe(false);
  });
});

describe('engine properties', () => {
  it('shows assignee, candidate groups and form key for a user task', async () => {
    const modeler = await mountSample();
    await select(modeler, 'user');
    await expect.poll(() => groupIds()).toContain(GroupIds.engine);
    expect(entryIds(GroupIds.engine)).toEqual(['assignee', 'candidateGroups', 'formKey'].map(entryIdOf));
    expect((await field(entryIdOf('assignee'))).value).toBe('${manager}');
    expect((await field(entryIdOf('candidateGroups'))).value).toBe('hr');
  });

  it('shows type and retries for a service task', async () => {
    const modeler = await mountSample();
    await select(modeler, 'service');
    await expect.poll(() => groupIds()).toContain(GroupIds.engine);
    expect(entryIds(GroupIds.engine)).toEqual(['type', 'retries'].map(entryIdOf));
    expect((await field(entryIdOf('retries'))).value).toBe('3');
  });

  it.each(['gateway', 'start', 'wait'])('shows no engine group for %s', async (id) => {
    const modeler = await mountSample();
    await select(modeler, id);
    expect(groupIds()).not.toContain(GroupIds.engine);
    expect(groupIds()).not.toContain(GroupIds.condition);
  });

  it('keeps only the general, documentation and timer groups of the standard provider', async () => {
    expect(KEPT_BASE_GROUPS).toEqual(['general', 'documentation', 'timer']);
    const modeler = await mountSample();
    await select(modeler, 'wait');
    expect(groupIds()).toEqual(['general', 'documentation', 'timer']);
    await select(modeler, 'user');
    expect(groupIds()).toEqual(['general', 'documentation', GroupIds.engine]);
    await select(modeler, 'f-task');
    expect(groupIds()).toEqual(['general', 'documentation', GroupIds.condition]);
    await select(modeler, 'message');
    expect(groupIds()).toEqual(['general', 'documentation']);
    await select(modeler, 'looped');
    expect(groupIds()).toEqual(['general', 'documentation', GroupIds.engine]);
  });

  it('writes the ext attribute and undo removes it', async () => {
    const modeler = await mountSample();
    await select(modeler, 'bare');
    await userEvent.fill(await field(entryIdOf('type')), 'mail');
    await expect.poll(() => extValue(modeler, 'bare', 'type')).toBe('mail');
    modeler.get<CommandStack>('commandStack').undo();
    expect(extValue(modeler, 'bare', 'type')).toBeUndefined();
    expect(canUndo(modeler)).toBe(false);
  });

  it('removes the attribute for a blank value', async () => {
    const modeler = await mountSample();
    await select(modeler, 'user');
    await userEvent.fill(await field(entryIdOf('assignee')), '   ');
    await expect.poll(() => extValue(modeler, 'user', 'assignee')).toBeUndefined();
    expect(await savedXml(modeler)).not.toContain(qualifiedNameOf('assignee'));
  });

  describe('retries', () => {
    const retriesEntry = entryIdOf('retries');

    it.each(['0', '101', '2.5', 'x'])('refuses "%s"', async (typed) => {
      const modeler = await mountSample();
      await select(modeler, 'service');
      await userEvent.fill(await field(retriesEntry), typed);
      await expect.poll(() => errorOf(retriesEntry)).toBeTruthy();
      const range = integerRange(qualifiedNameOf('retries'))!;
      expect(errorOf(retriesEntry)).toContain(`${range.min} to ${range.max}`);
      expect(extValue(modeler, 'service', 'retries')).toBe('3');
      expect(canUndo(modeler)).toBe(false);

      // A render that changes nothing stored must not clear the error of the value that was refused (H6).
      modeler.get<EventBus>('eventBus').fire('elements.changed', { elements: [elementOf(modeler, 'service')] });
      await nextFrame();
      await nextFrame();
      expect(errorOf(retriesEntry)).toBeTruthy();
      expect(canUndo(modeler)).toBe(false);
    });

    it('writes a whole number in range', async () => {
      const modeler = await mountSample();
      await select(modeler, 'service');
      await userEvent.fill(await field(retriesEntry), '7');
      await expect.poll(() => extValue(modeler, 'service', 'retries')).toBe('7');
      expect(errorOf(retriesEntry)).toBeUndefined();
    });
  });

  it('keeps the old value and shows the error when a required field is cleared', async () => {
    const modeler = await mountSample();
    await select(modeler, 'service');
    await userEvent.clear(await field(entryIdOf('type')));
    await expect.poll(() => errorOf(entryIdOf('type'))).toBe(Messages.required);
    expect(extValue(modeler, 'service', 'type')).toBe('mail');
    expect(canUndo(modeler)).toBe(false);
  });

  it('marks a service task without type as an error', async () => {
    const modeler = await mountSample();
    await select(modeler, 'bare');
    await expect.poll(() => errorOf(entryIdOf('type'))).toBe(Messages.required);
    expect(errorOf(entryIdOf('retries'))).toBeUndefined();
  });

  it('stores markup as text', async () => {
    const modeler = await mountSample();
    await select(modeler, 'user');
    const assignee = await field(entryIdOf('assignee'));
    await userEvent.fill(assignee, MARKUP);
    await expect.poll(() => extValue(modeler, 'user', 'assignee')).toBe(MARKUP);
    // The saved file holds the text as an attribute value, not as an element.
    const saved = new DOMParser().parseFromString(await savedXml(modeler), 'application/xml');
    const task = saved.getElementsByTagNameNS(BPMN_NAMESPACE, 'userTask')[0];
    expect(task?.getAttributeNS(extModdle.uri, 'assignee')).toBe(MARKUP);
    expect(saved.getElementsByTagName('img')).toHaveLength(0);
    expect(assignee.value).toBe(MARKUP);
    expect(document.querySelector('img[src="x"]')).toBeNull();
  });

  describe('conditions', () => {
    const condition = (modeler: Modeler, id: string) => businessObjectOf(modeler, id).conditionExpression;

    it.each(['f-task', 'f-xor'])('edits the condition of %s', async (flowId) => {
      const modeler = await mountSample();
      await select(modeler, flowId);
      expect(entryIds(GroupIds.condition)).toEqual([CONDITION_ENTRY_ID]);
      const input = await field(CONDITION_ENTRY_ID);

      await userEvent.fill(input, '${amount > 100}');
      await expect.poll(() => condition(modeler, flowId)?.body).toBe('${amount > 100}');
      expect(condition(modeler, flowId).$type).toBe(BpmnTypes.formalExpression);
      expect(await savedXml(modeler)).toContain('&gt; 100}');

      await userEvent.fill(input, '');
      await expect.poll(() => condition(modeler, flowId)).toBeUndefined();
    });

    it('is one undoable command', async () => {
      const modeler = await mountSample();
      await select(modeler, 'f-task');
      await userEvent.fill(await field(CONDITION_ENTRY_ID), '${ok}');
      await expect.poll(() => condition(modeler, 'f-task')?.body).toBe('${ok}');
      modeler.get<CommandStack>('commandStack').undo();
      expect(condition(modeler, 'f-task')).toBeUndefined();
    });

    it.each(['f-par', 'f-default'])('offers no condition on %s', async (flowId) => {
      const modeler = await mountSample();
      await select(modeler, flowId);
      expect(groupIds()).not.toContain(GroupIds.condition);
      expect(conditionApplies(businessObjectOf(modeler, flowId))).toBe(false);
    });

    // A file can hold a condition the engine refuses (after a parallel gateway) or ignores (on a default flow):
    // the panel shows what the file has, so the user can read it and clear it (final review M2).
    describe('that an imported file already has', () => {
      const CONDITION = '${amount > 100}';
      const mountWithConditionOn = (flowId: string): Promise<Modeler> =>
        mountModeler(diagramXml(nodes, flows.map((flow) => (flow.id === flowId ? { ...flow, inner: conditionMarkup(CONDITION) } : flow))));

      it.each(['f-par', 'f-default'])('shows the condition of %s so it can be cleared', async (flowId) => {
        const modeler = await mountWithConditionOn(flowId);
        expect(conditionApplies(businessObjectOf(modeler, flowId))).toBe(true);
        await select(modeler, flowId);
        expect(entryIds(GroupIds.condition)).toEqual([CONDITION_ENTRY_ID]);
        const input = await field(CONDITION_ENTRY_ID);
        expect(input.value).toBe(CONDITION);

        await userEvent.fill(input, '');
        await expect.poll(() => condition(modeler, flowId)).toBeUndefined();
        await expect.poll(() => groupIds()).not.toContain(GroupIds.condition);
      });

      it('does not show a condition on an element that is not a flow', async () => {
        const modeler = await mountWithConditionOn('f-par');
        expect(conditionApplies(businessObjectOf(modeler, 'fork'))).toBe(false);
      });
    });

    it('applies to a flow that is not a default flow, and to no other element', async () => {
      const modeler = await mountSample();
      expect(conditionApplies(businessObjectOf(modeler, 'f-xor'))).toBe(true);
      expect(conditionApplies(businessObjectOf(modeler, 'user'))).toBe(false);
    });
  });

  it('reads the ext properties through the moddle, in its order', async () => {
    const modeler = await mountSample();
    expect(extPropertiesFor(businessObjectOf(modeler, 'service')).map((property) => property.qualifiedName)).toEqual([
      qualifiedNameOf('type'),
      qualifiedNameOf('retries'),
    ]);
  });
});
