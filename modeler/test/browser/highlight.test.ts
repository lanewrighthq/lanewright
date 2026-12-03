import type Modeler from 'bpmn-js/lib/Modeler';
import type Canvas from 'diagram-js/lib/core/Canvas';
import type Overlays from 'diagram-js/lib/features/overlays/Overlays';
import type Selection from 'diagram-js/lib/features/selection/Selection';
import { describe, expect, it } from 'vitest';
import type { DeploymentError } from '../../src/deploy/problem';
import { ERROR_MARKER, clearDeployErrors, elementForError, showDeployErrors } from '../../src/errors/highlight';
import { Messages } from '../../src/ui/messages';
import { collaborationXml, definitionsXml, diagramXml } from './support/diagramXml';
import { elementOf, rootOf } from './support/elements';
import { errorListContainer, hasErrorMarker } from './support/errorMarkers';
import { mountModeler } from './support/mountModeler';

const TWO_TASKS = diagramXml([
  { id: 'first', markup: '<bpmn:userTask id="first" />' },
  { id: 'second', markup: '<bpmn:serviceTask id="second" />' },
]);

/** A process with one collapsed sub-process: its start event lives on the sub-process's own plane. */
const COLLAPSED = definitionsXml(`
  <bpmn:process id="p" isExecutable="true"><bpmn:subProcess id="sub"><bpmn:startEvent id="inner" /></bpmn:subProcess></bpmn:process>
  <bpmndi:BPMNDiagram id="d1"><bpmndi:BPMNPlane id="plane1" bpmnElement="p">
    <bpmndi:BPMNShape id="sub_di" bpmnElement="sub" isExpanded="false"><dc:Bounds x="100" y="100" width="100" height="80" /></bpmndi:BPMNShape>
  </bpmndi:BPMNPlane></bpmndi:BPMNDiagram>
  <bpmndi:BPMNDiagram id="d2"><bpmndi:BPMNPlane id="plane2" bpmnElement="sub">
    <bpmndi:BPMNShape id="inner_di" bpmnElement="inner"><dc:Bounds x="100" y="100" width="36" height="36" /></bpmndi:BPMNShape>
  </bpmndi:BPMNPlane></bpmndi:BPMNDiagram>
`);

const WITH_POOL = collaborationXml([{ id: 'pool', processId: 'p', executable: true, tasks: ['task'] }]);

const error = (elementId: string | null, code: string, message = `${code} message`): DeploymentError => ({ elementId, code, message });

const canvasOf = (modeler: Modeler): Canvas => modeler.get<Canvas>('canvas');
const overlaysOf = (modeler: Modeler): Overlays => modeler.get<Overlays>('overlays');
const itemTexts = (panel: HTMLElement): string[] => [...panel.querySelectorAll('li')].map((item) => item.textContent ?? '');
const overlayCount = (modeler: Modeler): number => (overlaysOf(modeler).get({ type: ERROR_MARKER }) as unknown[]).length;

describe('elementForError', () => {
  it('finds an element by its id', async () => {
    const modeler = await mountModeler(TWO_TASKS);
    expect(elementForError(modeler, 'first')).toBe(elementOf(modeler, 'first'));
  });

  it.each([[null], ['ghost'], [''], ['constructor'], ['__proto__'], ['a"] , [id=\'b']])('finds nothing for %j', async (id) => {
    const modeler = await mountModeler(TWO_TASKS);
    expect(elementForError(modeler, id)).toBeUndefined();
  });

  it('finds the pool of a process id', async () => {
    const modeler = await mountModeler(WITH_POOL);
    expect(elementForError(modeler, 'p')).toBe(elementOf(modeler, 'pool'));
  });

  it('finds the root for the process id when there is no pool', async () => {
    const modeler = await mountModeler(TWO_TASKS);
    expect(elementForError(modeler, 'p')).toBe(rootOf(modeler));
  });
});

// Review Focus 3
describe('deploy errors on the canvas', () => {
  it('marks the named elements and lists every error in order', async () => {
    const modeler = await mountModeler(TWO_TASKS);
    const panel = errorListContainer();
    const errors = [error('second', 'MissingAttribute'), error('first', 'UnsupportedElement'), error('second', 'InvalidAttribute')];

    showDeployErrors(modeler, errors, panel);

    expect(hasErrorMarker(modeler, 'first')).toBe(true);
    expect(hasErrorMarker(modeler, 'second')).toBe(true);
    expect(itemTexts(panel)).toEqual(errors.map((item) => Messages.errorLine(item.code, item.message)));
    // One badge per marked element, with its count.
    expect(overlayCount(modeler)).toBe(2);
    const badges = [...document.querySelectorAll('.djs-overlay [data-badge]')].map((badge) => badge.textContent);
    expect(badges.sort()).toEqual(['1', '2']);
  });

  it('lists errors it cannot mark', async () => {
    const modeler = await mountModeler(TWO_TASKS);
    const panel = errorListContainer();
    const errors = [error(null, 'InvalidXml'), error('ghost', 'UnsupportedElement'), error(null, 'TooManyErrors')];

    expect(() => showDeployErrors(modeler, errors, panel)).not.toThrow();

    expect(itemTexts(panel)).toHaveLength(3);
    expect(hasErrorMarker(modeler, 'first')).toBe(false);
    expect(overlayCount(modeler)).toBe(0);
    // Nothing to go to, so no button.
    expect(panel.querySelectorAll('button')).toHaveLength(0);
  });

  it('maps the process id to its pool, and lists it only when there is none', async () => {
    const pooled = await mountModeler(WITH_POOL);
    showDeployErrors(pooled, [error('p', 'NoStartEvent')], errorListContainer());
    expect(hasErrorMarker(pooled, 'pool')).toBe(true);

    const plain = await mountModeler(TWO_TASKS);
    const panel = errorListContainer();
    showDeployErrors(plain, [error('p', 'NoStartEvent')], panel);
    expect(itemTexts(panel)).toHaveLength(1);
    expect(canvasOf(plain).hasMarker(rootOf(plain) as never, ERROR_MARKER)).toBe(false);
    expect(overlayCount(plain)).toBe(0);
  });

  it('selects an element inside a collapsed sub-process from the list', async () => {
    const modeler = await mountModeler(COLLAPSED);
    const panel = errorListContainer();
    const rootBefore = rootOf(modeler);
    showDeployErrors(modeler, [error('inner', 'MissingAttribute')], panel);

    panel.querySelector('button')?.click();

    expect(rootOf(modeler)).not.toBe(rootBefore);
    expect(modeler.get<Selection>('selection').get()).toEqual([elementOf(modeler, 'inner')]);
  });

  it('selects an element on the current plane from the list', async () => {
    const modeler = await mountModeler(TWO_TASKS);
    const panel = errorListContainer();
    showDeployErrors(modeler, [error('second', 'MissingAttribute')], panel);

    panel.querySelector('button')?.click();

    expect(modeler.get<Selection>('selection').get()).toEqual([elementOf(modeler, 'second')]);
  });

  it('clears markers, badges and the list on the next deploy and on open', async () => {
    const modeler = await mountModeler(TWO_TASKS);
    const panel = errorListContainer();
    showDeployErrors(modeler, [error('first', 'X'), error('second', 'Y')], panel);

    clearDeployErrors(modeler, panel);

    expect(hasErrorMarker(modeler, 'first')).toBe(false);
    expect(hasErrorMarker(modeler, 'second')).toBe(false);
    expect(overlayCount(modeler)).toBe(0);
    expect(panel.childElementCount).toBe(0);

    // Showing again replaces what was shown before instead of adding to it.
    showDeployErrors(modeler, [error('first', 'X')], panel);
    showDeployErrors(modeler, [error('second', 'Y')], panel);
    expect(hasErrorMarker(modeler, 'first')).toBe(false);
    expect(hasErrorMarker(modeler, 'second')).toBe(true);
    expect(itemTexts(panel)).toHaveLength(1);
  });

  // Review Focus 2
  it('renders error texts as text', async () => {
    const modeler = await mountModeler(TWO_TASKS);
    const panel = errorListContainer();
    const markup = '<img src=x onerror=alert(1)>';

    showDeployErrors(modeler, [error('first', markup, markup), error(null, 'Y', markup)], panel);

    expect(itemTexts(panel)[0]).toBe(Messages.errorLine(markup, markup));
    expect(panel.querySelector('img')).toBeNull();
    expect(document.querySelector('.djs-overlay img')).toBeNull();
    expect(document.querySelector('.djs-overlay')?.textContent).not.toContain('<');
  });

  it('does not use an element id as a selector', async () => {
    const modeler = await mountModeler(TWO_TASKS);
    expect(() => showDeployErrors(modeler, [error('x"] y[z="', 'X')], errorListContainer())).not.toThrow();
  });
});
