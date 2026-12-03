/**
 * bpmn-js registers its palette, context pad, popup menu and properties providers at the default priority,
 * 1000, and diagram-js runs a higher priority first. A provider at this one runs after them, so its updater
 * sees what they made.
 */
export const BELOW_STANDARD_PROVIDER = 500;

/** Rules are asked from the highest priority down, and the first answer wins; bpmn-js's own sit at 1000. */
export const ABOVE_STANDARD_RULES = 1500;
