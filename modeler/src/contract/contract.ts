import { is, isAny } from 'bpmn-js/lib/util/ModelUtil';
import type { ModdleElement } from 'bpmn-js/lib/model/Types';
import engineContractJson from '../../engine-contract.json';

export interface IntegerRange {
  min: number;
  max: number;
  default: number;
}

export interface SequenceFlowRules {
  /** Source element types whose flows may be the source's default flow. */
  defaultFrom: readonly string[];
  /** Source element types whose flows may not carry a condition. */
  noConditionFrom: readonly string[];
}

/** One kind of flow element the engine runs: a BPMN type plus the details that tell it from its siblings. */
export interface ElementKind {
  /** The contract's own name for the kind (also the key of its palette look and its text). */
  key: string;
  type: string;
  eventDefinitionType?: string;
  /** Boundary events only: `false` for the non-interrupting kind. */
  cancelActivity?: boolean;
  /** Whether the palette offers the kind. */
  palette: boolean;
  /** Whether the context pad offers to append the kind after another element. */
  appendable?: boolean;
  /** The engine refuses the kind directly inside a sub-process. */
  notInSubProcess?: boolean;
}

/** What a kind is looked up by: the shape of a replace target or of a business object. */
export interface KindTarget {
  type: string;
  eventDefinitionType?: string | undefined;
  cancelActivity?: boolean | undefined;
  triggeredByEvent?: boolean | undefined;
  isInterrupting?: boolean | undefined;
}

/**
 * The names of the response members the client reads, by the role they play here. The .NET tests write each
 * response with the API's JSON options and compare, so a rename on the API side is a red `dotnet test`.
 */
export interface ApiMembers {
  deployment: { key: string; version: string; isNewVersion: string };
  caller: { userId: string; tenantId: string; roles: string };
  deploymentError: { elementId: string; code: string; message: string };
  problem: { code: string; traceId: string; errors: string };
}

/** The API's problem codes the modeler acts on, by the name the modeler gives them. */
export interface ProblemCodes {
  invalidDefinition: string;
  invalidIdentity: string;
}

export interface EngineContract {
  flowElements: readonly ElementKind[];
  /** The connection types the modeler may draw. */
  connections: readonly string[];
  /** The other types it may draw: annotations, groups, pools and lanes. */
  artifacts: readonly string[];
  /** Keyed by qualified attribute name (`ext:...`). */
  integerRanges: Readonly<Record<string, IntegerRange>>;
  /** Qualified attribute names the engine refuses an element without, keyed by BPMN element type. */
  requiredAttributes: Readonly<Record<string, readonly string[]>>;
  sequenceFlows: SequenceFlowRules;
  members: ApiMembers;
  /** A caller with one of these roles may deploy (the server decides; the modeler only hints). */
  deployRoles: readonly string[];
  problemCodes: ProblemCodes;
}

/** What the engine accepts, as the modeler knows it: one JSON file, checked against the parser by the .NET tests. */
export const contract: EngineContract = engineContractJson;

/** The BPMN types the code names itself; every other type comes from the contract. */
export const BpmnTypes = {
  startEvent: 'bpmn:StartEvent',
  subProcess: 'bpmn:SubProcess',
  sequenceFlow: 'bpmn:SequenceFlow',
  participant: 'bpmn:Participant',
  formalExpression: 'bpmn:FormalExpression',
} as const;

/**
 * The kind a target is, or undefined when the engine does not run it. The match is exact; an absent detail
 * means its default: no event definition, interrupting, not a sub-process triggered by an event. Whether
 * a sub-process is expanded is a diagram detail the engine does not see, so it is not part of a target.
 */
export function findKind(target: KindTarget): ElementKind | undefined {
  if (target.triggeredByEvent === true || target.isInterrupting === false) {
    return undefined;
  }
  return contract.flowElements.find(
    (kind) =>
      kind.type === target.type &&
      kind.eventDefinitionType === target.eventDefinitionType &&
      (kind.cancelActivity ?? true) === (target.cancelActivity ?? true),
  );
}

/** The kind the contract names with this key; an unknown key is a programming error. */
export function kindByKey(key: string): ElementKind {
  const kind = contract.flowElements.find((candidate) => candidate.key === key);
  if (!kind) {
    throw new Error(`The contract has no kind '${key}'.`);
  }
  return kind;
}

/** The kinds the context pad offers to append, in the contract's order. */
export function appendableKinds(): readonly ElementKind[] {
  return contract.flowElements.filter((kind) => kind.appendable === true);
}

/** The kind of a business object, read from its type, first event definition and interrupting flags. */
export function kindOf(businessObject: ModdleElement): ElementKind | undefined {
  const definitions = businessObject['eventDefinitions'] as ModdleElement[] | undefined;
  return findKind({
    type: businessObject.$type,
    eventDefinitionType: definitions?.[0]?.$type,
    cancelActivity: businessObject['cancelActivity'] as boolean | undefined,
    triggeredByEvent: businessObject['triggeredByEvent'] as boolean | undefined,
    isInterrupting: businessObject['isInterrupting'] as boolean | undefined,
  });
}

export function integerRange(qualifiedName: string): IntegerRange | undefined {
  return Object.hasOwn(contract.integerRanges, qualifiedName) ? contract.integerRanges[qualifiedName] : undefined;
}

/** The qualified names of the ext attributes the engine refuses this element without. */
export function requiredAttributes(businessObject: ModdleElement): readonly string[] {
  return Object.entries(contract.requiredAttributes)
    .filter(([elementType]) => is(businessObject, elementType))
    .flatMap(([, names]) => names);
}

/** Whether the business object is a sequence flow. */
export function isSequenceFlow(businessObject: ModdleElement): boolean {
  return is(businessObject, BpmnTypes.sequenceFlow);
}

function sourceOf(flow: ModdleElement): ModdleElement | undefined {
  return isSequenceFlow(flow) ? (flow.sourceRef as ModdleElement | undefined) : undefined;
}

/** Whether the flow's source type lets it carry a condition (the one rule the panel and the menus share). */
export function mayHaveCondition(flow: ModdleElement): boolean {
  const source = sourceOf(flow);
  return source !== undefined && !isAny(source, [...contract.sequenceFlows.noConditionFrom]);
}

/** Whether the flow's source type lets it be the source's default flow. */
export function mayBeDefault(flow: ModdleElement): boolean {
  const source = sourceOf(flow);
  return source !== undefined && isAny(source, [...contract.sequenceFlows.defaultFrom]);
}
