// Typings for the vendor packages that ship none, limited to the members this project uses.

// didi's ModuleDeclaration is not exported by bpmn-js; derive it from the option that takes it.
type ModuleDeclaration = NonNullable<
  NonNullable<ConstructorParameters<typeof import('bpmn-js/lib/Modeler').default>[0]>['additionalModules']
>[number];

declare module 'bpmn-js-properties-panel' {
  export const BpmnPropertiesPanelModule: ModuleDeclaration;
  export const BpmnPropertiesProviderModule: ModuleDeclaration;
  /** The service of the open properties panel; call it only while an entry renders. */
  export function useService<T>(name: string, strict?: boolean): T;
}

declare module '@bpmn-io/properties-panel' {
  import type { VNode } from '@bpmn-io/properties-panel/preact';

  export interface TextEntryProps {
    element: unknown;
    id: string;
    label: string;
    description?: string;
    debounce?: unknown;
    getValue(element: unknown): string | undefined;
    /** `error` is set when `validate` rejected the value; the value is passed on anyway. */
    setValue(value: string | undefined, error: string | null): void;
    validate?(value: string | undefined): string | undefined;
  }

  export function TextFieldEntry(props: TextEntryProps): VNode;
  export function TextAreaEntry(props: TextEntryProps): VNode;
  export function isTextFieldEntryEdited(node: HTMLInputElement | null): boolean;
  export function isTextAreaEntryEdited(node: HTMLTextAreaElement | null): boolean;
  /** The component that renders a group's header and entries. */
  export const Group: unknown;
}
