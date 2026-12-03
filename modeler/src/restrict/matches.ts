import * as replaceOptions from 'bpmn-js/lib/features/replace/ReplaceOptions';
import type { ReplaceOption } from 'bpmn-js/lib/features/replace/ReplaceOptions';
import { is, isAny } from 'bpmn-js/lib/util/ModelUtil';
import type { ModdleElement } from 'bpmn-js/lib/model/Types';
import { BpmnTypes, type ElementKind, type KindTarget, contract, findKind, kindOf } from '../contract/contract';

/**
 * The one notion of "supported" the palette, the context pad, the menus and the rules share. Each asks here,
 * and this asks the contract, so no filter keeps a type list of its own.
 */

function isAllowedIn(kind: ElementKind, parent: ModdleElement | undefined): boolean {
  return !(kind.notInSubProcess && parent !== undefined && is(parent, BpmnTypes.subProcess));
}

/** Whether the engine runs a flow element like this one inside this parent (a replace target or a new shape). */
export function isAllowedTarget(target: KindTarget, parent: ModdleElement | undefined): boolean {
  const kind = findKind(target);
  return kind !== undefined && isAllowedIn(kind, parent);
}

/** Whether the connection type is one the modeler may draw. */
export function isAllowedConnection(connectionType: string): boolean {
  return contract.connections.includes(connectionType);
}

/** Whether a shape's business object is a supported flow element in this parent, or an artifact. */
export function isAllowedShape(businessObject: ModdleElement, parent: ModdleElement | undefined): boolean {
  if (isAny(businessObject, [...contract.artifacts])) {
    return true;
  }
  const kind = kindOf(businessObject);
  return kind !== undefined && isAllowedIn(kind, parent);
}

/**
 * Whether a shape may be moved into this parent. Only a kind the contract names can be refused: an element the
 * engine does not run, or an artifact, is left to bpmn-js (an imported diagram is not altered).
 */
export function isAllowedToMoveInto(businessObject: ModdleElement, parent: ModdleElement | undefined): boolean {
  const kind = kindOf(businessObject);
  return kind === undefined || isAllowedIn(kind, parent);
}

/** The attributes `elementFactory.createShape` needs to make a shape of this kind. */
export function createAttributes(kind: ElementKind): { type: string; eventDefinitionType?: string } {
  return kind.eventDefinitionType === undefined
    ? { type: kind.type }
    : { type: kind.type, eventDefinitionType: kind.eventDefinitionType };
}

function* allReplaceOptions(): Generator<ReplaceOption> {
  for (const exported of Object.values(replaceOptions)) {
    // Every export is a list of options, except TYPED_EVENT: lists keyed by event definition.
    yield* Array.isArray(exported) ? exported : Object.values(exported).flat();
  }
}

// The replace-menu entries carry no target (H1); bpmn-js's options do, under the entry's key.
const replaceTargets = new Map<string, KindTarget>(
  [...allReplaceOptions()].filter((option) => option.target !== undefined).map((option) => [option.actionName, option.target as KindTarget]),
);

/** What the replace-menu entry with this key turns an element into; undefined for an entry without a target. */
export function replaceTargetOf(entryKey: string): KindTarget | undefined {
  return replaceTargets.get(entryKey);
}
