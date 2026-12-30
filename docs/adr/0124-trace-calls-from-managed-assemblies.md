---
status: accepted
date: 2026-12-29
---

# ADR-0124. Trace calls from the selected .NET application

A test can call a new discount while checkout still calls its predecessor ([#2126](https://github.com/trulic/trulic/issues/2126)).
A search of the source also finds helpers that no entry point can reach.
The application can ship a different build from the one in the checkout.

[Trace calls](../guide/tooling/README.md#trace-calls-from-a-net-application) in the managed assemblies the author selects.
Assume these files form the application under review. Read their instructions without execution.
Keep the revision of the application independent of the test files and list the roots of each search.
A library has no known consumer until the author supplies one or selects a method.

Identify each function and transition on the generated method itself.
A name can refer to several overloads. A namespace prefix can change the name in C#.
A question such as `CanPay` can call the implementation of `Pay` without a request to pay.
Keep that path separate. Reuse the [library stamp](0112-bind-a-package-to-its-evidence.md) to match the exact inputs of the rule.
A Logic Hash alone can match different examples or decisions.

A static path gives no evidence that a request took a branch. Reflection and dispatch can hide calls.
Only a host test can report what happened in a test. Neither result changes verification.
Revisit the choice of input if the application has no managed assemblies with the original metadata.
