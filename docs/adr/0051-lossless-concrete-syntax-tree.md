---
status: accepted
date: 2026-12-13
---

# A lossless concrete syntax tree

## Context

The parser wrote one syntax tree, the records under `Ast/`. The lexer took comments and blank lines out of the token stream into a separate list, and the records kept only what analysis needs, plus some flags for the formatter (`WrittenAssignments`, `SpelledIs`, `IsElseIf`, `TrailingComma`). The formatter put comments back by line number (`TriviaCursor`) and lexed its own output again to find a comment it had dropped. Code actions edited source text through regular expressions and token scans. Patterns shared expression records (`BinaryExpr`, `ConstructExpr`), so a reader asked the position to learn which one a node was.

## Decision

**One parse writes a lossless concrete syntax tree** (`Syntax/Tree/`). Every token keeps its exact text. Every character between two tokens is trivia that one token owns: the text after a token up to its line break trails it, and the rest leads the next token. A block comment that starts in that trailing text and spans lines trails whole. So the root prints back the source byte for byte for any input, also one with lexer or parse errors.

- **The tree is green and red.** A green node is immutable and knows its width but not its position, so a subtree can be shared. A red node (`SyntaxNode`, `SyntaxToken`) adds the parent and the position when a reader walks the tree.
- **The parser records events.** Each production opens and closes a node, or wraps what it has already parsed from a checkpoint. A speculation that fails truncates the events, and a recovery loop wraps the tokens it skips in an `Error` node. A recovery that skips no token leaves no `Error` node. The tree is built from the events after the parse.
- **A construct's kind names what it is.** Expressions, statements and patterns are distinct kinds, and so are doc comments and rationale blocks.

**The tree replaces `Ast/`.** The formatter and syntax-level code actions read the tree. Every semantic reader reads the typed IR, which the binder builds from the tree. A pass that makes up syntax today, such as the decoration fold or the mutation generator, makes up typed IR or core IR instead, because a lossless tree holds only what was written. Until every reader has moved, the parser writes both trees from the same parse.

## Consequences

- The formatter reads each comment from the trivia of the tree and marks each comment that it writes. A comment that it does not write stops the format with TRULIC9002 at that comment, so the formatter needs no second lex of its output.
- A code action edits a token or the trivia around it, not a text range it found by a pattern.
- A wrong node boundary in a production shows up as an `Error` node in a valid module, which the corpus tests report. A production that rewinds without the parser's `Reset` records a token twice; the parse then falls back to a flat tree, so the error cannot fail a compile.

## Alternatives considered

- **A tree with absolute positions and no green layer.** It is simpler, but a subtree cannot be shared between two trees, which an incremental reparse in the editor needs.
- **Trivia on the existing records.** It keeps one tree, but the records would still be what analysis needs and not what was written: a record built by a pass has no source text, so the tree could not promise to print back the source.
