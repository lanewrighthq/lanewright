import { provide } from '../modeler/provide';
import { RestrictedContextPad } from './RestrictedContextPad';
import { RestrictedPalette } from './RestrictedPalette';
import { RestrictedPopupMenu } from './RestrictedPopupMenu';
import { SupportRules } from './SupportRules';

/** Limits the palette, the context pad, the "change element" menu and the modeling rules to what the engine runs. */
export const RestrictModule: ModuleDeclaration = {
  __init__: ['restrictedPalette', 'restrictedContextPad', 'restrictedPopupMenu', 'supportRules'],
  restrictedPalette: provide(RestrictedPalette),
  restrictedContextPad: provide(RestrictedContextPad),
  restrictedPopupMenu: provide(RestrictedPopupMenu),
  supportRules: provide(SupportRules),
};
