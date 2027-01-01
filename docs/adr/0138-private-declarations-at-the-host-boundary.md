---
status: accepted
date: 2027-01-01
---

# ADR-0138. Keep private declarations out of the host API

A library that embeds a private rule had to list an empty public class in
its API file ([#2227](https://github.com/trulic/trulic/issues/2227)).
Even a policy with no host input carried parsers and JSON converters.

Let [visibility](../language-reference.md#2-file-structure--modules) determine
which declarations a host can name. A functions class needs a public member
to justify a public name. An [extern](0005-extern-host-implemented-not-host-callable.md)
implementation can leave that decision to Trulic. A second declaration of
access in C# can disagree when the author removes the last export.

A host can receive a value without access to its type. For example, an event
can carry a private amount. Without its converter, the JSON can change from
a number to an object. Keep the [boundary contract](0052-alias-default-guards-input-wire-casing-and-json-alignment.md)
for values that can reach the host, including their contents. Treat event
contracts and implementations of public traits conservatively. This can keep
a parser that one application never uses. It avoids dependence on which
call sites the compiler can see.

We assume that a host declares its input types public. Code in the same
assembly that parses a private helper must expose an input type instead.
Keep the source checks independent of parser emission so an export cannot
reveal a hidden collision in a wire name.
