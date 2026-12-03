import type Modeler from 'bpmn-js/lib/Modeler';
import { is } from 'bpmn-js/lib/util/ModelUtil';
import type { Element, ModdleElement } from 'bpmn-js/lib/model/Types';
import type Canvas from 'diagram-js/lib/core/Canvas';
import type ElementRegistry from 'diagram-js/lib/core/ElementRegistry';
import type Overlays from 'diagram-js/lib/features/overlays/Overlays';
import type Selection from 'diagram-js/lib/features/selection/Selection';
import type { DeploymentError } from '../deploy/problem';
import { el } from '../ui/dom';
import { BpmnTypes } from '../contract/contract';
import { clearErrorList, renderErrorList } from './errorPanel';

/** The canvas marker class (styled in `styles.css`) and the type of the count badge overlays. */
export const ERROR_MARKER = 'engine-error';

/** Where the count badge sits on a shape's top right corner. */
const BADGE_POSITION = { top: -10, right: 10 };

interface Shown {
  elements: Element[];
  overlayIds: string[];
}

// What each modeler currently shows, so that clearing removes exactly that.
const shown = new WeakMap<Modeler, Shown>();

const isRoot = (element: Element): boolean => !element.parent;

/**
 * The canvas element an engine error is about, or undefined when there is none to find. An id is looked up in the
 * registry (never as a selector); the process id is the pool's when there is one, else the root, which the list
 * shows but the canvas does not mark.
 */
export function elementForError(modeler: Modeler, elementId: string | null): Element | undefined {
  if (elementId === null || elementId === '') {
    return undefined;
  }
  const registry = modeler.get<ElementRegistry>('elementRegistry');
  const direct = registry.get(elementId);
  if (direct) {
    return direct as Element;
  }
  const pool = registry.find((element) => is(element.businessObject, BpmnTypes.participant) && (element.businessObject['processRef'] as ModdleElement | undefined)?.id === elementId);
  if (pool) {
    return pool as Element;
  }
  const root = modeler.get<Canvas>('canvas').getRootElement() as unknown as Element;
  return root.businessObject?.id === elementId ? root : undefined;
}

/** Shows the plane the element is on, selects it and scrolls it into view. */
function reveal(modeler: Modeler, element: Element): void {
  const canvas = modeler.get<Canvas>('canvas');
  const root = canvas.findRoot(element as never);
  if (root && root !== canvas.getRootElement()) {
    canvas.setRootElement(root);
  }
  modeler.get<Selection>('selection').select(element as never);
  canvas.scrollToElement(element as never);
}

/** Replaces what was shown with the errors: a marker and a count badge on each element named, the list in engine order. */
export function showDeployErrors(modeler: Modeler, errors: readonly DeploymentError[], panel: HTMLElement): void {
  clearDeployErrors(modeler, panel);
  const canvas = modeler.get<Canvas>('canvas');
  const overlays = modeler.get<Overlays>('overlays');

  const found = errors.map((error) => ({ error, element: elementForError(modeler, error.elementId) }));
  const counts = new Map<Element, number>();
  for (const { element } of found) {
    if (element && !isRoot(element)) {
      counts.set(element, (counts.get(element) ?? 0) + 1);
    }
  }

  const current: Shown = { elements: [], overlayIds: [] };
  for (const [element, count] of counts) {
    canvas.addMarker(element as never, ERROR_MARKER);
    current.elements.push(element);
    const badge = el('span', { class: 'engine-error-badge', 'data-badge': true }, String(count));
    current.overlayIds.push(overlays.add(element as never, ERROR_MARKER, { position: BADGE_POSITION, html: badge }));
  }
  shown.set(modeler, current);

  renderErrorList(
    panel,
    found.map(({ error, element }) => (element && !isRoot(element) ? { error, select: () => reveal(modeler, element) } : { error })),
  );
}

/** Removes the markers, the badges and the list of the last deployment. */
export function clearDeployErrors(modeler: Modeler, panel: HTMLElement): void {
  const current = shown.get(modeler);
  if (current) {
    const canvas = modeler.get<Canvas>('canvas');
    current.elements.forEach((element) => canvas.removeMarker(element as never, ERROR_MARKER));
    current.overlayIds.forEach((id) => modeler.get<Overlays>('overlays').remove(id));
    shown.delete(modeler);
  }
  clearErrorList(panel);
}
