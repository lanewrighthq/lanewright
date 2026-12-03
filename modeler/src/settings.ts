/** The timeouts and list caps of the page, in one place. */
export const settings = {
  /** A request to the engine is given up after this long (and the user told it timed out). */
  deployTimeoutMs: 30_000,
  /** At most this many import warnings are listed after a file is opened. */
  maxShownWarnings: 20,
} as const;
