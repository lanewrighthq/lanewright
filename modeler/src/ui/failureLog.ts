/**
 * The one place the page writes to the console (a unit test guards it). A failure is logged as a fixed text per
 * action and the error's name: never its message, its stack or the error itself, because a parser's message can
 * quote the diagram and a request's can carry the token.
 */
export const FailedActions = {
  start: 'The modeler could not start:',
  newDiagram: 'The new diagram could not be made:',
  open: 'The file could not be opened:',
  import: 'The diagram could not be imported:',
  save: 'The diagram could not be saved:',
  checkToken: 'The token could not be checked:',
  deploy: 'The diagram could not be deployed:',
} as const;

export type FailedAction = keyof typeof FailedActions;

/** Leaves the trace the administrator needs: which action failed and what kind of error it was. */
export function reportFailure(action: FailedAction, error: unknown): void {
  console.error(FailedActions[action], error instanceof Error ? error.name : typeof error);
}
