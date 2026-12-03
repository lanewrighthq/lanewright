import { describe, expect, it } from 'vitest';
import { type KindTarget, appendableKinds, contract, findKind, integerRange, kindByKey } from '../../src/contract/contract';
import { extModdle, qualifiedNameOf } from '../../src/contract/moddle';
import { routes } from '../../src/deploy/routes';
import { paletteLook } from '../../src/restrict/paletteLook';
import { Messages } from '../../src/ui/messages';
import { TestBpmnTypes } from '../support/bpmnTypes';

function moddleNamesOf(baseType: string): string[] {
  return extModdle.types
    .filter((type) => type.extends.includes(baseType))
    .flatMap((type) => type.properties.map((property) => qualifiedNameOf(property.name)));
}

describe('engine contract', () => {
  // No moddle property is typed Integer (S4: the engine reads the text), so the ranges are keyed by name.
  it('gives a range only to ext properties the moddle has', () => {
    const allNames = extModdle.types.flatMap((type) => type.properties.map((property) => qualifiedNameOf(property.name)));
    expect(Object.keys(contract.integerRanges).length).toBeGreaterThan(0);
    for (const name of Object.keys(contract.integerRanges)) {
      expect(allNames, name).toContain(name);
    }
  });

  it('has ranges whose default lies between min and max', () => {
    for (const [name, range] of Object.entries(contract.integerRanges)) {
      expect(range.min, name).toBeLessThanOrEqual(range.default);
      expect(range.default, name).toBeLessThanOrEqual(range.max);
    }
  });

  it('finds a range by qualified name and only by own keys', () => {
    expect(integerRange(qualifiedNameOf('retries'))).toBeDefined();
    expect(integerRange(qualifiedNameOf('assignee'))).toBeUndefined();
    expect(integerRange('constructor')).toBeUndefined();
  });

  it('names only moddle properties as required', () => {
    expect(Object.keys(contract.requiredAttributes).length).toBeGreaterThan(0);
    for (const [elementType, required] of Object.entries(contract.requiredAttributes)) {
      expect(required.length, elementType).toBeGreaterThan(0);
      for (const name of required) {
        expect(moddleNamesOf(elementType), `${elementType} ${name}`).toContain(name);
      }
    }
  });

  it('lists source types for the sequence-flow rules', () => {
    expect(contract.sequenceFlows.defaultFrom.length).toBeGreaterThan(0);
    expect(contract.sequenceFlows.noConditionFrom.length).toBeGreaterThan(0);
    for (const type of [...contract.sequenceFlows.defaultFrom, ...contract.sequenceFlows.noConditionFrom]) {
      expect(type).toMatch(/^bpmn:[A-Z]/);
    }
  });
});

const TIMER = TestBpmnTypes.timerDefinition;

describe('element kinds', () => {
  it.each<[string, KindTarget, string | undefined]>([
    ['a start event', { type: 'bpmn:StartEvent' }, 'startEvent'],
    ['a timer start event', { type: 'bpmn:StartEvent', eventDefinitionType: TIMER }, 'timerStartEvent'],
    ['a terminate end event', { type: 'bpmn:EndEvent', eventDefinitionType: 'bpmn:TerminateEventDefinition' }, 'terminateEndEvent'],
    ['a timer boundary event', { type: 'bpmn:BoundaryEvent', eventDefinitionType: TIMER }, 'timerBoundaryEvent'],
    ['a timer boundary event, interrupting', { type: 'bpmn:BoundaryEvent', eventDefinitionType: TIMER, cancelActivity: true }, 'timerBoundaryEvent'],
    [
      'a non-interrupting timer boundary event',
      { type: 'bpmn:BoundaryEvent', eventDefinitionType: TIMER, cancelActivity: false },
      'nonInterruptingTimerBoundaryEvent',
    ],
    ['a sub-process', { type: 'bpmn:SubProcess' }, 'subProcess'],
    ['a generic task', { type: 'bpmn:Task' }, undefined],
    ['a script task', { type: 'bpmn:ScriptTask' }, undefined],
    ['an event sub-process', { type: 'bpmn:SubProcess', triggeredByEvent: true }, undefined],
    ['a non-interrupting start event', { type: 'bpmn:StartEvent', isInterrupting: false }, undefined],
    ['a message start event', { type: 'bpmn:StartEvent', eventDefinitionType: 'bpmn:MessageEventDefinition' }, undefined],
    ['a throw event', { type: 'bpmn:IntermediateThrowEvent' }, undefined],
    ['an untyped catch event', { type: 'bpmn:IntermediateCatchEvent' }, undefined],
  ])('finds the kind of %s', (_name, target, expectedKey) => {
    expect(findKind(target)?.key).toBe(expectedKey);
  });

  it('has unique keys and unique signatures', () => {
    const keys = contract.flowElements.map((kind) => kind.key);
    expect(new Set(keys).size).toBe(keys.length);
    const signatures = contract.flowElements.map((kind) => [kind.type, kind.eventDefinitionType, kind.cancelActivity ?? true].join('|'));
    expect(new Set(signatures).size).toBe(signatures.length);
  });

  it('has a palette look and a name for every palette kind and for no other', () => {
    const paletteKeys = contract.flowElements.filter((kind) => kind.palette).map((kind) => kind.key);
    expect(paletteKeys.length).toBeGreaterThan(0);
    expect(Object.keys(paletteLook).sort()).toEqual([...paletteKeys].sort());
    expect(Object.keys(Messages.kindNames).sort()).toEqual([...paletteKeys].sort());
    for (const key of paletteKeys) {
      expect(paletteLook[key]?.className, key).toMatch(/^bpmn-icon-/);
      expect(Messages.kindNames[key]?.trim(), key).toBeTruthy();
    }
  });

  it('names only BPMN types', () => {
    const types = [...contract.flowElements.map((kind) => kind.type), ...contract.connections, ...contract.artifacts];
    for (const type of types) {
      expect(type).toMatch(/^bpmn:[A-Z]/);
    }
    for (const kind of contract.flowElements.filter((candidate) => candidate.eventDefinitionType !== undefined)) {
      expect(kind.eventDefinitionType, kind.key).toMatch(/^bpmn:\w+EventDefinition$/);
    }
  });

  it('finds a kind by its key and refuses an unknown key', () => {
    for (const kind of contract.flowElements) {
      expect(kindByKey(kind.key)).toBe(kind);
    }
    expect(() => kindByKey('noSuchKind')).toThrow('noSuchKind');
    expect(() => kindByKey('constructor')).toThrow('constructor');
  });

  it('offers to append only palette kinds, in the contract order', () => {
    const appendable = appendableKinds();
    expect(appendable.length).toBeGreaterThan(0);
    expect(appendable.every((kind) => kind.palette)).toBe(true);
    expect(appendable.map((kind) => kind.key)).toEqual(contract.flowElements.filter((kind) => kind.appendable).map((kind) => kind.key));
  });

  it('names the deploy roles, the problem codes and the API paths the client reads', () => {
    expect(contract.deployRoles.length).toBeGreaterThan(0);
    expect(contract.deployRoles.every((role) => role.trim() !== '')).toBe(true);
    expect(Object.values(contract.problemCodes).every((code) => /^[a-z]+(-[a-z]+)*$/.test(code))).toBe(true);
    expect(Object.keys(contract.problemCodes).sort()).toEqual(['invalidDefinition', 'invalidIdentity']);
    expect(routes.DEPLOYMENTS).toMatch(/^\/\w+$/);
    expect(routes.ME).toMatch(/^\/\w+$/);
    expect(routes.FILE_FIELD).toMatch(/^\w+$/);
  });

  // The names of the response members the client reads; the .NET tests compare them with what the API writes (final review I3).
  it('names the response members the client reads', () => {
    const sorted = (members: object): string[] => Object.keys(members).sort();
    expect(sorted(contract.members)).toEqual(['caller', 'deployment', 'deploymentError', 'problem']);
    expect(sorted(contract.members.deployment)).toEqual(['isNewVersion', 'key', 'version']);
    expect(sorted(contract.members.caller)).toEqual(['roles', 'tenantId', 'userId']);
    expect(sorted(contract.members.deploymentError)).toEqual(['code', 'elementId', 'message']);
    expect(sorted(contract.members.problem)).toEqual(['code', 'errors', 'traceId']);
    for (const section of Object.values(contract.members)) {
      for (const name of Object.values(section)) {
        expect(name).toMatch(/^[a-z][A-Za-z]*$/);
      }
    }
  });

});
