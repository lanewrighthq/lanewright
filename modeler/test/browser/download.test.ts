import { describe, expect, it, onTestFinished, vi } from 'vitest';
import { downloadDiagram } from '../../src/io/download';

const PROCESS_ID = 'order-42';
const XML = '<definitions/>';

// Every other test hands the page its own way to save. This one runs the default (a click on a link with a blob address),
// and lets the click through, so the browser really saves the file; what the link says is read at the moment of the click.
describe('downloadDiagram with the default trigger', () => {
  it('clicks a link that saves the content under the name of the process, and releases the address afterwards', async () => {
    const click = HTMLAnchorElement.prototype.click;
    const clicked: { href: string; download: string; content: Promise<string> }[] = [];
    const spy = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      clicked.push({ href: this.href, download: this.download, content: fetch(this.href).then((response) => response.text()) });
      click.call(this);
    });
    onTestFinished(() => spy.mockRestore());
    const revoke = vi.spyOn(URL, 'revokeObjectURL');
    onTestFinished(() => revoke.mockRestore());

    downloadDiagram(XML, PROCESS_ID);

    expect(clicked).toHaveLength(1);
    expect(clicked[0]?.download).toBe(`${PROCESS_ID}.bpmn`);
    expect(clicked[0]?.href).toMatch(/^blob:/);
    expect(await clicked[0]?.content).toBe(XML);
    expect(revoke).toHaveBeenCalledWith(clicked[0]?.href);
  });
});
