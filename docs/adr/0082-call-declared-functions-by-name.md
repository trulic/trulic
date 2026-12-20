---
status: accepted
date: 2026-12-20
---

# Call declared functions by name

An import made `raw.Clamp(lo, hi)` look like an operation on every integer
(#1874). A reader had to check the imports to tell which operations a value
supplied. We assume that a rule should show where the author chose a helper.

Call a declared function as `Clamp(raw, lo, hi)` or qualify the name.
Keep member syntax for built-in operations and field reads. This changes
Trulic source only. A .NET caller keeps the same methods.

A warning would leave two ways to write the same call. A mechanical edit
based on the last name could change a built-in or mistake a module for a
value. The compiler resolves the old call under the import rules of
[ADR-0070](0070-an-import-reaches-only-what-it-lists.md) before it offers
an edit. The first argument stays first, so the first failure stays the
same under [ADR-0072](0072-operands-run-once-in-source-order.md).

An arrow can read a field of its host. It cannot pass the whole host as
a value (#1122, #1252). An automatic edit of `self.Summarize()` would
require that additional language change or a guess about which fields
the helper needs. The author must choose those inputs.
