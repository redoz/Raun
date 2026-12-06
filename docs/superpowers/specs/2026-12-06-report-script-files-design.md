# The report's script as source files

The HTML report's script was 2,200 lines inside `report-template.html`, the most-changed source file. No
tool read it: no lint, no check for undefined names, no editor support inside the page. Unit tests cut it
up at text markers, so renaming a function next to a cut broke tests that had nothing to do with it.

## Design

The script lives in `src/Raun/Reporting/Html/script/*.js`, split by responsibility. The template keeps the
markup, the CSS and the order, one `/*__RAUN_SCRIPT__ name.js */` line per file.

- **Joining.** The files are embedded resources next to the template. `HtmlReportTemplate` puts each one in
  place of its line the first time a process writes a report, then computes the hash for the page's
  Content-Security-Policy. `test/Browser/support/report-template.ts` joins the same way for the tests. The
  compiler already rebuilds when an embedded resource changes, so incremental builds need nothing extra,
  and `dotnet build` needs no JavaScript tool.
- **Plain scripts, one scope.** The files are not modules. Joined they are one classic script, as before.
  Files declare; only `start.js`, the last one, does anything when it loads. So a unit test loads the whole
  files it needs.
- **Checks.** TypeScript reads all files as one program (`checkJs`, not strict): an undefined name or one
  declared twice is an error. ESLint reads each file, told which names the other files declare and which of
  its own they use, so a top-level function nobody calls is an error too. The size limits for tests do not
  apply; the code predates them.
- **Layout.** Prettier does not format these files. It would rewrite every line and bury the move.

## Alternatives

- **ES modules and a bundler.** Explicit imports are the better way to write this code, but esbuild or
  Rollup would become a requirement for `dotnet build`, or its output would have to be committed.
- **ES modules, with imports and exports stripped while joining.** That is a small bundler of our own. It
  only works for the import styles it knows, and two files with the same private name would still clash.
- **Joining in MSBuild.** It needs an inline task or text handling in properties, where a semicolon or a
  percent sign changes meaning, plus hand-written inputs and outputs to stay incremental.
- **Several `<script>` elements.** No joining at all, but each needs its own hash, and a page with one
  script missing half works.
- **One file, linted inside the HTML.** That fixes lint and leaves the size and the text markers.
