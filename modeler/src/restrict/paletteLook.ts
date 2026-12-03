import type { ElementKind } from '../contract/contract';
import { Messages } from '../ui/messages';

export interface PaletteLook {
  /** The palette group (the line the entry sits on) and the context pad group. */
  group: string;
  /** The bpmn-js icon class. */
  className: string;
}

const EVENT_GROUP = 'event';
const GATEWAY_GROUP = 'gateway';
const ACTIVITY_GROUP = 'activity';

/** How each palette kind looks, keyed by `ElementKind.key`. Its texts are in `Messages.kindNames`. */
export const paletteLook: Readonly<Record<string, PaletteLook>> = {
  startEvent: { group: EVENT_GROUP, className: 'bpmn-icon-start-event-none' },
  timerStartEvent: { group: EVENT_GROUP, className: 'bpmn-icon-start-event-timer' },
  endEvent: { group: EVENT_GROUP, className: 'bpmn-icon-end-event-none' },
  terminateEndEvent: { group: EVENT_GROUP, className: 'bpmn-icon-end-event-terminate' },
  timerCatchEvent: { group: EVENT_GROUP, className: 'bpmn-icon-intermediate-event-catch-timer' },
  userTask: { group: ACTIVITY_GROUP, className: 'bpmn-icon-user-task' },
  serviceTask: { group: ACTIVITY_GROUP, className: 'bpmn-icon-service-task' },
  exclusiveGateway: { group: GATEWAY_GROUP, className: 'bpmn-icon-gateway-xor' },
  parallelGateway: { group: GATEWAY_GROUP, className: 'bpmn-icon-gateway-parallel' },
  subProcess: { group: ACTIVITY_GROUP, className: 'bpmn-icon-subprocess-expanded' },
};

export function lookOf(kind: ElementKind): PaletteLook {
  const look = paletteLook[kind.key];
  if (!look) {
    throw new Error(`No palette look for the kind '${kind.key}'.`);
  }
  return look;
}

export function kindNameOf(kind: ElementKind): string {
  const name = Messages.kindNames[kind.key];
  if (!name) {
    throw new Error(`No name for the kind '${kind.key}'.`);
  }
  return name;
}
