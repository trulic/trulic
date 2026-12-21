---
status: accepted
date: 2026-05-31
---

# ADR-0005. The library supplies an extern and controls who can call it

An application that imports a domain primitive must get the same implementation that the library verified.
If each host supplied its own body, the library's examples would say little about the application.

The library bundles the C# body with its [extern module](../language-reference.md#extern-functions).
A private implementation behind a generated wrapper lets the compiler check the signature.
The wrapper checks returned values before Trulic uses them and reports unexpected faults separately from domain rejections.
A bare `extern` keeps that wrapper internal. A `public extern` lets a host call it.

## Limits of trust

An ambient clock or a mutable global can change the answer to an identical call.
The purity gate rejects prohibited operations. A project cannot relax that rule without weakening every caller's assumptions.
[ADR-0058](0058-standalone-domain-library-boundary.md) covers the declarations that may share the library.

These checks cannot establish the result of arbitrary C# for every input.
For example, a read-only reference alone cannot prevent a change to the contents of an array.
Examples check specific results. A `because` clause states what callers rely on beyond them.
Keep that assumption visible in the [trust report](../language-reference.md#225-what-the-rendered-pages-add).
