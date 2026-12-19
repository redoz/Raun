# Admission and coverage preview scaling

Admission keeps candidates in registration order. Walk a linked list with a
cursor saved before removal. On refusal leave the candidate and its first
wait timestamp in place. Restart at the head after completion. This removes
array shifts without changing which candidates can overtake a blocked one.
A rotating queue would reorder previously refused candidates. Per-resource
wait queues would also need to coordinate multi-resource requests and are
unnecessary to eliminate the shifts. A heavily contended pass can still visit
many refused candidates.

For source previews, index evidence once per syntax tree and assembly. Keep
raw collector evidence separate from method-specific Coverlet adjustments.
Use ordered source intervals to find ranges touching a context window, respecting
exclusive end positions. Expand the window once, as before, then merge adjacent
windows. Use exact endpoint lookup for independent path judgments. A full table
of ranges copied onto every line would duplicate long measurements, and repeatedly
scanning every range for every line makes ordinary large files quadratic.
Preserve tie ordering, execution counts, clipped ranges and the rule that a line
is missed only if it has evidence and every overlapping measurement was missed.
