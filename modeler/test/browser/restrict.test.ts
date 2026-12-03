import type BpmnReplace from 'bpmn-js/lib/features/replace/BpmnReplace';
import type ElementFactory from 'bpmn-js/lib/features/modeling/ElementFactory';
import type Modeling from 'bpmn-js/lib/features/modeling/Modeling';
import type Modeler from 'bpmn-js/lib/Modeler';
import type { Element, Shape } from 'bpmn-js/lib/model/Types';
import type CommandStack from 'diagram-js/lib/command/CommandStack';
import type ElementRegistry from 'diagram-js/lib/core/ElementRegistry';
import type ContextPad from 'diagram-js/lib/features/context-pad/ContextPad';
import type CopyPaste from 'diagram-js/lib/features/copy-paste/CopyPaste';
import type Create from 'diagram-js/lib/features/create/Create';
import type Palette from 'diagram-js/lib/features/palette/Palette';
import type PopupMenu from 'diagram-js/lib/features/popup-menu/PopupMenu';
import type Rules from 'diagram-js/lib/features/rules/Rules';
import { describe, expect, it, vi } from 'vitest';
import { type ElementKind, BpmnTypes, appendableKinds, contract, findKind, kindByKey, kindOf } from '../../src/contract/contract';
import { appendEntryId } from '../../src/restrict/RestrictedContextPad';
import { createAttributes, isAllowedConnection, isAllowedShape, replaceTargetOf } from '../../src/restrict/matches';
import { Messages } from '../../src/ui/messages';
import { TestBpmnTypes } from '../support/bpmnTypes';
import { collaborationXml, diagramXml } from './support/diagramXml';
import { COLLAPSED_SUB_PROCESS_ENTRY, DrawnIds, drawSample, shapeOf } from './support/draw';
import { elementOf, rootOf, savedXml } from './support/elements';
import { mountModeler } from './support/mountModeler';

const POSITION = { x: 400, y: 300 };
const MENU_POSITION = { x: 100, y: 100 };
const FLOW_NAME = 'yes';

// The ids bpmn-js gives its entries (probed in 18.33.1); pinned so an upgrade that renames one fails here.
const TOOL_ENTRY_IDS = ['hand-tool', 'lasso-tool', 'space-tool', 'global-connect-tool', 'tool-separator'];
const SEQUENCE_FLOW_ENTRIES = { plain: 'replace-with-sequence-flow', default: 'replace-with-default-flow', conditional: 'replace-with-conditional-flow' };
// The append entries bpmn-js keeps; every other append entry is the contract's.
const BPMN_JS_APPENDS = ['append.end-event', 'append.gateway', 'append.text-annotation'];
const NON_INTERRUPTING_SWITCH = 'toggle-non-interrupting';
const GENERIC_APPEND_ENTRIES = ['append.append-task', 'append.intermediate-event'];

async function mountDrawn(kind: ElementKind): Promise<Modeler> {
  const modeler = await mountModeler(diagramXml([]));
  drawSample(modeler, kind);
  return modeler;
}

interface OpenMenu {
  entries: string[];
  header: string[];
}

/** Opens the "change element" menu, reads the ids of its entries and header switches, closes it. */
async function replaceMenuOf(modeler: Modeler, id: string): Promise<OpenMenu> {
  const popupMenu = modeler.get<PopupMenu>('popupMenu');
  popupMenu.open(elementOf(modeler, id), 'bpmn-replace', MENU_POSITION);
  await expect.poll(() => document.querySelector('.djs-popup')).not.toBeNull();
  const idsIn = (selector: string): string[] => [...document.querySelectorAll<HTMLElement>(selector)].map((entry) => entry.dataset['id'] ?? '');
  const menu = { entries: idsIn('.djs-popup-results [data-id]'), header: idsIn('.djs-popup-header [data-id]') };
  popupMenu.close();
  return menu;
}

const rulesOf = (modeler: Modeler): Rules => modeler.get<Rules>('rules');
const newShape = (modeler: Modeler, attributes: object): Shape => modeler.get<ElementFactory>('elementFactory').createShape(attributes);
// A label shares its target's business object, so it is not counted as one more element of the type.
const countOf = (modeler: Modeler, type: string): number =>
  modeler.get<ElementRegistry>('elementRegistry').filter((element) => element.businessObject?.$type === type && !('labelTarget' in element && element.labelTarget)).length;

function clickAction(entry: { action: unknown }, ...args: unknown[]): unknown {
  const action = entry.action as { click?: (...parameters: unknown[]) => unknown } | ((...parameters: unknown[]) => unknown);
  return typeof action === 'function' ? action(...args) : action.click?.(...args);
}

describe('palette', () => {
  it('offers exactly the contract palette kinds and the tools', async () => {
    const modeler = await mountModeler();
    const entries = modeler.get<Palette>('palette').getEntries();
    const ids = Object.keys(entries);
    const tools = ids.filter((id) => entries[id]?.group === 'tools');
    expect(tools.sort()).toEqual([...TOOL_ENTRY_IDS].sort());
    expect(ids.filter((id) => !tools.includes(id))).toEqual(contract.flowElements.filter((kind) => kind.palette).map((kind) => `create.${kind.key}`));
    for (const kind of contract.flowElements.filter((candidate) => candidate.palette)) {
      expect(entries[`create.${kind.key}`]?.title, kind.key).toBe(Messages.createEntry(Messages.kindNames[kind.key] ?? ''));
    }
  });

  it('creates the kind of its entry, and the rules accept it', async () => {
    const modeler = await mountModeler(diagramXml([]));
    const palette = modeler.get<Palette>('palette');
    const started: unknown[] = [];
    vi.spyOn(modeler.get<Create>('create'), 'start').mockImplementation(((_event: Event, shapes: unknown) => {
      started.push(shapes);
    }) as never);

    for (const kind of contract.flowElements.filter((candidate) => candidate.palette)) {
      started.length = 0;
      clickAction(palette.getEntries()[`create.${kind.key}`] as never, new MouseEvent('click'));
      const elements = ([] as Shape[]).concat(started[0] as Shape | Shape[]);
      expect(kindOf(elements[0]?.businessObject)?.key, kind.key).toBe(kind.key);
      expect(rulesOf(modeler).allowed('elements.create', { elements, position: POSITION, target: rootOf(modeler) }), kind.key).toBeTruthy();
    }
  });

  // H14: a sub-process without a start event is refused at deploy.
  it('creates a sub-process with its own start event', async () => {
    const modeler = await mountModeler(diagramXml([]));
    const started: Shape[][] = [];
    vi.spyOn(modeler.get<Create>('create'), 'start').mockImplementation(((_event: Event, shapes: Shape[]) => {
      started.push(shapes);
    }) as never);
    clickAction(modeler.get<Palette>('palette').getEntries()['create.subProcess'] as never, new MouseEvent('click'));
    const [subProcess, innerStart] = started[0] ?? [];
    expect(subProcess?.businessObject.$type).toBe(BpmnTypes.subProcess);
    expect(innerStart?.parent).toBe(subProcess);

    modeler.get<Modeling>('modeling').createElements(started[0] as Shape[], POSITION, rootOf(modeler));
    const inner = (subProcess?.businessObject.flowElements as { $type: string }[]).map((element) => element.$type);
    expect(inner).toEqual([BpmnTypes.startEvent]);
  });
});

describe('replace menu', () => {
  it.each(contract.flowElements.map((kind) => [kind.key, kind] as const))('offers only supported kinds for %s', async (_key, kind) => {
    const modeler = await mountDrawn(kind);
    const menu = await replaceMenuOf(modeler, kind.key);
    for (const entry of menu.entries) {
      const target = replaceTargetOf(entry);
      expect(target, entry).toBeDefined();
      expect(findKind(target ?? { type: '' }), entry).toBeDefined();
    }
  });

  it('offers a start event the other start kinds', async () => {
    const modeler = await mountDrawn(kindByKey('startEvent'));
    const menu = await replaceMenuOf(modeler, 'startEvent');
    expect(menu.entries.length).toBeGreaterThan(0);
    expect(menu.entries.map((entry) => findKind(replaceTargetOf(entry) ?? { type: '' })?.key)).toContain('timerStartEvent');
  });

  it('offers no timer start event inside a sub-process', async () => {
    const modeler = await mountDrawn(kindByKey('subProcess'));
    const menu = await replaceMenuOf(modeler, DrawnIds.subStart);
    const kinds = menu.entries.map((entry) => findKind(replaceTargetOf(entry) ?? { type: '' })?.key);
    expect(kinds).not.toContain('timerStartEvent');
  });

  it('offers the non-interrupting switch on a timer boundary event and no loop or multi-instance switches on tasks', async () => {
    const boundary = await mountDrawn(kindByKey('timerBoundaryEvent'));
    expect((await replaceMenuOf(boundary, 'timerBoundaryEvent')).header).toEqual([NON_INTERRUPTING_SWITCH]);
    const nonInterrupting = await mountDrawn(kindByKey('nonInterruptingTimerBoundaryEvent'));
    expect((await replaceMenuOf(nonInterrupting, 'nonInterruptingTimerBoundaryEvent')).header).toEqual([NON_INTERRUPTING_SWITCH]);

    // The host of the boundary event is a user task, whose menu bpmn-js gives loop and multi-instance switches.
    expect((await replaceMenuOf(boundary, DrawnIds.host)).header).toEqual([]);
  });

  it('offers no non-interrupting switch on an imported boundary event the engine does not run', async () => {
    const modeler = await mountModeler(
      diagramXml([
        { id: 'task', markup: '<bpmn:userTask id="task" />' },
        { id: 'message', markup: '<bpmn:boundaryEvent id="message" attachedToRef="task"><bpmn:messageEventDefinition /></bpmn:boundaryEvent>' },
      ]),
    );
    expect((await replaceMenuOf(modeler, 'message')).header).toEqual([]);
  });

  describe('sequence flows', () => {
    const nodes = [
      { id: 'task', markup: '<bpmn:userTask id="task" />' },
      { id: 'xor', markup: '<bpmn:exclusiveGateway id="xor" />' },
      { id: 'par', markup: '<bpmn:parallelGateway id="par" />' },
      { id: 'end-a', markup: '<bpmn:endEvent id="end-a" />' },
      { id: 'end-b', markup: '<bpmn:endEvent id="end-b" />' },
      { id: 'end-c', markup: '<bpmn:endEvent id="end-c" />' },
    ];
    const flows = [
      { id: 'from-task', from: 'task', to: 'end-a' },
      { id: 'from-xor', from: 'xor', to: 'end-b' },
      { id: 'from-par', from: 'par', to: 'end-c' },
    ];

    it('offers a default flow only from an exclusive gateway', async () => {
      const modeler = await mountModeler(diagramXml(nodes, flows));
      expect((await replaceMenuOf(modeler, 'from-xor')).entries).toContain(SEQUENCE_FLOW_ENTRIES.default);
      // bpmn-js also offers it from tasks; the contract's defaultFrom does not name them.
      const fromTask = await replaceMenuOf(modeler, 'from-task');
      expect(fromTask.entries).not.toContain(SEQUENCE_FLOW_ENTRIES.default);
    });

    it('offers a conditional flow from a task and none from a parallel gateway', async () => {
      const modeler = await mountModeler(diagramXml(nodes, flows));
      expect((await replaceMenuOf(modeler, 'from-task')).entries).toContain(SEQUENCE_FLOW_ENTRIES.conditional);
      const fromParallel = modeler.get<PopupMenu>('popupMenu').isEmpty(elementOf(modeler, 'from-par'), 'bpmn-replace')
        ? { entries: [] as string[] }
        : await replaceMenuOf(modeler, 'from-par');
      expect(fromParallel.entries).not.toContain(SEQUENCE_FLOW_ENTRIES.conditional);
      expect(fromParallel.entries).not.toContain(SEQUENCE_FLOW_ENTRIES.default);
    });

    it('still lets a default flow be made a plain flow again', async () => {
      const xml = diagramXml(
        [...nodes.slice(0, 1), { id: 'xor', markup: '<bpmn:exclusiveGateway id="xor" default="from-xor" />' }, ...nodes.slice(2)],
        flows,
      );
      const modeler = await mountModeler(xml);
      expect((await replaceMenuOf(modeler, 'from-xor')).entries).toContain(SEQUENCE_FLOW_ENTRIES.plain);
    });
  });

  // H3: bpmn-js 18.33.1 has no append or create popup menu (they come from a package the plan does not use).
  it('has no append or create menu', async () => {
    const modeler = await mountDrawn(kindByKey('userTask'));
    const popupMenu = modeler.get<PopupMenu>('popupMenu');
    expect(popupMenu.isEmpty(elementOf(modeler, 'userTask'), 'bpmn-append')).toBe(true);
    expect(popupMenu.isEmpty(elementOf(modeler, 'userTask'), 'bpmn-create')).toBe(true);
  });

  it('offers an imported script task the supported tasks and nothing else', async () => {
    const modeler = await mountModeler(diagramXml([{ id: 'legacy', markup: '<bpmn:scriptTask id="legacy" />' }]));
    const menu = await replaceMenuOf(modeler, 'legacy');
    const keys = menu.entries.map((entry) => findKind(replaceTargetOf(entry) ?? { type: '' })?.key);
    expect(keys).toContain('userTask');
    expect(keys).toContain('serviceTask');
    expect(keys).not.toContain(undefined);
  });
});

describe('context pad', () => {
  const padEntries = (modeler: Modeler, id: string): Record<string, { action: unknown }> =>
    modeler.get<ContextPad>('contextPad').getEntries(elementOf(modeler, id)) as Record<string, { action: unknown }>;

  it('offers no append for generic tasks or throw events and offers user and service task', async () => {
    const modeler = await mountDrawn(kindByKey('startEvent'));
    const ids = Object.keys(padEntries(modeler, 'startEvent'));
    for (const generic of GENERIC_APPEND_ENTRIES) {
      expect(ids).not.toContain(generic);
    }
    expect(ids).toEqual(expect.arrayContaining(BPMN_JS_APPENDS.slice(0, 2)));
    // The appendable kinds are the contract's, so a kind added there is offered without a code change.
    const appended = ids.filter((id) => id.startsWith('append.') && !BPMN_JS_APPENDS.includes(id)).sort();
    expect(appended).toEqual(appendableKinds().map((kind) => appendEntryId(kind)).sort());
    expect(appended.length).toBeGreaterThan(1);
    expect(ids).toEqual(expect.arrayContaining(['connect', 'delete', 'replace', 'append.text-annotation']));
  });

  it.each(contract.flowElements.map((kind) => [kind.key, kind] as const))('appends only supported elements from %s', async (_key, kind) => {
    const modeler = await mountDrawn(kind);
    const registry = modeler.get<ElementRegistry>('elementRegistry');
    const commandStack = modeler.get<CommandStack>('commandStack');
    const appendIds = Object.keys(padEntries(modeler, kind.key)).filter((id) => id.startsWith('append.'));
    for (const id of appendIds) {
      const before = new Set(registry.getAll());
      clickAction(padEntries(modeler, kind.key)[id] as never, new MouseEvent('click'), elementOf(modeler, kind.key));
      const created = registry.filter((element) => !before.has(element));
      expect(created.length, id).toBeGreaterThan(0);
      for (const element of created as Element[]) {
        const allowed = 'waypoints' in element ? isAllowedConnection(element.type) : isAllowedShape(element.businessObject, element.parent?.businessObject);
        expect(allowed, `${id} made ${element.type}`).toBe(true);
      }
      while (commandStack.canUndo()) {
        commandStack.undo();
      }
    }
  });

  it('appends a user task from a start event', async () => {
    const modeler = await mountDrawn(kindByKey('startEvent'));
    clickAction(padEntries(modeler, 'startEvent')[appendEntryId(kindByKey('userTask'))] as never, new MouseEvent('click'), elementOf(modeler, 'startEvent'));
    expect(countOf(modeler, 'bpmn:UserTask')).toBe(1);
  });
});

const POOLS = collaborationXml(
  [
    { id: 'poolA', processId: 'processA', executable: true, tasks: ['taskA', 'taskA2'] },
    { id: 'poolB', processId: 'processB', tasks: ['taskB'] },
  ],
  [{ id: 'message', from: 'taskA', to: 'taskB' }],
);

describe('rules', () => {
  it('refuse to create an unsupported shape', async () => {
    const modeler = await mountDrawn(kindByKey('userTask'));
    const rules = rulesOf(modeler);
    const script = newShape(modeler, { type: TestBpmnTypes.scriptTask });
    expect(rules.allowed('shape.create', { shape: script, target: rootOf(modeler), position: POSITION })).toBe(false);
    expect(rules.allowed('elements.create', { elements: [script], target: rootOf(modeler), position: POSITION })).toBe(false);
    // The same call for a supported kind is not blocked.
    const task = newShape(modeler, { type: kindByKey('userTask').type });
    expect(rules.allowed('shape.create', { shape: task, target: rootOf(modeler), position: POSITION })).toBeTruthy();
  });

  it('refuse a timer start event inside a sub-process and allow it outside', async () => {
    const modeler = await mountDrawn(kindByKey('subProcess'));
    const timerStart = (): Shape => newShape(modeler, { type: BpmnTypes.startEvent, eventDefinitionType: TestBpmnTypes.timerDefinition });
    const rules = rulesOf(modeler);
    expect(rules.allowed('shape.create', { shape: timerStart(), target: shapeOf(modeler, 'subProcess'), position: POSITION })).toBe(false);
    expect(rules.allowed('shape.create', { shape: timerStart(), target: rootOf(modeler), position: POSITION })).toBeTruthy();
  });

  // A move skips the create rules; without this rule a timer start event could be dragged into a sub-process.
  describe('on a move', () => {
    const moveContext = (shapes: Shape[], target: Shape): object => ({ shapes, target, delta: { x: 0, y: 0 }, position: POSITION });

    async function mountWithTimerStart(): Promise<{ modeler: Modeler; timerStart: Shape }> {
      const modeler = await mountDrawn(kindByKey('subProcess'));
      const timerKind = kindByKey('timerStartEvent');
      const timerStart = modeler.get<Modeling>('modeling').createShape(newShape(modeler, createAttributes(timerKind)), { x: 100, y: 450 }, rootOf(modeler));
      return { modeler, timerStart };
    }

    it('refuse a timer start event into a sub-process and allow it back out', async () => {
      const { modeler, timerStart } = await mountWithTimerStart();
      const rules = rulesOf(modeler);
      expect(rules.allowed('elements.move', moveContext([timerStart], shapeOf(modeler, 'subProcess')))).toBe(false);
      expect(rules.allowed('elements.move', moveContext([timerStart], rootOf(modeler)))).toBeTruthy();
    });

    it('refuse it when the timer start event is moved together with other shapes', async () => {
      const { modeler, timerStart } = await mountWithTimerStart();
      const shapes = [shapeOf(modeler, DrawnIds.end), timerStart];
      expect(rulesOf(modeler).allowed('elements.move', moveContext(shapes, shapeOf(modeler, 'subProcess')))).toBe(false);
    });

    it('allow a user task into a sub-process and a shape within the parent it already has', async () => {
      const { modeler } = await mountWithTimerStart();
      const rules = rulesOf(modeler);
      const task = modeler.get<Modeling>('modeling').createShape(newShape(modeler, createAttributes(kindByKey('userTask'))), { x: 300, y: 450 }, rootOf(modeler));
      expect(rules.allowed('elements.move', moveContext([task], shapeOf(modeler, 'subProcess')))).toBeTruthy();
      expect(rules.allowed('elements.move', moveContext([shapeOf(modeler, DrawnIds.subStart)], shapeOf(modeler, 'subProcess')))).toBeTruthy();
    });

    it('do not touch an imported shape the engine does not run', async () => {
      const modeler = await mountModeler(diagramXml([{ id: 'legacy', markup: '<bpmn:scriptTask id="legacy" />' }]));
      expect(rulesOf(modeler).allowed('elements.move', moveContext([shapeOf(modeler, 'legacy')], rootOf(modeler)))).toBeTruthy();
    });
  });

  // Minor 6: the replace menu offers a collapsed sub-process; the engine reads no diagram plane, so what the modeler saves must keep the children.
  it('saves a collapsed sub-process with its children inside it', async () => {
    const modeler = await mountDrawn(kindByKey('subProcess'));
    const target = replaceTargetOf(COLLAPSED_SUB_PROCESS_ENTRY);
    expect(target).toBeDefined();
    expect(findKind(target as never)?.key).toBe('subProcess');
    modeler.get<BpmnReplace>('bpmnReplace').replaceElement(shapeOf(modeler, 'subProcess'), target as never);

    const xml = await savedXml(modeler);
    const document = new DOMParser().parseFromString(xml, 'application/xml');
    const subProcess = document.querySelector('subProcess[id="subProcess"]');
    expect([...(subProcess?.children ?? [])].map((child) => child.getAttribute('id'))).toEqual(expect.arrayContaining([DrawnIds.subStart, DrawnIds.subEnd]));
    expect(document.querySelector('BPMNShape[bpmnElement="subProcess"]')?.getAttribute('isExpanded')).toBe('false');
  });

  it('keep what the engine accepts: annotations, groups, pools and lanes', async () => {
    const modeler = await mountModeler(POOLS);
    for (const id of ['poolA', 'poolB']) {
      expect(isAllowedShape(elementOf(modeler, id).businessObject, undefined), id).toBe(true);
    }
    for (const type of contract.artifacts) {
      expect(isAllowedShape(modeler.get<{ create(type: string): never }>('moddle').create(type), undefined), type).toBe(true);
    }
    const annotation = newShape(modeler, { type: TestBpmnTypes.textAnnotation });
    expect(rulesOf(modeler).allowed('shape.create', { shape: annotation, target: shapeOf(modeler, 'poolA'), position: POSITION })).toBeTruthy();
  });

  // Review Focus 5 and H4: a direct paste skips the create rules, so the copy rule keeps the element out.
  it('keep an unsupported element out of a copy and so out of a paste', async () => {
    const modeler = await mountModeler(
      diagramXml([
        { id: 'legacy', markup: '<bpmn:scriptTask id="legacy" />' },
        { id: 'task', markup: '<bpmn:userTask id="task" />' },
      ]),
    );
    const copyPaste = modeler.get<CopyPaste>('copyPaste');
    const tree = copyPaste.copy([elementOf(modeler, 'legacy'), elementOf(modeler, 'task')]) as Record<string, { id: string }[]>;
    const copiedIds = Object.values(tree).flat().map((descriptor) => descriptor.id);
    expect(copiedIds).toContain('task');
    expect(copiedIds).not.toContain('legacy');

    copyPaste.paste({ element: rootOf(modeler), point: POSITION } as never);
    expect(countOf(modeler, TestBpmnTypes.scriptTask)).toBe(1);
    expect(countOf(modeler, 'bpmn:UserTask')).toBe(2);
  });

  // A label is a shape whose business object is its target's: the rules judge the target, never the label (final review I1).
  describe('on a label', () => {
    const labelsOf = (modeler: Modeler): Element[] =>
      modeler.get<ElementRegistry>('elementRegistry').filter((element) => 'labelTarget' in element && element.labelTarget) as Element[];

    it('keep the label of a named flow in a copy and so in a paste', async () => {
      const modeler = await mountModeler(
        diagramXml(
          [
            { id: 'task-a', markup: '<bpmn:userTask id="task-a" />' },
            { id: 'task-b', markup: '<bpmn:userTask id="task-b" />' },
          ],
          [{ id: 'yes-flow', from: 'task-a', to: 'task-b', name: FLOW_NAME }],
        ),
      );
      expect(labelsOf(modeler)).toHaveLength(1);
      const copyPaste = modeler.get<CopyPaste>('copyPaste');
      copyPaste.copy([elementOf(modeler, 'task-a'), elementOf(modeler, 'task-b')]);
      copyPaste.paste({ element: rootOf(modeler), point: POSITION } as never);

      expect(countOf(modeler, BpmnTypes.sequenceFlow)).toBe(2);
      expect(labelsOf(modeler).map((label) => label.businessObject.name)).toEqual([FLOW_NAME, FLOW_NAME]);
    });

    it('keep the label of an unsupported element out of a copy together with it', async () => {
      const modeler = await mountModeler(
        diagramXml([
          { id: 'task', markup: '<bpmn:userTask id="task" />' },
          { id: 'message-start', markup: `<bpmn:startEvent id="message-start" name="${FLOW_NAME}"><bpmn:messageEventDefinition /></bpmn:startEvent>` },
        ]),
      );
      expect(labelsOf(modeler)).toHaveLength(1);
      const copyPaste = modeler.get<CopyPaste>('copyPaste');
      copyPaste.copy([elementOf(modeler, 'task'), elementOf(modeler, 'message-start')]);
      copyPaste.paste({ element: rootOf(modeler), point: POSITION } as never);

      expect(countOf(modeler, 'bpmn:UserTask')).toBe(2);
      expect(countOf(modeler, 'bpmn:StartEvent')).toBe(1);
      expect(labelsOf(modeler)).toHaveLength(1);
    });

    it('do not refuse to move the label of a timer start event into a sub-process', async () => {
      const modeler = await mountDrawn(kindByKey('subProcess'));
      const modeling = modeler.get<Modeling>('modeling');
      const timerStart = modeling.createShape(newShape(modeler, createAttributes(kindByKey('timerStartEvent'))), { x: 100, y: 450 }, rootOf(modeler));
      modeling.updateLabel(timerStart, FLOW_NAME);
      const [label] = labelsOf(modeler);
      expect(label).toBeDefined();
      expect(rulesOf(modeler).allowed('elements.move', { shapes: [label as Shape], target: shapeOf(modeler, 'subProcess'), delta: { x: 0, y: 0 }, position: POSITION })).toBeTruthy();
    });
  });

  it('refuse a message flow between two pools', async () => {
    const modeler = await mountModeler(POOLS);
    const rules = rulesOf(modeler);
    // bpmn-js alone answers a message flow here (the probe's finding); the sequence flow inside one pool is not blocked.
    expect(rules.allowed('connection.create', { source: elementOf(modeler, 'taskA2'), target: elementOf(modeler, 'taskB') })).toBe(false);
    expect(rules.allowed('connection.create', { source: elementOf(modeler, 'taskA'), target: elementOf(modeler, 'taskA2') })).toEqual({
      type: BpmnTypes.sequenceFlow,
    });
    expect(rules.allowed('connection.reconnect', { connection: elementOf(modeler, 'message'), source: elementOf(modeler, 'taskA2'), target: elementOf(modeler, 'taskB') })).toBe(
      false,
    );
  });

  it('still shows and saves an imported unsupported element', async () => {
    const modeler = await mountModeler(diagramXml([{ id: 'legacy', markup: '<bpmn:scriptTask id="legacy" />' }]));
    expect(elementOf(modeler, 'legacy').businessObject.$type).toBe(TestBpmnTypes.scriptTask);
    expect(await savedXml(modeler)).toContain('<bpmn:scriptTask id="legacy"');
  });
});
