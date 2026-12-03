import type ElementFactory from 'bpmn-js/lib/features/modeling/ElementFactory';
import type { Element, Shape } from 'bpmn-js/lib/model/Types';
import type { ContextPadEntries, ContextPadEntry } from 'diagram-js/lib/features/context-pad/ContextPadProvider';
import type Create from 'diagram-js/lib/features/create/Create';
import { type ElementKind, appendableKinds } from '../contract/contract';
import { BELOW_STANDARD_PROVIDER } from '../modeler/providerPriority';
import { Messages } from '../ui/messages';
import { createAttributes } from './matches';
import { kindNameOf, lookOf } from './paletteLook';

/**
 * The bpmn-js entries that stay: appending an end event, a gateway and an annotation, connecting, deleting,
 * changing the element (a menu `RestrictedPopupMenu` filters) and the lane entries. Any other entry is hidden.
 */
const KEPT_ENTRIES: readonly string[] = [
  'append.end-event',
  'append.gateway',
  'append.text-annotation',
  'connect',
  'delete',
  'replace',
  'lane-insert-above',
  'lane-divide-two',
  'lane-divide-three',
  'lane-insert-below',
];

/** Where bpmn-js offers "append task" (a generic task, which the engine does not run), the pad offers these kinds instead. */
const GENERIC_TASK_ENTRY = 'append.append-task';

/** The context pad entry id that appends this kind. */
export function appendEntryId(kind: ElementKind): string {
  return `append.${kind.key}`;
}

const MODEL_GROUP = 'model';

interface ContextPadPlacement {
  registerProvider(priority: number, provider: object): void;
}

interface AutoPlace {
  append(source: Element, shape: Shape): unknown;
}

interface AppendPreview {
  create(source: Element, type: string, options: object): void;
  cleanUp(): void;
}

interface Injector {
  get<T>(name: string, strict: false): T | null;
}

/** Keeps the context pad to what the engine runs, and appends user and service tasks instead of a generic task. */
export class RestrictedContextPad {
  static readonly $inject = ['contextPad', 'create', 'elementFactory', 'injector', 'appendPreview'];

  private readonly autoPlace: AutoPlace | null;

  constructor(
    contextPad: ContextPadPlacement,
    private readonly create: Create,
    private readonly elementFactory: ElementFactory,
    injector: Injector,
    private readonly appendPreview: AppendPreview,
  ) {
    this.autoPlace = injector.get<AutoPlace>('autoPlace', false);
    contextPad.registerProvider(BELOW_STANDARD_PROVIDER, this);
  }

  getContextPadEntries(): (entries: ContextPadEntries) => ContextPadEntries {
    return (entries) =>
      Object.fromEntries(
        Object.entries(entries).flatMap(([id, entry]): [string, ContextPadEntry][] => {
          if (id === GENERIC_TASK_ENTRY) {
            return appendableKinds().map((kind): [string, ContextPadEntry] => [appendEntryId(kind), this.appendEntry(kind)]);
          }
          return KEPT_ENTRIES.includes(id) ? [[id, entry]] : [];
        }),
      );
  }

  private appendEntry(kind: ElementKind): ContextPadEntry {
    const attributes = createAttributes(kind);
    const newShape = (): Shape => this.elementFactory.createShape(attributes);
    const startAppend = (event: Event, source: Element): void => this.create.start(event, newShape(), { source });
    const autoPlace = this.autoPlace;
    return {
      group: MODEL_GROUP,
      className: lookOf(kind).className,
      title: Messages.appendEntry(kindNameOf(kind)),
      action: {
        dragstart: startAppend as never,
        click: autoPlace ? (((_event: Event, source: Element) => autoPlace.append(source, newShape())) as never) : (startAppend as never),
        ...(autoPlace
          ? {
              // Returns the function that removes the preview again.
              hover: ((_event: Event, source: Element) => {
                this.appendPreview.create(source, kind.type, attributes);
                return () => this.appendPreview.cleanUp();
              }) as never,
            }
          : {}),
      },
    };
  }
}
