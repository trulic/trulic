---
status: accepted
date: 2026-12-28
---

# ADR-0116. Check a host in the test framework of its team

A `verify` block runs the rules and nothing else. A host can send the rejection of a payment to the client and still save the order as paid ([#2106](https://github.com/trulic/trulic/issues/2106)).
The next payment then saves the correct state, so a test that reads only the last state passes.

`Trulic.HostTesting` runs the same steps against the rule and the host. After each step it compares the answer, the saved state and the events.

- **A library, not a test framework.** A test of a host needs the web server, the database and the fixtures that the team already has in xUnit, NUnit or MSTest. `Trulic.Testing` is a framework of its own ([ADR-0025](0025-test-surface-on-microsoft-testing-platform.md)), and one application can hold only one.
- **The rule keeps its own state.** Each step of the rule starts from the last state of the rule, not from what the host saved. A defect of the host then cannot change what the check expects.
- **A case stops at its first difference.** From there the host runs from another state, so a later difference says nothing about its code. The other cases still run.
- **A case starts at an entry of the `transitions` block**, as a history does ([ADR-0101](0101-transition-histories.md)). A difference after a state that no command can reach is no defect. The generated code publishes the entries, and the check gives no verdict when they are missing.
- **The check compares fields, not values.** Two entities with one identity are equal in C#, whatever their other fields hold.
- **A part that the host does not expose fails the check until the author accepts it in code.** A check that is silent about a field looks like a check that compared it. The report also names each accepted part.
- **A failure of the test itself is not a difference.** When a reset, a step or a read fails, the case has no verdict. The check fails, and its report does not blame the host.
- **The report shows the values of the steps.** They are test data that the author wrote, as the inputs of a `verify` row are. A field that a tag redacts shows only that it differs.

This decision assumes that the test can put the host at a start and can read what it saved.

## Alternatives

The comparison could run in `trulic compile`. The toolchain then has to load the web server and the database of the host, and a domain library can have many hosts.
A test could check only the last state of a case. That misses each defect that a later step repairs.
The check could copy the state of the host back into the rule after each step, and continue. A wrong state then becomes the expected one.
The cases could come from the histories in the `verify` blocks. A row can hide a value or start at an example that no command reaches, so the steps need a public form first.

## Limits

A check that agrees covers the cases that it ran. It is no evidence for the claims of the rules, and the generated docs do not show it.
A reviewer can [inspect an explicit report beside the guide](0136-link-host-tests-to-their-build.md).
It runs one step at a time, so it finds no race between two requests.
A `flow` across two machines and the creation of a value are not steps.
Reopen this decision when the histories of a build have a public form that a test can read.
