import type Modeler from 'bpmn-js/lib/Modeler';
import type ContextPad from 'diagram-js/lib/features/context-pad/ContextPad';
import { onTestFinished } from 'vitest';
import { createModeler } from '../../../src/modeler/createModeler';
import { newDiagramXml } from '../../../src/modeler/newDiagram';
import { el } from '../../../src/ui/dom';

const HOST_HEIGHT = '600px';
const CANVAS_WIDTH = '800px';
const PANEL_WIDTH = '300px';

/** Mounts a modeler into a fresh container and destroys it, with the container, when the test ends. */
export async function mountModeler(xml: string = newDiagramXml(), modules: readonly ModuleDeclaration[] = []): Promise<Modeler> {
  const canvas = el('div', { style: `width:${CANVAS_WIDTH};height:${HOST_HEIGHT}` });
  const properties = el('div', { style: `width:${PANEL_WIDTH}` });
  const container = el('div', { style: 'display:flex' }, canvas, properties);
  document.body.append(container);

  const modeler = createModeler({ canvas, properties }, modules);
  onTestFinished(() => {
    // The context pad schedules a position update after a selection; close it, or that update runs on a destroyed canvas.
    try {
      modeler.get<ContextPad>('contextPad').close();
    } finally {
      modeler.destroy();
      container.remove();
    }
  });

  await modeler.importXML(xml);
  return modeler;
}
