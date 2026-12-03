import type Modeler from 'bpmn-js/lib/Modeler';
import type EventBus from 'diagram-js/lib/core/EventBus';
import { clearDeployErrors, showDeployErrors } from './errors/highlight';
import type { DeployOutcome, EngineClient } from './deploy/engineClient';
import { decodeDiagramBytes } from './io/decodeDiagramBytes';
import { type SaveTrigger, downloadDiagram, fileNameFor } from './io/download';
import { createModeler } from './modeler/createModeler';
import { newDiagramXml } from './modeler/newDiagram';
import { processIdOf } from './modeler/processId';
import { settings } from './settings';
import { el } from './ui/dom';
import { type FailedAction, reportFailure } from './ui/failureLog';
import { failureText } from './ui/failureText';
import { Messages } from './ui/messages';
import { createToolbar } from './ui/toolbar';

export interface AppDependencies {
  client: EngineClient;
  /** Where a token typed into the page goes. */
  token: { set(token: string): void; clear(): void };
  /** Asks the user a yes-or-no question; the browser's own dialog by default. */
  confirm?: (message: string) => boolean;
  /** Hands the browser a file to save; a link click by default. */
  saveFile?: SaveTrigger;
}

export interface App {
  modeler: Modeler;
  /** Removes what the page put on `window` and destroys the modeler; safe to call twice. */
  destroy(): void;
}

/** bpmn-js types its warnings as text, but each is an object with a `message` (the importer's and the parser's). */
function warningText(warning: unknown): string {
  const message = typeof warning === 'string' ? warning : (warning as { message?: unknown } | null)?.message;
  return typeof message === 'string' ? message : Messages.importWarningWithoutText;
}

const NO_XML = 'The modeler gave no XML when it saved the diagram.';
const NOT_IMPORTED = 'The diagram could not be shown.';

/** The diagram as text. bpmn-js 18 always gives it when the save resolves; if it did not, an empty file must not be saved or deployed. */
async function diagramText(modeler: Modeler, format: boolean): Promise<string> {
  const { xml } = await modeler.saveXML({ format });
  if (xml === undefined) {
    throw new Error(NO_XML);
  }
  return xml;
}

type ImportOutcome = { ok: true; warnings: readonly string[] } | { ok: false };

/** The page: toolbar, modeler, properties panel, status line and the list of errors the engine reported. */
export async function mountApp(host: HTMLElement, dependencies: AppDependencies): Promise<App> {
  const { client, token } = dependencies;
  const confirmDiscard = dependencies.confirm ?? ((message: string) => window.confirm(message));

  let dirty = false;
  let deploying = false;
  let destroyed = false;

  const canvas = el('div', { class: 'canvas' });
  const properties = el('div', { class: 'properties' });
  const errorPanel = el('div', { class: 'errors', 'data-panel': 'errors', hidden: true });

  /** Runs a user action; whatever it throws is logged (the action and the error name only), the user gets the standard text and the page stays usable. */
  const guarded =
    <A extends unknown[]>(name: FailedAction, action: (...args: A) => Promise<void>) =>
    async (...args: A): Promise<void> => {
      try {
        await action(...args);
      } catch (error) {
        reportFailure(name, error);
        toolbar.showStatus(Messages.unexpected, 'error');
      }
    };

  const toolbar = createToolbar({
    newDiagram: guarded('newDiagram', newDiagram),
    open: guarded('open', openFile),
    save: guarded('save', save),
    checkToken: guarded('checkToken', checkToken),
    forgetToken: async () => {
      token.clear();
      toolbar.clearTokenField();
    },
    deploy: guarded('deploy', deploy),
  });

  host.append(el('div', { class: 'app' }, toolbar.element, toolbar.status, el('div', { class: 'layout' }, canvas, properties), errorPanel));

  const modeler = createModeler({ canvas, properties });
  modeler.get<EventBus>('eventBus').on('commandStack.changed', () => {
    dirty = true;
  });

  /** Replaces the diagram. A file that does not import leaves the diagram that was open. */
  async function importDiagram(xml: string): Promise<ImportOutcome> {
    clearDeployErrors(modeler, errorPanel);
    // An import that fails after parsing has already emptied the canvas, so what was open is kept to put back.
    // Nothing is open before the first import, so there is nothing to keep. If what is open cannot be saved,
    // the import does not start: the action fails and the diagram stays as it is.
    const backup = modeler.getDefinitions() === undefined ? undefined : await diagramText(modeler, false);
    const wasDirty = dirty;
    try {
      const { warnings } = await modeler.importXML(xml);
      dirty = false;
      return { ok: true, warnings: warnings.map(warningText) };
    } catch (error) {
      reportFailure('import', error);
      if (backup !== undefined) {
        await modeler.importXML(backup);
      }
      dirty = wasDirty;
      return { ok: false };
    }
  }

  function confirmReplace(): boolean {
    return !dirty || confirmDiscard(Messages.discardChanges);
  }

  async function newDiagram(): Promise<void> {
    if (!confirmReplace()) {
      return;
    }
    const imported = await importDiagram(newDiagramXml());
    if (imported.ok) {
      toolbar.showStatus('', 'info');
    } else {
      toolbar.showStatus(Messages.unexpected, 'error');
    }
  }

  async function openFile(file: File): Promise<void> {
    const decoded = decodeDiagramBytes(new Uint8Array(await file.arrayBuffer()));
    if (!decoded.ok) {
      toolbar.showStatus(Messages.notText, 'error');
      return;
    }
    if (!confirmReplace()) {
      return;
    }
    const imported = await importDiagram(decoded.text);
    if (!imported.ok) {
      toolbar.showStatus(Messages.notBpmn, 'error');
    } else if (imported.warnings.length > 0) {
      const shown = imported.warnings.slice(0, settings.maxShownWarnings);
      toolbar.showStatus(Messages.importWarnings(shown.length, imported.warnings.length), 'info', shown);
    } else {
      toolbar.showStatus('', 'info');
    }
  }

  async function save(): Promise<void> {
    downloadDiagram(await diagramText(modeler, true), processIdOf(modeler), dependencies.saveFile);
    dirty = false;
  }

  function applyTokenField(): void {
    const typed = toolbar.takeToken();
    if (typed !== undefined) {
      token.set(typed);
    }
  }

  async function checkToken(): Promise<void> {
    applyTokenField();
    const outcome = await client.me();
    if (outcome.kind === 'caller') {
      toolbar.showStatus(Messages.caller(outcome.userId, outcome.tenantId, outcome.roles, outcome.canDeploy), outcome.canDeploy ? 'ok' : 'info');
    } else {
      toolbar.showStatus(failureText(outcome), 'error');
    }
  }

  function showOutcome(outcome: DeployOutcome): void {
    switch (outcome.kind) {
      case 'deployed':
        toolbar.showStatus(Messages.deployed(outcome.version, outcome.isNewVersion), 'ok');
        return;
      case 'invalid':
        showDeployErrors(modeler, outcome.errors, errorPanel);
        toolbar.showStatus(Messages.refused(outcome.errors.length), 'error');
        return;
      case 'failed':
        toolbar.showStatus(failureText(outcome), 'error');
    }
  }

  async function deploy(): Promise<void> {
    if (deploying) {
      return;
    }
    deploying = true;
    toolbar.setDeploying(true);
    try {
      clearDeployErrors(modeler, errorPanel);
      applyTokenField();
      showOutcome(await client.deploy(await diagramText(modeler, true), fileNameFor(processIdOf(modeler))));
    } finally {
      deploying = false;
      toolbar.setDeploying(false);
    }
  }

  // A file dropped on the canvas opens like a chosen one.
  const onDragOver = (event: DragEvent): void => event.preventDefault();
  const onDrop = (event: DragEvent): void => {
    event.preventDefault();
    const file = event.dataTransfer?.files[0];
    if (file) {
      void guarded('open', openFile)(file);
    }
  };
  canvas.addEventListener('dragover', onDragOver);
  canvas.addEventListener('drop', onDrop);

  const onBeforeUnload = (event: BeforeUnloadEvent): void => {
    if (dirty) {
      event.preventDefault();
    }
  };
  window.addEventListener('beforeunload', onBeforeUnload);

  if (!(await importDiagram(newDiagramXml())).ok) {
    modeler.destroy();
    throw new Error(NOT_IMPORTED);
  }

  return {
    modeler,
    destroy() {
      if (destroyed) {
        return;
      }
      destroyed = true;
      window.removeEventListener('beforeunload', onBeforeUnload);
      modeler.destroy();
    },
  };
}
