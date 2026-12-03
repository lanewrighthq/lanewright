import { type MockInstance, onTestFinished, vi } from 'vitest';
import { type App, type AppDependencies, mountApp } from '../../../src/app';
import type { EngineClient } from '../../../src/deploy/engineClient';

export const APP_HEIGHT = '700px';

/** A client whose answers each test sets: both calls are spies that answer nothing until told to. */
export interface StubClient extends EngineClient {
  deploy: ReturnType<typeof vi.fn<EngineClient['deploy']>>;
  me: ReturnType<typeof vi.fn<EngineClient['me']>>;
}

export function stubClient(): StubClient {
  return { deploy: vi.fn<EngineClient['deploy']>(), me: vi.fn<EngineClient['me']>() };
}

export interface MountedApp {
  app: App;
  host: HTMLElement;
  client: StubClient;
  confirm: ReturnType<typeof vi.fn<(message: string) => boolean>>;
  /** What the page was asked to save: the file name and the text of the file. */
  saved: { fileName: string; text: Promise<string> }[];
}

/** Mounts the page into a fresh container with a stubbed client, and tears it down when the test ends. */
export async function mountTestApp(overrides: Partial<AppDependencies> = {}): Promise<MountedApp> {
  const host = document.createElement('div');
  host.style.height = APP_HEIGHT;
  document.body.append(host);

  const client = stubClient();
  const confirm = vi.fn<(message: string) => boolean>(() => true);
  const saved: MountedApp['saved'] = [];
  const app = await mountApp(host, {
    client,
    token: { set: () => undefined, clear: () => undefined },
    confirm,
    // The blob is read while the page still holds its address.
    saveFile: (url, fileName) => saved.push({ fileName, text: fetch(url).then((response) => response.text()) }),
    ...overrides,
  });
  onTestFinished(() => {
    app.destroy();
    host.remove();
  });
  return { app, host, client, confirm, saved };
}

/** Takes over `console.error` for the test: the log of a failure the test causes on purpose can be read, and stays out of the output. */
export function captureFailureLog(): MockInstance<typeof console.error> {
  const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  onTestFinished(() => log.mockRestore());
  return log;
}

export function buttonNamed(host: HTMLElement, name: string): HTMLButtonElement {
  const button = [...host.querySelectorAll('button')].find((candidate) => candidate.textContent === name);
  if (!button) {
    throw new Error(`The page has no button '${name}'.`);
  }
  return button;
}

export function tokenField(host: HTMLElement): HTMLInputElement {
  return host.querySelector<HTMLInputElement>('input[type="password"]') ?? fail('token field');
}

export function fileInput(host: HTMLElement): HTMLInputElement {
  return host.querySelector<HTMLInputElement>('input[type="file"]') ?? fail('file input');
}

export function statusOf(host: HTMLElement): HTMLElement {
  return host.querySelector<HTMLElement>('[role="status"]') ?? fail('status area');
}

export function errorPanelOf(host: HTMLElement): HTMLElement {
  return host.querySelector<HTMLElement>('[data-panel="errors"]') ?? fail('error panel');
}

function fail(what: string): never {
  throw new Error(`The page has no ${what}.`);
}

/** Gives the file input a file and fires the event a user's choice fires. */
export function chooseFile(host: HTMLElement, content: BlobPart, name = 'diagram.bpmn'): void {
  const input = fileInput(host);
  const transfer = new DataTransfer();
  transfer.items.add(new File([content], name));
  input.files = transfer.files;
  input.dispatchEvent(new Event('change', { bubbles: true }));
}
