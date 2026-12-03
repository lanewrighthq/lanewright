import { Group } from '@bpmn-io/properties-panel';
import type { Element } from 'bpmn-js/lib/model/Types';
import { type ExtProperty, extPropertiesFor } from '../contract/moddle';
import { BELOW_STANDARD_PROVIDER } from '../modeler/providerPriority';
import { Messages } from '../ui/messages';
import { conditionApplies, conditionEntries } from './conditionEntry';
import { extEntriesFor } from './extEntries';

export const GroupIds = { engine: 'engine', condition: 'engine-condition' } as const;

/** The standard groups that edit something the engine uses: the name and id, the documentation, the timer. */
export const KEPT_BASE_GROUPS: readonly string[] = ['general', 'documentation', 'timer'];

interface GroupDefinition {
  id: string;
  label?: string;
  entries?: unknown[];
  component?: unknown;
  shouldOpen?: boolean;
}

export interface PropertiesPanelService {
  registerProvider(priority: number, provider: EnginePropertiesProvider): void;
}

/**
 * Shows the engine's fields and nothing the engine ignores: it drops every standard group but
 * {@link KEPT_BASE_GROUPS} and adds the ext fields and the condition of a sequence flow.
 */
export class EnginePropertiesProvider {
  static readonly $inject = ['propertiesPanel'];

  constructor(propertiesPanel: PropertiesPanelService) {
    propertiesPanel.registerProvider(BELOW_STANDARD_PROVIDER, this);
  }

  getGroups(element: Element): (groups: GroupDefinition[]) => GroupDefinition[] {
    return (groups) => {
      const kept = KEPT_BASE_GROUPS.flatMap((id) => groups.filter((group) => group.id === id));
      const extProperties: readonly ExtProperty[] = extPropertiesFor(element.businessObject);
      if (extProperties.length > 0) {
        kept.push(openGroup(GroupIds.engine, Messages.engineGroup, extEntriesFor(extProperties)));
      }
      if (conditionApplies(element.businessObject)) {
        kept.push(openGroup(GroupIds.condition, Messages.conditionGroup, conditionEntries()));
      }
      return kept;
    };
  }
}

function openGroup(id: string, label: string, entries: unknown[]): GroupDefinition {
  return { id, label, entries, component: Group, shouldOpen: true };
}
