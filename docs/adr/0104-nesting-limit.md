---
status: accepted
date: 2026-12-25
---

# ADR-0104. Limit how deep code can nest

Deep nesting could end the compiler and the editor server.
The parser, the typing pass and the emitter each walk nested code with recursive calls.
On a thread with a stack of 1 MB, 33 nested receiver calls overflowed it, and .NET cannot catch that failure.
In the editor, the author lost every open file for one line.

Refuse code that nests more than 256 levels, with one [diagnostic](../language-reference.md#24-nesting-limit) at the place where it passes the limit.
A diagnostic states the cause and the repair. A crash states neither.
We set 256 because every stage then fits the stack that .NET gives a thread of its pool, 1.4 MB, in a debug build.
A sum of 200 terms is one level for each term and still compiles.

We considered a larger stack for the compiler.
The source generator runs inside the build server, and the C# compiler has its own limit for the code we generate.
So a larger stack moves the crash and does not remove it.
We considered loops in the place of recursion, as the typing pass has for a chain of operators.
Each stage and each later construct would need its own loop, and one that lacks it brings the crash back.

The limit counts levels of the syntax tree, not lines or names.
Thus a chain of operators, calls or `else if` counts one level for each link, also where the author sees a flat list.
A generator of Trulic code can reach the limit with such a chain. A decision table or a `let` for each part has no such cost.

A new stage or construct must keep its recursive calls small enough for 256 levels on 1.4 MB.
A debug build reserves stack for every case of a method on each call.
So a case with many values of its own belongs in its own method, not in the method that calls itself.
A walk that needs the result of another walk asks for it before it starts, because two walks on one stack need the sum of both.
A walk enters each part of a level once.
A second entry, for example into a receiver that the callee already holds, doubles the work with each level. Then 30 levels take minutes, and code that the limit accepts does not build.
If that stack or the size of a call changes, measure the depth again before you change the limit.
