# Module: Trulic.Lsp.EditorPolicy

[Source file](../../src/Trulic.Lsp/EditorPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Scenarios

- punctuation and the enclosing declaration · `Context` · verified
- where a typed blank may supply values · `TryValue` · verified
- values in an argument position · `Rank` · verified
- watcher notifications · `Route` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 34 passed ([Context](Trulic.Lsp.EditorPolicy.md#/declarations/function/436f6e74657874) 10, [TryValue](Trulic.Lsp.EditorPolicy.md#/declarations/function/54727956616c7565) 6, [Rank](Trulic.Lsp.EditorPolicy.md#/declarations/function/52616e6b) 6, [Route](Trulic.Lsp.EditorPolicy.md#/declarations/function/526f757465) 12)
- **Claims about all inputs:** none
- **Outcomes:** 31 of 31 with passing evidence (31 by examples: [Context](Trulic.Lsp.EditorPolicy.md#/declarations/function/436f6e74657874) 10, [TryValue](Trulic.Lsp.EditorPolicy.md#/declarations/function/54727956616c7565) 6, [Rank](Trulic.Lsp.EditorPolicy.md#/declarations/function/52616e6b) 4, [Route](Trulic.Lsp.EditorPolicy.md#/declarations/function/526f757465) 11)
- **Would we notice a change?** [43 changes](Trulic.Lsp.EditorPolicy.md#/evidence) · 43 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/437572736f72546f6b656e"></a>

### `private enum CursorToken`

| Member | Value | Wire string |
|---|---|---|
| `Start` | 0 | `Start` |
| `Ternary` | 1 | `Ternary` |
| `Dot` | 2 | `Dot` |
| `Colon` | 3 | `Colon` |
| `Expression` | 4 | `Expression` |
| `Other` | 5 | `Other` |

<a id="/declarations/enum/456e636c6f73757265"></a>

### `private enum Enclosure`

| Member | Value | Wire string |
|---|---|---|
| `Transitions` | 0 | `Transitions` |
| `Function` | 1 | `Function` |
| `Enum` | 2 | `Enum` |
| `Type` | 3 | `Type` |
| `Other` | 4 | `Other` |

<a id="/declarations/enum/436f6d706c6574696f6e436f6e74657874"></a>

### `private enum CompletionContext`

| Member | Value | Wire string |
|---|---|---|
| `TopLevel` | 0 | `TopLevel` |
| `TypePosition` | 1 | `TypePosition` |
| `FunctionBody` | 2 | `FunctionBody` |
| `MemberAccess` | 3 | `MemberAccess` |
| `EnumBody` | 4 | `EnumBody` |
| `TransitionsBody` | 5 | `TransitionsBody` |

<a id="/declarations/enum/43616e646964617465"></a>

### `private enum Candidate`

| Member | Value | Wire string |
|---|---|---|
| `Local` | 0 | `Local` |
| `Declaration` | 1 | `Declaration` |
| `Keyword` | 2 | `Keyword` |

<a id="/declarations/enum/53756767657374696f6e52616e6b"></a>

### `private enum SuggestionRank`

| Member | Value | Wire string |
|---|---|---|
| `Expected` | 0 | `Expected` |
| `Label` | 1 | `Label` |
| `Local` | 2 | `Local` |
| `Other` | 3 | `Other` |
| `Keyword` | 4 | `Keyword` |

<a id="/declarations/enum/5761746368656446696c65"></a>

### `private enum WatchedFile`

| Member | Value | Wire string |
|---|---|---|
| `Config` | 0 | `Config` |
| `Host` | 1 | `Host` |
| `MutationResults` | 2 | `MutationResults` |
| `MutationProgress` | 3 | `MutationProgress` |
| `Exploration` | 4 | `Exploration` |
| `Source` | 5 | `Source` |
| `Other` | 6 | `Other` |

<a id="/declarations/enum/4368616e6765"></a>

### `private enum Change`

| Member | Value | Wire string |
|---|---|---|
| `Created` | 0 | `Created` |
| `Changed` | 1 | `Changed` |
| `Deleted` | 2 | `Deleted` |
| `Unknown` | 3 | `Unknown` |

<a id="/declarations/enum/46696c65416374696f6e"></a>

### `private enum FileAction`

| Member | Value | Wire string |
|---|---|---|
| `Config` | 0 | `Config` |
| `Host` | 1 | `Host` |
| `Results` | 2 | `Results` |
| `Progress` | 3 | `Progress` |
| `Reload` | 4 | `Reload` |
| `DeleteAndReload` | 5 | `DeleteAndReload` |
| `Delete` | 6 | `Delete` |
| `Load` | 7 | `Load` |
| `Ignore` | 8 | `Ignore` |

<a id="/declarations/function/436f6e74657874"></a>

### `private pure Context`(previous: [CursorToken](Trulic.Lsp.EditorPolicy.md#/declarations/enum/437572736f72546f6b656e), inside: [Enclosure](Trulic.Lsp.EditorPolicy.md#/declarations/enum/456e636c6f73757265)): [CompletionContext](Trulic.Lsp.EditorPolicy.md#/declarations/enum/436f6d706c6574696f6e436f6e74657874)

A ternary opens an expression even in a transition. A plain colon
in that block starts an arrow. A dot always asks for members.

**Rule:** decision table

| `previous` | `inside` | result | shown by |
|---|---|---|---|
| `Start` | `_` | `CompletionContext.TopLevel` | ["punctuation and the enclosing declaration", row 1](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/1) |
| `Ternary` | `_` | `CompletionContext.FunctionBody` | ["punctuation and the enclosing declaration", row 2](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/2) |
| `Dot` | `_` | `CompletionContext.MemberAccess` | ["punctuation and the enclosing declaration", row 3](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/3) |
| `_` | `Transitions` | `CompletionContext.TransitionsBody` | ["punctuation and the enclosing declaration", row 4](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/4) |
| `Colon` | `_` | `CompletionContext.TypePosition` | ["punctuation and the enclosing declaration", row 5](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/5) |
| `_` | `Function` | `CompletionContext.FunctionBody` | ["punctuation and the enclosing declaration", row 6](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/6) |
| `_` | `Enum` | `CompletionContext.EnumBody` | ["punctuation and the enclosing declaration", row 7](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/7) |
| `_` | `Type` | `CompletionContext.TypePosition` | ["punctuation and the enclosing declaration", row 8](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/8) |
| `Expression` | `_` | `CompletionContext.FunctionBody` | ["punctuation and the enclosing declaration", row 9](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/9) |
| `_` | `_` | `CompletionContext.TopLevel` | ["punctuation and the enclosing declaration", row 10](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/10) |

**Verified behaviors:**

- **punctuation and the enclosing declaration** _[verified]_ — listed examples checked
  - <a id="/functions/Context/verify/1/row/1"></a>`(CursorToken.Start, Enclosure.Transitions)` == CompletionContext.TopLevel _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/2"></a>`(CursorToken.Ternary, Enclosure.Transitions)` == CompletionContext.FunctionBody _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/3"></a>`(CursorToken.Dot, Enclosure.Transitions)` == CompletionContext.MemberAccess _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/4"></a>`(CursorToken.Colon, Enclosure.Transitions)` == CompletionContext.TransitionsBody _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/5"></a>`(CursorToken.Colon, Enclosure.Function)` == CompletionContext.TypePosition _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/6"></a>`(CursorToken.Other, Enclosure.Function)` == CompletionContext.FunctionBody _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/7"></a>`(CursorToken.Expression, Enclosure.Enum)` == CompletionContext.EnumBody _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/8"></a>`(CursorToken.Expression, Enclosure.Type)` == CompletionContext.TypePosition _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/9"></a>`(CursorToken.Expression, Enclosure.Other)` == CompletionContext.FunctionBody _[verified]_ — returned a value
  - <a id="/functions/Context/verify/1/row/10"></a>`(CursorToken.Other, Enclosure.Other)` == CompletionContext.TopLevel _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 10

**Mutation:** 17 changes · 17 caught by examples

- `(Start, _); (_, Transitions) -> (_, Transitions); (Start, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 1](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/1)
- `CompletionContext.TopLevel -> CompletionContext.TypePosition` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 1](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/1)
- `(Ternary, _); (_, Transitions) -> (_, Transitions); (Ternary, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 2](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/2)
- `CompletionContext.FunctionBody -> CompletionContext.MemberAccess` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 2](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/2)
- `(Dot, _); (_, Transitions) -> (_, Transitions); (Dot, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 3](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/3)
- `CompletionContext.MemberAccess -> CompletionContext.EnumBody` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 3](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/3)
- `(_, Transitions); (Colon, _) -> (Colon, _); (_, Transitions)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 4](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/4)
- `CompletionContext.TransitionsBody -> CompletionContext.TopLevel` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 4](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/4)
- `(Colon, _); (_, Function) -> (_, Function); (Colon, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 5](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/5)
- `CompletionContext.TypePosition -> CompletionContext.FunctionBody` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 5](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/5)
- `CompletionContext.FunctionBody -> CompletionContext.MemberAccess` (occurrence 2) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 6](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/6)
- `(_, Enum); (Expression, _) -> (Expression, _); (_, Enum)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 7](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/7)
- `CompletionContext.EnumBody -> CompletionContext.TransitionsBody` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 7](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/7)
- `(_, Type); (Expression, _) -> (Expression, _); (_, Type)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 8](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/8)
- `CompletionContext.TypePosition -> CompletionContext.FunctionBody` (occurrence 2) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 8](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/8)
- `CompletionContext.FunctionBody -> CompletionContext.MemberAccess` (occurrence 3) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 9](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/9)
- `CompletionContext.TopLevel -> CompletionContext.TypePosition` (occurrence 2) caught by `Trulic.Lsp.EditorPolicy.Context` ["punctuation and the enclosing declaration", row 10](Trulic.Lsp.EditorPolicy.md#/functions/Context/verify/1/row/10)

<a id="/declarations/function/54727956616c7565"></a>

### `private pure TryValue`(context: [CompletionContext](Trulic.Lsp.EditorPolicy.md#/declarations/enum/436f6d706c6574696f6e436f6e74657874)): `Boolean`

**Rule:** cases of `context`

| case | result | shown by |
|---|---|---|
| `MemberAccess` | `false` | ["where a typed blank may supply values", row 1](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/1) |
| `TransitionsBody` | `false` | ["where a typed blank may supply values", row 2](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/2) |
| `EnumBody` | `false` | ["where a typed blank may supply values", row 3](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/3) |
| `TopLevel` | `true` | ["where a typed blank may supply values", row 4](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/4) |
| `TypePosition` | `true` | ["where a typed blank may supply values", row 5](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/5) |
| `FunctionBody` | `true` | ["where a typed blank may supply values", row 6](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/6) |

**Verified behaviors:**

- **where a typed blank may supply values** _[verified]_ — listed examples checked
  - <a id="/functions/TryValue/verify/1/row/1"></a>`CompletionContext.MemberAccess` == false _[verified]_ — returned `false`
  - <a id="/functions/TryValue/verify/1/row/2"></a>`CompletionContext.TransitionsBody` == false _[verified]_ — returned `false`
  - <a id="/functions/TryValue/verify/1/row/3"></a>`CompletionContext.EnumBody` == false _[verified]_ — returned `false`
  - <a id="/functions/TryValue/verify/1/row/4"></a>`CompletionContext.TopLevel` == true _[verified]_ — returned `true`
  - <a id="/functions/TryValue/verify/1/row/5"></a>`CompletionContext.TypePosition` == true _[verified]_ — returned `true`
  - <a id="/functions/TryValue/verify/1/row/6"></a>`CompletionContext.FunctionBody` == true _[verified]_ — returned `true`

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 changes · 6 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.TryValue` ["where a typed blank may supply values", row 1](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/1)
- `false -> true` (occurrence 2) caught by `Trulic.Lsp.EditorPolicy.TryValue` ["where a typed blank may supply values", row 2](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/2)
- `false -> true` (occurrence 3) caught by `Trulic.Lsp.EditorPolicy.TryValue` ["where a typed blank may supply values", row 3](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/3)
- `true -> false` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.TryValue` ["where a typed blank may supply values", row 4](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/4)
- `true -> false` (occurrence 2) caught by `Trulic.Lsp.EditorPolicy.TryValue` ["where a typed blank may supply values", row 5](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/5)
- `true -> false` (occurrence 3) caught by `Trulic.Lsp.EditorPolicy.TryValue` ["where a typed blank may supply values", row 6](Trulic.Lsp.EditorPolicy.md#/functions/TryValue/verify/1/row/6)

<a id="/declarations/function/52616e6b"></a>

### `private pure Rank`(candidate: [Candidate](Trulic.Lsp.EditorPolicy.md#/declarations/enum/43616e646964617465), fits: `Boolean`): [SuggestionRank](Trulic.Lsp.EditorPolicy.md#/declarations/enum/53756767657374696f6e52616e6b)

Values that fit the expected type precede the remaining argument labels.

**Rule:** decision table

| `candidate` | `fits` | result | shown by |
|---|---|---|---|
| `_` | `true` | `SuggestionRank.Expected` | ["values in an argument position", row 1](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/1), ["values in an argument position", row 2](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/2), ["values in an argument position", row 3](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/3) |
| `Local` | `false` | `SuggestionRank.Local` | ["values in an argument position", row 4](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/4) |
| `Declaration` | `false` | `SuggestionRank.Other` | ["values in an argument position", row 5](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/5) |
| `Keyword` | `false` | `SuggestionRank.Keyword` | ["values in an argument position", row 6](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/6) |

**Verified behaviors:**

- **values in an argument position** _[verified]_ — listed examples checked
  - <a id="/functions/Rank/verify/1/row/1"></a>`(Candidate.Local, true)` == SuggestionRank.Expected _[verified]_ — returned a value
  - <a id="/functions/Rank/verify/1/row/2"></a>`(Candidate.Declaration, true)` == SuggestionRank.Expected _[verified]_ — returned a value
  - <a id="/functions/Rank/verify/1/row/3"></a>`(Candidate.Keyword, true)` == SuggestionRank.Expected _[verified]_ — returned a value
  - <a id="/functions/Rank/verify/1/row/4"></a>`(Candidate.Local, false)` == SuggestionRank.Local _[verified]_ — returned a value
  - <a id="/functions/Rank/verify/1/row/5"></a>`(Candidate.Declaration, false)` == SuggestionRank.Other _[verified]_ — returned a value
  - <a id="/functions/Rank/verify/1/row/6"></a>`(Candidate.Keyword, false)` == SuggestionRank.Keyword _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `SuggestionRank.Expected -> SuggestionRank.Label` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Rank` ["values in an argument position", row 1](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/1), `Trulic.Lsp.EditorPolicy.Rank` ["values in an argument position", row 2](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/2), `Trulic.Lsp.EditorPolicy.Rank` ["values in an argument position", row 3](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/3)
- `SuggestionRank.Local -> SuggestionRank.Other` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Rank` ["values in an argument position", row 4](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/4)
- `SuggestionRank.Other -> SuggestionRank.Keyword` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Rank` ["values in an argument position", row 5](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/5)
- `SuggestionRank.Keyword -> SuggestionRank.Expected` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Rank` ["values in an argument position", row 6](Trulic.Lsp.EditorPolicy.md#/functions/Rank/verify/1/row/6)

<a id="/declarations/function/526f757465"></a>

### `private pure Route`(file: [WatchedFile](Trulic.Lsp.EditorPolicy.md#/declarations/enum/5761746368656446696c65), change: [Change](Trulic.Lsp.EditorPolicy.md#/declarations/enum/4368616e6765), projects: `Boolean`): [FileAction](Trulic.Lsp.EditorPolicy.md#/declarations/enum/46696c65416374696f6e)

A new or deleted source can change which projects own files.
Drop the disk copy of a deleted file before the projects open again.

**Rule:** decision table

| `file` | `change` | `projects` | result | shown by |
|---|---|---|---|---|
| `Config` | `_` | `_` | `FileAction.Config` | ["watcher notifications", row 1](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/1) |
| `Host` | `_` | `_` | `FileAction.Host` | ["watcher notifications", row 2](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/2) |
| `MutationResults` | `_` | `_` | `FileAction.Results` | ["watcher notifications", row 3](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/3) |
| `MutationProgress` | `_` | `_` | `FileAction.Progress` | ["watcher notifications", row 4](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/4) |
| `Exploration` | `_` | `_` | `FileAction.Results` | ["watcher notifications", row 5](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/5) |
| `_` | `Deleted` | `true` | `FileAction.DeleteAndReload` | ["watcher notifications", row 6](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/6) |
| `_` | `Created` | `true` | `FileAction.Reload` | ["watcher notifications", row 7](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/7) |
| `_` | `Deleted` | `false` | `FileAction.Delete` | ["watcher notifications", row 8](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/8) |
| `Source` | `Created` | `false` | `FileAction.Load` | ["watcher notifications", row 9](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/9) |
| `Source` | `Changed` | `_` | `FileAction.Load` | ["watcher notifications", row 10](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/10) |
| `_` | `_` | `_` | `FileAction.Ignore` | ["watcher notifications", row 11](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/11), ["watcher notifications", row 12](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/12) |

**Verified behaviors:**

- **watcher notifications** _[verified]_ — listed examples checked
  - <a id="/functions/Route/verify/1/row/1"></a>`(WatchedFile.Config, Change.Deleted, true)` == FileAction.Config _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/2"></a>`(WatchedFile.Host, Change.Deleted, true)` == FileAction.Host _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/3"></a>`(WatchedFile.MutationResults, Change.Deleted, true)` == FileAction.Results _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/4"></a>`(WatchedFile.MutationProgress, Change.Deleted, true)` == FileAction.Progress _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/5"></a>`(WatchedFile.Exploration, Change.Deleted, true)` == FileAction.Results _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/6"></a>`(WatchedFile.Source, Change.Deleted, true)` == FileAction.DeleteAndReload _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/7"></a>`(WatchedFile.Other, Change.Created, true)` == FileAction.Reload _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/8"></a>`(WatchedFile.Source, Change.Deleted, false)` == FileAction.Delete _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/9"></a>`(WatchedFile.Source, Change.Created, false)` == FileAction.Load _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/10"></a>`(WatchedFile.Source, Change.Changed, true)` == FileAction.Load _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/11"></a>`(WatchedFile.Other, Change.Changed, true)` == FileAction.Ignore _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/12"></a>`(WatchedFile.Source, Change.Unknown, false)` == FileAction.Ignore _[verified]_ — returned a value

**Evidence:** 11 outcomes · 11 by rows · CC 11

**Mutation:** 16 changes · 16 caught by examples

- `(Config, _, _); (_, Deleted, true) -> (_, Deleted, true); (Config, _, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 1](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/1)
- `FileAction.Config -> FileAction.Host` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 1](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/1)
- `(Host, _, _); (_, Deleted, true) -> (_, Deleted, true); (Host, _, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 2](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/2)
- `FileAction.Host -> FileAction.Results` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 2](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/2)
- `(MutationResults, _, _); (_, Deleted, true) -> (_, Deleted, true); (MutationResults, _, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 3](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/3)
- `FileAction.Results -> FileAction.Progress` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 3](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/3)
- `(MutationProgress, _, _); (_, Deleted, true) -> (_, Deleted, true); (MutationProgress, _, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 4](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/4)
- `FileAction.Progress -> FileAction.Reload` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 4](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/4)
- `(Exploration, _, _); (_, Deleted, true) -> (_, Deleted, true); (Exploration, _, _)` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 5](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/5)
- `FileAction.Results -> FileAction.Progress` (occurrence 2) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 5](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/5)
- `FileAction.DeleteAndReload -> FileAction.Delete` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 6](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/6)
- `FileAction.Reload -> FileAction.DeleteAndReload` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 7](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/7)
- `FileAction.Delete -> FileAction.Load` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 8](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/8)
- `FileAction.Load -> FileAction.Ignore` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 9](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/9)
- `FileAction.Load -> FileAction.Ignore` (occurrence 2) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 10](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/10)
- `FileAction.Ignore -> FileAction.Config` (occurrence 1) caught by `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 11](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/11), `Trulic.Lsp.EditorPolicy.Route` ["watcher notifications", row 12](Trulic.Lsp.EditorPolicy.md#/functions/Route/verify/1/row/12)

## Verification work

- `Trulic.Lsp.EditorPolicy.Context` arguments · routine check · checked the full admitted domain. Population 30 before admission. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 10, Enumeration 28, Draw 3. Independent draws 3. Generator 5, seed 42.
- `Trulic.Lsp.EditorPolicy.TryValue` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.EditorPolicy.Rank` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Lsp.EditorPolicy.Route` arguments · routine check · checked the full admitted domain. Population 56 before admission. Distinct inputs 56 of 56, checked 56, excluded 0, lost 0. Evaluator calls 56. Evaluator only. Sources Example 12, Enumeration 56, Draw 5. Independent draws 5. Generator 5, seed 42.
- Exploration · questions 4, failures 0, unresolved 0.
- Inputs from the budget 98. Evaluator calls 98, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 31 outcomes · 31 by rows · CC 31

**Mutation:** 43 changes · 43 caught by examples

## Trust

No trust entries.

