import { fileURLToPath } from 'node:url';
import { playwright } from '@vitest/browser-playwright';
import { defineConfig } from 'vitest/config';

// Locally the tests drive the installed Microsoft Edge (no browser download). An empty value, or the
// sentinel below, selects Playwright's own Chromium (a CI agent after `npx playwright install chromium`).
const DEFAULT_CHANNEL = 'msedge';
const OWN_CHROMIUM = 'chromium-default';

function browserChannel(): string | undefined {
  const requested = process.env.PLAYWRIGHT_CHANNEL ?? DEFAULT_CHANNEL;
  return requested === '' || requested === OWN_CHROMIUM ? undefined : requested;
}

const repositoryRoot = fileURLToPath(new URL('..', import.meta.url));
const channel = browserChannel();

export default defineConfig({
  test: {
    projects: [
      {
        test: {
          name: 'unit',
          environment: 'node',
          include: ['test/unit/**/*.test.ts'],
        },
      },
      {
        // Real browser: bpmn-js needs SVG layout (getBBox, transforms) that jsdom lacks.
        server: { fs: { allow: [repositoryRoot] } },
        // Listed so Vite does not find them while a test runs and reload the page under it.
        optimizeDeps: { include: ['bpmn-js/lib/features/replace/ReplaceOptions', 'diagram-js/lib/features/rules/RuleProvider', 'diagram-js/lib/util/ModelUtil'] },
        test: {
          name: 'browser',
          include: ['test/browser/**/*.test.ts'],
          browser: {
            enabled: true,
            headless: true,
            provider: playwright({ launchOptions: channel ? { channel } : {} }),
            instances: [{ browser: 'chromium' }],
          },
        },
      },
    ],
  },
});
