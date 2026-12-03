import type BpmnReplace from 'bpmn-js/lib/features/replace/BpmnReplace';
import type BpmnFactory from 'bpmn-js/lib/features/modeling/BpmnFactory';
import type Modeling from 'bpmn-js/lib/features/modeling/Modeling';
import type Modeler from 'bpmn-js/lib/Modeler';
import type { Connection, ModdleElement, Shape } from 'bpmn-js/lib/model/Types';
import type CommandStack from 'diagram-js/lib/command/CommandStack';
import type ElementRegistry from 'diagram-js/lib/core/ElementRegistry';
import { BpmnTypes, type ElementKind, findKind, kindByKey, requiredAttributes } from '../../../src/contract/contract';
import { TestBpmnTypes } from '../../support/bpmnTypes';
import { replaceTargetOf } from '../../../src/restrict/matches';
import { elementOf, rootOf } from './elements';
import { Layout, columnsOf } from './layout';

const ROW_Y = Layout.rowY;
const BELOW_Y = Layout.secondRowY;
// The x of the first, middle and last shape; a sub-process is wide, so its columns are further apart.
const COLUMNS = { narrow: columnsOf(Layout.stepX), wide: columnsOf(2 * Layout.stepX) } as const;
const { subProcessSize: SUB_PROCESS_SIZE, innerOffset: INNER_OFFSET } = Layout;
const TIMER_EVENT_DEFINITION = TestBpmnTypes.timerDefinition;

/** The values a sample takes where the engine wants one: a required attribute, a timer. */
export const SampleValues = { attribute: 'sample', timer: 'PT5M' } as const;

export const DrawnIds = { start: 'start', end: 'end', host: 'host', boundaryEnd: 'boundary-end', subStart: 'sub-start', subEnd: 'sub-end' } as const;

/** The shape with this id, typed as a shape. */
export function shapeOf(modeler: Modeler, id: string): Shape {
  return elementOf(modeler, id) as Shape;
}

type ShapeFactory = { createShape(attrs: object): Shape };

/** Draws with the real modeling API, and with explicit ids, so the same call always saves the same XML (H5). */
export class Drawing {
  readonly modeling: Modeling;
  readonly bpmnFactory: BpmnFactory;
  private readonly elementFactory: ShapeFactory;

  constructor(readonly modeler: Modeler) {
    this.modeling = modeler.get<Modeling>('modeling');
    this.bpmnFactory = modeler.get<BpmnFactory>('bpmnFactory');
    this.elementFactory = modeler.get<ShapeFactory>('elementFactory');
  }

  /** The diagram's root now: drawing a pool replaces the process by a collaboration. */
  get root(): Shape {
    return rootOf(this.modeler);
  }

  /** A shape of a BPMN type with its own business object (its id is given); `extra` goes to the shape, not to the business object. */
  create(type: string, attributes: Record<string, unknown>, position: { x: number; y: number }, parent: Shape = this.root, extra: object = {}): Shape {
    const shape = this.elementFactory.createShape({ type, businessObject: this.bpmnFactory.create(type, attributes), ...extra });
    return this.modeling.createShape(shape, position, parent);
  }

  /** A shape of the kind, with its own business object and event definition (ids derived from `id`). */
  node(kind: ElementKind, id: string, x: number, y: number, parent: Shape = this.root, size?: { width: number; height: number }): Shape {
    const attributes: Record<string, unknown> = { id };
    if (kind.eventDefinitionType !== undefined) {
      attributes['eventDefinitions'] = [this.bpmnFactory.create(kind.eventDefinitionType, { id: `${id}-definition` })];
    }
    if (kind.cancelActivity !== undefined) {
      attributes['cancelActivity'] = kind.cancelActivity;
    }
    return this.create(kind.type, attributes, { x, y }, parent, { ...(kind.type === BpmnTypes.subProcess ? { isExpanded: true } : {}), ...size });
  }

  attach(kind: ElementKind, id: string, host: Shape): Shape {
    const attributes: Record<string, unknown> = {
      id,
      cancelActivity: kind.cancelActivity,
      attachedToRef: host.businessObject as ModdleElement,
      eventDefinitions: [this.bpmnFactory.create(kind.eventDefinitionType ?? '', { id: `${id}-definition` })],
    };
    const shape = this.elementFactory.createShape({ type: kind.type, businessObject: this.bpmnFactory.create(kind.type, attributes), host });
    return this.modeling.createShape(shape, { x: host.x + host.width, y: host.y + host.height }, host, { attach: true });
  }

  flow(from: Shape, to: Shape): Connection {
    return this.modeling.connect(from, to, {
      type: BpmnTypes.sequenceFlow,
      businessObject: this.bpmnFactory.create(BpmnTypes.sequenceFlow, { id: `${from.id}-${to.id}` }),
    }) as Connection;
  }

  /** The flow carries this condition, written as the properties panel writes it. */
  condition(flow: Connection, body: string): void {
    this.modeling.updateProperties(flow, { conditionExpression: this.bpmnFactory.create(BpmnTypes.formalExpression, { body }) });
  }

  /** The flow is the default flow of its source. */
  makeDefault(flow: Connection): void {
    this.modeling.updateProperties(flow.source as Shape, { default: flow.businessObject });
  }

  /** The element's first timer definition gets a duration. */
  timer(shape: Shape, duration: string): void {
    const definition = (shape.businessObject['eventDefinitions'] as ModdleElement[]).find((candidate) => candidate.$type === TIMER_EVENT_DEFINITION);
    if (!definition) {
      throw new Error(`'${shape.id}' has no timer definition.`);
    }
    this.modeling.updateModdleProperties(shape, definition, { timeDuration: this.bpmnFactory.create(BpmnTypes.formalExpression, { body: duration }) });
  }

  /** Gives an element another id (and its diagram shape the matching one), for what bpmn-js names itself. */
  rename(element: Shape | Connection, id: string): void {
    this.modeling.updateProperties(element, { id });
    this.modeling.updateModdleProperties(element, (element as { di: ModdleElement }).di, { id: `${id}_di` });
  }
}

/** The key bpmn-js 18.33.1 gives the replace-menu entry that makes a sub-process collapsed. */
export const COLLAPSED_SUB_PROCESS_ENTRY = 'replace-with-collapsed-subprocess';

/**
 * Replaces the expanded sub-process by a collapsed one, as the replace menu does; its children move to a plane of
 * their own. bpmn-js names that diagram and plane itself, so they are given ids derived from the sub-process (H5).
 */
export function collapseSubProcess(modeler: Modeler, id: string): void {
  const target = replaceTargetOf(COLLAPSED_SUB_PROCESS_ENTRY);
  if (!target) {
    throw new Error(`The replace menu has no entry '${COLLAPSED_SUB_PROCESS_ENTRY}'.`);
  }
  const collapsed = modeler.get<BpmnReplace>('bpmnReplace').replaceElement(shapeOf(modeler, id), target as never) as Shape;
  const diagrams = (modeler.getDefinitions() as unknown as ModdleElement)['diagrams'] as ModdleElement[];
  const diagram = diagrams.find((candidate) => ((candidate['plane'] as ModdleElement)['bpmnElement'] as ModdleElement | undefined)?.id === id);
  if (!diagram) {
    throw new Error(`The collapsed sub-process '${id}' has no plane of its own.`);
  }
  const modeling = modeler.get<Modeling>('modeling');
  modeling.updateModdleProperties(collapsed, diagram, { id: `${id}-diagram` });
  modeling.updateModdleProperties(collapsed, diagram['plane'] as ModdleElement, { id: `${id}-plane` });
}

function kindOfType(type: string): ElementKind {
  const kind = findKind({ type });
  if (!kind) {
    throw new Error(`The contract has no plain '${type}' kind.`);
  }
  return kind;
}

const isStart = (kind: ElementKind): boolean => kind.type === BpmnTypes.startEvent;
const isEnd = (kind: ElementKind): boolean => kind.type === kindByKey('endEvent').type;
const isBoundary = (kind: ElementKind): boolean => kind.cancelActivity !== undefined;
const isSubProcess = (kind: ElementKind): boolean => kind.type === BpmnTypes.subProcess;

/**
 * Draws a small process around one kind into an empty diagram: start → kind → end, with the shape's id the
 * kind's key. A start event has no start before it and an end event no end after it; a boundary event sits on
 * a user task (`host`) and leads to its own end event; a sub-process holds a start and an end event of its own.
 * Ids and positions are fixed.
 */
export function drawSample(modeler: Modeler, kind: ElementKind): void {
  drawKind(modeler, kind);
  clearHistory(modeler);
}

// Like an imported diagram, a drawing starts with no history, so a test's undo goes back to it and no further.
function clearHistory(modeler: Modeler): void {
  modeler.get<CommandStack>('commandStack').clear();
}

/**
 * Fills in what the engine wants of a drawing: each required attribute (`SampleValues.attribute`) and each timer's
 * duration (`SampleValues.timer`), so that a sample of any kind deploys.
 */
export function fillSampleValues(modeler: Modeler): void {
  const drawing = new Drawing(modeler);
  for (const shape of modeler.get<ElementRegistry>('elementRegistry').filter((element) => 'businessObject' in element && element.businessObject !== undefined) as Shape[]) {
    const required = requiredAttributes(shape.businessObject);
    if (required.length > 0) {
      drawing.modeling.updateProperties(shape, Object.fromEntries(required.map((name) => [name, SampleValues.attribute])));
    }
    const definitions = (shape.businessObject['eventDefinitions'] as ModdleElement[] | undefined) ?? [];
    if (definitions.some((definition) => definition.$type === TIMER_EVENT_DEFINITION)) {
      drawing.timer(shape, SampleValues.timer);
    }
  }
  clearHistory(modeler);
}

function drawKind(modeler: Modeler, kind: ElementKind): void {
  const drawing = new Drawing(modeler);
  const start = kindOfType(BpmnTypes.startEvent);
  const end = kindByKey('endEvent');
  const task = kindByKey('userTask');

  if (isBoundary(kind)) {
    const first = drawing.node(start, DrawnIds.start, COLUMNS.narrow[0], ROW_Y);
    const host = drawing.node(task, DrawnIds.host, COLUMNS.narrow[1], ROW_Y);
    const last = drawing.node(end, DrawnIds.end, COLUMNS.narrow[2], ROW_Y);
    drawing.flow(first, host);
    drawing.flow(host, last);
    const boundary = drawing.attach(kind, kind.key, host);
    drawing.flow(boundary, drawing.node(end, DrawnIds.boundaryEnd, COLUMNS.narrow[2], BELOW_Y));
    return;
  }

  const [startX, kindX, endX] = isSubProcess(kind) ? COLUMNS.wide : COLUMNS.narrow;
  const nodes: Shape[] = [];
  if (!isStart(kind)) {
    nodes.push(drawing.node(start, DrawnIds.start, startX, ROW_Y));
  }
  if (isSubProcess(kind)) {
    const sub = drawing.node(kind, kind.key, kindX, ROW_Y, undefined, SUB_PROCESS_SIZE);
    const innerStart = drawing.node(start, DrawnIds.subStart, kindX - INNER_OFFSET, ROW_Y, sub);
    const innerEnd = drawing.node(end, DrawnIds.subEnd, kindX + INNER_OFFSET, ROW_Y, sub);
    drawing.flow(innerStart, innerEnd);
    nodes.push(sub);
  } else {
    nodes.push(drawing.node(kind, kind.key, kindX, ROW_Y));
  }
  if (!isEnd(kind)) {
    nodes.push(drawing.node(end, DrawnIds.end, endX, ROW_Y));
  }
  nodes.slice(1).forEach((node, position) => drawing.flow(nodes[position] as Shape, node));
}
