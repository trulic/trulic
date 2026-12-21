---
status: accepted
date: 2026-07-17
---

# ADR-0018. Break the compiler's dependency on its own generator

The compiler uses Trulic to express its own decisions.
The source generator needs that compiler, so a clean build cannot first ask the generator to build the compiler.

Check in the generated C# for the modules required to start the build.
Compare that snapshot with fresh output from the same tree and verify the source modules independently.
An exact copy can still implement the wrong rule.

This puts generated code in reviews and requires regeneration after a relevant edit.
A previous release could supply the generator instead, but would require a published package and restrict these modules to the previous language.
The snapshot also lets a new checkout build without a prior Trulic installation.
