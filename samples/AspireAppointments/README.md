# Appointments API tests

This sample starts an ASP.NET API with Aspire, then checks it through HTTP.
It uses one project resource and needs no container runtime. Start with
[AppointmentTests](../AppointmentTests/README.md) for the basic authoring examples.

From the repository root, with .NET SDK 10.0.400 or later:

```bash
dotnet run --project samples/AspireAppointments/AspireAppointments.Tests -- --report-html --results-directory "$PWD/out"
```

Open `out/AspireAppointments.Tests_net10.0.html`. Preflight starts the AppHost and waits for the API's health check.

| What to look for | Where to read |
| --- | --- |
| AppHost resources and health checks | [AppHost.cs](AspireAppointments.AppHost/AppHost.cs) |
| Startup, service registration, HTTP clients, and runner extensions | [Test entry point](AspireAppointments.Tests/Program.cs) |
| A world that resolves services | [AppointmentsWorld and step classes](AspireAppointments.Tests/AppointmentsDsl.cs) |
| Admin and patient requests | [Scenarios](AspireAppointments.Tests/Scenarios.cs) and [clients](AspireAppointments.Tests/Actors.cs) |
| Shared and exclusive access | [Schedule](AspireAppointments.Tests/Scenarios.cs): bookings share the schedule; clearing it requires exclusive access |
| Notes and result-based titles | [Scenarios](AspireAppointments.Tests/Scenarios.cs) and [step classes](AspireAppointments.Tests/AppointmentsDsl.cs) |
| Trace export | [Test entry point](AspireAppointments.Tests/Program.cs) and [API](AspireAppointments.Api/Program.cs) |
| Coverage collectors and branch classification | [Test entry point](AspireAppointments.Tests/Program.cs) |

The API uses an in-memory store and an X-Role header to keep the example small.
Use your application's authentication when adapting the tests.

## Coverage and traces

For per-test statement hits, build the sample in its separate instrumented configuration:

```bash
dotnet run --project samples/AspireAppointments/AspireAppointments.Tests -c TraceCoverage -- --report-html --results-directory "$PWD/out"
```

In **Coverage**, hover over a statement in the API source. **Hit by** lists the scenario cases and steps that reached that exact span. Trace-only runs offer a source file picker and do not need a collector or OTLP exporter. To get the classified branch tree and its source snippets **with the same hover information**, run:

```bash
dotnet run --project samples/AspireAppointments/AspireAppointments.Tests -c TraceCoverage -- --report-html --coverage --coverage-output-format xml --results-directory "$PWD/out"
```

To use this in your own suite, reference `Raun.Coverage` in the test host and register `UseTraceCoverage()`. Reference `Raun.Coverage.Runtime` in each owned C# project you want to measure and set `<Instrument>TestCoverage</Instrument>` **only in a dedicated build configuration**; use that configuration for the whole graph. You can apply both settings centrally in `Directory.Build.props` to selected projects. The runtime package has no dependency on Raun, Aspire or MTP.

The sample also sets `<RaunBranchProbes>true</RaunBranchProbes>`, which is [experimental](../../docs/reference/running-tests.md#branch-probes-experimental) and tells the paths of a branch apart.

For service processes pass a `TraceCoverageResources` instance to `UseTraceCoverage` and set `RAUN_STATEMENT_CAPTURE_DIRECTORY` to `resources.DirectoryFor(resourceName)` on each selected service during preflight, as in the test entry point. For an owned container, publish the instrumented service into the test image (this needs `RaunAllowInstrumentedOutput=true`), bind mount that directory read/write, and pass the **container-side** path. Its service identity needs write access to the mount. No coverage configuration belongs on third-party resources. The host requests a final checkpoint while services are still alive and marks missing acknowledgements as partial. Use the same version of `Raun.Coverage` and `Raun.Coverage.Runtime`; when the report says to rebuild the service image, the image was built with another one.

Attribution follows the activity at **method entry**. In particular, Roslyn can assign a deferred lambda's probes to the method that created it; an inline HTTP handler created at startup can record under startup rather than the request. Named request handlers select a payload when they actually run. Statement hits do not distinguish both arms of a conditional expression; branch probes do, for supported code.

For whole-run branch coverage choose either registered collector:

```bash
dotnet run --project samples/AspireAppointments/AspireAppointments.Tests -- --report-html --coverage --coverage-output-format xml --results-directory "$PWD/out"
dotnet run --project samples/AspireAppointments/AspireAppointments.Tests -- --report-html --coverlet --coverlet-output-format json --results-directory "$PWD/out"
```

Raun.Coverage classifies the recorded branches. The report shows both logical-branch coverage and total branch coverage.
To export traces, set `OTEL_EXPORTER_OTLP_ENDPOINT` to your collector before running the sample.
The test process and the API then export spans to that collector. Without the variable, neither process exports spans.

See [running tests](../../docs/reference/running-tests.md) for runner options and provider setup.
