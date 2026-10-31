# Report JavaScript tests

Tests for the self-contained HTML report (`src/Raun/Reporting/Html/report-template.html`). The tools
here are for development only; the shipped report has no JavaScript dependencies.

| Folder     | What                                                                                                  | Runs with                           |
| ---------- | ----------------------------------------------------------------------------------------------------- | ----------------------------------- |
| `specs/`   | Browser tests: the real report in headless Chromium, filled with the AppointmentTests sample's data   | `npm test` (Playwright Test)        |
| `unit/`    | Unit tests: slices of the template's script run in Node against a small fake DOM                      | `npm run test:unit` (`node --test`) |
| `support/` | Shared pieces of the browser tests: fixtures, report page objects, layout measuring, fixture builders |                                     |
| `tools/`   | `report-perf.js`, a load-time profiler; it measures, it does not assert                               | `node tools/report-perf.js`         |

## How a browser test gets its report

The tests never run Raun. The AppointmentTests sample produces a report once; `support/report-file.js`
takes the model JSON out of it and writes it into the report template **in this checkout**. So a run
always checks the current template against real sample results. Tests that need a case the sample
does not have (a failure, a crowded scenario) copy the sample model, change it, and say so in the
fixture builder's comment; they never change the sample's own results.

Each test opens its own report page, so tests do not depend on one another and can run in any order.
An uncaught error in the page fails the test. Nothing is retried: a flaky check fails the run.

## Running

Once, in this folder:

    npm ci
    npx playwright install chromium

Produce the sample report (from the repository root):

    dotnet run --project samples/AppointmentTests/AppointmentTests.csproj -- --report-html --results-directory "$PWD/artifacts/matrix-sample"

Then, in this folder:

    RAUN_SAMPLE_REPORT=../../artifacts/matrix-sample/raun-report.html npm test
    npm run test:unit
    npm run lint

`npx playwright test specs/scenario-tags.spec.js` runs one file; `--grep "phone"` runs the tests whose
name matches. Screenshots, the rendered pages and traces of failed tests land in
`artifacts/browser-tests`; `npx playwright show-report ../../artifacts/browser-report` opens the run's report.

Environment:

- `RAUN_SAMPLE_REPORT` (required for `npm test`): the sample's `raun-report.html`.
- `RAUN_REPORT_TEMPLATE`: use another template instead of the one in `src/`. To check that a test
  can fail, break a copy of the template and point this at it.
- `PLAYWRIGHT_CHROMIUM_EXECUTABLE`: use an existing Chromium instead of Playwright's download.

## Profiling load time

    node tools/report-perf.js /absolute/path/to/raun-report.html --scenarios 300 --runs 3

Clones the sample's scenarios to the requested count, renders them with the current template (or
`--template`), and prints time to settled, Chromium's script, layout and style totals, and CPU time
by function (medians over the runs). CPU profiles land in `--out` (default `artifacts/report-perf`)
for a closer look in DevTools.

## Writing tests here

`npm run lint` runs in CI. Prettier owns the layout. ESLint limits function length (60 lines),
statements (25), nesting depth (3) and complexity (10). When a test grows past that, name its
parts as helpers or page objects in `support/` instead of silencing the rule. Name each test as a
sentence about the behaviour it checks. Keep comments about _why_ a layout rule exists next to the
check that guards it.
