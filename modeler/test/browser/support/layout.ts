/** The positions and sizes the drawings and the hand-written diagrams share, so the same call always saves the same XML (H5). */
export const Layout = {
  firstX: 100,
  stepX: 150,
  rowY: 100,
  secondRowY: 300,
  nodeWidth: 100,
  nodeHeight: 80,
  subProcessSize: { width: 350, height: 200 },
  /** How far the start and end of a sub-process sit from its middle. */
  innerOffset: 100,
  /** How far two inner events of a sub-process sit above and below its row. */
  innerSpread: 50,
} as const;

/** The x of the first, middle and last of three columns a step apart. */
export const columnsOf = (step: number): readonly [number, number, number] => [Layout.firstX, Layout.firstX + step, Layout.firstX + 2 * step];
