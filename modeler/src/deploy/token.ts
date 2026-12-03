/** Where the client gets the bearer token from; another source (an OIDC login) replaces this one without touching the client (D3). */
export interface TokenSource {
  get(): string | undefined;
}

let held: string | undefined;

/** The pasted token: one module variable, never in storage, a URL or a log; gone when the page reloads. */
export const memoryToken: TokenSource & { set(token: string): void; clear(): void } = {
  get: () => held,
  set: (token) => {
    held = token === '' ? undefined : token;
  },
  clear: () => {
    held = undefined;
  },
};
