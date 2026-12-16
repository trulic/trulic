---
status: accepted
date: 2026-12-13
amended: 2026-12-16
---

# A lossless concrete syntax tree

> **Amendment 2026-12-16 (#1810).** [ADR-0059](0059-formatter-checks-comment-order.md) supersedes the consequence that the formatter needs no second lex of its output: the formatter parses its output to check the order of the comments.

> **Amendment 2026-12-15 (#1651, #1652 — migration complete).** The migration is complete. `src/Trulic.Compiler/Ast/`,
> `AstSyntaxMap`, `AstSyntaxKinds`, `AstWalk`, `TrulicExpressionFormatter`, `TriviaCursor`, `AstBridge`, and
> `Hir/UnboundHir` are deleted. `Parser` builds only the lossless concrete syntax tree (`Syntax/Tree/`), and
> `ParsedModule` wraps `SyntaxTree` directly (`Syntax/Views/` provides typed views, `SyntaxSpelling` spells nodes).
> The compiler now runs the three-tier pipeline: `Source → Lossless CST (Syntax/Tree + Syntax/Views + ParsedModule) → Typed HIR (BoundModule) → Lowered Core IR (CoreModule)`.

> **Amendment 2026-12-13 (#1651).** The decision now states how the readers of `Ast/` move. A rule that
> judges what was written reads typed views of the tree and the typing. A generator reads the typed IR
> or the core IR. A mutation is a text edit, and the SMT encoder walks the typed IR. A map between the
> Ast and the tree lets one reader move at a time.

## Context

The parser wrote one syntax tree, the records under `Ast/`. The lexer took comments and blank lines out of the token stream into a separate list, and the records kept only what analysis needs, plus some flags for the formatter (`WrittenAssignments`, `SpelledIs`, `IsElseIf`, `TrailingComma`). The formatter put comments back by line number (`TriviaCursor`) and lexed its own output again to find a comment it had dropped. Code actions edited source text through regular expressions and token scans. Patterns shared expression records (`BinaryExpr`, `ConstructExpr`), so a reader asked the position to learn which one a node was.

## Decision

**One parse writes a lossless concrete syntax tree** (`Syntax/Tree/`). Every token keeps its exact text. Every character between two tokens is trivia that one token owns: the text after a token up to its line break trails it, and the rest leads the next token. A block comment that starts in that trailing text and spans lines trails whole. So the root prints back the source byte for byte for any input, also one with lexer or parse errors.

- **The tree is green and red.** A green node is immutable and knows its width but not its position, so a subtree can be shared. A red node (`SyntaxNode`, `SyntaxToken`) adds the parent and the position when a reader walks the tree.
- **The parser records events.** Each production opens and closes a node, or wraps what it has already parsed from a checkpoint. A speculation that fails truncates the events, and a recovery loop wraps the tokens it skips in an `Error` node. A recovery that skips no token leaves no `Error` node. The tree is built from the events after the parse.
- **A construct's kind names what it is.** Expressions, statements and patterns are distinct kinds, and so are doc comments and rationale blocks.

**The tree replaces `Ast/`.** The formatter and syntax-level code actions read the tree. Until the last reader has moved, the parser writes both trees from the same parse.

- **A rule reads typed views.** A rule that judges what was written, such as the binder, an analysis rule or the typing, reads a typed view of the tree: one wrapper for each construct kind, with typed accessors. It reads what a node resolves to and its type from the typing. A generator, such as code generation, the docs, the SMT encoder or the language server, reads the typed IR or the core IR.
- **A mutation is a text edit.** The mutation generator writes each variant as an edit of the text of the tree. The compiler parses the edited text again and analyzes it incrementally.
- **The SMT encoder walks the typed IR.** A transition projection is a node of the typed IR that the binder synthesizes. The node has a `Synthesized` flag, and its `Syntax` is the nearest written node.
- **A diagnostic spells code with one printer.** A diagnostic quotes code through a canonical printer over nodes of the tree, not through the source text. The printer writes what `TrulicExpressionFormatter` writes.
- **Identity stays the same.** Each Logic Hash and each node location stays the same through the migration. Parity tests compare them.
- **One reader moves at a time.** A map between the Ast and the tree (`AstSyntaxMap`) gives each Ast node the node of the tree that it came from. A reader can read views while the core still keys on the Ast. The map marks each Ast node that the parser made up as desugared.

## Consequences

- The formatter reads each comment from the trivia of the tree and marks each comment that it writes. A comment that it does not write stops the format with TRULIC9002 at that comment. [ADR-0059](0059-formatter-checks-comment-order.md) adds a parse of the output, which checks that the comments keep their order.
- A code action edits a token or the trivia around it, not a text range it found by a pattern.
- A diagnostic that quotes code does not change when the author spaces the code in a different way.
- A mutation variant is text that the parser reads, so the generator cannot make a variant that no author can write.
- Each desugaring of the parser must move into a view or into the binder before the parser stops writing the Ast.
- A wrong node boundary in a production shows up as an `Error` node in a valid module, which the corpus tests report. A production that rewinds without the parser's `Reset` records a token twice; the parse then falls back to a flat tree, so the error cannot fail a compile.

## Alternatives considered

- **Every semantic reader reads the typed IR** (the decision before the amendment). A rule that judges what was written then reads nodes that the binder has resolved and folded, so the rule cannot see the spelling that it judges.
- **A tree with absolute positions and no green layer.** It is simpler, but a subtree cannot be shared between two trees, which an incremental reparse in the editor needs.
- **Trivia on the existing records.** It keeps one tree, but the records would still be what analysis needs and not what was written: a record built by a pass has no source text, so the tree could not promise to print back the source.
