import type Modeler from 'bpmn-js/lib/Modeler';
import type { Element, ModdleElement, Shape } from 'bpmn-js/lib/model/Types';
import type Canvas from 'diagram-js/lib/core/Canvas';
import type ElementRegistry from 'diagram-js/lib/core/ElementRegistry';

/** The diagram element with this id, or undefined when there is none. */
export function findElement(modeler: Modeler, id: string): Element | undefined {
  return modeler.get<ElementRegistry>('elementRegistry').get(id) as Element | undefined;
}

/** The diagram element with this id; a missing id fails the test with its name. */
export function elementOf(modeler: Modeler, id: string): Element {
  const element = findElement(modeler, id);
  if (!element) {
    throw new Error(`The diagram has no element '${id}'.`);
  }
  return element;
}

/** The root of the plane on show: the process, the collaboration or a sub-process. */
export function rootOf(modeler: Modeler): Shape {
  return modeler.get<Canvas>('canvas').getRootElement() as unknown as Shape;
}

export function businessObjectOf(modeler: Modeler, id: string): ModdleElement {
  return elementOf(modeler, id).businessObject;
}

/** The diagram as the modeler would save it, unformatted. */
export async function savedXml(modeler: Modeler): Promise<string> {
  const { xml } = await modeler.saveXML({ format: false });
  return xml ?? '';
}
