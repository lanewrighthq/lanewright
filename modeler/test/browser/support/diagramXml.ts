import { extModdle } from '../../../src/contract/moddle';
import { Layout } from './layout';

export interface NodeSpec {
  id: string;
  /** The element's markup with its `id`, in the `bpmn:` prefix; the builder lays it out. */
  markup: string;
}

export interface FlowSpec {
  id: string;
  from: string;
  to: string;
  /** The flow's name; bpmn-js shows it as a label of its own. */
  name?: string;
  /** Markup inside the flow, for example a condition expression. */
  inner?: string;
}

const XSI_NAMESPACE = 'http://www.w3.org/2001/XMLSchema-instance';

/** A condition as the engine's parser reads it (and bpmn-js writes it), for a flow's `inner` markup. */
export function conditionMarkup(body: string): string {
  return `<bpmn:conditionExpression xmlns:xsi="${XSI_NAMESPACE}" xsi:type="bpmn:tFormalExpression">${body}</bpmn:conditionExpression>`;
}

const { firstX: FIRST_X, stepX: STEP_X, rowY: NODE_Y, nodeWidth: NODE_WIDTH, nodeHeight: NODE_HEIGHT } = Layout;
const PROCESS_ID = 'p';

/** The XML declaration and the `definitions` element with every namespace the tests use; `inner` goes between its tags. */
export function definitionsXml(inner: string): string {
  return `<?xml version="1.0" encoding="UTF-8"?>
<bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI" xmlns:${extModdle.prefix}="${extModdle.uri}" id="definitions">${inner}</bpmn:definitions>`;
}

export interface PoolSpec {
  id: string;
  processId: string;
  executable?: boolean;
  /** The ids of the user tasks in the pool's process, left to right. */
  tasks: readonly string[];
}

export interface MessageFlowSpec {
  id: string;
  /** A task of one pool and a task of a pool below it. */
  from: string;
  to: string;
}

const POOL = { x: 100, firstY: 50, stepY: 250, width: 600, height: 200 };
const TASK = { firstX: 200, stepX: 200, offsetY: 50 };

/** A collaboration: one pool for each spec, one above the other, each with its process and its tasks, and the message flows between tasks. */
export function collaborationXml(pools: readonly PoolSpec[], messageFlows: readonly MessageFlowSpec[] = []): string {
  const bounds = new Map<string, { x: number; y: number }>();
  const poolShapes = pools.map((pool, index) => {
    const y = POOL.firstY + index * POOL.stepY;
    const tasks = pool.tasks.map((task, position) => {
      const at = { x: TASK.firstX + position * TASK.stepX, y: y + TASK.offsetY };
      bounds.set(task, at);
      return `<bpmndi:BPMNShape id="${task}_di" bpmnElement="${task}"><dc:Bounds x="${at.x}" y="${at.y}" width="${NODE_WIDTH}" height="${NODE_HEIGHT}" /></bpmndi:BPMNShape>`;
    });
    return [
      `<bpmndi:BPMNShape id="${pool.id}_di" bpmnElement="${pool.id}" isHorizontal="true"><dc:Bounds x="${POOL.x}" y="${y}" width="${POOL.width}" height="${POOL.height}" /></bpmndi:BPMNShape>`,
      ...tasks,
    ];
  });
  const edges = messageFlows.map((flow) => {
    const from = bounds.get(flow.from) ?? { x: 0, y: 0 };
    const to = bounds.get(flow.to) ?? { x: 0, y: 0 };
    return `<bpmndi:BPMNEdge id="${flow.id}_di" bpmnElement="${flow.id}"><di:waypoint x="${from.x + NODE_WIDTH / 2}" y="${from.y + NODE_HEIGHT}" /><di:waypoint x="${to.x + NODE_WIDTH / 2}" y="${to.y}" /></bpmndi:BPMNEdge>`;
  });
  return definitionsXml(`
  <bpmn:collaboration id="collaboration">
    ${pools.map((pool) => `<bpmn:participant id="${pool.id}" processRef="${pool.processId}" />`).join('\n    ')}
    ${messageFlows.map((flow) => `<bpmn:messageFlow id="${flow.id}" sourceRef="${flow.from}" targetRef="${flow.to}" />`).join('\n    ')}
  </bpmn:collaboration>
  ${pools.map((pool) => `<bpmn:process id="${pool.processId}"${pool.executable === true ? ' isExecutable="true"' : ''}>${pool.tasks.map((task) => `<bpmn:userTask id="${task}" />`).join('')}</bpmn:process>`).join('\n  ')}
  <bpmndi:BPMNDiagram id="diagram"><bpmndi:BPMNPlane id="plane" bpmnElement="collaboration">
    ${[...poolShapes.flat(), ...edges].join('\n    ')}
  </bpmndi:BPMNPlane></bpmndi:BPMNDiagram>
`);
}

function centreRight(index: number): string {
  return `<di:waypoint x="${FIRST_X + index * STEP_X + NODE_WIDTH}" y="${NODE_Y + NODE_HEIGHT / 2}" />`;
}

function centreLeft(index: number): string {
  return `<di:waypoint x="${FIRST_X + index * STEP_X}" y="${NODE_Y + NODE_HEIGHT / 2}" />`;
}

/** A one-process diagram: the nodes in a row, a straight edge for each flow. */
export function diagramXml(nodes: readonly NodeSpec[], flows: readonly FlowSpec[] = []): string {
  const indexOf = (id: string): number => nodes.findIndex((node) => node.id === id);
  const shapes = nodes.map(
    (node, index) =>
      `<bpmndi:BPMNShape id="${node.id}_di" bpmnElement="${node.id}"><dc:Bounds x="${FIRST_X + index * STEP_X}" y="${NODE_Y}" width="${NODE_WIDTH}" height="${NODE_HEIGHT}" /></bpmndi:BPMNShape>`,
  );
  const edges = flows.map(
    (flow) =>
      `<bpmndi:BPMNEdge id="${flow.id}_di" bpmnElement="${flow.id}">${centreRight(indexOf(flow.from))}${centreLeft(indexOf(flow.to))}</bpmndi:BPMNEdge>`,
  );
  const sequenceFlows = flows.map(
    (flow) =>
      `<bpmn:sequenceFlow id="${flow.id}"${flow.name === undefined ? '' : ` name="${flow.name}"`} sourceRef="${flow.from}" targetRef="${flow.to}">${flow.inner ?? ''}</bpmn:sequenceFlow>`,
  );
  return definitionsXml(`
  <bpmn:process id="${PROCESS_ID}" isExecutable="true">${nodes.map((node) => node.markup).join('')}${sequenceFlows.join('')}</bpmn:process>
  <bpmndi:BPMNDiagram id="diagram"><bpmndi:BPMNPlane id="plane" bpmnElement="${PROCESS_ID}">${shapes.join('')}${edges.join('')}</bpmndi:BPMNPlane></bpmndi:BPMNDiagram>
`);
}
