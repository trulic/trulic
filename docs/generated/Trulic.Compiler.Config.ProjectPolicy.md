# Module: Trulic.Compiler.Config.ProjectPolicy

[Source file](../../src/Trulic.Compiler/Config/ProjectPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- member settings replace defaults, even with an explicit empty value · `Setting` · verified
- a workspace has neither references nor a host unit · `InvalidProjectSetting` · verified
- at least one page a reader can open · `MissingIndex` · verified
- a relative path with forward slashes · `PathIssue` · verified
- a recursive wildcard occupies its whole segment · `SegmentIssue` · verified

**Evidence in this build** · source `561451ec5a8d`

- **Build:** passed
- **Examples:** 33 passed ([Setting](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/function/53657474696e67) 10, [InvalidProjectSetting](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/function/496e76616c696450726f6a65637453657474696e67) 5, [MissingIndex](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/function/4d697373696e67496e646578) 3, [PathIssue](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/function/506174684973737565) 8, [SegmentIssue](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/function/5365676d656e744973737565) 7)
- **Claims about all inputs:** none
- **Outcomes:** 24 of 24 with passing evidence (24 by examples: [Setting](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/function/53657474696e67) 9, [PathIssue](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/function/506174684973737565) 8, [SegmentIssue](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/function/5365676d656e744973737565) 7)
- **Would we notice a change?** [33 changes](Trulic.Compiler.Config.ProjectPolicy.md#/evidence) · 33 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/536f75726365"></a>

### `private enum Source`

| Member | Value | Wire string |
|---|---|---|
| `Workspace` | 0 | `Workspace` |
| `Member` | 1 | `Member` |
| `Merge` | 2 | `Merge` |

<a id="/declarations/enum/476c6f624973737565"></a>

### `private enum GlobIssue`

| Member | Value | Wire string |
|---|---|---|
| `Empty` | 0 | `Empty` |
| `Negation` | 1 | `Negation` |
| `Absolute` | 2 | `Absolute` |
| `Backslash` | 3 | `Backslash` |
| `EmptySegment` | 4 | `EmptySegment` |
| `Current` | 5 | `Current` |
| `Parent` | 6 | `Parent` |
| `EmbeddedWildcard` | 7 | `EmbeddedWildcard` |

<a id="/declarations/function/53657474696e67"></a>

### `private pure Setting`(key: `String`, written: `Boolean`): [Source](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/enum/536f75726365)

Only a project owns files. A map inherits each entry separately.

**Rule:** cases of `key`

| case | result | shown by |
|---|---|---|
| `"layout"` | `Source.Member` | ["member settings replace defaults, even with an explicit empty value", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/1) |
| `"exclude"` | `Source.Member` | ["member settings replace defaults, even with an explicit empty value", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/2) |
| `"projects"` | `Source.Member` | ["member settings replace defaults, even with an explicit empty value", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/3) |
| `"references"` | `Source.Member` | ["member settings replace defaults, even with an explicit empty value", row 4](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/4) |
| `"trackers"` | `Source.Merge` | ["member settings replace defaults, even with an explicit empty value", row 5](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/5) |
| `"diagnostics"` | `Source.Merge` | ["member settings replace defaults, even with an explicit empty value", row 6](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/6) |
| `_` | `written ? Source.Member : Source.Workspace` | ["member settings replace defaults, even with an explicit empty value", row 10](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/10), ["member settings replace defaults, even with an explicit empty value", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/7), ["member settings replace defaults, even with an explicit empty value", row 8](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/8), ["member settings replace defaults, even with an explicit empty value", row 9](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/9) |

**Verified behaviors:**

- **member settings replace defaults, even with an explicit empty value** _[verified]_ — listed examples checked
  - <a id="/functions/Setting/verify/1/row/1"></a>`("layout", false)` == Source.Member _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/2"></a>`("exclude", false)` == Source.Member _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/3"></a>`("projects", false)` == Source.Member _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/4"></a>`("references", false)` == Source.Member _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/5"></a>`("trackers", true)` == Source.Merge _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/6"></a>`("diagnostics", false)` == Source.Merge _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/7"></a>`("verify", true)` == Source.Member _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/8"></a>`("verify", false)` == Source.Workspace _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/9"></a>`("docs", true)` == Source.Member _[verified]_ — returned a value
  - <a id="/functions/Setting/verify/1/row/10"></a>`("docs.source", false)` == Source.Workspace _[verified]_ — returned a value

**Evidence:** 9 outcomes · 9 by rows · CC 8

**Mutation:** 9 changes · 9 caught by examples

- `Source.Member -> Source.Merge` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/1)
- `Source.Member -> Source.Merge` (occurrence 2) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/2)
- `Source.Member -> Source.Merge` (occurrence 3) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/3)
- `Source.Member -> Source.Merge` (occurrence 4) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 4](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/4)
- `Source.Merge -> Source.Workspace` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 5](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/5)
- `Source.Merge -> Source.Workspace` (occurrence 2) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 6](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/6)
- `written ? … -> !written ? …` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 10](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/10), `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/7), `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 8](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/8), `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 9](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/9)
- `Source.Member -> Source.Merge` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/7), `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 9](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/9)
- `Source.Workspace -> Source.Member` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 10](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/10), `Trulic.Compiler.Config.ProjectPolicy.Setting` ["member settings replace defaults, even with an explicit empty value", row 8](Trulic.Compiler.Config.ProjectPolicy.md#/functions/Setting/verify/1/row/8)

<a id="/declarations/function/496e76616c696450726f6a65637453657474696e67"></a>

### `private pure InvalidProjectSetting`(workspace: `Boolean`, key: `String`, specified: `Boolean`): `Boolean`

**Rule:** `workspace && specified && (key == "references" || key == "layout")`

**Verified behaviors:**

- **a workspace has neither references nor a host unit** _[verified]_ — listed examples checked
  - <a id="/functions/InvalidProjectSetting/verify/1/row/1"></a>`(workspace: true, key: "references", specified: true)` == true _[verified]_ — returned a value
  - <a id="/functions/InvalidProjectSetting/verify/1/row/2"></a>`(workspace: true, key: "layout", specified: true)` == true _[verified]_ — returned a value
  - <a id="/functions/InvalidProjectSetting/verify/1/row/3"></a>`(workspace: true, key: "layout", specified: false)` == false _[verified]_ — returned a value
  - <a id="/functions/InvalidProjectSetting/verify/1/row/4"></a>`(workspace: false, key: "references", specified: true)` == false _[verified]_ — returned a value
  - <a id="/functions/InvalidProjectSetting/verify/1/row/5"></a>`(workspace: true, key: "exclude", specified: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 5 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/3), `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 4](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/4), `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 5](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/3), `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 4](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/4)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/1), `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/1), `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 5](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/5)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/2), `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` ["a workspace has neither references nor a host unit", row 5](Trulic.Compiler.Config.ProjectPolicy.md#/functions/InvalidProjectSetting/verify/1/row/5)

<a id="/declarations/function/4d697373696e67496e646578"></a>

### `private pure MissingIndex`(formats: `List<String>`): `Boolean`

**Rule:** `!formats.contains("markdown") && !formats.contains("html")`

**Verified behaviors:**

- **at least one page a reader can open** _[verified]_ — listed examples checked
  - <a id="/functions/MissingIndex/verify/1/row/1"></a>`["json"]` == true _[verified]_ — returned a value
  - <a id="/functions/MissingIndex/verify/1/row/2"></a>`["markdown"]` == false _[verified]_ — returned a value
  - <a id="/functions/MissingIndex/verify/1/row/3"></a>`["html", "json"]` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.MissingIndex` ["at least one page a reader can open", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/MissingIndex/verify/1/row/2), `Trulic.Compiler.Config.ProjectPolicy.MissingIndex` ["at least one page a reader can open", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/MissingIndex/verify/1/row/3)
- `!formats.contains("markdown") -> formats.contains("markdown")` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.MissingIndex` ["at least one page a reader can open", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/MissingIndex/verify/1/row/1), `Trulic.Compiler.Config.ProjectPolicy.MissingIndex` ["at least one page a reader can open", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/MissingIndex/verify/1/row/2)
- `!formats.contains("html") -> formats.contains("html")` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.MissingIndex` ["at least one page a reader can open", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/MissingIndex/verify/1/row/1), `Trulic.Compiler.Config.ProjectPolicy.MissingIndex` ["at least one page a reader can open", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/MissingIndex/verify/1/row/3)

<a id="/declarations/function/506174684973737565"></a>

### `private pure PathIssue`(pattern: `String`): Option\<[GlobIssue](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/enum/476c6f624973737565)\>

Path errors take precedence over a problem in one segment.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (pattern == "") {
        return Some(GlobIssue.Empty)
    }
    if (pattern.startsWith("!")) {
        return Some(GlobIssue.Negation)
    }
    if (pattern.startsWith("/")) {
        return Some(GlobIssue.Absolute)
    }
    if (pattern.contains("\\")) {
        return Some(GlobIssue.Backslash)
    }
    return None
}
```

</details>

**Verified behaviors:**

- **a relative path with forward slashes** _[verified]_ — listed examples checked
  - <a id="/functions/PathIssue/verify/1/row/1"></a>`""` == Some(GlobIssue.Empty) _[verified]_ — returned a value
  - <a id="/functions/PathIssue/verify/1/row/2"></a>`"!dir"` == Some(GlobIssue.Negation) _[verified]_ — returned a value
  - <a id="/functions/PathIssue/verify/1/row/3"></a>`"/dir"` == Some(GlobIssue.Absolute) _[verified]_ — returned a value
  - <a id="/functions/PathIssue/verify/1/row/4"></a>`"a\\b"` == Some(GlobIssue.Backslash) _[verified]_ — returned a value
  - <a id="/functions/PathIssue/verify/1/row/5"></a>`"a/**"` == None — inferred: `None: Option<GlobIssue>` _[verified]_ — returned a value
  - <a id="/functions/PathIssue/verify/1/row/6"></a>`"dir!"` == None — inferred: `None: Option<GlobIssue>` _[verified]_ — returned a value
  - <a id="/functions/PathIssue/verify/1/row/7"></a>`"!/a\\b"` == Some(GlobIssue.Negation) _[verified]_ — returned a value
  - <a id="/functions/PathIssue/verify/1/row/8"></a>`"/a\\b"` == Some(GlobIssue.Absolute) _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 11 changes · 11 caught by examples

- `if (pattern == "") { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/1), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/2), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/3), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 4](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/4), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 5](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/5), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 6](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/6), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/7), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 8](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/8)
- `GlobIssue.Empty -> GlobIssue.Negation` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/1)
- `if (pattern.startsWith("!")) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/2), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/7)
- `pattern.startsWith("!") -> pattern.endsWith("!")` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/2), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 6](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/6), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/7)
- `GlobIssue.Negation -> GlobIssue.Absolute` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/2), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/7)
- `if (pattern.startsWith("/")) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/3), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 8](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/8)
- `pattern.startsWith("/") -> pattern.endsWith("/")` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/3), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 8](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/8)
- `GlobIssue.Absolute -> GlobIssue.Backslash` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/3), `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 8](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/8)
- `if (pattern.contains("\\")) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 4](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/4)
- `GlobIssue.Backslash -> GlobIssue.EmptySegment` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.PathIssue` ["a relative path with forward slashes", row 4](Trulic.Compiler.Config.ProjectPolicy.md#/functions/PathIssue/verify/1/row/4)

<a id="/declarations/function/5365676d656e744973737565"></a>

### `private pure SegmentIssue`(segment: `String`): Option\<[GlobIssue](Trulic.Compiler.Config.ProjectPolicy.md#/declarations/enum/476c6f624973737565)\>

**Rule:** cases of `segment`

| case | result | shown by |
|---|---|---|
| `""` | `Some(GlobIssue.EmptySegment)` | ["a recursive wildcard occupies its whole segment", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/1) |
| `"."` | `Some(GlobIssue.Current)` | ["a recursive wildcard occupies its whole segment", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/2) |
| `".."` | `Some(GlobIssue.Parent)` | ["a recursive wildcard occupies its whole segment", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/3) |
| `"**"` | `None` | ["a recursive wildcard occupies its whole segment", row 4](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/4) |
| `_` | `segment.contains("**") ? Some(GlobIssue.EmbeddedWildcard) : None` | ["a recursive wildcard occupies its whole segment", row 5](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/5), ["a recursive wildcard occupies its whole segment", row 6](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/6), ["a recursive wildcard occupies its whole segment", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/7) |

**Verified behaviors:**

- **a recursive wildcard occupies its whole segment** _[verified]_ — listed examples checked
  - <a id="/functions/SegmentIssue/verify/1/row/1"></a>`""` == Some(GlobIssue.EmptySegment) _[verified]_ — returned a value
  - <a id="/functions/SegmentIssue/verify/1/row/2"></a>`"."` == Some(GlobIssue.Current) _[verified]_ — returned a value
  - <a id="/functions/SegmentIssue/verify/1/row/3"></a>`".."` == Some(GlobIssue.Parent) _[verified]_ — returned a value
  - <a id="/functions/SegmentIssue/verify/1/row/4"></a>`"**"` == None — inferred: `None: Option<GlobIssue>` _[verified]_ — returned a value
  - <a id="/functions/SegmentIssue/verify/1/row/5"></a>`"*"` == None — inferred: `None: Option<GlobIssue>` _[verified]_ — returned a value
  - <a id="/functions/SegmentIssue/verify/1/row/6"></a>`"x**y"` == Some(GlobIssue.EmbeddedWildcard) _[verified]_ — returned a value
  - <a id="/functions/SegmentIssue/verify/1/row/7"></a>`"*.trulic"` == None — inferred: `None: Option<GlobIssue>` _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 6

**Mutation:** 5 changes · 5 caught by examples

- `GlobIssue.EmptySegment -> GlobIssue.Current` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.SegmentIssue` ["a recursive wildcard occupies its whole segment", row 1](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/1)
- `GlobIssue.Current -> GlobIssue.Parent` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.SegmentIssue` ["a recursive wildcard occupies its whole segment", row 2](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/2)
- `GlobIssue.Parent -> GlobIssue.EmbeddedWildcard` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.SegmentIssue` ["a recursive wildcard occupies its whole segment", row 3](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/3)
- `segment.contains("**") ? … -> !segment.contains("**") ? …` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.SegmentIssue` ["a recursive wildcard occupies its whole segment", row 5](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/5), `Trulic.Compiler.Config.ProjectPolicy.SegmentIssue` ["a recursive wildcard occupies its whole segment", row 6](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/6), `Trulic.Compiler.Config.ProjectPolicy.SegmentIssue` ["a recursive wildcard occupies its whole segment", row 7](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/7)
- `GlobIssue.EmbeddedWildcard -> GlobIssue.Empty` (occurrence 1) caught by `Trulic.Compiler.Config.ProjectPolicy.SegmentIssue` ["a recursive wildcard occupies its whole segment", row 6](Trulic.Compiler.Config.ProjectPolicy.md#/functions/SegmentIssue/verify/1/row/6)

## Verification work

- `Trulic.Compiler.Config.ProjectPolicy.Setting` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Config.ProjectPolicy.InvalidProjectSetting` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Boundary 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Config.ProjectPolicy.MissingIndex` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 3, Boundary 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Config.ProjectPolicy.PathIssue` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 8, Boundary 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Config.ProjectPolicy.SegmentIssue` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 5, Draw 5. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 5, failures 0, unresolved 5.
- Inputs from the budget 50. Evaluator calls 50, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 24 outcomes · 24 by rows · CC 21

**Mutation:** 33 changes · 33 caught by examples

## Trust

No trust entries.

