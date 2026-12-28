---
status: accepted
date: 2026-12-28
---

# ADR-0115. The language guide ships in the CLI

An author or a coding agent asks how to write one thing in Trulic. The language reference answers, but it is long, it is online, and the page that a search finds can describe another release.
An example from another release can use syntax that the installed compiler refuses ([#2111](https://github.com/trulic/trulic/issues/2111)).

`trulic guide` prints nine short topics from the tool itself. It needs no project, no network and no skill, and it writes no file.

- **One version for the text and the compiler.** The topics are files of `docs/guide/` in the package of the CLI. A project pins its CLI, so its guide describes the compiler that builds the project.
- **In the CLI, not in the compiler.** The generator package brings the compiler into each editor and each `dotnet build`, and neither prints a guide.
- **A topic answers one question in 5 KB or less.** A reader takes in one screen or two, and an agent can read each topic it needs. A subject that does not fit belongs in the [language reference](../language-reference.md), which stays the complete description.
- **An example that starts with `module` is complete.** The tests build each one as a reader would, with the exploration and the mutation analysis. A part of a module says so by its form, because a complete module for each point would fill the budget.
- **A statement about the language has source that the tests run.** A sentence or a table can be false while every example builds. So the tests hold Trulic source for what a topic allows, for what it refuses and with which diagnostic, and for the C# that it describes. Where the topic prints a form, the test uses that form.
- **A topic for traps.** Some habits from other languages compile and check too little, such as `==` between two entities. A diagnostic cannot point at them, so the guide does.

## Alternatives

A command that opens the online reference for the installed version is smaller, but it needs a network and does not shorten the text.
Sections cut out of the reference would follow it without work. They answer what a construct does in each case, and not which one an author needs.
A complete example in the text for each statement needs no separate tests, but it does not fit the budget.
The [release skill](../getting-started.md#agent-skill-optional) tells an agent how to work, and an agent must install it. It points to the guide for the syntax.

## Limits

The tests find a statement that a change of the language makes false. They do not find advice that is no longer the best, or a new construct that a topic does not name. So a change of the language must still read the topics that it can affect.
Reopen the format if authors need subjects that nine topics cannot hold.
