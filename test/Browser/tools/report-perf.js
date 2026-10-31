// Load-time profile of the HTML report at scale. A measuring tool, not a test: it asserts nothing.
//
//   node test/Browser/tools/report-perf.js /absolute/path/to/raun-report.html \
//     [--scenarios 300] [--runs 3] [--out dir] [--template file]
//
// The sample's scenarios are cloned (with fresh ids) until the run holds --scenarios of them, then
// rendered with the current template (or --template). Each run loads the page in headless Chromium
// and waits until it has been quiet for a second. It prints time to settled (the end of the last
// long frame or task), Chromium's script/layout/style totals, and CPU time by function, as medians
// over the runs. The CPU profiles are saved to --out for a closer look in DevTools.
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('@playwright/test');
const { repositoryRoot, readModel, readTemplate, writeReport } = require('../support/report-file');

const USAGE = 'usage: report-perf.js <raun-report.html> [--scenarios 300] [--runs 3] [--out dir] [--template file]';

function parseArguments(args) {
  const option = (name, fallback) => {
    const at = args.indexOf(`--${name}`);
    return at >= 0 ? args[at + 1] : fallback;
  };
  const source = args[0];
  if (!source || source.startsWith('--')) {
    console.error(USAGE);
    process.exit(2);
  }
  return {
    source,
    scenarioCount: Number(option('scenarios', 300)),
    runs: Number(option('runs', 3)),
    out: path.resolve(option('out', path.join(repositoryRoot, 'artifacts/report-perf'))),
    template: option('template', undefined),
  };
}

/** The sample model with its scenarios repeated until there are `count` of them. */
function scaleModel(model, count) {
  const scenarios = [];
  for (let copy = 0; scenarios.length < count; copy++) {
    for (const scenario of model.scenarios.slice(0, count - scenarios.length)) {
      const clone =
        copy === 0
          ? scenario
          : {
              ...scenario,
              scenarioId: `${scenario.scenarioId}~${copy}`,
              displayName: `${scenario.displayName} #${copy}`,
            };
      scenarios.push(clone);
    }
  }
  return { ...model, scenarios };
}

// Runs in the page before the report script: records the end of every long frame and long task.
function observeLongWork() {
  window.__perf = { lastBusy: 0, frames: 0 };
  const record = (entry) => {
    window.__perf.lastBusy = Math.max(window.__perf.lastBusy, entry.startTime + entry.duration);
    window.__perf.frames++;
  };
  for (const type of ['long-animation-frame', 'longtask']) {
    try {
      new PerformanceObserver((list) => list.getEntries().forEach(record)).observe({ type, buffered: true });
    } catch {
      // This Chromium does not know the entry type; the other one still reports.
    }
  }
}

/** Self and inclusive milliseconds per function ("name:line") in a V8 CPU profile. */
function summarizeProfile(profile) {
  const nodes = new Map(profile.nodes.map((node) => [node.id, node]));
  const parentOf = new Map();
  for (const node of profile.nodes) for (const child of node.children ?? []) parentOf.set(child, node.id);
  const nameOf = (id) => {
    const frame = nodes.get(id).callFrame;
    return (frame.functionName || '(anonymous)') + (frame.url ? `:${frame.lineNumber + 1}` : '');
  };
  const self = new Map();
  const total = new Map();
  const add = (map, name, ms) => map.set(name, (map.get(name) ?? 0) + ms);

  profile.samples.forEach((sampledId, index) => {
    const ms = (profile.timeDeltas[index + 1] ?? 0) / 1000;
    add(self, nameOf(sampledId), ms);
    // Inclusive time: each distinct function on the stack counts once per sample, however deep it recurses.
    const onStack = new Set();
    for (let id = sampledId; id !== undefined; id = parentOf.get(id)) onStack.add(nameOf(id));
    for (const name of onStack) add(total, name, ms);
  });
  return { self, total };
}

/** Polls until a full second passes with no new long frame or task. */
async function waitUntilSettled(page) {
  let lastBusy = -1;
  for (;;) {
    await page.waitForTimeout(1000);
    const busy = await page.evaluate(() => window.__perf.lastBusy);
    if (busy === lastBusy) return;
    lastBusy = busy;
  }
}

/** Loads the report once with the profiler running; returns its timings, metrics and profile summary. */
async function profileOneLoad(browser, url, profileFile) {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  await page.addInitScript(observeLongWork);
  const cdp = await page.context().newCDPSession(page);
  await cdp.send('Performance.enable');
  await cdp.send('Profiler.enable');
  await cdp.send('Profiler.setSamplingInterval', { interval: 100 });
  await cdp.send('Profiler.start');

  await page.goto(url, { waitUntil: 'load' });
  await waitUntilSettled(page);

  const { profile } = await cdp.send('Profiler.stop');
  const { metrics } = await cdp.send('Performance.getMetrics');
  const timing = await page.evaluate(() => ({
    settled: window.__perf.lastBusy,
    domContentLoaded: performance.getEntriesByType('navigation')[0].domContentLoadedEventEnd,
    cards: document.querySelectorAll('.card').length,
    elements: document.getElementsByTagName('*').length,
  }));
  fs.writeFileSync(profileFile, JSON.stringify(profile));
  await page.close();
  return {
    timing,
    metrics: Object.fromEntries(metrics.map((m) => [m.name, m.value])),
    profile: summarizeProfile(profile),
  };
}

const median = (values) => values.toSorted((a, b) => a - b)[Math.floor(values.length / 2)];
const ms = (value) => `${value.toFixed(0).padStart(6)} ms`;

function printSummary(results) {
  const pick = (read) => median(results.map(read));
  const { cards, elements } = results[0].timing;
  console.log(`report: ${cards} scenario cards, ${elements} elements, ${results.length} runs (medians)`);
  console.log(`  time to settled      ${ms(pick((r) => Math.max(r.timing.settled, r.timing.domContentLoaded)))}`);
  console.log(`  DOMContentLoaded     ${ms(pick((r) => r.timing.domContentLoaded))}`);
  console.log(`  script               ${ms(pick((r) => r.metrics.ScriptDuration * 1000))}`);
  const layouts = pick((r) => r.metrics.LayoutCount);
  console.log(`  layout               ${ms(pick((r) => r.metrics.LayoutDuration * 1000))}  (${layouts} layouts)`);
  const recalcs = pick((r) => r.metrics.RecalcStyleCount);
  console.log(`  style recalc         ${ms(pick((r) => r.metrics.RecalcStyleDuration * 1000))}  (${recalcs} recalcs)`);

  const names = new Set(results.flatMap((r) => [...r.profile.total.keys()]));
  const rows = [...names].map((name) => ({
    name,
    total: pick((r) => r.profile.total.get(name) ?? 0),
    self: pick((r) => r.profile.self.get(name) ?? 0),
  }));
  const isRealFunction = (name) => !/^\((root|idle|program)\)/.test(name);
  console.log('  inclusive time by function (top 15):');
  for (const row of rows
    .filter((r) => isRealFunction(r.name))
    .toSorted((a, b) => b.total - a.total)
    .slice(0, 15)) {
    console.log(`    ${ms(row.total)}  ${row.name}`);
  }
  console.log('  self time by function (top 10):');
  for (const row of rows.toSorted((a, b) => b.self - a.self).slice(0, 10))
    console.log(`    ${ms(row.self)}  ${row.name}`);
}

async function main() {
  const options = parseArguments(process.argv.slice(2));
  fs.mkdirSync(options.out, { recursive: true });
  const model = scaleModel(readModel(options.source), options.scenarioCount);
  const reportFile = path.join(options.out, `report-${options.scenarioCount}.html`);
  const url = writeReport(reportFile, model, readTemplate(options.template));

  const browser = await chromium.launch({
    headless: true,
    executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE || undefined,
  });
  const results = [];
  try {
    for (let run = 0; run < options.runs; run++) {
      results.push(await profileOneLoad(browser, url, path.join(options.out, `profile-${run}.cpuprofile`)));
    }
  } finally {
    await browser.close();
  }
  printSummary(results);
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
