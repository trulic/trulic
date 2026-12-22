import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { pathToFileURL } from 'node:url';
import { chromium } from 'playwright';

async function rendererBytes(browser) {
  const session = await browser.newBrowserCDPSession();
  const { processInfo } = await session.send('SystemInfo.getProcessInfo');
  const ids = processInfo.filter(p => p.type === 'renderer').map(p => p.id);
  assert.ok(ids.length);
  const output = execFileSync('ps', ['-o', 'rss=', '-p', ids.join(',')], { encoding: 'utf8' });
  const values = output.trim().split(/\s+/).map(Number);
  assert.equal(values.length, ids.length);
  assert.ok(values.every(n => n > 0));
  return values.reduce((a, b) => a + b) * 1024;
}

// Run in the document so the timings exclude automation round trips.
async function findRule(query) {
  const frame = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  const input = document.getElementById('filter');
  input.focus();
  const start = performance.now();
  input.value = query;
  input.dispatchEvent(new Event('input', { bubbles: true }));
  await frame();
  const results = performance.now();
  const link = document.querySelector('#matches a');
  const target = link && document.getElementById(link.hash.slice(1));
  if (target?.dataset.name !== query.toLowerCase() || !link.getClientRects().length)
    throw Error('Expected the requested rule as the first visible result');
  const changed = new Promise((resolve, reject) => {
    const timeout = setTimeout(() => reject(Error('Result did not navigate')), 30000);
    window.addEventListener('hashchange', () => {
      clearTimeout(timeout);
      resolve();
    }, { once: true });
  });
  link.click();
  await changed;
  await frame();
  const end = performance.now();
  const box = target.querySelector('.rule-name').getBoundingClientRect();
  if (document.activeElement !== target || box.top >= innerHeight || box.bottom <= 0)
    throw Error('Expected focus and a visible rule heading');
  return {
    modules: document.querySelectorAll('.page.module').length,
    rules: document.querySelectorAll('.decl[data-name^="allowance"]').length,
    rows: document.querySelectorAll('.decl a[data-result]').length,
    ready: Math.round(window.readyMs),
    results: Math.round(results - start),
    find: Math.round(end - start),
  };
}

export async function measure(path, query) {
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, offline: true });
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await page.addInitScript(() => {
      window.addEventListener('DOMContentLoaded', () => {
        requestAnimationFrame(() => requestAnimationFrame(() => {
          if (document.getElementById('filter')?.getBoundingClientRect().width) window.readyMs = performance.now();
        }));
      });
    });
    await page.goto(pathToFileURL(path).href, { timeout: 90000 });
    await page.waitForFunction(() => window.readyMs);
    const session = await page.context().newCDPSession(page);
    await session.send('HeapProfiler.collectGarbage');
    const rss = await rendererBytes(browser);
    const { usedSize } = await session.send('Runtime.getHeapUsage');
    const task = await page.evaluate(findRule, query);
    assert.deepEqual(errors, []);
    return { chromium: browser.version(), ...task, rss, heap: usedSize };
  } finally {
    await browser.close();
  }
}
