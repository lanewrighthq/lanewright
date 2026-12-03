import { describe, expect, it } from 'vitest';
import { extModdle, extPropertiesFor, qualifiedNameOf } from '../../src/contract/moddle';
import { NEW_PROCESS_ID } from '../../src/modeler/newDiagram';
import { diagramXml } from './support/diagramXml';
import { businessObjectOf, findElement, rootOf, savedXml } from './support/elements';
import { mountModeler } from './support/mountModeler';

const PANEL_CONTAINER = '.bio-properties-panel-container';
const GENERAL_GROUP = '[data-group-id="group-general"]';

const EXT_NAMESPACE = extModdle.uri;
const EXT_PREFIX = extModdle.prefix;

function processWithExt(retries: string): string {
  return diagramXml([
    { id: 'start', markup: '<bpmn:startEvent id="start" />' },
    {
      id: 'user',
      markup: `<bpmn:userTask id="user" ${qualifiedNameOf('assignee')}="\${manager}" ${qualifiedNameOf('candidateGroups')}="hr" ${qualifiedNameOf('formKey')}="f" />`,
    },
    { id: 'service', markup: `<bpmn:serviceTask id="service" ${qualifiedNameOf('type')}="mail" ${qualifiedNameOf('retries')}="${retries}" />` },
    { id: 'gateway', markup: '<bpmn:exclusiveGateway id="gateway" />' },
  ]);
}

describe('modeler', () => {
  it('creates the modeler with the properties panel and the ext package', async () => {
    const modeler = await mountModeler();
    const pkg = modeler.get<{ getPackage(prefix: string): { uri: string } }>('moddle').getPackage(EXT_PREFIX);
    expect(pkg.uri).toBe(EXT_NAMESPACE);
    await expect.poll(() => document.querySelector(`${PANEL_CONTAINER} ${GENERAL_GROUP}`)).not.toBeNull();
  });

  it('opens a new diagram with one executable process and one start event', async () => {
    const modeler = await mountModeler();
    expect(findElement(modeler, NEW_PROCESS_ID)?.businessObject.isExecutable).toBe(true);
    expect(findElement(modeler, 'start')).toBeDefined();
    expect(rootOf(modeler).id).toBe(NEW_PROCESS_ID);
  });

  it('keeps ext attributes through import and export', async () => {
    const modeler = await mountModeler(processWithExt('5'));
    const xml = await savedXml(modeler);
    for (const expected of [
      `${qualifiedNameOf('assignee')}="\${manager}"`,
      `${qualifiedNameOf('candidateGroups')}="hr"`,
      `${qualifiedNameOf('formKey')}="f"`,
      `${qualifiedNameOf('type')}="mail"`,
      `${qualifiedNameOf('retries')}="5"`,
    ]) {
      expect(xml).toContain(expected);
    }
    expect(xml.split(`xmlns:${EXT_PREFIX}=`)).toHaveLength(2);
  });

  // The engine's own checks read the text; a typed value would be rewritten on save (2.5 becomes 2).
  it.each(['5', '2.5', '', 'abc'])('keeps ext:retries as written: "%s"', async (written) => {
    const modeler = await mountModeler(processWithExt(written));
    expect(await savedXml(modeler)).toContain(`${qualifiedNameOf('retries')}="${written}"`);
  });

  it('lists the ext properties of a user task and none of a gateway', async () => {
    const modeler = await mountModeler(processWithExt('5'));
    expect(extPropertiesFor(businessObjectOf(modeler, 'user')).map((p) => p.qualifiedName)).toEqual([
      qualifiedNameOf('assignee'),
      qualifiedNameOf('candidateGroups'),
      qualifiedNameOf('formKey'),
    ]);
    expect(extPropertiesFor(businessObjectOf(modeler, 'gateway'))).toEqual([]);
  });
});
