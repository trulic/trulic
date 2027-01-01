# Module: Trulic.Compiler.Config.ConfigSeverityPolicy

[Source file](../../src/Trulic.Compiler/Config/ConfigSeverityPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> Single source of truth for the trulic.json diagnostic-severity rules:
> which severity tokens are recognized, how an override renders as a
> diagnostic severity, which diagnostic codes may be overridden at all
> (band 1 syntax and band 2 semantic codes are locked, with documented
> exceptions), and what applying an override does to a diagnostic. The
> loader calls the functions generated from this module — compiled into
> Trulic.Compiler itself through the checked-in bootstrap snapshot
> (ADR-0018), the first Trulic inside the compiler.

## Scenarios

- Recognized tokens · `ParseSeverityToken` · verified
- Severity rendering · `RenderSeverity` · verified
- Override effect · `ApplyOverride` · verified
- Override bands · `IsOverridable` · verified

**Evidence in this build** · source `de2b5908e2fc`

- **Build:** passed
- **Examples:** 53 passed ([ParseSeverityToken](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/50617273655365766572697479546f6b656e) 5, [RenderSeverity](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/52656e6465725365766572697479) 4, [ApplyOverride](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/4170706c794f76657272696465) 4, [IsOverridable](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/49734f76657272696461626c65) 40)
- **Claims about all inputs:** none
- **Outcomes:** 35 of 35 with passing evidence (35 by examples: [ParseSeverityToken](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/50617273655365766572697479546f6b656e) 5, [RenderSeverity](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/52656e6465725365766572697479) 3, [ApplyOverride](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/4170706c794f76657272696465) 2, [IsOverridable](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/49734f76657272696461626c65) 25)
- **Would we notice a change?** [32 changes](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/evidence) · 32 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/union/436f6e6669675365766572697479"></a>

### `private union ConfigSeverity`

A recognized trulic.json severity override value.

- **`Error`**
- **`Warning`**
- **`Info`**
- **`Suppressed`**

<a id="/declarations/union/53657665726974795061727365"></a>

### `private union SeverityParse`

Result of parsing a trulic.json severity token (already lowercased at
the boundary).

- **`Recognized`(Value: [ConfigSeverity](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/union/436f6e6669675365766572697479))**
- **`Unrecognized`**

<a id="/declarations/union/52656e64657265645365766572697479"></a>

### `private union RenderedSeverity`

Severity vocabulary a rendered diagnostic can carry.

- **`Error`**
- **`Warning`**
- **`Info`**

<a id="/declarations/union/4f76657272696465456666656374"></a>

### `private union OverrideEffect`

What applying an override does to a diagnostic: Suppressed drops it,
anything else adjusts its severity.

- **`Dropped`**
- **`Adjusted`(Severity: [RenderedSeverity](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/union/52656e64657265645365766572697479))**

<a id="/declarations/function/50617273655365766572697479546f6b656e"></a>

### `private pure ParseSeverityToken`(token: `String`): [SeverityParse](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/union/53657665726974795061727365)

Parse a lowercased trulic.json severity token.

**Rule:** cases of `token`

| case | result | shown by |
|---|---|---|
| `"error"` | `SeverityParse.Recognized(ConfigSeverity.Error)` | ["Recognized tokens", row 1](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/1) |
| `"warning"` | `SeverityParse.Recognized(ConfigSeverity.Warning)` | ["Recognized tokens", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/2) |
| `"info"` | `SeverityParse.Recognized(ConfigSeverity.Info)` | ["Recognized tokens", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/3) |
| `"none"` | `SeverityParse.Recognized(ConfigSeverity.Suppressed)` | ["Recognized tokens", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/4) |
| `_` | `SeverityParse.Unrecognized` | ["Recognized tokens", row 5](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/5) |

**Verified behaviors:**

- **Recognized tokens** _[verified]_ — listed examples checked
  - <a id="/functions/ParseSeverityToken/verify/1/row/1"></a>`"error"` == SeverityParse.Recognized(ConfigSeverity.Error) _[verified]_ — returned a value
  - <a id="/functions/ParseSeverityToken/verify/1/row/2"></a>`"warning"` == SeverityParse.Recognized(ConfigSeverity.Warning) _[verified]_ — returned a value
  - <a id="/functions/ParseSeverityToken/verify/1/row/3"></a>`"info"` == SeverityParse.Recognized(ConfigSeverity.Info) _[verified]_ — returned a value
  - <a id="/functions/ParseSeverityToken/verify/1/row/4"></a>`"none"` == SeverityParse.Recognized(ConfigSeverity.Suppressed) _[verified]_ — returned a value
  - <a id="/functions/ParseSeverityToken/verify/1/row/5"></a>`"silent"` == SeverityParse.Unrecognized _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 4 changes · 4 caught by examples

- `ConfigSeverity.Error -> ConfigSeverity.Warning` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.ParseSeverityToken` ["Recognized tokens", row 1](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/1)
- `ConfigSeverity.Warning -> ConfigSeverity.Info` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.ParseSeverityToken` ["Recognized tokens", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/2)
- `ConfigSeverity.Info -> ConfigSeverity.Suppressed` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.ParseSeverityToken` ["Recognized tokens", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/3)
- `ConfigSeverity.Suppressed -> ConfigSeverity.Error` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.ParseSeverityToken` ["Recognized tokens", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ParseSeverityToken/verify/1/row/4)

<a id="/declarations/function/52656e6465725365766572697479"></a>

### `private pure RenderSeverity`(o: [ConfigSeverity](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/union/436f6e6669675365766572697479)): [RenderedSeverity](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/union/52656e64657265645365766572697479)

How an override value renders as a diagnostic severity. Suppressed
never renders — its diagnostics are dropped before rendering — so it
maps to the weakest severity to keep the function total.

**Rule:** cases of `o`

| case | result | shown by |
|---|---|---|
| `Error` | `RenderedSeverity.Error` | ["Override effect", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/2), ["Severity rendering", row 1](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/RenderSeverity/verify/1/row/1) |
| `Warning` | `RenderedSeverity.Warning` | ["Override effect", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/3), ["Severity rendering", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/RenderSeverity/verify/1/row/2) |
| `_` | `RenderedSeverity.Info` | ["Override effect", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/4), ["Severity rendering", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/RenderSeverity/verify/1/row/3), ["Severity rendering", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/RenderSeverity/verify/1/row/4) |

**Called by Trulic functions:** [Trulic.Compiler.Config.ConfigSeverityPolicy.ApplyOverride](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/4170706c794f76657272696465)

**Verified behaviors:**

- **Severity rendering** _[verified]_ — listed examples checked
  - <a id="/functions/RenderSeverity/verify/1/row/1"></a>`ConfigSeverity.Error` == RenderedSeverity.Error _[verified]_ — returned a value
  - <a id="/functions/RenderSeverity/verify/1/row/2"></a>`ConfigSeverity.Warning` == RenderedSeverity.Warning _[verified]_ — returned a value
  - <a id="/functions/RenderSeverity/verify/1/row/3"></a>`ConfigSeverity.Info` == RenderedSeverity.Info _[verified]_ — returned a value
  - <a id="/functions/RenderSeverity/verify/1/row/4"></a>`ConfigSeverity.Suppressed` == RenderedSeverity.Info _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `RenderedSeverity.Error -> RenderedSeverity.Warning` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.ApplyOverride` ["Override effect", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/2), `Trulic.Compiler.Config.ConfigSeverityPolicy.RenderSeverity` ["Severity rendering", row 1](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/RenderSeverity/verify/1/row/1)
- `RenderedSeverity.Warning -> RenderedSeverity.Info` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.ApplyOverride` ["Override effect", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/3), `Trulic.Compiler.Config.ConfigSeverityPolicy.RenderSeverity` ["Severity rendering", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/RenderSeverity/verify/1/row/2)
- `RenderedSeverity.Info -> RenderedSeverity.Error` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.ApplyOverride` ["Override effect", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/4), `Trulic.Compiler.Config.ConfigSeverityPolicy.RenderSeverity` ["Severity rendering", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/RenderSeverity/verify/1/row/3), `Trulic.Compiler.Config.ConfigSeverityPolicy.RenderSeverity` ["Severity rendering", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/RenderSeverity/verify/1/row/4)

<a id="/declarations/function/4170706c794f76657272696465"></a>

### `private pure ApplyOverride`(o: [ConfigSeverity](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/union/436f6e6669675365766572697479)): [OverrideEffect](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/union/4f76657272696465456666656374)

What applying a configured override does to a diagnostic.

**Rule:** cases of `o`

| case | result | shown by |
|---|---|---|
| `Suppressed` | `OverrideEffect.Dropped` | ["Override effect", row 1](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/1) |
| `_` | `OverrideEffect.Adjusted(RenderSeverity(o))` | ["Override effect", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/2), ["Override effect", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/3), ["Override effect", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/ApplyOverride/verify/1/row/4) |

**Calls:** [Trulic.Compiler.Config.ConfigSeverityPolicy.RenderSeverity](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/declarations/function/52656e6465725365766572697479)

**Verified behaviors:**

- **Override effect** _[verified]_ — listed examples checked
  - <a id="/functions/ApplyOverride/verify/1/row/1"></a>`ConfigSeverity.Suppressed` == OverrideEffect.Dropped _[verified]_ — returned a value
  - <a id="/functions/ApplyOverride/verify/1/row/2"></a>`ConfigSeverity.Error` == OverrideEffect.Adjusted(RenderedSeverity.Error) _[verified]_ — returned a value
  - <a id="/functions/ApplyOverride/verify/1/row/3"></a>`ConfigSeverity.Warning` == OverrideEffect.Adjusted(RenderedSeverity.Warning) _[verified]_ — returned a value
  - <a id="/functions/ApplyOverride/verify/1/row/4"></a>`ConfigSeverity.Info` == OverrideEffect.Adjusted(RenderedSeverity.Info) _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** No changes tested

<a id="/declarations/function/49734f76657272696461626c65"></a>

### `private pure IsOverridable`(band: `Integer`, code: `String`): `Boolean`

Whether a diagnostic code accepts a trulic.json severity override.
Syntax and semantic errors are locked except for the four advisory
or project boundary checks below. A project cannot waive required
evidence, a failed proof gate or a failure to build the program.

**Rule:** decision table

| `band` | `code` | result | shown by |
|---|---|---|---|
| `1` | `_` | `false` | ["Override bands", row 1](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/1) |
| `2` | `"TRULIC2030"` | `true` | ["Override bands", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/2) |
| `2` | `"TRULIC2051"` | `true` | ["Override bands", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/3) |
| `2` | `"TRULIC2086"` | `true` | ["Override bands", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/4) |
| `2` | `"TRULIC2102"` | `true` | ["Override bands", row 5](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/5) |
| `2` | `_` | `false` | ["Override bands", row 10](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/10), ["Override bands", row 11](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/11), ["Override bands", row 12](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/12), ["Override bands", row 13](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/13), ["Override bands", row 14](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/14), ["Override bands", row 15](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/15), ["Override bands", row 16](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/16), ["Override bands", row 17](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/17), ["Override bands", row 18](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/18), ["Override bands", row 6](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/6), ["Override bands", row 7](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/7), ["Override bands", row 8](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/8), ["Override bands", row 9](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/9) |
| `_` | `"TRULIC3001"` | `false` | ["Override bands", row 19](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/19) |
| `_` | `"TRULIC3002"` | `false` | ["Override bands", row 20](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/20) |
| `_` | `"TRULIC3005"` | `false` | ["Override bands", row 21](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/21) |
| `_` | `"TRULIC3011"` | `false` | ["Override bands", row 22](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/22) |
| `_` | `"TRULIC3017"` | `false` | ["Override bands", row 23](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/23) |
| `_` | `"TRULIC3020"` | `false` | ["Override bands", row 24](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/24) |
| `_` | `"TRULIC3021"` | `false` | ["Override bands", row 25](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/25) |
| `_` | `"TRULIC3024"` | `false` | ["Override bands", row 26](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/26) |
| `_` | `"TRULIC3025"` | `false` | ["Override bands", row 36](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/36) |
| `_` | `"TRULIC3026"` | `false` | ["Override bands", row 37](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/37) |
| `_` | `"TRULIC3027"` | `false` | ["Override bands", row 38](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/38) |
| `_` | `"TRULIC0001"` | `false` | ["Override bands", row 27](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/27) |
| `_` | `"TRULIC3004"` | `false` | ["Override bands", row 28](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/28) |
| `_` | `"TRULIC3012"` | `false` | ["Override bands", row 29](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/29) |
| `_` | `"TRULIC4018"` | `false` | ["Override bands", row 30](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/30) |
| `_` | `"TRULIC4020"` | `false` | ["Override bands", row 31](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/31) |
| `_` | `"TRULIC4024"` | `false` | ["Override bands", row 32](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/32) |
| `_` | `"TRULIC4025"` | `false` | ["Override bands", row 33](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/33) |
| `_` | `_` | `true` | ["Override bands", row 34](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/34), ["Override bands", row 35](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/35), ["Override bands", row 39](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/39), ["Override bands", row 40](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/40) |

**Verified behaviors:**

- **Override bands** _[verified]_ — listed examples checked
  - <a id="/functions/IsOverridable/verify/1/row/1"></a>`(1, "TRULIC1001")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/2"></a>`(2, "TRULIC2030")` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOverridable/verify/1/row/3"></a>`(2, "TRULIC2051")` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOverridable/verify/1/row/4"></a>`(2, "TRULIC2086")` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOverridable/verify/1/row/5"></a>`(2, "TRULIC2102")` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOverridable/verify/1/row/6"></a>`(2, "TRULIC2038")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/7"></a>`(2, "TRULIC2101")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/8"></a>`(2, "TRULIC2107")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/9"></a>`(2, "TRULIC2108")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/10"></a>`(2, "TRULIC2114")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/11"></a>`(2, "TRULIC2115")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/12"></a>`(2, "TRULIC2116")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/13"></a>`(2, "TRULIC2117")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/14"></a>`(2, "TRULIC2118")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/15"></a>`(2, "TRULIC2119")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/16"></a>`(2, "TRULIC2120")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/17"></a>`(2, "TRULIC2121")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/18"></a>`(2, "TRULIC2122")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/19"></a>`(3, "TRULIC3001")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/20"></a>`(3, "TRULIC3002")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/21"></a>`(3, "TRULIC3005")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/22"></a>`(3, "TRULIC3011")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/23"></a>`(3, "TRULIC3017")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/24"></a>`(3, "TRULIC3020")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/25"></a>`(3, "TRULIC3021")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/26"></a>`(3, "TRULIC3024")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/27"></a>`(0, "TRULIC0001")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/28"></a>`(3, "TRULIC3004")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/29"></a>`(3, "TRULIC3012")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/30"></a>`(4, "TRULIC4018")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/31"></a>`(4, "TRULIC4020")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/32"></a>`(4, "TRULIC4024")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/33"></a>`(4, "TRULIC4025")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/34"></a>`(3, "TRULIC3019")` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOverridable/verify/1/row/35"></a>`(3, "TRULIC3018")` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOverridable/verify/1/row/36"></a>`(3, "TRULIC3025")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/37"></a>`(3, "TRULIC3026")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/38"></a>`(3, "TRULIC3027")` == false _[verified]_ — returned `false`
  - <a id="/functions/IsOverridable/verify/1/row/39"></a>`(6, "TRULIC6006")` == true _[verified]_ — returned `true`
  - <a id="/functions/IsOverridable/verify/1/row/40"></a>`(9, "TRULIC9001")` == true _[verified]_ — returned `true`

**Evidence:** 25 outcomes · 25 by rows · CC 25

**Mutation:** 25 changes · 25 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 1](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/1)
- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 2](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/2)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 3](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/3)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 4](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/4)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 5](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/5)
- `false -> true` (occurrence 2) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 10](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/10), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 11](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/11), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 12](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/12), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 13](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/13), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 14](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/14), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 15](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/15), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 16](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/16), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 17](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/17), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 18](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/18), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 6](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/6), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 7](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/7), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 8](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/8), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 9](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/9)
- `false -> true` (occurrence 3) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 19](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/19)
- `false -> true` (occurrence 4) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 20](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/20)
- `false -> true` (occurrence 5) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 21](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/21)
- `false -> true` (occurrence 6) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 22](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/22)
- `false -> true` (occurrence 7) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 23](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/23)
- `false -> true` (occurrence 8) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 24](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/24)
- `false -> true` (occurrence 9) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 25](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/25)
- `false -> true` (occurrence 10) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 26](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/26)
- `false -> true` (occurrence 11) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 36](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/36)
- `false -> true` (occurrence 12) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 37](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/37)
- `false -> true` (occurrence 13) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 38](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/38)
- `false -> true` (occurrence 14) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 27](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/27)
- `false -> true` (occurrence 15) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 28](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/28)
- `false -> true` (occurrence 16) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 29](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/29)
- `false -> true` (occurrence 17) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 30](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/30)
- `false -> true` (occurrence 18) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 31](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/31)
- `false -> true` (occurrence 19) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 32](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/32)
- `false -> true` (occurrence 20) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 33](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/33)
- `true -> false` (occurrence 5) caught by `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 34](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/34), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 35](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/35), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 39](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/39), `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` ["Override bands", row 40](Trulic.Compiler.Config.ConfigSeverityPolicy.md#/functions/IsOverridable/verify/1/row/40)

## Verification work

- `Trulic.Compiler.Config.ConfigSeverityPolicy.ParseSeverityToken` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 5, Boundary 6, Draw 13. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Config.ConfigSeverityPolicy.IsOverridable` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 14, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Config.ConfigSeverityPolicy.RenderSeverity` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Config.ConfigSeverityPolicy.ApplyOverride` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 4, failures 0, unresolved 2.
- Inputs from the budget 38. Evaluator calls 38, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 35 outcomes · 35 by rows · CC 35

**Mutation:** 32 changes · 32 caught by examples

## Trust

No trust entries.

