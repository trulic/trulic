---
status: accepted
date: 2026-12-21
---

# ADR-0089. Keep one stable line while the next release develops on main

A Trulic author needs to try a fix before the next release without an ordinary install selecting an experimental compiler.
The CLI also pins its own version in new projects. Distribute the matching packages together.

Use [three release channels](../../CONTRIBUTING.md#releasing).
Keep daily builds in short-lived archives. A daily registry upload would leave permanent versions for commits that few authors need.
Assume authors can use a local package source for these trials. Revisit that choice if projects need unattended nightly restores.
Publish selected previews through the ordinary registries so authors can test the install and upgrade path.

The [release performance review](../../CONTRIBUTING.md#release-performance-review) belongs before the tag because fixes and features can change the cost of a build.
The pass already measures its own optimizations. A merge of those improvements alone gives Neon no new behavior to assess.
The CI smoke test can pass even if a build takes twice as long.
A mandatory speedup would reward changes within measurement noise and put correct results at risk.

[VS Code requires distinct numeric versions](https://code.visualstudio.com/api/working-with-extensions/publishing-extension#pre-release-extensions).
Reserve space above stable patches and below the next stable release so a preview user can update to it.
A major release has no preceding minor in its own major. Use the last tagged minor of the previous major on `main`.
This keeps the extension version above earlier previews without a fixed limit on the number of minor releases.
This assumes a minor release has fewer than 10000 patches and previews.

Keep one development branch while previews and the next release share the same work.
A separate preview branch would require duplicate fixes without a separate stabilization period.
Maintain only the latest stable line. A false verification success or incorrect generated decision warrants a patch even if the build succeeds.
A preview does not move that support commitment.

An author can follow the installed instructions exactly and still write the wrong rule.
For example, a guide that rules out rejection by a fact handler can lead an author to omit a check.
A website edit cannot correct the text in an installed CLI or its link to a tagged reference.
Allow a [maintenance patch](../../CONTRIBUTING.md#maintenance) for material errors in that guidance, including diagnostics.
A patch republishes the toolchain and requires projects to update their pins to receive the correction.
Batch verified corrections and related guides for existing behavior. Leave cosmetic changes for the next release.
