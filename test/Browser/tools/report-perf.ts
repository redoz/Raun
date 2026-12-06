// Load-time profile of the HTML report at scale. A measuring tool, not a test: it asserts nothing.
//
//   node test/Browser/tools/report-perf.ts /absolute/path/to/raun-report.html \
//     [--scenarios 300] [--runs 3] [--out dir] [--template file]
//
// The sample's scenarios are cloned (with fresh ids) until the run holds --scenarios of them, then
// rendered with the current template (or --template). Each run loads the page in headless Chromium
// and waits until it has been quiet for a second. It prints time to settled (the end of the last
// long frame or task), Chromium's script/layout/style totals, and CPU time by function, as medians
// over the runs. The CPU profiles are saved to --out for a closer look in DevTools.
import fs from 'node:fs';
import path from 'node:path';
import { chromium, type Browser, type Page } from '@playwright/test';
import { readModel, readTemplate, writeReport } from '../support/report-file.ts';
import { repositoryRoot } from '../support/report-template.ts';
import type { ReportModel, ReportScenario } from '../support/report-model.ts';

const USAGE = 'usage: report-perf.ts <raun-report.html> [--scenarios 300] [--runs 3] [--out dir] [--template file]';

interface Options {
  source: string;
  scenarioCount: number;
  runs: number;
  out: string;
  template: string | undefined;
}

function parseArguments(args: string[]): Options {
  const option = (name: string): string | undefined => {
    const at = args.indexOf(`--${name}`);
    return at >= 0 ? args[at + 1] : undefined;
  };
  const source = args[0];
  if (!source || source.startsWith('--')) {
    console.error(USAGE);
    process.exit(2);
  }
  return {
    source,
    scenarioCount: Number(option('scenarios') ?? 300),
    runs: Number(option('runs') ?? 3),
    out: path.resolve(option('out') ?? path.join(repositoryRoot, 'artifacts/report-perf')),
    template: option('template'),
  };
}

/** The sample model with its scenarios repeated until there are `count` of them. */
function scaleModel(model: ReportModel, count: number): ReportModel {
  const scenarios: ReportScenario[] = [];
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

/** What the page records about long frames and tasks, on `window.__perf`. */
interface LongWork {
  lastBusy: number;
  frames: number;
}

declare global {
  interface Window {
    /** Set in the profiled page by observeLongWork, before the report script runs. */
    __perf: LongWork;
  }
}

// Runs in the page before the report script: records the end of every long frame and long task.
function observeLongWork(): void {
  window.__perf = { lastBusy: 0, frames: 0 };
  const record = (entry: PerformanceEntry): void => {
    window.__perf.lastBusy = Math.max(window.__perf.lastBusy, entry.startTime + entry.duration);
    window.__perf.frames++;
  };
  for (const type of ['long-animation-frame', 'longtask']) {
    try {
      new PerformanceObserver((list) => {
        list.getEntries().forEach(record);
      }).observe({ type, buffered: true });
    } catch {
      // This Chromium does not know the entry type; the other one still reports.
    }
  }
}

/** The parts of a V8 CPU profile (Chrome DevTools Protocol `Profiler.Profile`) this tool reads. */
interface CpuProfile {
  nodes: { id: number; callFrame: { functionName: string; url: string; lineNumber: number }; children?: number[] }[];
  samples?: number[];
  timeDeltas?: number[];
}

interface ProfileSummary {
  self: Map<string, number>;
  total: Map<string, number>;
}

/** Self and inclusive milliseconds per function ("name:line") in a V8 CPU profile. */
function summarizeProfile(profile: CpuProfile): ProfileSummary {
  const nodes = new Map(profile.nodes.map((node) => [node.id, node]));
  const parentOf = new Map<number, number>();
  for (const node of profile.nodes) for (const child of node.children ?? []) parentOf.set(child, node.id);
  const nameOf = (id: number): string => {
    const frame = nodes.get(id)?.callFrame;
    if (!frame) throw new Error(`The CPU profile has no node ${id}.`);
    return (frame.functionName || '(anonymous)') + (frame.url ? `:${frame.lineNumber + 1}` : '');
  };
  const self = new Map<string, number>();
  const total = new Map<string, number>();
  const add = (map: Map<string, number>, name: string, ms: number): void => {
    map.set(name, (map.get(name) ?? 0) + ms);
  };

  const timeDeltas = profile.timeDeltas ?? [];
  (profile.samples ?? []).forEach((sampledId, index) => {
    const ms = (timeDeltas[index + 1] ?? 0) / 1000;
    add(self, nameOf(sampledId), ms);
    // Inclusive time: each distinct function on the stack counts once per sample, however deep it recurses.
    const onStack = new Set<string>();
    for (let id: number | undefined = sampledId; id !== undefined; id = parentOf.get(id)) onStack.add(nameOf(id));
    for (const name of onStack) add(total, name, ms);
  });
  return { self, total };
}

/** Polls until a full second passes with no new long frame or task. */
async function waitUntilSettled(page: Page): Promise<void> {
  let lastBusy = -1;
  for (;;) {
    // A fixed wait on purpose: a quiet second is what "settled" means here.
    await page.waitForTimeout(1000);
    const busy = await page.evaluate(() => window.__perf.lastBusy);
    if (busy === lastBusy) return;
    lastBusy = busy;
  }
}

interface LoadTiming {
  settled: number;
  domContentLoaded: number;
  cards: number;
  elements: number;
}

interface LoadResult {
  timing: LoadTiming;
  metrics: Record<string, number>;
  profile: ProfileSummary;
}

/** Loads the report once with the profiler running; returns its timings, metrics and profile summary. */
async function profileOneLoad(browser: Browser, url: string, profileFile: string): Promise<LoadResult> {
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
  const timing = await page.evaluate((): LoadTiming => {
    const navigationTiming = (): PerformanceNavigationTiming => {
      const [navigation] = performance.getEntriesByType('navigation');
      if (!(navigation instanceof PerformanceNavigationTiming)) throw new Error('The page has no navigation timing.');
      return navigation;
    };
    return {
      settled: window.__perf.lastBusy,
      domContentLoaded: navigationTiming().domContentLoadedEventEnd,
      cards: document.querySelectorAll('.card').length,
      elements: document.getElementsByTagName('*').length,
    };
  });
  fs.writeFileSync(profileFile, JSON.stringify(profile));
  await page.close();
  return {
    timing,
    metrics: Object.fromEntries(metrics.map((metric) => [metric.name, metric.value])),
    profile: summarizeProfile(profile),
  };
}

const median = (values: number[]): number => values.toSorted((a, b) => a - b)[Math.floor(values.length / 2)] ?? NaN;
const ms = (value: number): string => `${value.toFixed(0).padStart(6)} ms`;

/** A Chromium performance metric of one load (seconds or counts); 0 when Chromium did not report it. */
const metric = (result: LoadResult, name: string): number => result.metrics[name] ?? 0;

function printTimings(results: LoadResult[]): void {
  const pick = (read: (result: LoadResult) => number): number => median(results.map(read));
  const { cards, elements } = results[0].timing;
  console.log(`report: ${cards} scenario cards, ${elements} elements, ${results.length} runs (medians)`);
  console.log(`  time to settled      ${ms(pick((r) => Math.max(r.timing.settled, r.timing.domContentLoaded)))}`);
  console.log(`  DOMContentLoaded     ${ms(pick((r) => r.timing.domContentLoaded))}`);
  console.log(`  script               ${ms(pick((r) => metric(r, 'ScriptDuration') * 1000))}`);
  const layouts = pick((r) => metric(r, 'LayoutCount'));
  console.log(`  layout               ${ms(pick((r) => metric(r, 'LayoutDuration') * 1000))}  (${layouts} layouts)`);
  const recalcs = pick((r) => metric(r, 'RecalcStyleCount'));
  console.log(
    `  style recalc         ${ms(pick((r) => metric(r, 'RecalcStyleDuration') * 1000))}  (${recalcs} recalcs)`,
  );
}

function printFunctions(results: LoadResult[]): void {
  const pick = (read: (result: LoadResult) => number): number => median(results.map(read));
  const names = new Set(results.flatMap((r) => [...r.profile.total.keys()]));
  const rows = [...names].map((name) => ({
    name,
    total: pick((r) => r.profile.total.get(name) ?? 0),
    self: pick((r) => r.profile.self.get(name) ?? 0),
  }));
  const isRealFunction = (name: string): boolean => !/^\((root|idle|program)\)/.test(name);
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

async function main(): Promise<void> {
  const options = parseArguments(process.argv.slice(2));
  fs.mkdirSync(options.out, { recursive: true });
  const model = scaleModel(readModel(options.source), options.scenarioCount);
  const reportFile = path.join(options.out, `report-${options.scenarioCount}.html`);
  const url = writeReport(reportFile, model, readTemplate(options.template));

  const browser = await chromium.launch({
    headless: true,
    // Unset or empty: Playwright's own Chromium.
    executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE ? process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE : undefined,
  });
  const results: LoadResult[] = [];
  try {
    for (let run = 0; run < options.runs; run++) {
      results.push(await profileOneLoad(browser, url, path.join(options.out, `profile-${run}.cpuprofile`)));
    }
  } finally {
    await browser.close();
  }
  printTimings(results);
  printFunctions(results);
}

main().catch((error: unknown) => {
  console.error(error);
  process.exit(1);
});
