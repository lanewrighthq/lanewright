import type { Element, ModdleElement } from 'bpmn-js/lib/model/Types';
import type EventBus from 'diagram-js/lib/core/EventBus';
import RuleProvider from 'diagram-js/lib/features/rules/RuleProvider';
import { isConnection, isLabel } from 'diagram-js/lib/util/ModelUtil';
import { ABOVE_STANDARD_RULES } from '../modeler/providerPriority';
import { isAllowedConnection, isAllowedShape, isAllowedToMoveInto } from './matches';

interface BpmnRulesService {
  canConnect(source: Element, target: Element, connection?: Element): boolean | null | { type: string };
}

interface CreateContext {
  shape: Element;
  target?: Element;
}

interface CreateElementsContext {
  elements: Element[];
  target?: Element;
}

interface ConnectContext {
  source: Element;
  target: Element;
  connection?: Element;
  hints?: { targetParent?: Element };
}

interface MoveContext {
  shapes: Element[];
  target?: Element | null;
}

interface CopyContext {
  element: Element;
}

function parentOf(element: Element, fallback: Element | undefined): ModdleElement | undefined {
  return (element.parent ?? fallback)?.businessObject;
}

/**
 * Whether the element may exist: a connection of an allowed type, or a shape the contract names. A label is a
 * shape whose business object is its target's, so it is not judged: its target is, and diagram-js drops a
 * label whose target is not in a copy.
 */
function isAllowedElement(element: Element, fallbackParent: Element | undefined): boolean {
  if (isLabel(element)) {
    return true;
  }
  return isConnection(element) ? isAllowedConnection(element.type) : isAllowedShape(element.businessObject, parentOf(element, fallbackParent));
}

/** `false` refuses; undefined passes the question on to the next rule. */
function refuseUnless(allowed: boolean): false | undefined {
  return allowed ? undefined : false;
}

/**
 * The safety net under the menus: a paste, a drag or a code path never creates what the engine does not run.
 * An answer of `false` stops the action; no answer leaves the decision to bpmn-js's own rules, so what the
 * engine accepts (pools, lanes, groups, annotations) is never blocked here. An imported diagram is not altered.
 */
export class SupportRules extends RuleProvider {
  static readonly $inject = ['eventBus', 'bpmnRules'];

  constructor(
    eventBus: EventBus,
    private readonly bpmnRules: BpmnRulesService,
  ) {
    super(eventBus);
  }

  init(): void {
    this.addRule('shape.create', ABOVE_STANDARD_RULES, ({ shape, target }: CreateContext) => refuseUnless(isAllowedElement(shape, target)));

    this.addRule('elements.create', ABOVE_STANDARD_RULES, ({ elements, target }: CreateElementsContext) =>
      refuseUnless(elements.every((element) => isAllowedElement(element, target))),
    );

    this.addRule('connection.create', ABOVE_STANDARD_RULES, ({ source, target, hints }: ConnectContext) =>
      refuseUnless(this.connectionTypeAllowed(source, target, undefined, hints?.targetParent)),
    );

    this.addRule('connection.reconnect', ABOVE_STANDARD_RULES, ({ source, target, connection }: ConnectContext) =>
      refuseUnless(this.connectionTypeAllowed(source, target, connection, undefined)),
    );

    // A move skips the create rules; a shape that changes parent must be allowed in the new one (a timer start event is not allowed in a sub-process).
    this.addRule('elements.move', ABOVE_STANDARD_RULES, ({ shapes, target }: MoveContext) =>
      target
        ? refuseUnless(shapes.every((shape) => isLabel(shape) || shape.parent === target || isAllowedToMoveInto(shape.businessObject, target.businessObject)))
        : undefined,
    );

    // A direct paste skips the create rules (H4); keeping the element out of the copy keeps it out of every paste.
    this.addRule('element.copy', ABOVE_STANDARD_RULES, ({ element }: CopyContext) => refuseUnless(isAllowedElement(element, undefined)));
  }

  /** Whether the connection bpmn-js would draw between the two is of an allowed type (a message flow is not). */
  private connectionTypeAllowed(source: Element, target: Element, connection: Element | undefined, targetParent: Element | undefined): boolean {
    // bpmn-js's `canConnect` reads `target.parent`, but while a shape is being dragged onto a new parent that
    // parent is only in the hints (`targetParent`). So the future parent is put in place for the one question
    // and restored in `finally`, which mirrors what bpmn-js's own connect rule does with the same hint.
    const before = target.parent;
    if (targetParent) {
      Object.assign(target, { parent: targetParent });
    }
    try {
      const answer = this.bpmnRules.canConnect(source, target, connection);
      return typeof answer !== 'object' || answer === null || isAllowedConnection(answer.type);
    } finally {
      if (targetParent) {
        Object.assign(target, { parent: before });
      }
    }
  }
}
