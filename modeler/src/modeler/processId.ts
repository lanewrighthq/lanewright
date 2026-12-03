import type Modeler from 'bpmn-js/lib/Modeler';
import { is } from 'bpmn-js/lib/util/ModelUtil';
import type { ModdleElement } from 'bpmn-js/lib/model/Types';

const PROCESS = 'bpmn:Process';

/** The id of the diagram's process (the executable one when there are several): what a saved file and a deployment are named after. */
export function processIdOf(modeler: Modeler): string | undefined {
  const rootElements = (modeler.getDefinitions()?.['rootElements'] as ModdleElement[] | undefined) ?? [];
  const processes = rootElements.filter((element) => is(element, PROCESS));
  const chosen = processes.find((process) => process['isExecutable'] === true) ?? processes[0];
  return chosen?.id;
}
