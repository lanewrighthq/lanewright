import type ElementFactory from 'bpmn-js/lib/features/modeling/ElementFactory';
import type Create from 'diagram-js/lib/features/create/Create';
import type { PaletteEntries, PaletteEntry } from 'diagram-js/lib/features/palette/PaletteProvider';
import { BpmnTypes, type ElementKind, contract, findKind } from '../contract/contract';
import { BELOW_STANDARD_PROVIDER } from '../modeler/providerPriority';
import { Messages } from '../ui/messages';
import { createAttributes } from './matches';
import { kindNameOf, lookOf } from './paletteLook';

/** The tools (hand, lasso, space, global connect and their separator) are the one group of bpmn-js entries that stays. */
const TOOLS_GROUP = 'tools';

// Where the inner start event of a new sub-process goes, as bpmn-js's own sub-process entry puts it.
const INNER_START_OFFSET = { x: 40, y: 82 };

interface PalettePlacement {
  registerProvider(priority: number, provider: object): void;
}

/** Offers the engine's kinds (the contract's `palette` entries, in its order) and keeps bpmn-js's tools. */
export class RestrictedPalette {
  static readonly $inject = ['palette', 'create', 'elementFactory'];

  constructor(
    palette: PalettePlacement,
    private readonly create: Create,
    private readonly elementFactory: ElementFactory,
  ) {
    palette.registerProvider(BELOW_STANDARD_PROVIDER, this);
  }

  getPaletteEntries(): (entries: PaletteEntries) => PaletteEntries {
    return (entries) => ({
      ...Object.fromEntries(Object.entries(entries).filter(([, entry]) => entry.group === TOOLS_GROUP)),
      ...Object.fromEntries(contract.flowElements.filter((kind) => kind.palette).map((kind) => [`create.${kind.key}`, this.entryFor(kind)])),
    });
  }

  private entryFor(kind: ElementKind): PaletteEntry {
    const look = lookOf(kind);
    const start = (event: Event): void => this.startCreating(event, kind);
    return {
      group: look.group,
      className: look.className,
      title: Messages.createEntry(kindNameOf(kind)),
      action: { dragstart: start, click: start },
    };
  }

  private startCreating(event: Event, kind: ElementKind): void {
    if (kind.type !== BpmnTypes.subProcess) {
      this.create.start(event, this.elementFactory.createShape(createAttributes(kind)));
      return;
    }
    // A sub-process without a start event is refused at deploy, so the new one comes with its own (H14).
    const innerStartKind = findKind({ type: BpmnTypes.startEvent });
    if (!innerStartKind) {
      throw new Error('The contract has no plain start event.');
    }
    const subProcess = this.elementFactory.createShape({ ...createAttributes(kind), x: 0, y: 0, isExpanded: true });
    const innerStart = this.elementFactory.createShape({ ...createAttributes(innerStartKind), ...INNER_START_OFFSET, parent: subProcess });
    this.create.start(event, [subProcess, innerStart], { hints: { autoSelect: [subProcess] } });
  }
}
