---
status: accepted
date: 2026-12-20
---

# Editor help reads a draft of the latest text

Completion answered from the last analysis that parsed, and the language
server had no signature help. While an author typed a call, that analysis
held no call. Completion gave the same 52 suggestions, no parameter names
and no labels
([#1876](https://github.com/trulic/trulic/issues/1876)).

Completion and signature help now read a draft of the newest text that the
client sent. The draft puts the blank `___` in place of the word at the
cursor and closes the brackets that are still open. The language server
analyzes the draft in the real scope of the document and answers from the
binder: the expected type of the blank, the scope, and the enclosing call
or row. If no draft parses, completion answers from the last stored
analysis, as it did before. A request that sees a newer text before it
answers is cancelled.

Rejected alternatives:

- **Answer from the last analysis that parsed.** It is stale after a
  rename, and it does not hold the call that the author types.
- **An error-tolerant binder.** It is the better end state, but it changes
  the binder for each consumer. The draft needs no change to the binder.
- **Read the call from tokens in the language server.** It would resolve
  callees, labels and capabilities a second time, outside the binder.

This decision depends on these constraints:

- One analysis of the project costs about as much as one edit. Each
  request runs one more analysis. On the medium benchmark module, a
  completion takes about 3 ms, and an edit takes about 2.4 ms.
- The blank `___` parses wherever an expression can.

A position that no draft repairs gets the completions of the last stored
analysis. Examples are a block with no closing brace, an arm head with no
`=>`, and a partial keyword at the start of a statement.
