// Screenshot of the login page served by `vite preview` (no backend needed).
// Usage: npm run build && node scripts/screenshot-login.mjs [outFile]
// Uses the globally installed Playwright/Chromium (PLAYWRIGHT_BROWSERS_PATH) or the local @playwright/test.
import { spawn } from 'node:child_process';
import { createRequire } from 'node:module';
import { setTimeout as sleep } from 'node:timers/promises';

const require = createRequire(import.meta.url);
let chromium;
try { ({ chromium } = require('playwright')); } catch { ({ chromium } = await import('@playwright/test')); }

const out = process.argv[2] ?? 'login.png';
const port = Number(process.env.PREVIEW_PORT ?? 4173);
const preview = spawn(process.platform === 'win32' ? 'npx.cmd' : 'npx', ['vite', 'preview', '--port', String(port), '--strictPort'], { stdio: 'ignore' });
try {
  const url = `http://localhost:${port}/login`;
  for (let i = 0; i < 50; i++) {
    try { if ((await fetch(url)).ok) break; } catch { /* not up yet */ }
    await sleep(200);
  }
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 }, deviceScaleFactor: 1, locale: 'vi-VN' });
  await page.goto(url);
  await page.getByTestId('login-form').waitFor();
  await page.screenshot({ path: out });
  await browser.close();
  console.log(`saved ${out}`);
} finally {
  preview.kill();
}
