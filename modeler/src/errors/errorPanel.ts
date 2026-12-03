import type { DeploymentError } from '../deploy/problem';
import { clear, el } from '../ui/dom';
import { Messages } from '../ui/messages';

export interface ErrorEntry {
  error: DeploymentError;
  /** What a click does; absent when the error names nothing the canvas can show. */
  select?: () => void;
}

/** Lists the errors in the order given: "code — message" as text, and a button where there is somewhere to go. */
export function renderErrorList(panel: HTMLElement, entries: readonly ErrorEntry[]): void {
  clear(panel);
  panel.hidden = entries.length === 0;
  if (entries.length === 0) {
    return;
  }
  const items = entries.map(({ error, select }) => {
    const line = Messages.errorLine(error.code, error.message);
    return el('li', {}, select === undefined ? line : buttonFor(line, select));
  });
  panel.append(el('h2', {}, Messages.errorsHeading), el('ol', {}, ...items));
}

function buttonFor(text: string, select: () => void): HTMLButtonElement {
  const button = el('button', { type: 'button', class: 'link-button' }, text);
  button.addEventListener('click', select);
  return button;
}

export function clearErrorList(panel: HTMLElement): void {
  clear(panel);
  panel.hidden = true;
}
