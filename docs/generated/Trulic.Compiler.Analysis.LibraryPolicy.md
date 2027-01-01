# Module: Trulic.Compiler.Analysis.LibraryPolicy

[Source file](../../src/Trulic.Compiler/Analysis/LibraryPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Scenarios

- each name has four exact spellings · `Spellings` · verified
- file shapes · `Infrastructure` · verified
- report the first problem in the class header · `Header` · verified
- a private static method with a body · `Method` · verified
- a constant or a read-only static field · `Field` · verified
- a private static property with only a getter · `Property` · verified

**Evidence in this build** · source `561451ec5a8d`

- **Build:** passed
- **Examples:** 39 passed ([Spellings](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/5370656c6c696e6773) 2, [Infrastructure](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/496e667261737472756374757265) 15, [Header](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/486561646572) 6, [Method](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/4d6574686f64) 5, [Field](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/4669656c64) 6, [Property](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/50726f7065727479) 5)
- **Claims about all inputs:** none
- **Outcomes:** 74 of 74 with passing evidence (74 by examples: [Infrastructure](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/496e667261737472756374757265) 34, [Header](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/486561646572) 12, [Method](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/4d6574686f64) 8, [Field](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/4669656c64) 12, [Property](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/function/50726f7065727479) 8)
- **Would we notice a change?** [83 changes](Trulic.Compiler.Analysis.LibraryPolicy.md#/evidence) · 81 detected · 2 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/const/53646b41747472696275746573"></a>

### `private const SdkAttributes`

**Type:** `List<String>`

**Defined as:** `Spellings([AttributeName { Prefix: "System.Runtime.Versioning.", Short: "TargetFramework" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyCompany" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyConfiguration" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyCopyright" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyCulture" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyDescription" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyFileVersion" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyInformationalVersion" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyMetadata" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyProduct" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyTitle" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyTrademark" }, AttributeName { Prefix: "System.Reflection.", Short: "AssemblyVersion" }, AttributeName { Prefix: "System.Resources.", Short: "NeutralResourcesLanguage" }, AttributeName { Prefix: "System.Runtime.Versioning.", Short: "SupportedOSPlatform" }, AttributeName { Prefix: "System.Runtime.Versioning.", Short: "TargetPlatform" }, AttributeName { Prefix: "System.", Short: "CLSCompliant" }])`

<a id="/declarations/const/45787465726e41747472696275746573"></a>

### `private const ExternAttributes`

**Type:** `List<String>`

**Defined as:** `Spellings([AttributeName { Prefix: "System.Runtime.CompilerServices.", Short: "MethodImpl" }, AttributeName { Prefix: "System.Diagnostics.CodeAnalysis.", Short: "SuppressMessage" }, AttributeName { Prefix: "System.Diagnostics.CodeAnalysis.", Short: "ExcludeFromCodeCoverage" }, AttributeName { Prefix: "System.Diagnostics.", Short: "DebuggerStepThrough" }, AttributeName { Prefix: "System.", Short: "Obsolete" }])`

<a id="/declarations/const/416e616c797a657246696c6573"></a>

### `private const AnalyzerFiles`

**Type:** `List<String>`

**Defined as:** `["Trulic.SourceGenerator.dll", "Trulic.Compiler.dll", "Trulic.Runtime.dll", "Trulic.Analyzers.dll", "Microsoft.Bcl.AsyncInterfaces.dll"]`

<a id="/declarations/enum/53646b496e6672617374727563747572654b696e64"></a>

### `private enum SdkInfrastructureKind`

| Member | Value | Wire string |
|---|---|---|
| `Other` | 0 | `Other` |
| `Empty` | 1 | `Empty` |
| `GlobalUsingsOnly` | 2 | `GlobalUsingsOnly` |
| `AssemblyAttributesOnly` | 3 | `AssemblyAttributesOnly` |
| `TrulicSentinelOnly` | 4 | `TrulicSentinelOnly` |

<a id="/declarations/enum/4865616465724973737565"></a>

### `private enum HeaderIssue`

| Member | Value | Wire string |
|---|---|---|
| `Valid` | 0 | `Valid` |
| `NeedsStaticPartial` | 1 | `NeedsStaticPartial` |
| `Modifier` | 2 | `Modifier` |
| `BaseList` | 3 | `BaseList` |
| `Parameters` | 4 | `Parameters` |

<a id="/declarations/enum/4d656d6265724973737565"></a>

### `private enum MemberIssue`

| Member | Value | Wire string |
|---|---|---|
| `Valid` | 0 | `Valid` |
| `Visibility` | 1 | `Visibility` |
| `Instance` | 2 | `Instance` |
| `External` | 3 | `External` |
| `Unsafe` | 4 | `Unsafe` |
| `Mutable` | 5 | `Mutable` |

<a id="/declarations/shape/4174747269627574654e616d65"></a>

### `private shape AttributeName`

| Field | Type |
|-------|------|
| `Prefix` | `String` |
| `Short` | `String` |

<a id="/declarations/function/5370656c6c696e6773"></a>

### `private pure Spellings`(names: List\<[AttributeName](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/shape/4174747269627574654e616d65)\>): `List<String>`

**Rule:** `names.map(item => [item.Short, item.Short + "Attribute", item.Prefix + item.Short, item.Prefix + item.Short + "Attribute"]).Flatten`

**Verified behaviors:**

- **each name has four exact spellings** _[verified]_ — listed examples checked
  - `[]` == [] — inferred: `[]: List<AttributeName>`, `[]: List<String>` _[verified]_ — returned a value
  - <a id="/functions/Spellings/verify/1/row/2"></a>`[AttributeName { Prefix: "System.", Short: "Obsolete" }]` == ["Obsolete", "ObsoleteAttribute", "System.Obsolete", "System.ObsoleteAttribute"] _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `names.map(item => [item.Short, item.Short + "Attribute", item.Prefix + item.Short, item.Prefix + item.Short + "Attribute"]).Flatten -> names.map(item => [item.Short, item.Short + "Attribute", item.Prefix + item.Short, item.Prefix + item.Short + "Attribute"]).Flatten.Reverse` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Spellings` ["each name has four exact spellings", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Spellings/verify/1/row/2)

<a id="/declarations/function/496e667261737472756374757265"></a>

### `private pure Infrastructure`(hasExterns: `Boolean`, hasMembers: `Boolean`, sentinel: `Boolean`, hasAttributes: `Boolean`, assemblyOnly: `Boolean`, globals: `Boolean`, locals: `Boolean`): [SdkInfrastructureKind](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/enum/53646b496e6672617374727563747572654b696e64)

Local usings can accompany assembly attributes. The sentinel must stand alone.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (hasExterns) {
        return SdkInfrastructureKind.Other
    }
    if (hasMembers) {
        return sentinel && !hasAttributes && !globals && !locals ? SdkInfrastructureKind.TrulicSentinelOnly : SdkInfrastructureKind.Other
    }
    if (globals) {
        return locals || hasAttributes ? SdkInfrastructureKind.Other : SdkInfrastructureKind.GlobalUsingsOnly
    }
    if (hasAttributes && !assemblyOnly) {
        return SdkInfrastructureKind.Other
    }
    return hasAttributes || locals ? SdkInfrastructureKind.AssemblyAttributesOnly : SdkInfrastructureKind.Empty
}
```

</details>

**Verified behaviors:**

- **file shapes** _[verified]_ — listed examples checked
  - <a id="/functions/Infrastructure/verify/1/row/1"></a>`(hasExterns: false, hasMembers: false, sentinel: false, hasAttributes: false, assemblyOnly: true, globals: false, locals: false)` == SdkInfrastructureKind.Empty _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/2"></a>`(hasExterns: true, hasMembers: false, sentinel: false, hasAttributes: false, assemblyOnly: true, globals: false, locals: false)` == SdkInfrastructureKind.Other _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/3"></a>`(hasExterns: false, hasMembers: false, sentinel: false, hasAttributes: false, assemblyOnly: true, globals: true, locals: false)` == SdkInfrastructureKind.GlobalUsingsOnly _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/4"></a>`(hasExterns: false, hasMembers: false, sentinel: false, hasAttributes: false, assemblyOnly: true, globals: true, locals: true)` == SdkInfrastructureKind.Other _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/5"></a>`(hasExterns: false, hasMembers: false, sentinel: false, hasAttributes: true, assemblyOnly: true, globals: true, locals: false)` == SdkInfrastructureKind.Other _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/6"></a>`(hasExterns: false, hasMembers: false, sentinel: false, hasAttributes: false, assemblyOnly: true, globals: false, locals: true)` == SdkInfrastructureKind.AssemblyAttributesOnly _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/7"></a>`(hasExterns: false, hasMembers: false, sentinel: false, hasAttributes: true, assemblyOnly: true, globals: false, locals: true)` == SdkInfrastructureKind.AssemblyAttributesOnly _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/8"></a>`(hasExterns: false, hasMembers: false, sentinel: false, hasAttributes: true, assemblyOnly: true, globals: false, locals: false)` == SdkInfrastructureKind.AssemblyAttributesOnly _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/9"></a>`(hasExterns: false, hasMembers: false, sentinel: false, hasAttributes: true, assemblyOnly: false, globals: false, locals: false)` == SdkInfrastructureKind.Other _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/10"></a>`(hasExterns: false, hasMembers: true, sentinel: false, hasAttributes: false, assemblyOnly: true, globals: false, locals: false)` == SdkInfrastructureKind.Other _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/11"></a>`(hasExterns: false, hasMembers: true, sentinel: true, hasAttributes: false, assemblyOnly: true, globals: false, locals: false)` == SdkInfrastructureKind.TrulicSentinelOnly _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/12"></a>`(hasExterns: false, hasMembers: true, sentinel: true, hasAttributes: true, assemblyOnly: true, globals: false, locals: false)` == SdkInfrastructureKind.Other _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/13"></a>`(hasExterns: false, hasMembers: true, sentinel: true, hasAttributes: false, assemblyOnly: true, globals: true, locals: false)` == SdkInfrastructureKind.Other _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/14"></a>`(hasExterns: false, hasMembers: true, sentinel: true, hasAttributes: false, assemblyOnly: true, globals: false, locals: true)` == SdkInfrastructureKind.Other _[verified]_ — returned a value
  - <a id="/functions/Infrastructure/verify/1/row/15"></a>`(hasExterns: true, hasMembers: true, sentinel: true, hasAttributes: false, assemblyOnly: true, globals: false, locals: false)` == SdkInfrastructureKind.Other _[verified]_ — returned a value

**Evidence:** 34 outcomes · 34 by rows · CC 14

**Mutation:** 28 changes · 28 caught by examples

- `(hasExterns: Boolean, hasMembers: Boolean) -> (hasMembers: Boolean, hasExterns: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11)
- `(hasMembers: Boolean, sentinel: Boolean) -> (sentinel: Boolean, hasMembers: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 10](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/10)
- `(sentinel: Boolean, hasAttributes: Boolean) -> (hasAttributes: Boolean, sentinel: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/5), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 8](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/8), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 9](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/9)
- `(hasAttributes: Boolean, assemblyOnly: Boolean) -> (assemblyOnly: Boolean, hasAttributes: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/1), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/6), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 9](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/9)
- `(assemblyOnly: Boolean, globals: Boolean) -> (globals: Boolean, assemblyOnly: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/1), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/6), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 7](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/7), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 8](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/8)
- `(globals: Boolean, locals: Boolean) -> (locals: Boolean, globals: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/5), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/6), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 7](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/7)
- `if (hasExterns) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 15](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/15), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/2)
- `SdkInfrastructureKind.Other -> SdkInfrastructureKind.Empty` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 15](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/15), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/2)
- `if (hasMembers) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 10](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/10), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 12](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/12), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 13](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/13), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 14](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/14)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 10](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/10), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 12](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/12), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 13](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/13), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 14](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/14)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 10](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/10), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 12](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/12), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 13](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/13)
- `&& -> ||` (occurrence 3) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 10](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/10), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 12](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/12)
- `!hasAttributes -> hasAttributes` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 12](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/12)
- `!globals -> globals` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 13](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/13)
- `!locals -> locals` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 14](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/14)
- `SdkInfrastructureKind.TrulicSentinelOnly -> SdkInfrastructureKind.Other` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 11](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/11)
- `SdkInfrastructureKind.Other -> SdkInfrastructureKind.Empty` (occurrence 2) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 10](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/10), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 12](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/12), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 13](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/13), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 14](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/14)
- `if (globals) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/5)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/5)
- `SdkInfrastructureKind.Other -> SdkInfrastructureKind.Empty` (occurrence 3) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/5)
- `SdkInfrastructureKind.GlobalUsingsOnly -> SdkInfrastructureKind.AssemblyAttributesOnly` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/3)
- `if (hasAttributes && !assemblyOnly) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 9](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/9)
- `&& -> ||` (occurrence 4) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 7](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/7), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 8](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/8)
- `!assemblyOnly -> assemblyOnly` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 7](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/7), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 8](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/8), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 9](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/9)
- `SdkInfrastructureKind.Other -> SdkInfrastructureKind.Empty` (occurrence 4) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 9](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/9)
- `|| -> &&` (occurrence 2) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/6), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 8](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/8)
- `SdkInfrastructureKind.AssemblyAttributesOnly -> SdkInfrastructureKind.TrulicSentinelOnly` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/6), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 7](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/7), `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 8](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/8)
- `SdkInfrastructureKind.Empty -> SdkInfrastructureKind.GlobalUsingsOnly` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` ["file shapes", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Infrastructure/verify/1/row/1)

<a id="/declarations/function/486561646572"></a>

### `private pure Header`(isStatic: `Boolean`, partialClass: `Boolean`, forbiddenModifier: `Boolean`, baseList: `Boolean`, parameters: `Boolean`): [HeaderIssue](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/enum/4865616465724973737565)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!isStatic || !partialClass) {
        return HeaderIssue.NeedsStaticPartial
    }
    if (forbiddenModifier) {
        return HeaderIssue.Modifier
    }
    if (baseList) {
        return HeaderIssue.BaseList
    }
    return parameters ? HeaderIssue.Parameters : HeaderIssue.Valid
}
```

</details>

**Verified behaviors:**

- **report the first problem in the class header** _[verified]_ — listed examples checked
  - <a id="/functions/Header/verify/1/row/1"></a>`(isStatic: true, partialClass: true, forbiddenModifier: false, baseList: false, parameters: false)` == HeaderIssue.Valid _[verified]_ — returned a value
  - <a id="/functions/Header/verify/1/row/2"></a>`(isStatic: false, partialClass: true, forbiddenModifier: false, baseList: false, parameters: false)` == HeaderIssue.NeedsStaticPartial _[verified]_ — returned a value
  - <a id="/functions/Header/verify/1/row/3"></a>`(isStatic: true, partialClass: false, forbiddenModifier: true, baseList: true, parameters: true)` == HeaderIssue.NeedsStaticPartial _[verified]_ — returned a value
  - <a id="/functions/Header/verify/1/row/4"></a>`(isStatic: true, partialClass: true, forbiddenModifier: true, baseList: true, parameters: true)` == HeaderIssue.Modifier _[verified]_ — returned a value
  - <a id="/functions/Header/verify/1/row/5"></a>`(isStatic: true, partialClass: true, forbiddenModifier: false, baseList: true, parameters: true)` == HeaderIssue.BaseList _[verified]_ — returned a value
  - <a id="/functions/Header/verify/1/row/6"></a>`(isStatic: true, partialClass: true, forbiddenModifier: false, baseList: false, parameters: true)` == HeaderIssue.Parameters _[verified]_ — returned a value

**Evidence:** 12 outcomes · 12 by rows · CC 6

**Mutation:** 16 changes · 15 caught by examples · 1 proved equivalent

- `(partialClass: Boolean, forbiddenModifier: Boolean) -> (forbiddenModifier: Boolean, partialClass: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/1), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/5), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/6)
- `(forbiddenModifier: Boolean, baseList: Boolean) -> (baseList: Boolean, forbiddenModifier: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/5)
- `(baseList: Boolean, parameters: Boolean) -> (parameters: Boolean, baseList: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/6)
- `if (!isStatic || !partialClass) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/2), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/2), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/3)
- `!isStatic -> isStatic` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/1), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/2), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/5), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/6)
- `!partialClass -> partialClass` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/1), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/5), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/6)
- `HeaderIssue.NeedsStaticPartial -> HeaderIssue.Modifier` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/2), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/3)
- `if (forbiddenModifier) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/4)
- `HeaderIssue.Modifier -> HeaderIssue.BaseList` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/4)
- `if (baseList) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/5)
- `HeaderIssue.BaseList -> HeaderIssue.Parameters` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/5)
- `parameters ? … -> !parameters ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/1), `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/6)
- `HeaderIssue.Parameters -> HeaderIssue.Valid` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/6)
- `HeaderIssue.Valid -> HeaderIssue.NeedsStaticPartial` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Header` ["report the first problem in the class header", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Header/verify/1/row/1)

<a id="/declarations/function/4d6574686f64"></a>

### `private pure Method`(visible: `Boolean`, isStatic: `Boolean`, external: `Boolean`, unsafeCode: `Boolean`): [MemberIssue](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/enum/4d656d6265724973737565)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (visible) {
        return MemberIssue.Visibility
    }
    if (!isStatic) {
        return MemberIssue.Instance
    }
    if (external) {
        return MemberIssue.External
    }
    return unsafeCode ? MemberIssue.Unsafe : MemberIssue.Valid
}
```

</details>

**Verified behaviors:**

- **a private static method with a body** _[verified]_ — listed examples checked
  - <a id="/functions/Method/verify/1/row/1"></a>`(visible: true, isStatic: false, external: true, unsafeCode: true)` == MemberIssue.Visibility _[verified]_ — returned a value
  - <a id="/functions/Method/verify/1/row/2"></a>`(visible: false, isStatic: false, external: true, unsafeCode: true)` == MemberIssue.Instance _[verified]_ — returned a value
  - <a id="/functions/Method/verify/1/row/3"></a>`(visible: false, isStatic: true, external: true, unsafeCode: true)` == MemberIssue.External _[verified]_ — returned a value
  - <a id="/functions/Method/verify/1/row/4"></a>`(visible: false, isStatic: true, external: false, unsafeCode: true)` == MemberIssue.Unsafe _[verified]_ — returned a value
  - <a id="/functions/Method/verify/1/row/5"></a>`(visible: false, isStatic: true, external: false, unsafeCode: false)` == MemberIssue.Valid _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 13 changes · 13 caught by examples

- `(visible: Boolean, isStatic: Boolean) -> (isStatic: Boolean, visible: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/1), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/5)
- `(isStatic: Boolean, external: Boolean) -> (external: Boolean, isStatic: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/2), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/5)
- `(external: Boolean, unsafeCode: Boolean) -> (unsafeCode: Boolean, external: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/4)
- `if (visible) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/1)
- `MemberIssue.Visibility -> MemberIssue.Instance` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/1)
- `if (!isStatic) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/2)
- `!isStatic -> isStatic` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/2), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/5)
- `MemberIssue.Instance -> MemberIssue.External` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/2)
- `if (external) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/3)
- `MemberIssue.External -> MemberIssue.Unsafe` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/3)
- `unsafeCode ? … -> !unsafeCode ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/5)
- `MemberIssue.Unsafe -> MemberIssue.Mutable` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/4)
- `MemberIssue.Valid -> MemberIssue.Visibility` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Method` ["a private static method with a body", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Method/verify/1/row/5)

<a id="/declarations/function/4669656c64"></a>

### `private pure Field`(visible: `Boolean`, unsafeCode: `Boolean`, constant: `Boolean`, isStatic: `Boolean`, readOnly: `Boolean`): [MemberIssue](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/enum/4d656d6265724973737565)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (visible) {
        return MemberIssue.Visibility
    }
    if (unsafeCode) {
        return MemberIssue.Unsafe
    }
    return constant || isStatic && readOnly ? MemberIssue.Valid : MemberIssue.Mutable
}
```

</details>

**Verified behaviors:**

- **a constant or a read-only static field** _[verified]_ — listed examples checked
  - <a id="/functions/Field/verify/1/row/1"></a>`(visible: true, unsafeCode: true, constant: false, isStatic: false, readOnly: false)` == MemberIssue.Visibility _[verified]_ — returned a value
  - <a id="/functions/Field/verify/1/row/2"></a>`(visible: false, unsafeCode: true, constant: true, isStatic: false, readOnly: false)` == MemberIssue.Unsafe _[verified]_ — returned a value
  - <a id="/functions/Field/verify/1/row/3"></a>`(visible: false, unsafeCode: false, constant: true, isStatic: false, readOnly: false)` == MemberIssue.Valid _[verified]_ — returned a value
  - <a id="/functions/Field/verify/1/row/4"></a>`(visible: false, unsafeCode: false, constant: false, isStatic: true, readOnly: true)` == MemberIssue.Valid _[verified]_ — returned a value
  - <a id="/functions/Field/verify/1/row/5"></a>`(visible: false, unsafeCode: false, constant: false, isStatic: true, readOnly: false)` == MemberIssue.Mutable _[verified]_ — returned a value
  - <a id="/functions/Field/verify/1/row/6"></a>`(visible: false, unsafeCode: false, constant: false, isStatic: false, readOnly: true)` == MemberIssue.Mutable _[verified]_ — returned a value

**Evidence:** 12 outcomes · 12 by rows · CC 6

**Mutation:** 12 changes · 11 caught by examples · 1 proved equivalent

- `(visible: Boolean, unsafeCode: Boolean) -> (unsafeCode: Boolean, visible: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/2)
- `(unsafeCode: Boolean, constant: Boolean) -> (constant: Boolean, unsafeCode: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/3)
- `(constant: Boolean, isStatic: Boolean) -> (isStatic: Boolean, constant: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/5)
- `if (visible) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/1)
- `MemberIssue.Visibility -> MemberIssue.Instance` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/1)
- `if (unsafeCode) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/2)
- `MemberIssue.Unsafe -> MemberIssue.Mutable` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/2)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/5), `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/6)
- `MemberIssue.Valid -> MemberIssue.Visibility` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/4)
- `MemberIssue.Mutable -> MemberIssue.Valid` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/5), `Trulic.Compiler.Analysis.LibraryPolicy.Field` ["a constant or a read-only static field", row 6](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Field/verify/1/row/6)

<a id="/declarations/function/50726f7065727479"></a>

### `private pure Property`(visible: `Boolean`, isStatic: `Boolean`, unsafeCode: `Boolean`, getOnly: `Boolean`): [MemberIssue](Trulic.Compiler.Analysis.LibraryPolicy.md#/declarations/enum/4d656d6265724973737565)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (visible) {
        return MemberIssue.Visibility
    }
    if (!isStatic) {
        return MemberIssue.Instance
    }
    if (unsafeCode) {
        return MemberIssue.Unsafe
    }
    return getOnly ? MemberIssue.Valid : MemberIssue.Mutable
}
```

</details>

**Verified behaviors:**

- **a private static property with only a getter** _[verified]_ — listed examples checked
  - <a id="/functions/Property/verify/1/row/1"></a>`(visible: true, isStatic: false, unsafeCode: true, getOnly: false)` == MemberIssue.Visibility _[verified]_ — returned a value
  - <a id="/functions/Property/verify/1/row/2"></a>`(visible: false, isStatic: false, unsafeCode: true, getOnly: false)` == MemberIssue.Instance _[verified]_ — returned a value
  - <a id="/functions/Property/verify/1/row/3"></a>`(visible: false, isStatic: true, unsafeCode: true, getOnly: false)` == MemberIssue.Unsafe _[verified]_ — returned a value
  - <a id="/functions/Property/verify/1/row/4"></a>`(visible: false, isStatic: true, unsafeCode: false, getOnly: false)` == MemberIssue.Mutable _[verified]_ — returned a value
  - <a id="/functions/Property/verify/1/row/5"></a>`(visible: false, isStatic: true, unsafeCode: false, getOnly: true)` == MemberIssue.Valid _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 13 changes · 13 caught by examples

- `(visible: Boolean, isStatic: Boolean) -> (isStatic: Boolean, visible: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/1), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/5)
- `(isStatic: Boolean, unsafeCode: Boolean) -> (unsafeCode: Boolean, isStatic: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/2), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/5)
- `(unsafeCode: Boolean, getOnly: Boolean) -> (getOnly: Boolean, unsafeCode: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/5)
- `if (visible) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/1)
- `MemberIssue.Visibility -> MemberIssue.Instance` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 1](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/1)
- `if (!isStatic) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/2)
- `!isStatic -> isStatic` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/2), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/3), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/5)
- `MemberIssue.Instance -> MemberIssue.External` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 2](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/2)
- `if (unsafeCode) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/3)
- `MemberIssue.Unsafe -> MemberIssue.Mutable` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 3](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/3)
- `getOnly ? … -> !getOnly ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/4), `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/5)
- `MemberIssue.Valid -> MemberIssue.Visibility` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 5](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/5)
- `MemberIssue.Mutable -> MemberIssue.Valid` (occurrence 1) caught by `Trulic.Compiler.Analysis.LibraryPolicy.Property` ["a private static property with only a getter", row 4](Trulic.Compiler.Analysis.LibraryPolicy.md#/functions/Property/verify/1/row/4)

## Verification work

- `Trulic.Compiler.Analysis.LibraryPolicy.Spellings` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 2, Boundary 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.LibraryPolicy.Infrastructure` arguments · routine check · reached the input budget. Population 128 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.LibraryPolicy.Header` arguments · routine check · reached the input budget. Population 32 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 6, Boundary 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.LibraryPolicy.Method` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 5, Boundary 5, Draw 7. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.LibraryPolicy.Field` arguments · routine check · reached the input budget. Population 32 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 6, Boundary 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.LibraryPolicy.Property` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 5, Boundary 5, Draw 7. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 6, failures 0, unresolved 6.
- Inputs from the budget 66. Evaluator calls 66, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 74 outcomes · 74 by rows · CC 37

**Mutation:** 83 changes · 81 caught by examples · 2 proved equivalent

## Trust

No trust entries.

