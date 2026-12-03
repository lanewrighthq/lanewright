/** The extension of a diagram file the page saves. */
export const DIAGRAM_EXTENSION = '.bpmn';
/** What a diagram file is sent and saved as. */
export const DIAGRAM_MEDIA_TYPE = 'application/xml';
const FALLBACK_NAME = 'diagram';
const SAFE_NAME_CHARACTER = /[^A-Za-z0-9._-]/g;
const REPLACEMENT = '_';

/** Hands the browser one file to save: the address of its content and the name to save it under. */
export type SaveTrigger = (url: string, fileName: string) => void;

/** The file name for a process: its id with every character outside `A-Z a-z 0-9 . _ -` replaced, then `.bpmn`. */
export function fileNameFor(processId: string | undefined): string {
  const safe = (processId ?? '').replace(SAFE_NAME_CHARACTER, REPLACEMENT);
  return `${safe === '' ? FALLBACK_NAME : safe}${DIAGRAM_EXTENSION}`;
}

const clickLink: SaveTrigger = (url, fileName) => {
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
};

/** Saves the diagram as a file named after its process; the address of the content is released again at once. */
export function downloadDiagram(xml: string, processId: string | undefined, trigger: SaveTrigger = clickLink): void {
  const url = URL.createObjectURL(new Blob([xml], { type: DIAGRAM_MEDIA_TYPE }));
  try {
    trigger(url, fileNameFor(processId));
  } finally {
    URL.revokeObjectURL(url);
  }
}
