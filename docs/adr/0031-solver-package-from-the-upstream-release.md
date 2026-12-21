---
status: accepted
date: 2026-09-01
---

# ADR-0031. Use the solver package from its upstream release

The solver release we needed supplied a package upstream that the public NuGet feed did not carry.
A local installation would make the proof engine depend on each developer's machine.
A private rebuild would make the project responsible for reproducible native builds across platforms.

Restore the pinned upstream package through a dedicated local feed.
Check the expected digest even on a cache hit.
Map the package to that feed so that an additional source cannot silently change which package the build uses.
Projects with no solver dependency must also restore before the local feed exists.

A cold [build](../../CONTRIBUTING.md#building) needs the upstream release.
The larger native distribution lets developers on both ARM64 and x64 run the tool directly.
The separate execution layer keeps this cost out of projects that run only rows ([ADR-0023](0023-verification-execution-package-split.md)).
