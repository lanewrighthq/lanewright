import { contract } from '../contract/contract';
import type { FailureReason } from '../deploy/engineClient';

const STANDARD_FAILURE = 'The operation failed. Contact your system administrator.';

/** Every text the page shows (English, like the API and bpmn-js). */
export const Messages = {
  /** The owner's standard text for a failure whose cause the user cannot act on. */
  unexpected: STANDARD_FAILURE,
  /** Shown under an ext field the engine refuses to run without. */
  required: 'A value is required.',
  /** Shown under a field that takes a whole number in a range from the engine contract. */
  wholeNumber: (min: number, max: number): string => `Enter a whole number from ${min} to ${max}.`,
  engineGroup: 'Engine',
  conditionGroup: 'Condition',
  conditionLabel: 'Condition expression',
  conditionDescription: 'Written as ${...}; the engine checks it when the diagram is deployed.',
  /** The names of the palette kinds, keyed by the contract's kind key. */
  kindNames: {
    startEvent: 'start event',
    timerStartEvent: 'timer start event',
    endEvent: 'end event',
    terminateEndEvent: 'terminate end event',
    timerCatchEvent: 'timer intermediate event',
    userTask: 'user task',
    serviceTask: 'service task',
    exclusiveGateway: 'exclusive gateway',
    parallelGateway: 'parallel gateway',
    subProcess: 'sub-process',
  } as Readonly<Record<string, string>>,
  // Toolbar.
  newDiagram: 'New',
  open: 'Open',
  save: 'Save',
  deploy: 'Deploy',
  checkToken: 'Check token',
  forgetToken: 'Forget token',
  tokenLabel: 'Token',
  tokenHint: 'Paste a token from your identity provider. It is kept in memory only and is gone when the page is reloaded.',
  // Opening and saving.
  notText: 'The file is not UTF-8 or UTF-16 text, so it was not opened.',
  notBpmn: 'The file is not a BPMN diagram this modeler can open, so it was not opened.',
  discardChanges: 'The diagram has unsaved changes. Replace it anyway?',
  importWarningWithoutText: 'The importer reported a problem without a description.',
  importWarnings: (shown: number, total: number): string =>
    total > shown ? `The diagram was opened. ${total} problems were found; the first ${shown} are listed.` : `The diagram was opened. ${total} problems were found.`,
  // Deploying.
  deployed: (version: number, isNewVersion: boolean): string =>
    isNewVersion ? `Deployed as version ${version}.` : `Nothing changed: version ${version} is already deployed.`,
  refused: (count: number): string => `The engine refused the diagram: ${count} ${count === 1 ? 'problem' : 'problems'}, listed below.`,
  errorLine: (code: string, message: string): string => `${code} — ${message}`,
  caller: (userId: string, tenantId: string, roles: readonly string[], canDeploy: boolean): string =>
    `Token of ${userId} (tenant ${tenantId}); roles: ${roles.length > 0 ? roles.join(', ') : 'none'}. ${canDeploy ? 'It may deploy.' : 'It may not deploy.'}`,
  /** One fixed text per failure; the page never shows a response body or an exception. */
  failure: {
    'invalid-token': 'The token has characters that cannot be sent. Paste it again.',
    unauthenticated: 'The token is missing or has expired. Paste a valid token.',
    'token-refused': 'The engine does not accept this token.',
    forbidden: `The token does not allow deploying. It needs one of these roles: ${contract.deployRoles.join(', ')}.`,
    identity: 'The token does not name a user or tenant the engine accepts.',
    'too-large': 'The diagram is too large for the engine.',
    unavailable: 'The engine cannot take the request now.',
    network: 'The engine cannot be reached.',
    timeout: 'The engine did not answer in time.',
    unexpected: STANDARD_FAILURE,
  } as const satisfies Readonly<Record<FailureReason, string>>,
  retryAfter: (seconds: number): string => `Try again in ${seconds} seconds.`,
  withTrace: (text: string, traceId: string): string => `${text} (trace ${traceId})`,
  errorsHeading: 'Problems the engine found',
  createEntry: (kindName: string): string => `Create ${kindName}`,
  appendEntry: (kindName: string): string => `Append ${kindName}`,
} as const;
