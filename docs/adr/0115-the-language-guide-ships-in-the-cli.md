---
status: accepted
date: 2026-12-28
---

# ADR-0115. The language guide ships in the CLI

An author or a coding agent asks how to write one thing in Trulic. The language reference answers, but it is long, it is online, and the page that a search finds can describe another release.
An example from another release can use syntax that the installed compiler refuses ([#2111](https://github.com/trulic/trulic/issues/2111)).

`trulic guide` prints short topics from the tool itself. It needs no project, no network and no skill, and it writes no file.

- **One version for the text and the compiler.** The topics are files of `docs/guide/language/` in the package of the CLI. A project pins its CLI, so its guide describes the compiler that builds the project.
- **In the CLI, not in the compiler.** The generator package brings the compiler into each editor and each `dotnet build`, and neither prints a guide.
- **A topic answers one question.** Aim for 5 KiB. Allow up to 10 KiB of UTF-8 output, including the version and links, for the introduction and each topic separately.
  A short answer suits a terminal. A complete example sometimes needs more space than the explanation, especially when it includes a C# caller.
  Split a second question into its own topic. Keep longer workflows in the [usage guides](../guide/README.md) and exhaustive details in the [language reference](../language-reference.md).
- **An example that starts with `module` is complete.** The tests build each one as a reader would, with the exploration and the mutation analysis. A part of a module says so by its form, because a complete module for each point would fill the budget.
- **A statement about the language has source that the tests run.** A sentence or a table can be false while every example builds. So the tests hold Trulic source for what a topic allows, for what it refuses and with which diagnostic, and for the C# that it describes. Where the topic prints a form, the test uses that form.
- **A topic for traps.** Some habits from other languages compile and check too little, such as `==` between two entities. A diagnostic cannot point at them, so the guide does.

The [optional agent skill](../guide/getting-started/README.md#agent-skill-optional) teaches a workflow and asks the project CLI for language details.
A repository can contain projects with different tool manifests. A skill with a copy of the syntax or a fixed reference link can disagree with either project.
Keep the release number on the archive for provenance. A CLI upgrade alone does not require a skill update.
This assumes the agent can run the project tool. If the tool lacks a guide, use its help and the project examples.

## Alternatives

A command that opens the online reference for the installed version is smaller, but it needs a network and does not shorten the text.
Sections cut out of the reference would follow it without work. They answer what a construct does in each case, and not which one an author needs.
A complete example in the text for each statement needs no separate tests, but it does not fit the budget.

## Limits

The tests find a statement that a change of the language makes false. They do not find advice that is no longer the best, or a new construct that a topic does not name. So a change of the language must still read the topics that it can affect.
Revisit the limit if a single question regularly needs more space for a complete example.
