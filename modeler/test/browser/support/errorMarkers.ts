import type Modeler from 'bpmn-js/lib/Modeler';
import type Canvas from 'diagram-js/lib/core/Canvas';
import { onTestFinished } from 'vitest';
import { ERROR_MARKER } from '../../../src/errors/highlight';
import { elementOf } from './elements';

/** Whether the element with this id carries the marker of a deployment error. */
export function hasErrorMarker(modeler: Modeler, id: string): boolean {
  return Boolean(modeler.get<Canvas>('canvas').hasMarker(elementOf(modeler, id) as never, ERROR_MARKER));
}

/** A container for the list of errors, removed when the test ends. */
export function errorListContainer(): HTMLElement {
  const panel = document.body.appendChild(document.createElement('div'));
  onTestFinished(() => panel.remove());
  return panel;
}
