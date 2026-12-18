# Module: Trulic.Compiler.Analysis.IntrinsicCallPolicy

[Source file](../../src/Trulic.Compiler/Analysis/IntrinsicCallPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> One policy owns each intrinsic member's receiver shape, argument roles,
> result shape, call form, equality requirement, and collection-lambda binding.
> The C# seam translates these domain rows to TypeRef operations and diagnostics.
> The compiler uses the checked-in bootstrap snapshot from ADR-0018.

**Evidence in this build** · source `cfa90f2fac19`

- **Build:** passed
- **Examples:** 132 passed ([Lookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/4c6f6f6b7570) 18, [CollectionOperationOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/436f6c6c656374696f6e4f7065726174696f6e4f66) 25, [IsCollatedSort](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/4973436f6c6c61746564536f7274) 3, [ArgumentsOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/417267756d656e74734f66) 39, [ResultOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/526573756c744f66) 21, [HostSpelling](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/486f73745370656c6c696e67) 26)
- **Forall claims:** none
- **Outcomes:** 122 of 122 with passing evidence (122 by examples: [Lookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/4c6f6f6b7570) 18, [CollectionOperationOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/436f6c6c656374696f6e4f7065726174696f6e4f66) 25, [ArgumentsOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/417267756d656e74734f66) 37, [ResultOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/526573756c744f66) 20, [HostSpelling](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/486f73745370656c6c696e67) 22)
- **Mutations:** [166 variants](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/evidence) · 166 detected
- **Trust:** none

## Functions

<a id="/declarations/function/4c6f6f6b7570"></a>

### `pure Lookup`(name: `String`): [SignatureLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/5369676e61747572654c6f6f6b7570)

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"startsWith"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("endsWith") })` | ["all intrinsic contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/5) |
| `"endsWith"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("startsWith") })` | ["all intrinsic contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/6) |
| `"equalsIgnoringCase"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithEquality })` | ["all intrinsic contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/7) |
| `"slice"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/8) |
| `"Trim"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("String"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/9) |
| `"replace"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String"), ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/10) |
| `"join"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.StringListReceiver, Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseReceiver })` | ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11) |
| `"Last"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithHead })` | ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12) |
| `"Head"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("Last") })` | ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13) |
| `"FirstOrNone"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("Last") })` | ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14) |
| `"Distinct"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.ReceiverResult, AllowsProperty: true, RequiresDeclaredEquality: true, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15) |
| `"Flatten"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NestedListReceiver, Arguments: [], Returns: ResultContract.ListOfNestedElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseResult })` | ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16) |
| `"remove"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.MapReceiver, Arguments: [ArgumentContract.MapKey], Returns: ResultContract.ReceiverResult, AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17) |
| `"toDecimalExact"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NumericReceiver, Arguments: [], Returns: ResultContract.Exact("Decimal"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2) |
| `"toIntegerExact"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NumericReceiver, Arguments: [], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1) |
| `"mod"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("Integer"), Arguments: [ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("rem") })` | ["all intrinsic contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/3) |
| `"rem"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("Integer"), Arguments: [ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("mod") })` | ["all intrinsic contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/4) |
| `_` | `SignatureLookup.Unknown` | ["all intrinsic contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/18) |

**Verified behaviors:**

- **all intrinsic contracts** _[verified]_ — listed examples checked
  - <a id="/functions/Lookup/verify/1/row/1"></a>`"toIntegerExact"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NumericReceiver, Arguments: [], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/2"></a>`"toDecimalExact"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NumericReceiver, Arguments: [], Returns: ResultContract.Exact("Decimal"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/3"></a>`"mod"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("Integer"), Arguments: [ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("rem") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/4"></a>`"rem"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("Integer"), Arguments: [ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("mod") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/5"></a>`"startsWith"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("endsWith") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/6"></a>`"endsWith"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("startsWith") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/7"></a>`"equalsIgnoringCase"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithEquality }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/8"></a>`"slice"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/9"></a>`"Trim"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("String"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/10"></a>`"replace"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String"), ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/11"></a>`"join"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.StringListReceiver, Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/12"></a>`"Last"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithHead }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/13"></a>`"Head"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("Last") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/14"></a>`"FirstOrNone"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("Last") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/15"></a>`"Distinct"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.ReceiverResult, AllowsProperty: true, RequiresDeclaredEquality: true, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/16"></a>`"Flatten"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NestedListReceiver, Arguments: [], Returns: ResultContract.ListOfNestedElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseResult }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/17"></a>`"remove"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.MapReceiver, Arguments: [ArgumentContract.MapKey], Returns: ResultContract.ReceiverResult, AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/18"></a>`"sort"` == SignatureLookup.Unknown _[verified]_ — returned a value

**Evidence:** 18 outcomes · 18 by rows · CC 18

**Mutation:** 61 variants · 61 by rows

- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/5)
- `false -> true` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/5)
- `false -> true` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/6)
- `false -> true` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/6)
- `false -> true` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/7)
- `false -> true` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/7)
- `MutationContract.ReplaceWithEquality -> MutationContract.ReplaceWithReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/7)
- `false -> true` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/8)
- `false -> true` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/8)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReplaceWithHead` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/8)
- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/9)
- `false -> true` (occurrence 9) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/9)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReplaceWithHead` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/9)
- `false -> true` (occurrence 10) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/10)
- `false -> true` (occurrence 11) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/10)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReplaceWithHead` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/10)
- `ReceiverContract.StringListReceiver -> ReceiverContract.NestedListReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11)
- `false -> true` (occurrence 12) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11)
- `false -> true` (occurrence 13) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11)
- `MutationContract.ReverseReceiver -> MutationContract.ReplaceWithEquality` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11)
- `ReceiverContract.ListReceiver -> ReceiverContract.StringListReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12)
- `ResultContract.OptionOfElement -> ResultContract.OptionOfMapValue` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12)
- `false -> true` (occurrence 14) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12)
- `MutationContract.ReplaceWithHead -> MutationContract.ReverseResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12)
- `ReceiverContract.ListReceiver -> ReceiverContract.StringListReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13)
- `ResultContract.OptionOfElement -> ResultContract.OptionOfMapValue` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13)
- `false -> true` (occurrence 15) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13)
- `ReceiverContract.ListReceiver -> ReceiverContract.StringListReceiver` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14)
- `ResultContract.OptionOfElement -> ResultContract.OptionOfMapValue` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14)
- `false -> true` (occurrence 16) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14)
- `ReceiverContract.ListReceiver -> ReceiverContract.StringListReceiver` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `ResultContract.ReceiverResult -> ResultContract.OptionOfElement` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `true -> false` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `true -> false` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReplaceWithHead` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `ReceiverContract.NestedListReceiver -> ReceiverContract.MapReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `ResultContract.ListOfNestedElement -> ResultContract.ReceiverResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `true -> false` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `false -> true` (occurrence 17) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `MutationContract.ReverseResult -> MutationContract.ReverseReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `ReceiverContract.MapReceiver -> ReceiverContract.NumericReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `ResultContract.ReceiverResult -> ResultContract.OptionOfElement` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `false -> true` (occurrence 18) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `false -> true` (occurrence 19) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReplaceWithHead` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `ReceiverContract.NumericReceiver -> ReceiverContract.ListReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2)
- `false -> true` (occurrence 20) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2)
- `false -> true` (occurrence 21) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReplaceWithHead` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2)
- `ReceiverContract.NumericReceiver -> ReceiverContract.ListReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1)
- `false -> true` (occurrence 22) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1)
- `false -> true` (occurrence 23) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReplaceWithHead` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1)
- `false -> true` (occurrence 24) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/3)
- `false -> true` (occurrence 25) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/3)
- `false -> true` (occurrence 26) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/4)
- `false -> true` (occurrence 27) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/4)

<a id="/declarations/function/436f6c6c656374696f6e4f7065726174696f6e4f66"></a>

### `pure CollectionOperationOf`(name: `String`): [CollectionOperationLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/436f6c6c656374696f6e4f7065726174696f6e4c6f6f6b7570)

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"add"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false })` | ["all emitted collection contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/1) |
| `"set"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 2, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false })` | ["all emitted collection contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/2) |
| `"filter"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false })` | ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3) |
| `"sort"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false })` | ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4) |
| `"take"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false })` | ["all emitted collection contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/5) |
| `"drop"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false })` | ["all emitted collection contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/6) |
| `"Reverse"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrStringReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true })` | ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7) |
| `"Distinct"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true })` | ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8) |
| `"map"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.LambdaList(0), AllowsProperty: false })` | ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9) |
| `"split"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.StringReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.StringList, AllowsProperty: false })` | ["all emitted collection contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/10) |
| `"Keys"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapKeys, AllowsProperty: true })` | ["all emitted collection contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/11) |
| `"Values"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapValues, AllowsProperty: true })` | ["all emitted collection contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/12) |
| `"fold"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 2, Callback: CallbackContract.Fold { SeedIndex: 0, ArgumentIndex: 1 }, Returns: CollectionResultContract.FoldSeed(0), AllowsProperty: false })` | ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13) |
| `"reduce"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Reduce(0), Returns: CollectionResultContract.ReduceElement, AllowsProperty: false })` | ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14) |
| `"any"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })` | ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15) |
| `"exists"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })` | ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16) |
| `"some"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })` | ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17) |
| `"all"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })` | ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18) |
| `"forall"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })` | ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19) |
| `"every"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })` | ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20) |
| `"sum"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.NumericSelector(0), AllowsProperty: false })` | ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21) |
| `"count"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.IntegerResult, AllowsProperty: false })` | ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22) |
| `"min"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false })` | ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23) |
| `"max"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false })` | ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24) |
| `_` | `CollectionOperationLookup.Unknown` | ["all emitted collection contracts", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/25) |

**Verified behaviors:**

- **all emitted collection contracts** _[verified]_ — listed examples checked
  - <a id="/functions/CollectionOperationOf/verify/1/row/1"></a>`"add"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/2"></a>`"set"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 2, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/3"></a>`"filter"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/4"></a>`"sort"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/5"></a>`"take"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/6"></a>`"drop"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/7"></a>`"Reverse"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrStringReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/8"></a>`"Distinct"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/9"></a>`"map"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.LambdaList(0), AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/10"></a>`"split"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.StringReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.StringList, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/11"></a>`"Keys"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapKeys, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/12"></a>`"Values"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapValues, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/13"></a>`"fold"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 2, Callback: CallbackContract.Fold { SeedIndex: 0, ArgumentIndex: 1 }, Returns: CollectionResultContract.FoldSeed(0), AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/14"></a>`"reduce"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Reduce(0), Returns: CollectionResultContract.ReduceElement, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/15"></a>`"any"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/16"></a>`"exists"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/17"></a>`"some"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/18"></a>`"all"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/19"></a>`"forall"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/20"></a>`"every"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/21"></a>`"sum"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.NumericSelector(0), AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/22"></a>`"count"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.IntegerResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/23"></a>`"min"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/24"></a>`"max"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/25"></a>`"Last"` == CollectionOperationLookup.Unknown _[verified]_ — returned a value

**Evidence:** 25 outcomes · 25 by rows · CC 25

**Mutation:** 86 variants · 86 by rows

- `CollectionReceiverContract.ListReceiver -> CollectionReceiverContract.MapReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/1)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/1)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/1)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/2)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/2)
- `false -> true` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/2)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3)
- `false -> true` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4)
- `false -> true` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/5)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/5)
- `false -> true` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/5)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/6)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/6)
- `false -> true` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/6)
- `CollectionReceiverContract.ListOrStringReceiver -> CollectionReceiverContract.SequenceReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7)
- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7)
- `CollectionReceiverContract.ListReceiver -> CollectionReceiverContract.MapReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9)
- `CollectionResultContract.LambdaList(0) -> CollectionResultContract.FoldSeed(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9)
- `false -> true` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9)
- `CollectionReceiverContract.StringReceiver -> CollectionReceiverContract.ListOrMapReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/10)
- `CollectionResultContract.StringList -> CollectionResultContract.MapKeys` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/10)
- `false -> true` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/10)
- `CollectionReceiverContract.MapReceiver -> CollectionReceiverContract.StringReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/11)
- `CollectionResultContract.MapKeys -> CollectionResultContract.MapValues` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/11)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/11)
- `CollectionReceiverContract.MapReceiver -> CollectionReceiverContract.StringReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/12)
- `CollectionResultContract.MapValues -> CollectionResultContract.ReduceElement` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/12)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/12)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13)
- `CollectionResultContract.FoldSeed(0) -> CollectionResultContract.NumericSelector(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13)
- `false -> true` (occurrence 9) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14)
- `CallbackContract.Reduce(0) -> CallbackContract.Element(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14)
- `CollectionResultContract.ReduceElement -> CollectionResultContract.BooleanResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14)
- `false -> true` (occurrence 10) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15)
- `CollectionResultContract.BooleanResult -> CollectionResultContract.IntegerResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15)
- `false -> true` (occurrence 11) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16)
- `CollectionResultContract.BooleanResult -> CollectionResultContract.IntegerResult` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16)
- `false -> true` (occurrence 12) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17)
- `CollectionResultContract.BooleanResult -> CollectionResultContract.IntegerResult` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17)
- `false -> true` (occurrence 13) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18)
- `CollectionResultContract.BooleanResult -> CollectionResultContract.IntegerResult` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18)
- `false -> true` (occurrence 14) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 9) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19)
- `CollectionResultContract.BooleanResult -> CollectionResultContract.IntegerResult` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19)
- `false -> true` (occurrence 15) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 10) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 9) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20)
- `CollectionResultContract.BooleanResult -> CollectionResultContract.IntegerResult` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20)
- `false -> true` (occurrence 16) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 11) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 10) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21)
- `CollectionResultContract.NumericSelector(0) -> CollectionResultContract.LambdaList(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21)
- `false -> true` (occurrence 17) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 12) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 11) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22)
- `CollectionResultContract.IntegerResult -> CollectionResultContract.ElementOption` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22)
- `false -> true` (occurrence 18) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 12) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23)
- `CollectionResultContract.ElementOption -> CollectionResultContract.ReceiverResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23)
- `false -> true` (occurrence 19) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24)
- `CallbackContract.Element(0) -> CallbackContract.Reduce(0)` (occurrence 13) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24)
- `CollectionResultContract.ElementOption -> CollectionResultContract.ReceiverResult` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24)
- `false -> true` (occurrence 20) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24)

<a id="/declarations/function/4973436f6c6c61746564536f7274"></a>

### `pure IsCollatedSort`(name: `String`, arity: `Integer`): `Boolean`

Whether this call shape is the contextual linguistic sort overload.

**Rule:** `name == "sort" && arity == 2`

**Verified behaviors:**

- **only the collated sort form** _[verified]_ — listed examples checked
  - <a id="/functions/IsCollatedSort/verify/1/row/1"></a>`("sort", 2)` == true _[verified]_ — returned a value
  - <a id="/functions/IsCollatedSort/verify/1/row/2"></a>`("sort", 1)` == false _[verified]_ — returned a value
  - <a id="/functions/IsCollatedSort/verify/1/row/3"></a>`("map", 2)` == false _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 3 variants · 3 by rows

- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/2), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/3)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/2)

<a id="/declarations/function/417267756d656e74734f66"></a>

### `pure ArgumentsOf`(kind: `String`, member: `String`): [ArgumentLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/417267756d656e744c6f6f6b7570)

The argument types an intrinsic takes, keyed by the receiver kind and the
member: every member that takes an argument and no callback. A member a
kind does not carry, or one whose argument is a callback, is Unknown.

**Rule:** decision table

| `kind` | `member` | result | shown by |
|---|---|---|---|
| `"Integer"` | `"toDecimalExact"` | `ArgumentLookup.Found([])` | ["every argument-taking member of every kind", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/4) |
| `"Decimal"` | `"toDecimalExact"` | `ArgumentLookup.Found([])` | ["every argument-taking member of every kind", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/5) |
| `"Rational"` | `"toDecimalExact"` | `ArgumentLookup.Found([])` | ["every argument-taking member of every kind", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/6) |
| `"Integer"` | `"toIntegerExact"` | `ArgumentLookup.Found([])` | ["every argument-taking member of every kind", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/1) |
| `"Decimal"` | `"toIntegerExact"` | `ArgumentLookup.Found([])` | ["every argument-taking member of every kind", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/2) |
| `"Rational"` | `"toIntegerExact"` | `ArgumentLookup.Found([])` | ["every argument-taking member of every kind", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/3) |
| `"Integer"` | `"mod"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/7) |
| `"Integer"` | `"rem"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/8) |
| `"String"` | `"contains"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/9) |
| `"String"` | `"startsWith"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/10) |
| `"String"` | `"endsWith"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/11) |
| `"String"` | `"slice"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/12) |
| `"String"` | `"replace"` | `ArgumentLookup.Found([ArgumentContract.Exact("String"), ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/13) |
| `"String"` | `"equalsIgnoringCase"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/14) |
| `"String"` | `"split"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/15) |
| `"String"` | `"take"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/16) |
| `"String"` | `"drop"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/17) |
| `"String"` | `"toLower"` | `ArgumentLookup.Found([ArgumentContract.Exact("Locale")])` | ["every argument-taking member of every kind", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/18) |
| `"String"` | `"toUpper"` | `ArgumentLookup.Found([ArgumentContract.Exact("Locale")])` | ["every argument-taking member of every kind", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/19) |
| `"List"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Element])` | ["every argument-taking member of every kind", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/20) |
| `"List"` | `"contains"` | `ArgumentLookup.Found([ArgumentContract.Element])` | ["every argument-taking member of every kind", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/21) |
| `"List"` | `"get"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/22) |
| `"List"` | `"set"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Element])` | ["every argument-taking member of every kind", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/23) |
| `"List"` | `"take"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/24) |
| `"List"` | `"drop"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/25) |
| `"List"` | `"join"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/26) |
| `"Map"` | `"containsKey"` | `ArgumentLookup.Found([ArgumentContract.MapKey])` | ["every argument-taking member of every kind", row 27](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/27) |
| `"Map"` | `"get"` | `ArgumentLookup.Found([ArgumentContract.MapKey])` | ["every argument-taking member of every kind", row 28](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/28) |
| `"Map"` | `"set"` | `ArgumentLookup.Found([ArgumentContract.MapKey, ArgumentContract.MapValue])` | ["every argument-taking member of every kind", row 29](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/29) |
| `"Map"` | `"remove"` | `ArgumentLookup.Found([ArgumentContract.MapKey])` | ["every argument-taking member of every kind", row 30](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/30) |
| `"Map"` | `"take"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 31](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/31) |
| `"Map"` | `"drop"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 32](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/32) |
| `"Instant"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Exact("Duration")])` | ["every argument-taking member of every kind", row 33](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/33) |
| `"LocalDateTime"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Exact("Duration")])` | ["every argument-taking member of every kind", row 34](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/34) |
| `"Time"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Exact("Duration")])` | ["every argument-taking member of every kind", row 35](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/35) |
| `"Duration"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Exact("Duration")])` | ["every argument-taking member of every kind", row 36](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/36) |
| `_` | `_` | `ArgumentLookup.Unknown` | ["every argument-taking member of every kind", row 37](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/37), ["every argument-taking member of every kind", row 38](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/38), ["every argument-taking member of every kind", row 39](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/39) |

**Verified behaviors:**

- **every argument-taking member of every kind** _[verified]_ — listed examples checked
  - <a id="/functions/ArgumentsOf/verify/1/row/1"></a>`(kind: "Integer", member: "toIntegerExact")` == ArgumentLookup.Found([]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/2"></a>`(kind: "Decimal", member: "toIntegerExact")` == ArgumentLookup.Found([]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/3"></a>`(kind: "Rational", member: "toIntegerExact")` == ArgumentLookup.Found([]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/4"></a>`(kind: "Integer", member: "toDecimalExact")` == ArgumentLookup.Found([]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/5"></a>`(kind: "Decimal", member: "toDecimalExact")` == ArgumentLookup.Found([]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/6"></a>`(kind: "Rational", member: "toDecimalExact")` == ArgumentLookup.Found([]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/7"></a>`(kind: "Integer", member: "mod")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/8"></a>`(kind: "Integer", member: "rem")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/9"></a>`(kind: "String", member: "contains")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/10"></a>`(kind: "String", member: "startsWith")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/11"></a>`(kind: "String", member: "endsWith")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/12"></a>`(kind: "String", member: "slice")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/13"></a>`(kind: "String", member: "replace")` == ArgumentLookup.Found([ArgumentContract.Exact("String"), ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/14"></a>`(kind: "String", member: "equalsIgnoringCase")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/15"></a>`(kind: "String", member: "split")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/16"></a>`(kind: "String", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/17"></a>`(kind: "String", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/18"></a>`(kind: "String", member: "toLower")` == ArgumentLookup.Found([ArgumentContract.Exact("Locale")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/19"></a>`(kind: "String", member: "toUpper")` == ArgumentLookup.Found([ArgumentContract.Exact("Locale")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/20"></a>`(kind: "List", member: "add")` == ArgumentLookup.Found([ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/21"></a>`(kind: "List", member: "contains")` == ArgumentLookup.Found([ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/22"></a>`(kind: "List", member: "get")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/23"></a>`(kind: "List", member: "set")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/24"></a>`(kind: "List", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/25"></a>`(kind: "List", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/26"></a>`(kind: "List", member: "join")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/27"></a>`(kind: "Map", member: "containsKey")` == ArgumentLookup.Found([ArgumentContract.MapKey]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/28"></a>`(kind: "Map", member: "get")` == ArgumentLookup.Found([ArgumentContract.MapKey]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/29"></a>`(kind: "Map", member: "set")` == ArgumentLookup.Found([ArgumentContract.MapKey, ArgumentContract.MapValue]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/30"></a>`(kind: "Map", member: "remove")` == ArgumentLookup.Found([ArgumentContract.MapKey]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/31"></a>`(kind: "Map", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/32"></a>`(kind: "Map", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/33"></a>`(kind: "Instant", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/34"></a>`(kind: "LocalDateTime", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/35"></a>`(kind: "Time", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/36"></a>`(kind: "Duration", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/37"></a>`(kind: "Map", member: "contains")` == ArgumentLookup.Unknown _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/38"></a>`(kind: "List", member: "map")` == ArgumentLookup.Unknown _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/39"></a>`(kind: "Bytes", member: "take")` == ArgumentLookup.Unknown _[verified]_ — returned a value

**Evidence:** 37 outcomes · 37 by rows · CC 37

**Mutation:** 9 variants · 9 by rows

- `(kind: String, member: String) -> (member: String, kind: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/10), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/11), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/12), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/13), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/14), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/15), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/16), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/17), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/18), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/19), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/2), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/20), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/21), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/22), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/23), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/24), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/25), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/26), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 27](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/27), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 28](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/28), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 29](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/29), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/3), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 30](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/30), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 31](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/31), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 32](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/32), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 33](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/33), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 34](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/34), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 35](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/35), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 36](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/36), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/4), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/5), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/6), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/7), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/8), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/9)
- `ArgumentContract.Element -> ArgumentContract.MapKey` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/20)
- `ArgumentContract.Element -> ArgumentContract.MapKey` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/21)
- `ArgumentContract.Element -> ArgumentContract.MapKey` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/23)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 27](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/27)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 28](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/28)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 29](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/29)
- `ArgumentContract.MapValue -> ArgumentContract.Element` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 29](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/29)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 30](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/30)

<a id="/declarations/function/526573756c744f66"></a>

### `pure ResultOf`(kind: `String`, member: `String`): [ResultLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/526573756c744c6f6f6b7570)

The result of an intrinsic that takes an argument and no callback, keyed
by the receiver kind and the member, where no named signature and no
collection operation states one. A member a kind does not carry is Unknown.

**Rule:** decision table

| `kind` | `member` | result | shown by |
|---|---|---|---|
| `"Integer"` | `"toDecimalExact"` | `ResultLookup.Found(ResultContract.Exact("Decimal"))` | ["every result the keyed rows state", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/4) |
| `"Decimal"` | `"toDecimalExact"` | `ResultLookup.Found(ResultContract.Exact("Decimal"))` | ["every result the keyed rows state", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/5) |
| `"Rational"` | `"toDecimalExact"` | `ResultLookup.Found(ResultContract.Exact("Decimal"))` | ["every result the keyed rows state", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/6) |
| `"Integer"` | `"toIntegerExact"` | `ResultLookup.Found(ResultContract.Exact("Integer"))` | ["every result the keyed rows state", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/1) |
| `"Decimal"` | `"toIntegerExact"` | `ResultLookup.Found(ResultContract.Exact("Integer"))` | ["every result the keyed rows state", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/2) |
| `"Rational"` | `"toIntegerExact"` | `ResultLookup.Found(ResultContract.Exact("Integer"))` | ["every result the keyed rows state", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/3) |
| `"Integer"` | `"mod"` | `ResultLookup.Found(ResultContract.Exact("Integer"))` | ["every result the keyed rows state", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/7) |
| `"Integer"` | `"rem"` | `ResultLookup.Found(ResultContract.Exact("Integer"))` | ["every result the keyed rows state", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/8) |
| `"String"` | `"contains"` | `ResultLookup.Found(ResultContract.Exact("Boolean"))` | ["every result the keyed rows state", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/9) |
| `"String"` | `"toLower"` | `ResultLookup.Found(ResultContract.Exact("String"))` | ["every result the keyed rows state", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/10) |
| `"String"` | `"toUpper"` | `ResultLookup.Found(ResultContract.Exact("String"))` | ["every result the keyed rows state", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/11) |
| `"List"` | `"contains"` | `ResultLookup.Found(ResultContract.Exact("Boolean"))` | ["every result the keyed rows state", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/12) |
| `"List"` | `"get"` | `ResultLookup.Found(ResultContract.OptionOfElement)` | ["every result the keyed rows state", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/13) |
| `"Map"` | `"containsKey"` | `ResultLookup.Found(ResultContract.Exact("Boolean"))` | ["every result the keyed rows state", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/14) |
| `"Map"` | `"get"` | `ResultLookup.Found(ResultContract.OptionOfMapValue)` | ["every result the keyed rows state", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/15) |
| `"Instant"` | `"add"` | `ResultLookup.Found(ResultContract.Exact("Instant"))` | ["every result the keyed rows state", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/16) |
| `"LocalDateTime"` | `"add"` | `ResultLookup.Found(ResultContract.Exact("LocalDateTime"))` | ["every result the keyed rows state", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/17) |
| `"Time"` | `"add"` | `ResultLookup.Found(ResultContract.Exact("Time"))` | ["every result the keyed rows state", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/18) |
| `"Duration"` | `"add"` | `ResultLookup.Found(ResultContract.Exact("Duration"))` | ["every result the keyed rows state", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/19) |
| `_` | `_` | `ResultLookup.Unknown` | ["every result the keyed rows state", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/20), ["every result the keyed rows state", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/21) |

**Verified behaviors:**

- **every result the keyed rows state** _[verified]_ — listed examples checked
  - <a id="/functions/ResultOf/verify/1/row/1"></a>`(kind: "Integer", member: "toIntegerExact")` == ResultLookup.Found(ResultContract.Exact("Integer")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/2"></a>`(kind: "Decimal", member: "toIntegerExact")` == ResultLookup.Found(ResultContract.Exact("Integer")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/3"></a>`(kind: "Rational", member: "toIntegerExact")` == ResultLookup.Found(ResultContract.Exact("Integer")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/4"></a>`(kind: "Integer", member: "toDecimalExact")` == ResultLookup.Found(ResultContract.Exact("Decimal")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/5"></a>`(kind: "Decimal", member: "toDecimalExact")` == ResultLookup.Found(ResultContract.Exact("Decimal")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/6"></a>`(kind: "Rational", member: "toDecimalExact")` == ResultLookup.Found(ResultContract.Exact("Decimal")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/7"></a>`(kind: "Integer", member: "mod")` == ResultLookup.Found(ResultContract.Exact("Integer")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/8"></a>`(kind: "Integer", member: "rem")` == ResultLookup.Found(ResultContract.Exact("Integer")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/9"></a>`(kind: "String", member: "contains")` == ResultLookup.Found(ResultContract.Exact("Boolean")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/10"></a>`(kind: "String", member: "toLower")` == ResultLookup.Found(ResultContract.Exact("String")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/11"></a>`(kind: "String", member: "toUpper")` == ResultLookup.Found(ResultContract.Exact("String")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/12"></a>`(kind: "List", member: "contains")` == ResultLookup.Found(ResultContract.Exact("Boolean")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/13"></a>`(kind: "List", member: "get")` == ResultLookup.Found(ResultContract.OptionOfElement) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/14"></a>`(kind: "Map", member: "containsKey")` == ResultLookup.Found(ResultContract.Exact("Boolean")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/15"></a>`(kind: "Map", member: "get")` == ResultLookup.Found(ResultContract.OptionOfMapValue) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/16"></a>`(kind: "Instant", member: "add")` == ResultLookup.Found(ResultContract.Exact("Instant")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/17"></a>`(kind: "LocalDateTime", member: "add")` == ResultLookup.Found(ResultContract.Exact("LocalDateTime")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/18"></a>`(kind: "Time", member: "add")` == ResultLookup.Found(ResultContract.Exact("Time")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/19"></a>`(kind: "Duration", member: "add")` == ResultLookup.Found(ResultContract.Exact("Duration")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/20"></a>`(kind: "Map", member: "contains")` == ResultLookup.Unknown _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/21"></a>`(kind: "String", member: "get")` == ResultLookup.Unknown _[verified]_ — returned a value

**Evidence:** 20 outcomes · 20 by rows · CC 20

**Mutation:** 3 variants · 3 by rows

- `(kind: String, member: String) -> (member: String, kind: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/10), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/11), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/12), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/13), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/14), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/15), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/16), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/17), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/18), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/19), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/2), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/3), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/4), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/5), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/6), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/7), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/8), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/9)
- `ResultContract.OptionOfElement -> ResultContract.OptionOfMapValue` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/13)
- `ResultContract.OptionOfMapValue -> ResultContract.ListOfNestedElement` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/15)

<a id="/declarations/function/486f73745370656c6c696e67"></a>

### `pure HostSpelling`(name: `String`, comparison: `String`, arguments: `Integer`, onString: `Boolean`): [HostSpellingLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/486f73745370656c6c696e674c6f6f6b7570)

The Trulic member that does the job of a .NET or LINQ member call, so an
unknown member call names it: edit distance never bridges `Select` to
`map`. `comparison` is the `StringComparison` value the call passes, or
empty when it passes none; `arguments` is how many it passes; `onString`
says whether it is a static call on the host's `string`. A spelling that
names another operation in some of its forms maps only the forms that do
the Trulic member's job: `Replace` is ordinal and case-sensitive, and
`Join` is the separator join, static or with one argument.

**Rule:** decision table

| `name` | `comparison` | `arguments` | `onString` | result | shown by |
|---|---|---|---|---|---|
| `"Select"` | `_` | `_` | `_` | `HostSpellingLookup.Found("map")` | ["every host spelling", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/1) |
| `"Where"` | `_` | `_` | `_` | `HostSpellingLookup.Found("filter")` | ["every host spelling", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/2) |
| `"Aggregate"` | `_` | `_` | `_` | `HostSpellingLookup.Found("fold")` | ["every host spelling", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/3) |
| `"First"` | `_` | `_` | `_` | `HostSpellingLookup.Found("Head")` | ["every host spelling", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/4) |
| `"FirstOrDefault"` | `_` | `_` | `_` | `HostSpellingLookup.Found("FirstOrNone")` | ["every host spelling", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/5) |
| `"OrderBy"` | `_` | `_` | `_` | `HostSpellingLookup.Found("sort")` | ["every host spelling", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/6) |
| `"Count"` | `_` | `_` | `_` | `HostSpellingLookup.Found("Length")` | ["every host spelling", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/7) |
| `"Append"` | `_` | `_` | `_` | `HostSpellingLookup.Found("add")` | ["every host spelling", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/8) |
| `"Sum"` | `_` | `_` | `_` | `HostSpellingLookup.Found("sum")` | ["every host spelling", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/9) |
| `"Min"` | `_` | `_` | `_` | `HostSpellingLookup.Found("min")` | ["every host spelling", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/10) |
| `"MinBy"` | `_` | `_` | `_` | `HostSpellingLookup.Found("min")` | ["every host spelling", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/11) |
| `"Max"` | `_` | `_` | `_` | `HostSpellingLookup.Found("max")` | ["every host spelling", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/12) |
| `"MaxBy"` | `_` | `_` | `_` | `HostSpellingLookup.Found("max")` | ["every host spelling", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/13) |
| `"Replace"` | `""` | `2` | `_` | `HostSpellingLookup.Found("replace")` | ["every host spelling", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/14) |
| `"Replace"` | `"Ordinal"` | `3` | `_` | `HostSpellingLookup.Found("replace")` | ["every host spelling", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/15) |
| `"Replace"` | `_` | `_` | `_` | `HostSpellingLookup.NoTrulicMember` | ["every host spelling", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/16), ["every host spelling", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/17), ["every host spelling", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/18) |
| `"Join"` | `_` | `_` | `true` | `HostSpellingLookup.Found("join")` | ["every host spelling", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/19) |
| `"Join"` | `_` | `1` | `false` | `HostSpellingLookup.Found("join")` | ["every host spelling", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/20) |
| `"Join"` | `_` | `_` | `_` | `HostSpellingLookup.NoTrulicMember` | ["every host spelling", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/21) |
| `"EqualsIgnoreCase"` | `_` | `_` | `_` | `HostSpellingLookup.Found("equalsIgnoringCase")` | ["every host spelling", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/22) |
| `"Equals"` | `"OrdinalIgnoreCase"` | `_` | `_` | `HostSpellingLookup.Found("equalsIgnoringCase")` | ["every host spelling", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/23) |
| `_` | `_` | `_` | `_` | `HostSpellingLookup.Unknown` | ["every host spelling", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/24), ["every host spelling", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/25), ["every host spelling", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/26) |

**Verified behaviors:**

- **every host spelling** _[verified]_ — listed examples checked
  - <a id="/functions/HostSpelling/verify/1/row/1"></a>`(name: "Select", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("map") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/2"></a>`(name: "Where", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("filter") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/3"></a>`(name: "Aggregate", comparison: "", arguments: 2, onString: false)` == HostSpellingLookup.Found("fold") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/4"></a>`(name: "First", comparison: "", arguments: 0, onString: false)` == HostSpellingLookup.Found("Head") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/5"></a>`(name: "FirstOrDefault", comparison: "", arguments: 0, onString: false)` == HostSpellingLookup.Found("FirstOrNone") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/6"></a>`(name: "OrderBy", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("sort") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/7"></a>`(name: "Count", comparison: "", arguments: 0, onString: false)` == HostSpellingLookup.Found("Length") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/8"></a>`(name: "Append", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("add") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/9"></a>`(name: "Sum", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("sum") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/10"></a>`(name: "Min", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("min") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/11"></a>`(name: "MinBy", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("min") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/12"></a>`(name: "Max", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("max") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/13"></a>`(name: "MaxBy", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("max") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/14"></a>`(name: "Replace", comparison: "", arguments: 2, onString: false)` == HostSpellingLookup.Found("replace") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/15"></a>`(name: "Replace", comparison: "Ordinal", arguments: 3, onString: false)` == HostSpellingLookup.Found("replace") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/16"></a>`(name: "Replace", comparison: "OrdinalIgnoreCase", arguments: 3, onString: false)` == HostSpellingLookup.NoTrulicMember _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/17"></a>`(name: "Replace", comparison: "CurrentCulture", arguments: 3, onString: false)` == HostSpellingLookup.NoTrulicMember _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/18"></a>`(name: "Replace", comparison: "", arguments: 4, onString: false)` == HostSpellingLookup.NoTrulicMember _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/19"></a>`(name: "Join", comparison: "", arguments: 2, onString: true)` == HostSpellingLookup.Found("join") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/20"></a>`(name: "Join", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("join") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/21"></a>`(name: "Join", comparison: "", arguments: 4, onString: false)` == HostSpellingLookup.NoTrulicMember _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/22"></a>`(name: "EqualsIgnoreCase", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Found("equalsIgnoringCase") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/23"></a>`(name: "Equals", comparison: "OrdinalIgnoreCase", arguments: 2, onString: false)` == HostSpellingLookup.Found("equalsIgnoringCase") _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/24"></a>`(name: "Equals", comparison: "Ordinal", arguments: 2, onString: false)` == HostSpellingLookup.Unknown _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/25"></a>`(name: "Equals", comparison: "", arguments: 1, onString: false)` == HostSpellingLookup.Unknown _[verified]_ — returned a value
  - <a id="/functions/HostSpelling/verify/1/row/26"></a>`(name: "Distinct", comparison: "", arguments: 0, onString: false)` == HostSpellingLookup.Unknown _[verified]_ — returned a value

**Evidence:** 22 outcomes · 22 by rows · CC 22

**Mutation:** 4 variants · 4 by rows

- `(name: String, comparison: String) -> (comparison: String, name: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/10), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/11), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/12), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/13), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/14), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/15), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/16), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/17), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/18), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/19), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/2), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/20), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/21), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/22), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/23), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/3), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/4), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/5), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/6), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/7), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/8), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/9)
- `HostSpellingLookup.NoTrulicMember -> HostSpellingLookup.Unknown` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/16), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/17), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/18)
- `HostSpellingLookup.NoTrulicMember -> HostSpellingLookup.Unknown` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/21)
- `HostSpellingLookup.Unknown -> HostSpellingLookup.NoTrulicMember` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/24), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/25), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/26)

## Unions

<a id="/declarations/union/5265636569766572436f6e7472616374"></a>

### `ReceiverContract`

`StringListReceiver` is a `List` whose element is a `String`, or an alias
over one.

- **`NumericReceiver`**
- **`Exact`(TypeName: `String`)**
- **`ListReceiver`**
- **`StringListReceiver`**
- **`NestedListReceiver`**
- **`MapReceiver`**

<a id="/declarations/union/417267756d656e74436f6e7472616374"></a>

### `ArgumentContract`

- **`Exact`(TypeName: `String`)**
- **`MapKey`**
- **`MapValue`**
- **`Element`**

<a id="/declarations/union/526573756c74436f6e7472616374"></a>

### `ResultContract`

- **`Exact`(TypeName: `String`)**
- **`ReceiverResult`**
- **`OptionOfElement`**
- **`OptionOfMapValue`**
- **`ListOfNestedElement`**

<a id="/declarations/union/4d75746174696f6e436f6e7472616374"></a>

### `MutationContract`

- **`ReplaceMember`(Name: `String`)**
- **`ReplaceWithReceiver`**
- **`ReplaceWithHead`**
- **`ReverseResult`**
- **`ReverseReceiver`**
- **`ReplaceWithEquality`**

<a id="/declarations/union/5369676e61747572654c6f6f6b7570"></a>

### `SignatureLookup`

- **`Found`(Value: [IntrinsicSignature](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/shape/496e7472696e7369635369676e6174757265))**
- **`Unknown`**

<a id="/declarations/union/436f6c6c656374696f6e5265636569766572436f6e7472616374"></a>

### `CollectionReceiverContract`

A receiver contract of a collection operation. `SequenceReceiver` is a
`List`, a `Map` or a `String`: each walks as a sequence of its elements
(an element, an entry, or a one-code-point `String`).

- **`ListReceiver`**
- **`MapReceiver`**
- **`StringReceiver`**
- **`ListOrMapReceiver`**
- **`ListOrStringReceiver`**
- **`SequenceReceiver`**

<a id="/declarations/union/43616c6c6261636b436f6e7472616374"></a>

### `CallbackContract`

- **`NoCallback`**
- **`Element`(ArgumentIndex: `Integer`)**
- **`Fold`(SeedIndex: `Integer`, ArgumentIndex: `Integer`)**
- **`Reduce`(ArgumentIndex: `Integer`)**

<a id="/declarations/union/436f6c6c656374696f6e526573756c74436f6e7472616374"></a>

### `CollectionResultContract`

A result contract of a collection operation. `WalkResult` is the
receiver's own type for a `List` or a `String`, and a `List` of its entries
for a `Map`.

- **`ReceiverResult`**
- **`WalkResult`**
- **`LambdaList`(ArgumentIndex: `Integer`)**
- **`StringList`**
- **`MapKeys`**
- **`MapValues`**
- **`FoldSeed`(ArgumentIndex: `Integer`)**
- **`ReduceElement`**
- **`BooleanResult`**
- **`IntegerResult`**
- **`NumericSelector`(ArgumentIndex: `Integer`)**
- **`ElementOption`**

<a id="/declarations/union/436f6c6c656374696f6e4f7065726174696f6e4c6f6f6b7570"></a>

### `CollectionOperationLookup`

- **`Found`(Value: [CollectionOperationContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/shape/436f6c6c656374696f6e4f7065726174696f6e436f6e7472616374))**
- **`Unknown`**

<a id="/declarations/union/417267756d656e744c6f6f6b7570"></a>

### `ArgumentLookup`

- **`Found`(Value: List\<[ArgumentContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/417267756d656e74436f6e7472616374)\>)**
- **`Unknown`**

<a id="/declarations/union/526573756c744c6f6f6b7570"></a>

### `ResultLookup`

- **`Found`(Value: [ResultContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/526573756c74436f6e7472616374))**
- **`Unknown`**

<a id="/declarations/union/486f73745370656c6c696e674c6f6f6b7570"></a>

### `HostSpellingLookup`

`NoTrulicMember` is a host spelling known to do a job no Trulic member
does, so no member is suggested for it, not even by edit distance.

- **`Found`(Member: `String`)**
- **`NoTrulicMember`**
- **`Unknown`**

## Shapes

<a id="/declarations/shape/496e7472696e7369635369676e6174757265"></a>

### `IntrinsicSignature`

| Field | Type |
|-------|------|
| `Receiver` | [ReceiverContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/5265636569766572436f6e7472616374) |
| `Arguments` | List\<[ArgumentContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/417267756d656e74436f6e7472616374)\> |
| `Returns` | [ResultContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/526573756c74436f6e7472616374) |
| `AllowsProperty` | `Boolean` |
| `RequiresDeclaredEquality` | `Boolean` |
| `Mutation` | [MutationContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/4d75746174696f6e436f6e7472616374) |

<a id="/declarations/shape/436f6c6c656374696f6e4f7065726174696f6e436f6e7472616374"></a>

### `CollectionOperationContract`

| Field | Type |
|-------|------|
| `Receiver` | [CollectionReceiverContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/436f6c6c656374696f6e5265636569766572436f6e7472616374) |
| `Arity` | `Integer` |
| `Callback` | [CallbackContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/43616c6c6261636b436f6e7472616374) |
| `Returns` | [CollectionResultContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/436f6c6c656374696f6e526573756c74436f6e7472616374) |
| `AllowsProperty` | `Boolean` |

<a id="/evidence"></a>

## Module evidence

**Evidence:** 122 outcomes · 122 by rows · CC 123

**Mutation:** 166 variants · 166 by rows

## Trust

No trust entries.

