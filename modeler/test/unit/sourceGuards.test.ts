import { describe, expect, it } from 'vitest';
import extModdleJson from '../../ext-moddle.json';

// Every source file under src/, as text. Test files are not part of the rules below.
const sources = import.meta.glob('/src/**/*.ts', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;

// The one file allowed to name ext attributes: its keys are pinned to the moddle by a unit test (Task 2).
const FIELD_TEXT_FILE = '/src/properties/fieldText.ts';

// The one file allowed to write to the console: it logs a fixed text and the error's name, never its message.
const FAILURE_LOG_FILE = '/src/ui/failureLog.ts';

function filesMatching(pattern: RegExp, skip: readonly string[] = []): string[] {
  return Object.entries(sources)
    .filter(([path]) => !skip.includes(path))
    .filter(([, text]) => pattern.test(text))
    .map(([path]) => path);
}

const extNames = extModdleJson.types.flatMap((type) => type.properties.map((property) => property.name));

describe('source guards', () => {
  it('scans the source files', () => {
    expect(Object.keys(sources)).toContain('/src/modeler/createModeler.ts');
  });

  it('writes the DOM only through dom.ts or Preact', () => {
    expect(filesMatching(/innerHTML|outerHTML|insertAdjacentHTML|document\.write/)).toEqual([]);
  });

  it('stores nothing in the browser', () => {
    expect(filesMatching(/localStorage|sessionStorage|indexedDB|document\.cookie/)).toEqual([]);
  });

  it('runs no generated code', () => {
    expect(filesMatching(/\beval\(|new Function\(/)).toEqual([]);
  });

  it('spells no ext attribute name outside the moddle file', () => {
    expect(extNames.length).toBeGreaterThan(0);
    // A quoted literal equal to a property name, or to "ext:" + the name. The quote class is ' " and a backtick.
    const quoted = new RegExp(String.raw`([\x27\x22\x60])(ext:)?(${extNames.join('|')})\1`);
    expect(filesMatching(quoted, [FIELD_TEXT_FILE])).toEqual([]);
  });

  // One source per fact: the restriction code asks the contract (through `contract.ts`) for every type it needs.
  it('names no BPMN element type in the restriction code', () => {
    const restrictFiles = Object.keys(sources).filter((path) => path.startsWith('/src/restrict/'));
    expect(restrictFiles.length).toBeGreaterThan(0);
    const named = filesMatching(/['"`]bpmn:[A-Za-z]/).filter((path) => restrictFiles.includes(path));
    expect(named).toEqual([]);
  });

  // One source per fact: the paths and the part name are the contract's, the base's default is routes.ts's.
  it('types no API path or base path outside the routes module', () => {
    expect(filesMatching(/['"`]\/(deployments|me|engine-api)\b/, ['/src/deploy/routes.ts'])).toEqual([]);
  });

  it('logs only from the failure reporter', () => {
    expect(filesMatching(/\bconsole\./, [FAILURE_LOG_FILE])).toEqual([]);
  });

  it('keeps the failure reporter from reading the message or the stack of an error', () => {
    expect(sources[FAILURE_LOG_FILE]).toBeDefined();
    expect(sources[FAILURE_LOG_FILE]).not.toMatch(/\.(message|stack|cause)\b/);
  });
});
