import type Modeler from 'bpmn-js/lib/Modeler';
import type Canvas from 'diagram-js/lib/core/Canvas';
import type ElementRegistry from 'diagram-js/lib/core/ElementRegistry';
import { describe, expect, it, onTestFinished } from 'vitest';
import { contract, kindByKey } from '../../src/contract/contract';
import type { DeploymentError } from '../../src/deploy/problem';
import { ERROR_MARKER, showDeployErrors } from '../../src/errors/highlight';
import { diagramXml } from './support/diagramXml';
import { collapseSubProcess, drawSample, fillSampleValues } from './support/draw';
import { drawConnectionsAndArtifacts, invalidSamples } from './support/roundtripSamples';
import { mountModeler } from './support/mountModeler';

// The golden files are shared with the .NET tests (`ModelerRoundTripTests`), which parse every one with the engine's parser.
const GOLDEN_FOLDER = '../roundtrip';
const VALID = 'valid';
const RESAVED = 'resaved';
const INVALID = 'invalid';
const COMPOSITE = 'connections-and-artifacts';
const COLLAPSED = 'collapsed-sub-process';

// What bpmn-js names an element itself: a type and seven base-36 characters, between quotes (H5). A golden has none.
const RANDOM_ID = /"[A-Za-z]+_[0-9a-z]{7}"/;

// The Core fixtures the modeler opens and saves again, and the engine's verdict on each invalid sample, by file name.
const fixtures = import.meta.glob('../../../tests/Engine.Core.Tests/Fixtures/bpmnjs-*.bpmn', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
const expectations = import.meta.glob('../roundtrip/invalid/*.errors.json', { import: 'default', eager: true }) as Record<string, ExpectedError[]>;

// The golden files on disk, one listing for each folder. Only the listing is read (the loaders are never called), so a golden that nothing writes any more shows up.
const validGoldens = import.meta.glob('../roundtrip/valid/*.bpmn');
const resavedGoldens = import.meta.glob('../roundtrip/resaved/*.bpmn');
const invalidGoldens = import.meta.glob('../roundtrip/invalid/*.bpmn');

interface ExpectedError {
  elementId: string | null;
  code: string;
}

const nameOf = (path: string): string => path.slice(path.lastIndexOf('/') + 1).replace(/\..*$/, '');
const fixtureNames = Object.keys(fixtures).map(nameOf);
const goldenNames = (listing: Record<string, unknown>): string[] => Object.keys(listing).map(nameOf).sort();
const expectedErrors = new Map(Object.entries(expectations).map(([path, errors]) => [nameOf(path), errors]));
const invalidNames = [...expectedErrors.keys()];

async function formatted(modeler: Modeler): Promise<string> {
  return (await modeler.saveXML({ format: true })).xml ?? '';
}

/** The saved text is the golden file, byte for byte: written by `npm run test:update`, a difference fails. */
async function expectGolden(xml: string, path: string): Promise<void> {
  await expect(xml).toMatchFileSnapshot(`${GOLDEN_FOLDER}/${path}`);
}

async function drawnGolden(path: string, draw: (modeler: Modeler) => void): Promise<string> {
  const modeler = await mountModeler(diagramXml([]));
  draw(modeler);
  const xml = await formatted(modeler);
  expect(xml).not.toMatch(RANDOM_ID);
  await expectGolden(xml, path);
  return xml;
}

describe('the random id pattern', () => {
  it('matches the ids bpmn-js gives and none of the fixed ones', () => {
    expect('id="Activity_1ee4j5y"').toMatch(RANDOM_ID);
    expect('id="TimerEventDefinition_0gvpwi6"').toMatch(RANDOM_ID);
    expect('id="timerBoundaryEvent-definition" id="start-task" id="Flow_toApproval_di"').not.toMatch(RANDOM_ID);
  });
});

describe('modeler-saved files', () => {
  it.each(contract.flowElements)('saves a sample of $key as the golden file', async (kind) => {
    await drawnGolden(`${VALID}/${kind.key}.bpmn`, (modeler) => {
      drawSample(modeler, kind);
      fillSampleValues(modeler);
    });
  });

  it('saves connections and artifacts as the golden file', async () => {
    await drawnGolden(`${VALID}/${COMPOSITE}.bpmn`, drawConnectionsAndArtifacts);
  });

  it('saves a collapsed sub-process as the golden file', async () => {
    await drawnGolden(`${VALID}/${COLLAPSED}.bpmn`, (modeler) => {
      drawSample(modeler, kindByKey('subProcess'));
      collapseSubProcess(modeler, 'subProcess');
    });
  });

  it('has a valid golden file for each contract kind, the composite and the collapsed sub-process, and no other', () => {
    expect(goldenNames(validGoldens)).toEqual([...contract.flowElements.map((kind) => kind.key), COMPOSITE, COLLAPSED].sort());
  });

  it('has one resaved golden file for each engine fixture, and no other', () => {
    expect(fixtureNames.length).toBeGreaterThan(0);
    expect(goldenNames(resavedGoldens)).toEqual([...fixtureNames].sort());
  });

  it.each(fixtureNames)('resaves the engine fixture %s as the golden file', async (name) => {
    const [, source] = Object.entries(fixtures).find(([path]) => nameOf(path) === name) ?? [];
    const modeler = await mountModeler(source);
    await expectGolden(await formatted(modeler), `${RESAVED}/${name}.bpmn`);
  });
});

describe('invalid samples', () => {
  it('has a drawing for each expectation and an expectation for each drawing', () => {
    expect(invalidNames.length).toBeGreaterThan(0);
    expect([...invalidNames].sort()).toEqual(Object.keys(invalidSamples).sort());
    expect(goldenNames(invalidGoldens)).toEqual([...invalidNames].sort());
  });

  it.each(Object.keys(invalidSamples))('saves the invalid sample %s as the golden file', async (name) => {
    await drawnGolden(`${INVALID}/${name}.bpmn`, invalidSamples[name] as (modeler: Modeler) => void);
  });

  // The engine's answer is the expectation file; the page must show it on exactly the elements it names.
  it.each(Object.keys(invalidSamples))('marks exactly the elements the engine names in %s', async (name) => {
    const modeler = await mountModeler(diagramXml([]));
    (invalidSamples[name] as (modeler: Modeler) => void)(modeler);
    const errors = (expectedErrors.get(name) ?? []).map((error): DeploymentError => ({ ...error, message: error.code }));
    expect(errors.length).toBeGreaterThan(0);
    const panel = document.body.appendChild(document.createElement('div'));
    onTestFinished(() => panel.remove());

    showDeployErrors(modeler, errors, panel);

    const canvas = modeler.get<Canvas>('canvas');
    const marked = modeler
      .get<ElementRegistry>('elementRegistry')
      .filter((element) => canvas.hasMarker(element as never, ERROR_MARKER))
      .map((element) => element.id)
      .sort();
    expect(marked).toEqual([...new Set(errors.map((error) => error.elementId))].sort());
  });
});
