// scripts/verify/ui-walkthrough.mjs
//
// Read-only UI walkthrough of the Angular SPA with Playwright: the behaviour unit tests cannot show
// (PrimeNG overlays, leave guard, layout at phone width). It opens and cancels, never saves or
// deletes. Each step is a check; screenshots go to OUT_DIR. Exit code 1 when a check fails, a
// request fails or the page logs a console error.
//
// Checks, at desktop (1280) and phone (390) width:
//   - the patient list renders rows, the status filter works, the page does not scroll sideways
//   - a patient name opens the detail; Delete asks first and Cancel keeps the patient
//   - the user menu opens with Logout
//   - create patient: an empty submit shows the field errors; leaving with input asks, "Stay" stays
//
// The SPA needs the login cookie. Save it once with the BFF login script, then run the walkthrough:
//   $env:PLAYWRIGHT_MODULE = "$env:LOCALAPPDATA\npm-cache\_npx\<hash>\node_modules\playwright\index.mjs"
//   $env:BASE_URL = "https://localhost:7001"; $env:STATE_OUT = "$env:TEMP\ddd-state.json"
//   node scripts/verify/bff-login-create-patient.mjs
//   $env:STATE = "$env:TEMP\ddd-state.json"
//   node scripts/verify/ui-walkthrough.mjs
//
// Env:
//   STATE              storageState JSON with the login cookie (required)
//   APP                SPA url (default https://localhost:7003; slot N: 7003 + 100*(N-1))
//   OUT_DIR            screenshot folder (default <temp>/ddd-ui-walkthrough-<timestamp>; they show real names)
//   HEADED             "1" to watch it
//   CHANNEL            browser channel (default "chrome", the installed Chrome; "" for Playwright's Chromium)
//   PLAYWRIGHT_MODULE  abs path / file URL to the playwright package if it is not installed locally

import { mkdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { isAbsolute, join } from 'node:path';
import { pathToFileURL } from 'node:url';

const pwSpec = process.env.PLAYWRIGHT_MODULE
  ? (isAbsolute(process.env.PLAYWRIGHT_MODULE) ? pathToFileURL(process.env.PLAYWRIGHT_MODULE).href : process.env.PLAYWRIGHT_MODULE)
  : 'playwright';
const pwMod = await import(pwSpec);
const chromium = pwMod.chromium ?? pwMod.default?.chromium;
if (!chromium) throw new Error('could not load Playwright chromium from ' + pwSpec);

const STATE = process.env.STATE;
if (!STATE) throw new Error('STATE is required: save the login cookie with bff-login-create-patient.mjs (STATE_OUT) first');
const APP = process.env.APP ?? 'https://localhost:7003';
// Screenshots show real names: default to the temp folder, outside the repo.
// A folder per run, so parallel runs (worktree slots) do not overwrite each other's screenshots.
const OUT_DIR = process.env.OUT_DIR ?? join(tmpdir(), `ddd-ui-walkthrough-${new Date().toISOString().replace(/[:.]/g, '-')}`);
const HEADED = process.env.HEADED === '1';
const CHANNEL = process.env.CHANNEL ?? 'chrome';
mkdirSync(OUT_DIR, { recursive: true });

const failures = [];
const browser = await chromium.launch({ headless: !HEADED, slowMo: HEADED ? 200 : 0, ...(CHANNEL ? { channel: CHANNEL } : {}) });

async function walk(name, viewport) {
  const context = await browser.newContext({ storageState: STATE, ignoreHTTPSErrors: true, viewport });
  const page = await context.newPage();
  page.on('console', (m) => m.type() === 'error' && failures.push(`[${name}] console error: ${m.text()}`));
  page.on('pageerror', (e) => failures.push(`[${name}] page error: ${e.message}`));
  page.on('response', (r) => r.status() >= 400 && failures.push(`[${name}] HTTP ${r.status()} ${r.url()}`));

  const check = (ok, what) => {
    console.log(`${ok ? 'ok  ' : 'FAIL'} [${name}] ${what}`);
    if (!ok) failures.push(`[${name}] ${what}`);
  };
  const shot = async (step) => {
    await page.waitForTimeout(400);
    await page.screenshot({ path: `${OUT_DIR}/${name}-${step}.png`, fullPage: true });
  };
  /** Waits up to 3 s for the locator to show (rendering is async), instead of reading it once. */
  const shows = (locator) => locator.waitFor({ state: 'visible', timeout: 3000 }).then(() => true, () => false);
  const noSidewaysScroll = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);

  // List and filter.
  await page.goto(`${APP}/patients`, { waitUntil: 'networkidle' });
  check(page.url().includes('/patients'), 'the login cookie is accepted (no redirect to login)');
  check(await shows(page.locator('p-table tbody tr').first()), 'the patient list shows rows');
  check(await noSidewaysScroll(), 'the list page does not scroll sideways');
  await shot('01-list');
  await page.locator('p-select').first().click();
  // Wait and click together, so a failing click cannot leave the wait as an unhandled rejection.
  await Promise.all([
    page.waitForResponse((r) => r.url().includes('/api/patients?status=Suspended')),
    page.getByRole('option', { name: 'Suspended' }).click(),
  ]);
  await page.waitForTimeout(300);
  const tags = await page.locator('p-table tbody p-tag').allInnerTexts();
  // Not vacuous on an empty result: then the table must say so.
  const filterOk = tags.length > 0 ? tags.every((t) => t.trim() === 'Suspended') : await shows(page.getByText('No patients found.'));
  check(filterOk, 'the status filter shows only Suspended patients (or the empty message)');
  await shot('02-filter');
  await page.locator('p-select').first().click();
  await Promise.all([
    page.waitForResponse((r) => r.url().endsWith('/api/patients')),
    page.getByRole('option', { name: 'All' }).click(),
  ]);

  // Detail and delete confirmation.
  await page.locator('p-table tbody tr a').first().click();
  check(await shows(page.getByText('Back to patients')), 'a patient name opens the detail page');
  await page.waitForLoadState('networkidle');
  await shot('03-detail');
  // The seeded admin may delete; a missing button is a failure, not a skipped check.
  const del = page.getByRole('button', { name: 'Delete' });
  check(await shows(del), 'the detail page offers Delete to an admin');
  const detailUrl = page.url();
  await del.click();
  check(await shows(page.getByText('Delete patient')), 'Delete asks for confirmation');
  await shot('04-delete-confirm');
  await page.getByRole('button', { name: 'Cancel' }).click();
  await page.waitForTimeout(400);
  check(page.url() === detailUrl, 'Cancel keeps the patient');

  // User menu.
  // Desktop names the button after the user, the phone shows only the icon (aria-label "User menu").
  await page.locator('header p-button button').last().click();
  check(await shows(page.getByText('Logout')), 'the user menu opens with Logout');
  await shot('05-user-menu');
  await page.keyboard.press('Escape');

  // Create: field errors and the leave guard.
  await page.goto(`${APP}/patients/create`, { waitUntil: 'networkidle' });
  await page.getByRole('button', { name: 'Create' }).click();
  check(await shows(page.getByText('First name is required')), 'an empty submit shows the field errors');
  await shot('06-create-errors');
  await page.locator('#firstName').fill('Walkthrough');
  await page.getByText('Back to patients').click();
  check(await shows(page.getByText('Unsaved changes')), 'leaving the create form with input asks');
  await shot('07-leave-guard');
  await page.getByRole('button', { name: 'Stay' }).click();
  await page.waitForTimeout(400);
  check(page.url().includes('/patients/create'), '"Stay" stays on the create form');

  await context.close();
}

// A step that throws (a selector timing out) is a failure of that walk; the other walk and the summary still run.
for (const [name, viewport] of [['desktop', { width: 1280, height: 900 }], ['phone', { width: 390, height: 844 }]]) {
  try {
    await walk(name, viewport);
  } catch (error) {
    failures.push(`[${name}] step failed: ${error instanceof Error ? error.message.split('\n')[0] : error}`);
  }
}
await browser.close();

console.log(failures.length ? `\n${failures.length} problem(s):\n${failures.join('\n')}` : `\nall checks passed; screenshots in ${OUT_DIR}`);
process.exit(failures.length ? 1 : 0);
