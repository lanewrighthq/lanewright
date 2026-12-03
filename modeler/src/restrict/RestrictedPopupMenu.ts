import type { Element, ModdleElement } from 'bpmn-js/lib/model/Types';
import type { PopupMenuEntries } from 'diagram-js/lib/features/popup-menu/PopupMenuProvider';
import { kindOf, mayBeDefault, mayHaveCondition } from '../contract/contract';
import { BELOW_STANDARD_PROVIDER } from '../modeler/providerPriority';
import { isAllowedTarget, replaceTargetOf } from './matches';

/** The one popup menu bpmn-js 18 has (H3): "change element". */
const REPLACE_MENU = 'bpmn-replace';

/** The header switch that makes a timer boundary event non-interrupting; every other header switch is hidden. */
const NON_INTERRUPTING_SWITCH = 'toggle-non-interrupting';

/** The sequence-flow entries have no target; the contract's flow rules decide them. */
const FLOW_ENTRY_RULES: Readonly<Record<string, (flow: ModdleElement) => boolean>> = {
  'replace-with-sequence-flow': () => true,
  'replace-with-default-flow': mayBeDefault,
  'replace-with-conditional-flow': mayHaveCondition,
};

interface PopupMenuPlacement {
  registerProvider(id: string, priority: number, provider: object): void;
}

type HeaderEntries = Record<string, unknown>;

function isKept(entryKey: string, target: Element): boolean {
  const flowRule = FLOW_ENTRY_RULES[entryKey];
  if (flowRule) {
    return flowRule(target.businessObject);
  }
  const replaceTarget = replaceTargetOf(entryKey);
  // An entry nobody knows is dropped: the filter is a whitelist, so a new bpmn-js entry stays hidden until it is allowed here.
  return replaceTarget !== undefined && isAllowedTarget(replaceTarget, target.businessObject.$parent);
}

/** Drops the "change element" entries that would make something the engine does not run. */
export class RestrictedPopupMenu {
  static readonly $inject = ['popupMenu'];

  constructor(popupMenu: PopupMenuPlacement) {
    popupMenu.registerProvider(REPLACE_MENU, BELOW_STANDARD_PROVIDER, this);
  }

  getPopupMenuEntries(target: Element): (entries: PopupMenuEntries) => PopupMenuEntries {
    return (entries) => Object.fromEntries(Object.entries(entries).filter(([key]) => isKept(key, target)));
  }

  getPopupMenuHeaderEntries(target: Element): (entries: HeaderEntries) => HeaderEntries {
    // The switch makes sense only on a boundary event the engine runs: the contract's boundary kinds name cancelActivity.
    const keepsSwitch = kindOf(target.businessObject)?.cancelActivity !== undefined;
    return (entries) => Object.fromEntries(Object.entries(entries).filter(([key]) => keepsSwitch && key === NON_INTERRUPTING_SWITCH));
  }
}
