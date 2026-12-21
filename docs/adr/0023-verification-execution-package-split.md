---
status: accepted
date: 2026-08-13
---

# ADR-0023. Run concrete examples without a solver dependency

A developer should be able to run examples in a .NET test project without installing the native proof engine.
A reference to the full verification runtime would bring that engine with it even if no test invoked it.

Share the part that discovers and executes rows, supplies verification defaults and records outcomes.
Keep proof work in the layer that depends on the solver.
A second executor for tests would risk different results or traces for the same row.

The split requires an explicit way to disclose the claims that the test project cannot run ([ADR-0024](0024-manifest-lists-undischarged-claims.md)).
It also keeps the deployment cost of the solver out of the host application.
