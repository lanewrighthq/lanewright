import { DIAGRAM_EXTENSION } from '../io/download';
import { clear, el } from './dom';
import { Messages } from './messages';

export interface ToolbarActions {
  newDiagram(): unknown;
  open(file: File): unknown;
  save(): unknown;
  checkToken(): unknown;
  forgetToken(): unknown;
  deploy(): unknown;
}

export type StatusTone = 'info' | 'ok' | 'error';

export interface Toolbar {
  element: HTMLElement;
  /** The status line under the toolbar. */
  status: HTMLElement;
  /** Replaces the status line, and the list under it when there are details. All of it is text. */
  showStatus(text: string, tone: StatusTone, details?: readonly string[]): void;
  /** The token typed or pasted into the field, which is emptied by the read; undefined when it was empty. */
  takeToken(): string | undefined;
  /** Empties the token field without reading it. */
  clearTokenField(): void;
  /** Disables deploy while a deployment is in flight. */
  setDeploying(deploying: boolean): void;
}

const FILE_TYPES = `${DIAGRAM_EXTENSION},.xml`;

function button(text: string, onClick: () => unknown): HTMLButtonElement {
  const created = el('button', { type: 'button' }, text);
  created.addEventListener('click', () => void onClick());
  return created;
}

export function createToolbar(actions: ToolbarActions): Toolbar {
  const fileInput = el('input', { type: 'file', accept: FILE_TYPES, hidden: true });
  fileInput.addEventListener('change', () => {
    const file = fileInput.files?.[0];
    // Emptied so that choosing the same file again fires another change.
    fileInput.value = '';
    if (file) {
      void actions.open(file);
    }
  });

  // A bare field, no form and no name: the browser has nothing to offer to save as a password (H13).
  const tokenInput = el('input', { type: 'password', autocomplete: 'off', title: Messages.tokenHint, spellcheck: 'false' });
  const deployButton = button(Messages.deploy, actions.deploy);
  const statusArea = el('div', { role: 'status', class: 'status' });

  const element = el(
    'div',
    { class: 'toolbar' },
    button(Messages.newDiagram, actions.newDiagram),
    button(Messages.open, () => fileInput.click()),
    fileInput,
    button(Messages.save, actions.save),
    el('span', { class: 'spacer' }),
    el('label', {}, Messages.tokenLabel, tokenInput),
    button(Messages.checkToken, actions.checkToken),
    button(Messages.forgetToken, actions.forgetToken),
    deployButton,
  );

  return {
    element,
    status: statusArea,
    showStatus(text, tone, details = []) {
      clear(statusArea);
      statusArea.className = `status status-${tone}`;
      statusArea.append(text);
      if (details.length > 0) {
        statusArea.append(el('ul', {}, ...details.map((detail) => el('li', {}, detail))));
      }
    },
    takeToken() {
      const value = tokenInput.value;
      tokenInput.value = '';
      return value === '' ? undefined : value;
    },
    clearTokenField() {
      tokenInput.value = '';
    },
    setDeploying(deploying) {
      deployButton.disabled = deploying;
    },
  };
}
