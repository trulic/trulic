---
status: accepted
date: 2026-12-31
---

# ADR-0134. Match each guide to its build

An author can try a new command before its release. The stable guide lacks the command, and the guide on `main` can describe a later build.
The [nightly](0089-release-channels.md) already checks the examples and the [offline guide](0115-the-language-guide-ships-in-the-cli.md) with its own CLI.
That check lets the [website](../../CONTRIBUTING.md#website) offer two guides. This supersedes [ADR-0093](0093-stable-website.md).

Keep the stable release as the default for installation, guides, examples and search.
Use its release tag for the stable guide. Offer the development guide separately with its exact nightly download.
Show a new feature only when that build includes it. A stable patch can ship independently of the nightly.

We assume readers can sign in to GitHub for a nightly and that most visitors want the default installation.
One combined guide could give the installed CLI and a reader different instructions for the same version.
An example can still compile when the text recommends a command that the release lacks.

The development guide can lag behind `main`. Its address follows the nightly and can disappear when the download expires or the release catches up.
An author who needs a permanent reference can use the source at the commit in the archive.
