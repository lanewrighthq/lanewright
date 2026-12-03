import './styles.css';
import { mountApp } from './app';
import { engineApiBase } from './deploy/routes';
import { createEngineClient } from './deploy/engineClient';
import { memoryToken } from './deploy/token';
import { clear, el } from './ui/dom';
import { reportFailure } from './ui/failureLog';
import { Messages } from './ui/messages';

const APP_ID = 'app';

const app = document.getElementById(APP_ID);
if (!app) {
  throw new Error(`The page has no #${APP_ID} element.`);
}
const baseUrl = engineApiBase(import.meta.env.VITE_ENGINE_API_BASE);
mountApp(app, { client: createEngineClient({ baseUrl, token: memoryToken }), token: memoryToken }).catch((error: unknown) => {
  // The console gets the trace for whoever supports the page; the user gets only the standard text.
  reportFailure('start', error);
  clear(app);
  app.append(el('p', { class: 'failure' }, Messages.unexpected));
});
