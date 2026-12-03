import 'bpmn-js/dist/assets/diagram-js.css';
import 'bpmn-js/dist/assets/bpmn-js.css';
import 'bpmn-js/dist/assets/bpmn-font/css/bpmn-embedded.css';
import '@bpmn-io/properties-panel/dist/assets/properties-panel.css';
import Modeler from 'bpmn-js/lib/Modeler';
import { BpmnPropertiesPanelModule, BpmnPropertiesProviderModule } from 'bpmn-js-properties-panel';
import { extModdle } from '../contract/moddle';
import { EnginePropertiesModule } from '../properties';
import { RestrictModule } from '../restrict';

export interface ModelerHost {
  canvas: HTMLElement;
  properties: HTMLElement;
}

/**
 * The one modeler the page and the tests share. Later features join the default module list here,
 * so a test and the page get the same modeler; `additionalModules` is for a test's own extras.
 */
export function createModeler(host: ModelerHost, additionalModules: readonly ModuleDeclaration[] = []): Modeler {
  return new Modeler({
    container: host.canvas,
    // moddle rewrites the descriptor it is given (property names gain the prefix); give it a copy.
    moddleExtensions: { [extModdle.prefix]: structuredClone(extModdle) },
    propertiesPanel: { parent: host.properties },
    additionalModules: [BpmnPropertiesPanelModule, BpmnPropertiesProviderModule, EnginePropertiesModule, RestrictModule, ...additionalModules],
  });
}
