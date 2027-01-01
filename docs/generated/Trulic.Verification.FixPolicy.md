# Module: Trulic.Verification.FixPolicy

[Source file](../../src/Trulic.Verification/FixPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- recognized values and the fallback · `Suggest` · verified
- only a safe edit without opt-in can run automatically · `WrittenEdit` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 31 passed ([Suggest](Trulic.Verification.FixPolicy.md#/declarations/function/53756767657374) 15, [WrittenEdit](Trulic.Verification.FixPolicy.md#/declarations/function/5772697474656e45646974) 16)
- **Claims about all inputs:** none
- **Outcomes:** 36 of 36 with passing evidence (36 by examples: [Suggest](Trulic.Verification.FixPolicy.md#/declarations/function/53756767657374) 15, [WrittenEdit](Trulic.Verification.FixPolicy.md#/declarations/function/5772697474656e45646974) 21)
- **Would we notice a change?** [35 changes](Trulic.Verification.FixPolicy.md#/evidence) · 35 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/53756767657374696f6e"></a>

### `private enum Suggestion`

| Member | Value | Wire string |
|---|---|---|
| `RowLabels` | 0 | `RowLabels` |
| `ForallBinding` | 1 | `ForallBinding` |
| `ValueName` | 2 | `ValueName` |
| `MemberSpelling` | 3 | `MemberSpelling` |
| `RejectionMatch` | 4 | `RejectionMatch` |
| `DeadOutcome` | 5 | `DeadOutcome` |
| `SuggestedRow` | 6 | `SuggestedRow` |
| `MissingCases` | 7 | `MissingCases` |
| `BlankRow` | 8 | `BlankRow` |
| `MissingFact` | 9 | `MissingFact` |
| `Landing` | 10 | `Landing` |
| `NoSuggestion` | 11 | `NoSuggestion` |

<a id="/declarations/enum/45646974"></a>

### `private enum Edit`

| Member | Value | Wire string |
|---|---|---|
| `Rejection` | 0 | `Rejection` |
| `Automatic` | 1 | `Automatic` |
| `Preferred` | 2 | `Preferred` |
| `Optional` | 3 | `Optional` |

<a id="/declarations/function/53756767657374"></a>

### `private pure Suggest`(code: `String`): [Suggestion](Trulic.Verification.FixPolicy.md#/declarations/enum/53756767657374696f6e)

**Rule:** cases of `code`

| case | result | shown by |
|---|---|---|
| `"TRULIC6006"` | `Suggestion.RowLabels` | ["recognized values and the fallback", row 1](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/1) |
| `"TRULIC2184"` | `Suggestion.ForallBinding` | ["recognized values and the fallback", row 2](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/2) |
| `"TRULIC2165"` | `Suggestion.ValueName` | ["recognized values and the fallback", row 3](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/3) |
| `"TRULIC2175"` | `Suggestion.MemberSpelling` | ["recognized values and the fallback", row 4](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/4) |
| `"TRULIC2098"` | `Suggestion.RejectionMatch` | ["recognized values and the fallback", row 5](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/5) |
| `"TRULIC2131"` | `Suggestion.RejectionMatch` | ["recognized values and the fallback", row 6](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/6) |
| `"TRULIC3022"` | `Suggestion.DeadOutcome` | ["recognized values and the fallback", row 7](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/7) |
| `"TRULIC3005"` | `Suggestion.SuggestedRow` | ["recognized values and the fallback", row 8](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/8) |
| `"TRULIC3017"` | `Suggestion.SuggestedRow` | ["recognized values and the fallback", row 9](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/9) |
| `"TRULIC2077"` | `Suggestion.MissingCases` | ["recognized values and the fallback", row 10](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/10) |
| `"TRULIC3001"` | `Suggestion.BlankRow` | ["recognized values and the fallback", row 11](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/11) |
| `"TRULIC3002"` | `Suggestion.BlankRow` | ["recognized values and the fallback", row 12](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/12) |
| `"TRULIC2029"` | `Suggestion.MissingFact` | ["recognized values and the fallback", row 13](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/13) |
| `"TRULIC3020"` | `Suggestion.Landing` | ["recognized values and the fallback", row 14](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/14) |
| `_` | `Suggestion.NoSuggestion` | ["recognized values and the fallback", row 15](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/15) |

**Verified behaviors:**

- **recognized values and the fallback** _[verified]_ — listed examples checked
  - <a id="/functions/Suggest/verify/1/row/1"></a>`"TRULIC6006"` == Suggestion.RowLabels _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/2"></a>`"TRULIC2184"` == Suggestion.ForallBinding _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/3"></a>`"TRULIC2165"` == Suggestion.ValueName _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/4"></a>`"TRULIC2175"` == Suggestion.MemberSpelling _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/5"></a>`"TRULIC2098"` == Suggestion.RejectionMatch _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/6"></a>`"TRULIC2131"` == Suggestion.RejectionMatch _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/7"></a>`"TRULIC3022"` == Suggestion.DeadOutcome _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/8"></a>`"TRULIC3005"` == Suggestion.SuggestedRow _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/9"></a>`"TRULIC3017"` == Suggestion.SuggestedRow _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/10"></a>`"TRULIC2077"` == Suggestion.MissingCases _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/11"></a>`"TRULIC3001"` == Suggestion.BlankRow _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/12"></a>`"TRULIC3002"` == Suggestion.BlankRow _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/13"></a>`"TRULIC2029"` == Suggestion.MissingFact _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/14"></a>`"TRULIC3020"` == Suggestion.Landing _[verified]_ — returned a value
  - <a id="/functions/Suggest/verify/1/row/15"></a>`"TRULIC2001"` == Suggestion.NoSuggestion _[verified]_ — returned a value

**Evidence:** 15 outcomes · 15 by rows · CC 15

**Mutation:** 15 changes · 15 caught by examples

- `Suggestion.RowLabels -> Suggestion.ForallBinding` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 1](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/1)
- `Suggestion.ForallBinding -> Suggestion.ValueName` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 2](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/2)
- `Suggestion.ValueName -> Suggestion.MemberSpelling` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 3](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/3)
- `Suggestion.MemberSpelling -> Suggestion.RejectionMatch` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 4](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/4)
- `Suggestion.RejectionMatch -> Suggestion.DeadOutcome` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 5](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/5)
- `Suggestion.RejectionMatch -> Suggestion.DeadOutcome` (occurrence 2) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 6](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/6)
- `Suggestion.DeadOutcome -> Suggestion.SuggestedRow` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 7](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/7)
- `Suggestion.SuggestedRow -> Suggestion.MissingCases` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 8](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/8)
- `Suggestion.SuggestedRow -> Suggestion.MissingCases` (occurrence 2) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 9](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/9)
- `Suggestion.MissingCases -> Suggestion.BlankRow` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 10](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/10)
- `Suggestion.BlankRow -> Suggestion.MissingFact` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 11](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/11)
- `Suggestion.BlankRow -> Suggestion.MissingFact` (occurrence 2) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 12](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/12)
- `Suggestion.MissingFact -> Suggestion.Landing` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 13](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/13)
- `Suggestion.Landing -> Suggestion.NoSuggestion` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 14](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/14)
- `Suggestion.NoSuggestion -> Suggestion.RowLabels` (occurrence 1) caught by `Trulic.Verification.FixPolicy.Suggest` ["recognized values and the fallback", row 15](Trulic.Verification.FixPolicy.md#/functions/Suggest/verify/1/row/15)

<a id="/declarations/function/5772697474656e45646974"></a>

### `private pure WrittenEdit`(code: `String`, optIn: `Boolean`): [Edit](Trulic.Verification.FixPolicy.md#/declarations/enum/45646974)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (code == "TRULIC3003" || code == "TRULIC2100") {
        return Edit.Rejection
    }
    if (optIn) {
        return Edit.Optional
    }
    return match code {
        "TRULIC2230" => Edit.Automatic
        "TRULIC2209" => Edit.Automatic
        "TRULIC2002" => Edit.Automatic
        "TRULIC2001" => Edit.Automatic
        "TRULIC2232" => Edit.Automatic
        "TRULIC2212" => Edit.Automatic
        "TRULIC2214" => Edit.Automatic
        "TRULIC2220" => Edit.Automatic
        "TRULIC2225" => Edit.Automatic
        "TRULIC2217" => Edit.Automatic
        "TRULIC2178" => Edit.Automatic
        "TRULIC9001" => Edit.Automatic
        _ => Edit.Preferred
    }
}
```

</details>

**Verified behaviors:**

- **only a safe edit without opt-in can run automatically** _[verified]_ — listed examples checked
  - <a id="/functions/WrittenEdit/verify/1/row/1"></a>`("TRULIC3003", false)` == Edit.Rejection _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/2"></a>`("TRULIC2100", true)` == Edit.Rejection _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/3"></a>`("TRULIC2230", true)` == Edit.Optional _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/4"></a>`("TRULIC2077", false)` == Edit.Preferred _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/5"></a>`("TRULIC2230", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/6"></a>`("TRULIC2209", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/7"></a>`("TRULIC2002", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/8"></a>`("TRULIC2001", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/9"></a>`("TRULIC2232", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/10"></a>`("TRULIC2212", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/11"></a>`("TRULIC2214", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/12"></a>`("TRULIC2220", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/13"></a>`("TRULIC2225", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/14"></a>`("TRULIC2217", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/15"></a>`("TRULIC2178", false)` == Edit.Automatic _[verified]_ — returned a value
  - <a id="/functions/WrittenEdit/verify/1/row/16"></a>`("TRULIC9001", false)` == Edit.Automatic _[verified]_ — returned a value

**Evidence:** 21 outcomes · 21 by rows · CC 16

**Mutation:** 20 changes · 20 caught by examples

- `if (code == "TRULIC3003" || code == "TRULIC2100") { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 1](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/1), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 2](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/2)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 1](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/1), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 2](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 1](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/1), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 10](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/10), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 11](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/11), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 12](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/12), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 13](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/13), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 14](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/14), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 15](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/15), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 16](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/16), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 3](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/3), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 4](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/4), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 5](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/5), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 6](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/6), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 7](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/7), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 8](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/8), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 9](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/9)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 10](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/10), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 11](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/11), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 12](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/12), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 13](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/13), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 14](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/14), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 15](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/15), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 16](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/16), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 2](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/2), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 3](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/3), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 4](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/4), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 5](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/5), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 6](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/6), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 7](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/7), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 8](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/8), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 9](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/9)
- `Edit.Rejection -> Edit.Automatic` (occurrence 1) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 1](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/1), `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 2](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/2)
- `if (optIn) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 3](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/3)
- `Edit.Optional -> Edit.Rejection` (occurrence 1) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 3](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/3)
- `Edit.Automatic -> Edit.Preferred` (occurrence 1) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 5](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/5)
- `Edit.Automatic -> Edit.Preferred` (occurrence 2) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 6](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/6)
- `Edit.Automatic -> Edit.Preferred` (occurrence 3) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 7](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/7)
- `Edit.Automatic -> Edit.Preferred` (occurrence 4) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 8](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/8)
- `Edit.Automatic -> Edit.Preferred` (occurrence 5) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 9](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/9)
- `Edit.Automatic -> Edit.Preferred` (occurrence 6) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 10](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/10)
- `Edit.Automatic -> Edit.Preferred` (occurrence 7) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 11](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/11)
- `Edit.Automatic -> Edit.Preferred` (occurrence 8) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 12](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/12)
- `Edit.Automatic -> Edit.Preferred` (occurrence 9) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 13](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/13)
- `Edit.Automatic -> Edit.Preferred` (occurrence 10) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 14](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/14)
- `Edit.Automatic -> Edit.Preferred` (occurrence 11) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 15](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/15)
- `Edit.Automatic -> Edit.Preferred` (occurrence 12) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 16](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/16)
- `Edit.Preferred -> Edit.Optional` (occurrence 1) caught by `Trulic.Verification.FixPolicy.WrittenEdit` ["only a safe edit without opt-in can run automatically", row 4](Trulic.Verification.FixPolicy.md#/functions/WrittenEdit/verify/1/row/4)

## Verification work

- `Trulic.Verification.FixPolicy.Suggest` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.FixPolicy.WrittenEdit` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 2.
- Inputs from the budget 20. Evaluator calls 20, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 36 outcomes · 36 by rows · CC 31

**Mutation:** 35 changes · 35 caught by examples

## Trust

No trust entries.

