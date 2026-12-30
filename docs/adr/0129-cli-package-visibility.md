---
status: accepted
date: 2026-12-30
---

# ADR-0129. List one CLI package on NuGet.org

NuGet search showed eight CLI packages. Authors need only `Trulic.Cli`. The .NET SDK selects the runtime package for each machine.

Keep the platform packages and the portable fallback, and [unlist each version](../../CONTRIBUTING.md#trusted-publishing) after publication.
A single portable build would lose the [measured reduction in startup time](https://github.com/trulic/trulic/pull/2187).
A bundle of all builds would make each author download the binaries for every platform.

This assumes the SDK requests the exact runtime version and the feed serves [unlisted packages](https://learn.microsoft.com/en-us/nuget/policies/deleting-packages).
A mirror that copies only search results can omit the runtime packages. Revisit this decision if authors need such a mirror.
