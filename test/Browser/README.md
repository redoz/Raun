# Report JavaScript tests

Tests for the self-contained HTML report. The tools here are for development only; the shipped report
has no JavaScript dependencies, and building Raun needs none of this.

The report's markup and CSS are in `src/Raun/Reporting/Html/report-template.html`. Its script is in the
`script` folder beside it: plain files that share one scope, joined in the order the template lists them.
All of them only declare functions and constants, except the last, `start.js`, which builds the page. A new
file needs its own `/*__RAUN_SCRIPT__ name.js */` line in the template.

| Folder     | What                                                                                                  | Runs with                           |
| ---------- | ----------------------------------------------------------------------------------------------------- | ----------------------------------- |
| `specs/`   | Browser tests: the real report in headless Chromium, filled with the AppointmentTests sample's data   | `npm test` (Playwright Test)        |
| `unit/`    | Unit tests (`*.test.ts`): the report's script files run in Node against a small fake DOM              | `npm run test:unit` (`node --test`) |
| `support/` | Shared pieces of the browser tests: fixtures, report page objects, layout measuring, fixture builders |                                     |
| `tools/`   | `report-perf.ts`, a load-time profiler; it measures, it does not assert                               | `node tools/report-perf.ts`         |

## How a browser test gets its report

The tests never run Raun. The AppointmentTests sample produces a report once; `support/report-file.ts`
takes the model JSON out of it and writes it into the report template **in this checkout**. So a run
always checks the current template against real sample results. Tests that need a case the sample
does not have (a failure, a crowded scenario) copy the sample model, change it, and say so in the
fixture builder's comment; they never change the sample's own results.

The model JSON is typed by `support/report-model.ts`, written by hand to mirror the C# report model.
`specs/report-model.spec.ts` keeps it honest: it reads the interfaces from that file with the
TypeScript compiler API and checks them against every object in the sample's model, so a field added
to, removed from or renamed in C# fails a test instead of drifting silently. When it fails, change
`report-model.ts` (and the table in the spec, for a new type) to match the C# model.

Each test opens its own report page, so tests do not depend on one another and can run in any order.
An uncaught error in the page fails the test. Nothing is retried: a flaky check fails the run.

## Running

Once, in this folder:

    npm ci
    npx playwright install chromium

Produce the sample report (from the repository root):

    dotnet run --project samples/AppointmentTests/AppointmentTests.csproj -- --report-html --results-directory "$PWD/artifacts/matrix-sample"

Then, in this folder:

    RAUN_SAMPLE_REPORT=../../artifacts/matrix-sample/AppointmentTests_net10.0.html npm test
    npm run test:unit
    npm run lint

`npx playwright test specs/scenario-tags.spec.ts` runs one file; `--grep "phone"` runs the tests whose
name matches. Screenshots, the rendered pages and traces of failed tests land in
`artifacts/browser-tests`; `npx playwright show-report ../../artifacts/browser-report` opens the run's report.

Environment:

- `RAUN_SAMPLE_REPORT`: the AppointmentTests HTML report for the regular browser suite.
- `RAUN_ASPIRE_REPORT`: selects the Aspire statement-coverage suite instead. Point it at the
  trace report produced with `--coverage` and run `npm test`. For a statements-only report
  (including the container run), use `npm test -- --grep-invert 'classified paths'`.
- `RAUN_REPORT_TEMPLATE`: use another template instead of the one in `src/`, to check that a test can
  fail. See below.
- `PLAYWRIGHT_CHROMIUM_EXECUTABLE`: use an existing Chromium instead of Playwright's download.

## Breaking a copy to see a test fail

Copy the template, and break the CSS or markup there. To break the script, also copy the file you want to
break into a `script` folder next to your template; every other file still comes from `src/`:

    mkdir -p /tmp/broken/script
    cp ../../src/Raun/Reporting/Html/report-template.html /tmp/broken/
    cp ../../src/Raun/Reporting/Html/script/matrix.js /tmp/broken/script/
    # break /tmp/broken/script/matrix.js, then:
    RAUN_REPORT_TEMPLATE=/tmp/broken/report-template.html npx playwright test specs/resource-matrix-layout.spec.ts

## Profiling load time

    node tools/report-perf.ts /absolute/path/to/AppointmentTests_net10.0.html --scenarios 300 --runs 3

Clones the sample's scenarios to the requested count, renders them with the current template (or
`--template`), and prints time to settled, Chromium's script, layout and style totals, and CPU time
by function (medians over the runs). CPU profiles land in `--out` (default `artifacts/report-perf`)
for a closer look in DevTools.

## Writing tests here

These tests are only worth having if a pass means the report works. So:

- **No branching around assertions.** A test knows what the page should show; it does not `if` its
  way past a check, and a loop over measured elements first asserts there are some.
- **Wait for conditions, not time.** Use web-first assertions (`await expect(locator)...`) or
  `expect.poll`. A fixed wait is allowed only where the delay is what the test measures, with a
  comment saying so.
- **Measure in helpers, judge in tests.** A measuring helper returns numbers; the tolerance and the
  verdict are in the test, where a reader sees them.
- **Keep a helper next to its only user.** A helper one spec uses lives at the bottom of that spec.
  `support/` holds what two or more specs share.
- **Show that a new check can fail.** Break a copy of the template, point `RAUN_REPORT_TEMPLATE` at
  it, and watch the check fail before trusting it.

`npm run lint` runs in CI and enforces most of this. It also checks the report's own script, with TypeScript
(`tsconfig.report.json`) and ESLint (`eslint.report.config.js`), but not its layout or function size. Prettier owns the layout. ESLint limits function
length (60 lines), statements (25), nesting depth (3) and complexity (10), and its Playwright rules
reject conditionals in tests, unawaited assertions, fixed waits, and skipped or focused tests. When a
test grows past a limit, name its parts as helpers instead of silencing the rule. Name each test as a
sentence about the behaviour it checks, and keep comments about _why_ a layout rule exists next to
the check that guards it.
