import type Modeler from 'bpmn-js/lib/Modeler';
import type { ModdleElement, Shape } from 'bpmn-js/lib/model/Types';
import type CommandStack from 'diagram-js/lib/command/CommandStack';
import { BpmnTypes, kindByKey } from '../../../src/contract/contract';
import { TestBpmnTypes } from '../../support/bpmnTypes';
import { Drawing, SampleValues } from './draw';
import { Layout } from './layout';

// What the drawings below are made of; fixed, like the ids, so that the same call saves the same XML (H5).
const { rowY: ROW_Y, secondRowY: SECOND_ROW_Y, stepX: STEP_X, firstX: FIRST_X } = Layout;
const POOL = { x: 500, y: 300, width: 800, height: 400 };
const POOL_ID = 'pool';
const POOL_DIAGRAM_ID = 'collaboration';
const LANE_SET_ID = 'lanes';
const LANES = ['lane-top', 'lane-bottom'] as const;
const NOTE_ID = 'note';
const GROUP_ID = 'group';
const GROUP_BOX = { x: 700, y: 300, width: 200, height: 160 };
const CATEGORY_ID = 'group-category';
const CATEGORY_VALUE_ID = 'group-category-value';
const NOTE_TEXT = 'Checked by the manager';
const GROUP_LABEL = 'Approval';
const NOT_A_DURATION = 'not-a-duration';
const BROKEN_CONDITION = '${';
const CONDITIONS = { task: '${approved}', gateway: '${amount > 100}' } as const;

function column(index: number): number {
  return FIRST_X + index * STEP_X;
}

function end(drawing: Drawing, id: string, index: number, y: number = ROW_Y): Shape {
  return drawing.node(kindByKey('endEvent'), id, column(index), y);
}

/** A pool with two lanes, a conditional flow from a task, a conditional and a default flow from an exclusive gateway, a text annotation with an association, a group. */
export function drawConnectionsAndArtifacts(modeler: Modeler): void {
  const drawing = new Drawing(modeler);
  const { modeling, bpmnFactory } = drawing;

  const participant = drawing.create(BpmnTypes.participant, { id: POOL_ID }, POOL, drawing.root, { isExpanded: true, width: POOL.width, height: POOL.height });
  const lane = modeling.addLane(participant as never, 'bottom') as Shape;
  // What bpmn-js names itself is renamed: the collaboration, the lane set and the two lanes.
  modeling.updateModdleProperties(drawing.root, drawing.root.businessObject, { id: POOL_DIAGRAM_ID });
  modeling.updateModdleProperties(participant, (participant.businessObject['processRef'] as ModdleElement)['laneSets'][0], { id: LANE_SET_ID });
  const [upper, lower] = [(participant.children as Shape[]).find((child) => child !== lane), lane] as [Shape, Shape];
  drawing.rename(upper, LANES[0]);
  drawing.rename(lower, LANES[1]);

  const start = drawing.node(kindByKey('startEvent'), 'start', column(1), POOL.y - POOL.height / 2 + 60, participant);
  const task = drawing.node(kindByKey('userTask'), 'task', column(2), start.y + start.height / 2, participant);
  const gateway = drawing.node(kindByKey('exclusiveGateway'), 'gateway', column(3), start.y + start.height / 2, participant);
  const approved = drawing.node(kindByKey('endEvent'), 'approved', column(4), start.y + start.height / 2, participant);
  const rejected = drawing.node(kindByKey('endEvent'), 'rejected', column(3), lower.y + lower.height / 2, participant);

  drawing.flow(start, task);
  drawing.condition(drawing.flow(task, gateway), CONDITIONS.task);
  drawing.condition(drawing.flow(gateway, approved), CONDITIONS.gateway);
  drawing.makeDefault(drawing.flow(gateway, rejected));

  const note = drawing.create(TestBpmnTypes.textAnnotation, { id: NOTE_ID, text: NOTE_TEXT }, { x: column(2), y: POOL.y + 40 }, participant);
  modeling.connect(task, note, { type: TestBpmnTypes.association, businessObject: bpmnFactory.create(TestBpmnTypes.association, { id: `${task.id}-${note.id}` }) });

  const group = drawing.create(TestBpmnTypes.group, { id: GROUP_ID }, { x: GROUP_BOX.x, y: GROUP_BOX.y }, drawing.root, { width: GROUP_BOX.width, height: GROUP_BOX.height });
  const categoryValue = group.businessObject['categoryValueRef'] as ModdleElement;
  modeling.updateModdleProperties(group, categoryValue, { id: CATEGORY_VALUE_ID, value: GROUP_LABEL });
  modeling.updateModdleProperties(group, categoryValue.$parent as ModdleElement, { id: CATEGORY_ID });
  modeler.get<CommandStack>('commandStack').clear();
}

/** The invalid samples, by file name: each is drawn with the real modeling API, some past the limits the page's own palette and rules put on a user. */
export const invalidSamples: Readonly<Record<string, (modeler: Modeler) => void>> = {
  'missing-handler-type': (modeler) => {
    const drawing = new Drawing(modeler);
    const task = drawing.node(kindByKey('serviceTask'), 'task', column(1), ROW_Y);
    drawing.flow(drawing.node(kindByKey('startEvent'), 'start', column(0), ROW_Y), task);
    drawing.flow(task, end(drawing, 'end', 2));
  },

  'no-outgoing-flow': (modeler) => {
    const drawing = new Drawing(modeler);
    drawing.flow(drawing.node(kindByKey('startEvent'), 'start', column(0), ROW_Y), drawing.node(kindByKey('userTask'), 'task', column(1), ROW_Y));
  },

  'invalid-condition': (modeler) => {
    const drawing = new Drawing(modeler);
    const gateway = drawing.node(kindByKey('exclusiveGateway'), 'gateway', column(1), ROW_Y);
    drawing.flow(drawing.node(kindByKey('startEvent'), 'start', column(0), ROW_Y), gateway);
    drawing.condition(drawing.flow(gateway, end(drawing, 'end-a', 2)), BROKEN_CONDITION);
    drawing.makeDefault(drawing.flow(gateway, end(drawing, 'end-b', 2, SECOND_ROW_Y)));
  },

  'invalid-timer': (modeler) => {
    const drawing = new Drawing(modeler);
    const wait = drawing.node(kindByKey('timerCatchEvent'), 'wait', column(1), ROW_Y);
    drawing.timer(wait, NOT_A_DURATION);
    drawing.flow(drawing.node(kindByKey('startEvent'), 'start', column(0), ROW_Y), wait);
    drawing.flow(wait, end(drawing, 'end', 2));
  },

  'condition-after-parallel-gateway': (modeler) => {
    const drawing = new Drawing(modeler);
    const fork = drawing.node(kindByKey('parallelGateway'), 'fork', column(1), ROW_Y);
    drawing.flow(drawing.node(kindByKey('startEvent'), 'start', column(0), ROW_Y), fork);
    drawing.condition(drawing.flow(fork, end(drawing, 'end-a', 2)), CONDITIONS.gateway);
    drawing.flow(fork, end(drawing, 'end-b', 2, SECOND_ROW_Y));
  },

  'default-flow-from-task': (modeler) => {
    const drawing = new Drawing(modeler);
    const task = drawing.node(kindByKey('userTask'), 'task', column(1), ROW_Y);
    drawing.flow(drawing.node(kindByKey('startEvent'), 'start', column(0), ROW_Y), task);
    drawing.makeDefault(drawing.flow(task, end(drawing, 'end', 2)));
  },

  'timer-start-in-subprocess': (modeler) => {
    const drawing = new Drawing(modeler);
    const subX = column(2);
    const sub = drawing.node(kindByKey('subProcess'), 'sub', subX, ROW_Y, undefined, Layout.subProcessSize);
    const innerEnd = drawing.node(kindByKey('endEvent'), 'sub-finish', subX + Layout.innerOffset, ROW_Y, sub);
    drawing.flow(drawing.node(kindByKey('startEvent'), 'sub-start', subX - Layout.innerOffset, ROW_Y - Layout.innerSpread, sub), innerEnd);
    const timerStart = drawing.node(kindByKey('timerStartEvent'), 'sub-timer-start', subX - Layout.innerOffset, ROW_Y + Layout.innerSpread, sub);
    drawing.timer(timerStart, SampleValues.timer);
    drawing.flow(timerStart, innerEnd);
    drawing.flow(drawing.node(kindByKey('startEvent'), 'start', column(0), ROW_Y), sub);
    drawing.flow(sub, end(drawing, 'end', 7));
  },

  'unsupported-script-task': (modeler) => {
    const drawing = new Drawing(modeler);
    const script = drawing.create(TestBpmnTypes.scriptTask, { id: 'script' }, { x: column(1), y: ROW_Y });
    drawing.flow(drawing.node(kindByKey('startEvent'), 'start', column(0), ROW_Y), script);
    drawing.flow(script, end(drawing, 'end', 2));
  },
};
