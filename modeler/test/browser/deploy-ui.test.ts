import type Modeling from 'bpmn-js/lib/features/modeling/Modeling';
import { describe, expect, it, vi } from 'vitest';
import type { DeployOutcome } from '../../src/deploy/engineClient';
import { NEW_PROCESS_ID } from '../../src/modeler/newDiagram';
import { FailedActions } from '../../src/ui/failureLog';
import { settings } from '../../src/settings';
import { Messages } from '../../src/ui/messages';
import { diagramXml } from './support/diagramXml';
import { elementOf, findElement } from './support/elements';
import { hasErrorMarker } from './support/errorMarkers';
import { buttonNamed, captureFailureLog, chooseFile, errorPanelOf, mountTestApp, statusOf } from './support/mountApp';

const VERSION = 3;
const ORDER_PROCESS = 'order-42';
const SECRET = 'secret detail';
// More warnings than the page lists: each reference to a missing node is one.
const WARNING_COUNT = 30;

/** A promise the test settles itself, so it can look at the page while a call is in flight. */
function deferred<T>(): { promise: Promise<T>; resolve(value: T): void } {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

const deployed = (isNewVersion: boolean): DeployOutcome => ({ kind: 'deployed', key: ORDER_PROCESS, version: VERSION, isNewVersion });
const processXml = (id: string): string => diagramXml([{ id: 'task', markup: '<bpmn:userTask id="task" />' }]).replace('id="p"', `id="${id}"`).replace('bpmnElement="p"', `bpmnElement="${id}"`);

describe('deploy', () => {
  it('disables deploy while a deployment is in flight', async () => {
    const { host, client } = await mountTestApp();
    const pending = deferred<DeployOutcome>();
    client.deploy.mockReturnValue(pending.promise);
    const button = buttonNamed(host, Messages.deploy);

    button.click();
    await expect.poll(() => button.disabled).toBe(true);
    button.click();
    expect(client.deploy).toHaveBeenCalledTimes(1);

    pending.resolve(deployed(true));
    await expect.poll(() => button.disabled).toBe(false);
    expect(client.deploy).toHaveBeenCalledTimes(1);
  });

  it('sends the saved diagram under the process id', async () => {
    const { host, client, app } = await mountTestApp();
    await app.modeler.importXML(processXml(ORDER_PROCESS));
    client.deploy.mockResolvedValue(deployed(true));

    buttonNamed(host, Messages.deploy).click();

    await expect.poll(() => client.deploy.mock.calls.length).toBe(1);
    const [xml, fileName] = client.deploy.mock.calls[0] ?? [];
    expect(fileName).toBe(`${ORDER_PROCESS}.bpmn`);
    expect(xml).toBe((await app.modeler.saveXML({ format: true })).xml);
  });

  it('shows the version after a deployment, and which kind it was', async () => {
    const { host, client } = await mountTestApp();
    client.deploy.mockResolvedValueOnce(deployed(true)).mockResolvedValueOnce(deployed(false));

    buttonNamed(host, Messages.deploy).click();
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.deployed(VERSION, true));
    buttonNamed(host, Messages.deploy).click();
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.deployed(VERSION, false));
  });

  it('shows the errors and marks the elements after a refusal, and clears them on the next deploy', async () => {
    const { host, client, app } = await mountTestApp();
    const refusal: DeployOutcome = {
      kind: 'invalid',
      errors: [
        { elementId: 'start', code: 'MissingAttribute', message: 'The service task needs a type.' },
        { elementId: null, code: 'InvalidXml', message: 'The document is not valid XML.' },
      ],
    };
    client.deploy.mockResolvedValueOnce(refusal).mockResolvedValueOnce(deployed(true));

    buttonNamed(host, Messages.deploy).click();
    await expect.poll(() => errorPanelOf(host).querySelectorAll('li').length).toBe(2);
    expect(statusOf(host).textContent).toBe(Messages.refused(2));
    expect(hasErrorMarker(app.modeler, 'start')).toBe(true);

    buttonNamed(host, Messages.deploy).click();
    await expect.poll(() => errorPanelOf(host).querySelectorAll('li').length).toBe(0);
  });

  it.each<[DeployOutcome, string]>([
    [{ kind: 'failed', reason: 'unauthenticated' }, Messages.failure.unauthenticated],
    [{ kind: 'failed', reason: 'network', traceId: 'trace-9' }, Messages.withTrace(Messages.failure.network, 'trace-9')],
    [{ kind: 'failed', reason: 'unexpected' }, Messages.unexpected],
  ])('shows one fixed message for %j', async (outcome, expected) => {
    const { host, client } = await mountTestApp();
    client.deploy.mockResolvedValue(outcome);
    buttonNamed(host, Messages.deploy).click();
    await expect.poll(() => statusOf(host).textContent).toBe(expected);
    expect(buttonNamed(host, Messages.deploy).disabled).toBe(false);
  });

  it('shows the standard message and enables deploy when the client throws', async () => {
    const log = captureFailureLog();
    const { host, client } = await mountTestApp();
    client.deploy.mockRejectedValue(new Error(SECRET));
    buttonNamed(host, Messages.deploy).click();
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.unexpected);
    expect(buttonNamed(host, Messages.deploy).disabled).toBe(false);
    expectLoggedOnce(log, FailedActions.deploy, 'Error');
  });

  it('logs a failed token check, and shows the standard message', async () => {
    const log = captureFailureLog();
    const { host, client } = await mountTestApp();
    client.me.mockRejectedValue(new TypeError(SECRET));
    buttonNamed(host, Messages.checkToken).click();
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.unexpected);
    expectLoggedOnce(log, FailedActions.checkToken, 'TypeError');
  });

  // bpmn-js 18 always gives the text when it saves; if it did not, an empty file must not be deployed (final review M5).
  it('deploys nothing when the modeler gives no XML', async () => {
    const log = captureFailureLog();
    const { host, client, app } = await mountTestApp();
    vi.spyOn(app.modeler, 'saveXML').mockResolvedValue({} as never);

    buttonNamed(host, Messages.deploy).click();

    await expect.poll(() => statusOf(host).textContent).toBe(Messages.unexpected);
    expect(client.deploy).not.toHaveBeenCalled();
    expect(buttonNamed(host, Messages.deploy).disabled).toBe(false);
    expectLoggedOnce(log, FailedActions.deploy, 'Error');
  });
});

/** The console was written once, with the action's fixed text and the error's name, and nothing else (final review I2). */
function expectLoggedOnce(log: ReturnType<typeof captureFailureLog>, text: string, errorName: string): void {
  expect(log).toHaveBeenCalledTimes(1);
  expect(log).toHaveBeenCalledWith(text, errorName);
  expect(JSON.stringify(log.mock.calls)).not.toContain(SECRET);
}

describe('open and save', () => {
  it('keeps the current diagram when a file cannot be opened', async () => {
    const log = captureFailureLog();
    const { host, app } = await mountTestApp();
    const before = (await app.modeler.saveXML()).xml;

    chooseFile(host, Uint8Array.from([0x3c, 0xc3, 0x28]));
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.notText);
    chooseFile(host, '<this is not bpmn');
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.notBpmn);
    chooseFile(host, '<?xml version="1.0"?><root/>');
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.notBpmn);

    expect((await app.modeler.saveXML()).xml).toBe(before);
    expect(findElement(app.modeler, 'start')).toBeDefined();
    // The two files that were not BPMN are logged; the one that was not text never reached the importer.
    await expect.poll(() => log.mock.calls.map(([text]) => text)).toEqual([FailedActions.import, FailedActions.import]);
  });

  // The backup is what puts the open diagram back after a failed import; without it the import must not start.
  it('does not replace the open diagram when it cannot be saved first', async () => {
    const log = captureFailureLog();
    const { host, app } = await mountTestApp();
    const importXml = vi.spyOn(app.modeler, 'importXML');
    vi.spyOn(app.modeler, 'saveXML').mockRejectedValueOnce(new RangeError(SECRET));

    chooseFile(host, processXml(ORDER_PROCESS));

    await expect.poll(() => statusOf(host).textContent).toBe(Messages.unexpected);
    expect(importXml).not.toHaveBeenCalled();
    expect(app.modeler.getDefinitions()?.rootElements?.[0]?.id).toBe(NEW_PROCESS_ID);
    expectLoggedOnce(log, FailedActions.open, 'RangeError');
  });

  it('lists a warning that has no text under a text of its own', async () => {
    const { host, app } = await mountTestApp();
    vi.spyOn(app.modeler, 'importXML').mockResolvedValue({ warnings: [{}] } as never);

    chooseFile(host, processXml(ORDER_PROCESS));

    await expect.poll(() => statusOf(host).querySelectorAll('li').length).toBe(1);
    expect(statusOf(host).querySelector('li')?.textContent).toBe(Messages.importWarningWithoutText);
    expect(statusOf(host).textContent).not.toContain(Messages.unexpected);
  });

  it('still asks before replacing after a file that failed to open, when there were unsaved changes', async () => {
    const { host, app, confirm } = await mountTestApp();
    app.modeler.get<Modeling>('modeling').updateProperties(elementOf(app.modeler, 'start') as never, { name: 'edited' });

    chooseFile(host, '<this is not bpmn');
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.notBpmn);
    expect(confirm).toHaveBeenCalledTimes(1);

    chooseFile(host, processXml(ORDER_PROCESS));
    await expect.poll(() => confirm.mock.calls.length).toBe(2);
  });

  it('opens a file and lists its warnings as text, at most the cap', async () => {
    const { host, app } = await mountTestApp();
    const references = Array.from({ length: WARNING_COUNT }, (_, index) => `<bpmn:sequenceFlow id="f${index}" sourceRef="ghost${index}" targetRef="task" />`).join('');
    const xml = diagramXml([{ id: 'task', markup: `<bpmn:userTask id="task" name="&lt;img src=x onerror=alert(1)&gt;" />${references}` }]);

    chooseFile(host, xml);

    await expect.poll(() => findElement(app.modeler, 'task')).toBeDefined();
    await expect.poll(() => statusOf(host).querySelectorAll('li').length).toBeGreaterThan(0);
    expect(statusOf(host).querySelectorAll('li')).toHaveLength(settings.maxShownWarnings);
    expect(statusOf(host).firstChild?.textContent).toBe(Messages.importWarnings(settings.maxShownWarnings, WARNING_COUNT));
    expect(statusOf(host).querySelector('img')).toBeNull();
  });

  it('opens a UTF-16 file with a byte-order mark', async () => {
    const { host, app } = await mountTestApp();
    const text = processXml(ORDER_PROCESS);
    const bytes = new Uint8Array(2 + text.length * 2);
    bytes.set([0xff, 0xfe]);
    for (let index = 0; index < text.length; index += 1) {
      const unit = text.charCodeAt(index);
      bytes.set([unit & 0xff, unit >> 8], 2 + index * 2);
    }

    chooseFile(host, bytes);

    await expect.poll(() => app.modeler.getDefinitions()?.rootElements?.[0]?.id).toBe(ORDER_PROCESS);
  });

  it('names the saved file after the process id', async () => {
    const { host, app, saved } = await mountTestApp();
    await app.modeler.importXML(processXml(ORDER_PROCESS));

    buttonNamed(host, Messages.save).click();

    await expect.poll(() => saved.length).toBe(1);
    expect(saved[0]?.fileName).toBe(`${ORDER_PROCESS}.bpmn`);
    expect(await saved[0]?.text).toBe((await app.modeler.saveXML({ format: true })).xml);
  });

  it('names the file of the new diagram after its process', async () => {
    const { host, saved } = await mountTestApp();
    buttonNamed(host, Messages.save).click();
    await expect.poll(() => saved.length).toBe(1);
    expect(saved[0]?.fileName).toBe(`${NEW_PROCESS_ID}.bpmn`);
  });

  it('asks before replacing unsaved changes', async () => {
    const { host, app, confirm } = await mountTestApp();
    const changeName = (): void => app.modeler.get<Modeling>('modeling').updateProperties(elementOf(app.modeler, 'start') as never, { name: 'edited' });
    changeName();
    const edited = (await app.modeler.saveXML()).xml;

    confirm.mockReturnValueOnce(false);
    chooseFile(host, processXml(ORDER_PROCESS));
    await expect.poll(() => confirm.mock.calls.length).toBe(1);
    expect((await app.modeler.saveXML()).xml).toBe(edited);

    confirm.mockReturnValueOnce(false);
    buttonNamed(host, Messages.newDiagram).click();
    await expect.poll(() => confirm.mock.calls.length).toBe(2);
    expect((await app.modeler.saveXML()).xml).toBe(edited);

    confirm.mockReturnValueOnce(true);
    chooseFile(host, processXml(ORDER_PROCESS));
    await expect.poll(() => app.modeler.getDefinitions()?.rootElements?.[0]?.id).toBe(ORDER_PROCESS);
    expect(confirm.mock.calls[0]?.[0]).toBe(Messages.discardChanges);
  });

  it('does not ask when nothing changed since the diagram was opened or saved', async () => {
    const { host, app, confirm, saved } = await mountTestApp();

    chooseFile(host, processXml(ORDER_PROCESS));
    await expect.poll(() => app.modeler.getDefinitions()?.rootElements?.[0]?.id).toBe(ORDER_PROCESS);
    expect(confirm).not.toHaveBeenCalled();

    app.modeler.get<Modeling>('modeling').updateProperties(elementOf(app.modeler, 'task') as never, { name: 'edited' });
    buttonNamed(host, Messages.save).click();
    await expect.poll(() => saved.length).toBe(1);
    buttonNamed(host, Messages.newDiagram).click();
    await expect.poll(() => app.modeler.getDefinitions()?.rootElements?.[0]?.id).toBe(NEW_PROCESS_ID);
    expect(confirm).not.toHaveBeenCalled();
  });

  it('stays unsaved when the browser cannot be handed the file', async () => {
    const log = captureFailureLog();
    const failing = (): never => {
      throw new Error(SECRET);
    };
    const { host, app, confirm } = await mountTestApp({ saveFile: failing });
    app.modeler.get<Modeling>('modeling').updateProperties(elementOf(app.modeler, 'start') as never, { name: 'edited' });

    buttonNamed(host, Messages.save).click();
    await expect.poll(() => statusOf(host).textContent).toBe(Messages.unexpected);
    buttonNamed(host, Messages.newDiagram).click();

    await expect.poll(() => confirm.mock.calls.length).toBe(1);
    expectLoggedOnce(log, FailedActions.save, 'Error');
  });

  it('saves nothing when the modeler gives no XML', async () => {
    const log = captureFailureLog();
    const { host, app, saved } = await mountTestApp();
    vi.spyOn(app.modeler, 'saveXML').mockResolvedValue({} as never);

    buttonNamed(host, Messages.save).click();

    await expect.poll(() => statusOf(host).textContent).toBe(Messages.unexpected);
    expect(saved).toHaveLength(0);
    expectLoggedOnce(log, FailedActions.save, 'Error');
  });

  it('warns on unload only while there are unsaved changes', async () => {
    const { app } = await mountTestApp();
    const unload = (): boolean => !window.dispatchEvent(new Event('beforeunload', { cancelable: true }));

    expect(unload()).toBe(false);
    app.modeler.get<Modeling>('modeling').updateProperties(elementOf(app.modeler, 'start') as never, { name: 'edited' });
    expect(unload()).toBe(true);
  });

  it('removes the unload warning when the page is torn down', async () => {
    const { app } = await mountTestApp();
    app.modeler.get<Modeling>('modeling').updateProperties(elementOf(app.modeler, 'start') as never, { name: 'edited' });
    app.destroy();
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
  });
});
