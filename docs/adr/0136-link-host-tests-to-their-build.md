---
status: accepted
date: 2027-01-01
---

# ADR-0136. Link host tests to the application and rule they compare

A test can catch a wrong save before a retry repairs it ([#2139](https://github.com/trulic/trulic/issues/2139)).
A reviewer needs to distinguish that observation from a [possible call](0124-trace-calls-from-managed-assemblies.md) and from a test of another build.

Let the test export a separate record of each case, even after a failure.
[Inspect the report](../guide/tooling/README.md#review-a-host-test) only on request.
Keep the [host check](0116-check-a-host-in-its-own-tests.md) out of rule verification and the generated guide.
The same rule can serve several applications.

Match the application by its selected binaries. Match the command in the exact domain binary against the current rule and its library stamp.
A custom step can call several commands. A name from the test cannot identify one of them.
Use only the generated command of the state under test. Derive each [guide link](0127-inspect-a-rule-before-an-edit.md) locally.

Export the test method, case and step numbers, comparison scope and first difference.
Keep values, map keys, case names and exception text in the test process.
A log can include a private value anywhere in a line. A filter on the final text cannot reliably remove it.

We assume the reviewer trusts the test, its adapter and the report file.
The test author selects the assemblies and supplies the rule delegate. The report cannot establish which code a production request ran.
Revisit the match if a host must report a remote build or a custom step acquires a verifiable rule identity.
