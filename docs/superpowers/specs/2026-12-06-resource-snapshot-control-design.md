# Controlling resource snapshots

Every object passed to a resource verb, or named in a title, note or log, is serialized whole into the
HTML report. That is what makes a report useful on synthetic data, and what leaks a password hash or a
person's details when the data is not. Until now the only advice was "use synthetic data".

## Design

Snapshots stay on by default. There are two controls.

**`--report-html-no-snapshots`** leaves every snapshot out of the report. It works with the generated
entry point. A custom host sets `HtmlReportSink.IncludeSnapshots = false`.

**`resolver.SnapshotMembers<T>(params string[] members)`** captures only the named public properties and
fields of `T`, which can be a type the user does not own. No names means no data at all, so
`SnapshotMembers<object>()` turns snapshots off in code.

- It is an allow-list. A column added to the type next month stays out.
- A rule follows the value's runtime type, wherever the value sits: derived types, proxies, and values
  inside other captured objects or behind an interface-typed property. When several rules match, a
  member has to be allowed by each of them.
- It fails closed. A restricted type written by its own JSON converter, or as a collection, cannot be
  filtered, so a snapshot containing it is not captured.
- `{value:data}` prints `ToString()`, which no rule can filter. Once a resolver has a rule, the format
  prints the filtered snapshot instead, for every type.

The rules live on `ResourceIdentityResolver`, next to `Label<T>`: it is already what a host registers
to describe types it does not own.

Keys and labels are not snapshots. A type without a key uses its `ToString()` as the key, and for a
record that is every member, so such a type needs a key as well as a rule.

## Alternatives

- **A selector, `Snapshot<T>(x => new { x.Id })`.** It reads well, but the natural way to redact,
  `x => x with { Ssn = "***" }`, returns the same type. Filtering nested values of that type then either
  recurses or needs a second serializer setup that loses reference tracking.
- **A deny-list or a `[Sensitive]` attribute.** New members leak by default, and an attribute cannot go on
  a type the user does not own. `[JsonIgnore]` already covers the types they do.
- **Masking by name ("password", "token").** It misses most of what matters and suggests the rest is safe.
- **Off by default.** The resource matrix loses its main content for the many suites with synthetic data.
- **A `RunAsync` parameter for the switch.** The generated entry point cannot pass one, and a run-options
  type is coming.
- **Not serializing at all when the switch is set.** The switch would have to reach every scenario's
  resolver. Nothing but the report reads a snapshot, so leaving it out there is enough.
