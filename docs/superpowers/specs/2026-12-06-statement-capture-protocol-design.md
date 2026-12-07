# Statement capture: one set of records per boundary

> **Withdrawn 2026-12-07.** See [why](2026-12-07-withdraw-trace-coverage-design.md).

- **Date:** 2026-12-06
- **Status:** Implemented.
- **Extends:** [trace-correlated statement coverage](2026-12-05-trace-correlated-statement-coverage-design.md).

## Problem

`StatementSnapshot` and its records were three things at once: public API of `Raun.Coverage.Runtime`, the JSON a measured
service writes for the test host, and the schema of the HTML report. `HtmlReportSink` took them as an untyped
`JsonElement`. Renaming a property would break a service image built last week and the report's script, and no
compiler or message would say so.

## Decision

| Boundary | Records | May change |
|---|---|---|
| Inside a measured process, and service to test host | `StatementCapture`, the `Statement*` records, and `ServiceBatch` with a `Version` | When `ServiceBatch.CurrentVersion` is raised |
| Test host to report | `ReportStatement*` in `Raun.Reporting.Coverage`, public | As the rest of the report model |

`StatementCoverageMapping` copies from the first to the second. The report JSON is unchanged.

The host reads the version before anything else. A service of another version, or of none, gets a diagnostic in the
report that says to rebuild the service image, and the host stops waiting for it. There is no support for reading
older versions: the image is rebuilt from the same repository as the tests.

The capture records stay public because `Raun.Coverage` reads them, and [packages meet only at their public
surface](2026-09-09-core-adapter-boundary-design.md). They are for that package: use the same version of both. The
service's loop and its limits are internal.

## The exchange directory

A service can write to its directory, so the host trusts nothing in it.

- The host creates its request under a random name and renames it to `flush`. The rename replaces a link of that name
  and does not follow it.
- The host does not read a checkpoint that is a link, reads at most 64 MiB of each, gives up on a directory with more
  than 1000 files, and never waits past its limit for a file to open.
- A service retries after an I/O error and stops only when the directory is gone. It opens its next capture after the
  answer to a flush is complete on disk and before the rename makes it visible. A failed rename is repeated, not redone.
- A periodic checkpoint is written only when something was recorded since the last one.

## Rejected

- **A separate folder for the files the host writes.** Inside the one mounted directory the service could replace that
  folder with a link. A second mount would protect it, but every container setup would need both.
- **Opening the next capture after the answer is published.** Simpler, but the host may start its next session as soon
  as it sees the answer, and those first hits would go to the closed capture.
- **Internal capture records, shown to `Raun.Coverage`.** A contract between two packages that nobody can see.
- **Relying on the package version instead of one in the file.** The service image and the tests are two builds that
  meet at run time, where no package reference is checked.
