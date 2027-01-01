# Module: Trulic.Compiler.Analysis.IntrinsicCallPolicy

[Source file](../../src/Trulic.Compiler/Analysis/IntrinsicCallPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> One policy owns each intrinsic member's receiver shape, argument roles,
> result shape, call form, equality requirement, and collection-lambda binding.
> The C# seam translates these domain rows to TypeRef operations and diagnostics.
> The compiler uses the checked-in bootstrap snapshot from ADR-0018.

## Scenarios

- all intrinsic contracts · `Lookup` · verified
- all emitted collection contracts · `CollectionOperationOf` · verified
- only the collated sort form · `IsCollatedSort` · verified
- every argument-taking member of every kind · `ArgumentsOf` · verified
- every result the keyed rows state · `ResultOf` · verified
- every host spelling · `HostSpelling` · verified
- omit a list or its first item · `CollectionMutation` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 162 passed ([Lookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/4c6f6f6b7570) 21, [CollectionOperationOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/436f6c6c656374696f6e4f7065726174696f6e4f66) 25, [IsCollatedSort](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/4973436f6c6c61746564536f7274) 3, [ArgumentsOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/417267756d656e74734f66) 52, [ResultOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/526573756c744f66) 30, [HostSpelling](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/486f73745370656c6c696e67) 26, [CollectionMutation](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/436f6c6c656374696f6e4d75746174696f6e) 5)
- **Claims about all inputs:** none
- **Outcomes:** 151 of 151 with passing evidence (151 by examples: [Lookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/4c6f6f6b7570) 21, [CollectionOperationOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/436f6c6c656374696f6e4f7065726174696f6e4f66) 25, [ArgumentsOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/417267756d656e74734f66) 50, [ResultOf](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/526573756c744f66) 29, [HostSpelling](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/486f73745370656c6c696e67) 22, [CollectionMutation](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/function/436f6c6c656374696f6e4d75746174696f6e) 4)
- **Would we notice a change?** [186 changes](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/evidence) · 186 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/union/5265636569766572436f6e7472616374"></a>

### `private union ReceiverContract`

`StringListReceiver` is a `List` whose element is a `String`, or an alias
over one.

- **`NumericReceiver`**
- **`Exact`(TypeName: `String`)**
- **`ListReceiver`**
- **`StringListReceiver`**
- **`NestedListReceiver`**
- **`KeyCollectionReceiver`**

<a id="/declarations/union/417267756d656e74436f6e7472616374"></a>

### `private union ArgumentContract`

- **`Exact`(TypeName: `String`)**
- **`ListOfElement`**
- **`SetOfElement`**
- **`MapKey`**
- **`MapValue`**
- **`Element`**

<a id="/declarations/union/526573756c74436f6e7472616374"></a>

### `private union ResultContract`

- **`Exact`(TypeName: `String`)**
- **`ReceiverResult`**
- **`IndexOption`**
- **`OptionOfElement`**
- **`OptionOfMapValue`**
- **`ListOfNestedElement`**

<a id="/declarations/union/4d75746174696f6e436f6e7472616374"></a>

### `private union MutationContract`

- **`ReplaceMember`(Name: `String`)**
- **`ReplaceWithReceiver`**
- **`ReverseResult`**
- **`ReverseReceiver`**
- **`DropFirst`**
- **`ReplaceWithEquality`**

<a id="/declarations/union/5369676e61747572654c6f6f6b7570"></a>

### `private union SignatureLookup`

- **`Found`(Value: [IntrinsicSignature](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/shape/496e7472696e7369635369676e6174757265))**
- **`Unknown`**

<a id="/declarations/union/436f6c6c656374696f6e5265636569766572436f6e7472616374"></a>

### `private union CollectionReceiverContract`

A receiver contract of a collection operation. `SequenceReceiver` is a
`List`, a `Map` or a `String`: each walks as a sequence of its elements
(an element, an entry, or a one-code-point `String`).

- **`ListReceiver`**
- **`MapReceiver`**
- **`MapOrSetReceiver`**
- **`StringReceiver`**
- **`ListOrMapReceiver`**
- **`ListOrStringReceiver`**
- **`SequenceReceiver`**

<a id="/declarations/union/43616c6c6261636b436f6e7472616374"></a>

### `private union CallbackContract`

- **`NoCallback`**
- **`Element`(ArgumentIndex: `Integer`)**
- **`Fold`(SeedIndex: `Integer`, ArgumentIndex: `Integer`)**
- **`Zip`(ArgumentIndex: `Integer`)**
- **`Reduce`(ArgumentIndex: `Integer`)**

<a id="/declarations/union/436f6c6c656374696f6e526573756c74436f6e7472616374"></a>

### `private union CollectionResultContract`

A result contract of a collection operation. `WalkResult` is the
receiver's own type for a `List` or a `String`, and a `List` of its entries
for a `Map`.

- **`ReceiverResult`**
- **`WalkResult`**
- **`Groups`(ArgumentIndex: `Integer`)**
- **`Zipped`(ArgumentIndex: `Integer`)**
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

### `private union CollectionOperationLookup`

- **`Found`(Value: [CollectionOperationContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/shape/436f6c6c656374696f6e4f7065726174696f6e436f6e7472616374))**
- **`Unknown`**

<a id="/declarations/union/417267756d656e744c6f6f6b7570"></a>

### `private union ArgumentLookup`

- **`Found`(Value: List\<[ArgumentContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/417267756d656e74436f6e7472616374)\>)**
- **`Unknown`**

<a id="/declarations/union/526573756c744c6f6f6b7570"></a>

### `private union ResultLookup`

- **`Found`(Value: [ResultContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/526573756c74436f6e7472616374))**
- **`Unknown`**

<a id="/declarations/union/486f73745370656c6c696e674c6f6f6b7570"></a>

### `private union HostSpellingLookup`

`NoTrulicMember` is a host spelling known to do a job no Trulic member
does, so no member is suggested for it, not even by edit distance.

- **`Found`(Member: `String`)**
- **`NoTrulicMember`**
- **`Unknown`**

<a id="/declarations/shape/496e7472696e7369635369676e6174757265"></a>

### `private shape IntrinsicSignature`

| Field | Type |
|-------|------|
| `Receiver` | [ReceiverContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/5265636569766572436f6e7472616374) |
| `Arguments` | List\<[ArgumentContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/417267756d656e74436f6e7472616374)\> |
| `Returns` | [ResultContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/526573756c74436f6e7472616374) |
| `AllowsProperty` | `Boolean` |
| `RequiresDeclaredEquality` | `Boolean` |
| `Mutation` | [MutationContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/4d75746174696f6e436f6e7472616374) |

<a id="/declarations/shape/436f6c6c656374696f6e4f7065726174696f6e436f6e7472616374"></a>

### `private shape CollectionOperationContract`

| Field | Type |
|-------|------|
| `Receiver` | [CollectionReceiverContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/436f6c6c656374696f6e5265636569766572436f6e7472616374) |
| `Arity` | `Integer` |
| `Callback` | [CallbackContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/43616c6c6261636b436f6e7472616374) |
| `Returns` | [CollectionResultContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/436f6c6c656374696f6e526573756c74436f6e7472616374) |
| `AllowsProperty` | `Boolean` |

<a id="/declarations/function/4c6f6f6b7570"></a>

### `private pure Lookup`(name: `String`): [SignatureLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/5369676e61747572654c6f6f6b7570)

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"IsAsciiDigit"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("Boolean"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("IsAsciiLetter") })` | ["all intrinsic contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/5) |
| `"IsAsciiLetter"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("Boolean"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("IsAsciiDigit") })` | ["all intrinsic contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/6) |
| `"IsAsciiHexDigit"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("Boolean"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("IsAsciiDigit") })` | ["all intrinsic contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/7) |
| `"IsAsciiLetterOrDigit"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("Boolean"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("IsAsciiLetter") })` | ["all intrinsic contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/8) |
| `"startsWith"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("endsWith") })` | ["all intrinsic contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/9) |
| `"endsWith"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("startsWith") })` | ["all intrinsic contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/10) |
| `"equalsIgnoringCase"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithEquality })` | ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11) |
| `"slice"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12) |
| `"Trim"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("String"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13) |
| `"replace"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String"), ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14) |
| `"join"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.StringListReceiver, Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseReceiver })` | ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15) |
| `"LastOrNone"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("FirstOrNone") })` | ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16) |
| `"FirstOrNone"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("LastOrNone") })` | ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17) |
| `"Distinct"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.ReceiverResult, AllowsProperty: true, RequiresDeclaredEquality: true, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/18) |
| `"Flatten"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NestedListReceiver, Arguments: [], Returns: ResultContract.ListOfNestedElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseResult })` | ["all intrinsic contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/19) |
| `"remove"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.KeyCollectionReceiver, Arguments: [ArgumentContract.MapKey], Returns: ResultContract.ReceiverResult, AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/20) |
| `"toDecimalExact"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NumericReceiver, Arguments: [], Returns: ResultContract.Exact("Decimal"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2) |
| `"toIntegerExact"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NumericReceiver, Arguments: [], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })` | ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1) |
| `"mod"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("Integer"), Arguments: [ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("rem") })` | ["all intrinsic contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/3) |
| `"rem"` | `SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("Integer"), Arguments: [ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("mod") })` | ["all intrinsic contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/4) |
| `_` | `SignatureLookup.Unknown` | ["all intrinsic contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/21) |

**Verified behaviors:**

- **all intrinsic contracts** _[verified]_ — listed examples checked
  - <a id="/functions/Lookup/verify/1/row/1"></a>`"toIntegerExact"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NumericReceiver, Arguments: [], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/2"></a>`"toDecimalExact"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NumericReceiver, Arguments: [], Returns: ResultContract.Exact("Decimal"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/3"></a>`"mod"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("Integer"), Arguments: [ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("rem") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/4"></a>`"rem"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("Integer"), Arguments: [ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("Integer"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("mod") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/5"></a>`"IsAsciiDigit"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("Boolean"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("IsAsciiLetter") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/6"></a>`"IsAsciiLetter"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("Boolean"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("IsAsciiDigit") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/7"></a>`"IsAsciiHexDigit"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("Boolean"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("IsAsciiDigit") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/8"></a>`"IsAsciiLetterOrDigit"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("Boolean"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("IsAsciiLetter") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/9"></a>`"startsWith"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("endsWith") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/10"></a>`"endsWith"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("startsWith") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/11"></a>`"equalsIgnoringCase"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithEquality }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/12"></a>`"slice"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/13"></a>`"Trim"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("String"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/14"></a>`"replace"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String"), ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/15"></a>`"join"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.StringListReceiver, Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/16"></a>`"LastOrNone"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("FirstOrNone") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/17"></a>`"FirstOrNone"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("LastOrNone") }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/18"></a>`"Distinct"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.ReceiverResult, AllowsProperty: true, RequiresDeclaredEquality: true, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/19"></a>`"Flatten"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NestedListReceiver, Arguments: [], Returns: ResultContract.ListOfNestedElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseResult }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/20"></a>`"remove"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.KeyCollectionReceiver, Arguments: [ArgumentContract.MapKey], Returns: ResultContract.ReceiverResult, AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver }) _[verified]_ — returned a value
  - <a id="/functions/Lookup/verify/1/row/21"></a>`"sort"` == SignatureLookup.Unknown _[verified]_ — returned a value

**Evidence:** 21 outcomes · 21 by rows · CC 21

**Mutation:** 64 changes · 64 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/5)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/5)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/6)
- `false -> true` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/6)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/7)
- `false -> true` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/7)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/8)
- `false -> true` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/8)
- `false -> true` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/9)
- `false -> true` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/9)
- `false -> true` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/10)
- `false -> true` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/10)
- `false -> true` (occurrence 9) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11)
- `false -> true` (occurrence 10) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11)
- `MutationContract.ReplaceWithEquality -> MutationContract.ReplaceWithReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/11)
- `false -> true` (occurrence 11) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12)
- `false -> true` (occurrence 12) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReverseResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/12)
- `true -> false` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13)
- `false -> true` (occurrence 13) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReverseResult` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/13)
- `false -> true` (occurrence 14) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14)
- `false -> true` (occurrence 15) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReverseResult` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/14)
- `ReceiverContract.StringListReceiver -> ReceiverContract.NestedListReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `false -> true` (occurrence 16) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `false -> true` (occurrence 17) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `MutationContract.ReverseReceiver -> MutationContract.DropFirst` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/15)
- `ReceiverContract.ListReceiver -> ReceiverContract.StringListReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `ResultContract.OptionOfElement -> ResultContract.OptionOfMapValue` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `true -> false` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `false -> true` (occurrence 18) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/16)
- `ReceiverContract.ListReceiver -> ReceiverContract.StringListReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `ResultContract.OptionOfElement -> ResultContract.OptionOfMapValue` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `true -> false` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `false -> true` (occurrence 19) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/17)
- `ReceiverContract.ListReceiver -> ReceiverContract.StringListReceiver` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/18)
- `ResultContract.ReceiverResult -> ResultContract.IndexOption` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/18)
- `true -> false` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/18)
- `true -> false` (occurrence 9) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/18)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReverseResult` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/18)
- `ReceiverContract.NestedListReceiver -> ReceiverContract.KeyCollectionReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/19)
- `ResultContract.ListOfNestedElement -> ResultContract.ReceiverResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/19)
- `true -> false` (occurrence 10) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/19)
- `false -> true` (occurrence 20) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/19)
- `MutationContract.ReverseResult -> MutationContract.ReverseReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/19)
- `ReceiverContract.KeyCollectionReceiver -> ReceiverContract.NumericReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/20)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/20)
- `ResultContract.ReceiverResult -> ResultContract.IndexOption` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/20)
- `false -> true` (occurrence 21) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/20)
- `false -> true` (occurrence 22) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/20)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReverseResult` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/20)
- `ReceiverContract.NumericReceiver -> ReceiverContract.ListReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2)
- `false -> true` (occurrence 23) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2)
- `false -> true` (occurrence 24) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReverseResult` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/2)
- `ReceiverContract.NumericReceiver -> ReceiverContract.ListReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1)
- `false -> true` (occurrence 25) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1)
- `false -> true` (occurrence 26) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1)
- `MutationContract.ReplaceWithReceiver -> MutationContract.ReverseResult` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/1)
- `false -> true` (occurrence 27) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/3)
- `false -> true` (occurrence 28) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/3)
- `false -> true` (occurrence 29) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/4)
- `false -> true` (occurrence 30) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` ["all intrinsic contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/Lookup/verify/1/row/4)

<a id="/declarations/function/436f6c6c656374696f6e4f7065726174696f6e4f66"></a>

### `private pure CollectionOperationOf`(name: `String`): [CollectionOperationLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/436f6c6c656374696f6e4f7065726174696f6e4c6f6f6b7570)

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"Entries"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: true })` | ["all emitted collection contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/1) |
| `"concat"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false })` | ["all emitted collection contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/2) |
| `"zip"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 2, Callback: CallbackContract.Zip(1), Returns: CollectionResultContract.Zipped(1), AllowsProperty: false })` | ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3) |
| `"groupBy"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.Groups(0), AllowsProperty: false })` | ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4) |
| `"add"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false })` | ["all emitted collection contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/5) |
| `"set"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 2, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false })` | ["all emitted collection contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/6) |
| `"filter"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false })` | ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7) |
| `"sort"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false })` | ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8) |
| `"take"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false })` | ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9) |
| `"drop"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false })` | ["all emitted collection contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/10) |
| `"Reverse"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrStringReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true })` | ["all emitted collection contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/11) |
| `"Distinct"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true })` | ["all emitted collection contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/12) |
| `"map"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.LambdaList(0), AllowsProperty: false })` | ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13) |
| `"split"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.StringReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.StringList, AllowsProperty: false })` | ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14) |
| `"Keys"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapKeys, AllowsProperty: true })` | ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15) |
| `"Values"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapOrSetReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapValues, AllowsProperty: true })` | ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16) |
| `"fold"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 2, Callback: CallbackContract.Fold { SeedIndex: 0, ArgumentIndex: 1 }, Returns: CollectionResultContract.FoldSeed(0), AllowsProperty: false })` | ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17) |
| `"reduce"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Reduce(0), Returns: CollectionResultContract.ReduceElement, AllowsProperty: false })` | ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18) |
| `"any"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })` | ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19) |
| `"all"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })` | ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20) |
| `"sum"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.NumericSelector(0), AllowsProperty: false })` | ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21) |
| `"count"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.IntegerResult, AllowsProperty: false })` | ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22) |
| `"min"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false })` | ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23) |
| `"max"` | `CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false })` | ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24) |
| `_` | `CollectionOperationLookup.Unknown` | ["all emitted collection contracts", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/25) |

**Verified behaviors:**

- **all emitted collection contracts** _[verified]_ — listed examples checked
  - <a id="/functions/CollectionOperationOf/verify/1/row/1"></a>`"Entries"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/2"></a>`"concat"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/3"></a>`"zip"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 2, Callback: CallbackContract.Zip(1), Returns: CollectionResultContract.Zipped(1), AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/4"></a>`"groupBy"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.Groups(0), AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/5"></a>`"add"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/6"></a>`"set"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 2, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/7"></a>`"filter"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/8"></a>`"sort"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/9"></a>`"take"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/10"></a>`"drop"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/11"></a>`"Reverse"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrStringReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/12"></a>`"Distinct"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/13"></a>`"map"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.LambdaList(0), AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/14"></a>`"split"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.StringReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.StringList, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/15"></a>`"Keys"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapKeys, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/16"></a>`"Values"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapOrSetReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapValues, AllowsProperty: true }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/17"></a>`"fold"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 2, Callback: CallbackContract.Fold { SeedIndex: 0, ArgumentIndex: 1 }, Returns: CollectionResultContract.FoldSeed(0), AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/18"></a>`"reduce"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Reduce(0), Returns: CollectionResultContract.ReduceElement, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/19"></a>`"any"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/20"></a>`"all"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/21"></a>`"sum"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.NumericSelector(0), AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/22"></a>`"count"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.IntegerResult, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/23"></a>`"min"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/24"></a>`"max"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false }) _[verified]_ — returned a value
  - <a id="/functions/CollectionOperationOf/verify/1/row/25"></a>`"LastOrNone"` == CollectionOperationLookup.Unknown _[verified]_ — returned a value

**Evidence:** 25 outcomes · 25 by rows · CC 25

**Mutation:** 84 changes · 84 caught by examples

- `CollectionReceiverContract.MapReceiver -> CollectionReceiverContract.MapOrSetReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/1)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/1)
- `true -> false` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/1)
- `CollectionReceiverContract.ListReceiver -> CollectionReceiverContract.MapReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/2)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/2)
- `false -> true` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/2)
- `CollectionReceiverContract.ListReceiver -> CollectionReceiverContract.MapReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3)
- `CallbackContract.Zip(1) -> CallbackContract.Reduce(1)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3)
- `CollectionResultContract.Zipped(1) -> CollectionResultContract.LambdaList(1)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3)
- `false -> true` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/3)
- `CollectionReceiverContract.ListReceiver -> CollectionReceiverContract.MapReceiver` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4)
- `CollectionResultContract.Groups(0) -> CollectionResultContract.Zipped(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4)
- `false -> true` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/4)
- `CollectionReceiverContract.ListReceiver -> CollectionReceiverContract.MapReceiver` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/5)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/5)
- `false -> true` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/5)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/6)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/6)
- `false -> true` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/6)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7)
- `false -> true` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/7)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8)
- `false -> true` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/8)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9)
- `false -> true` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/9)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/10)
- `CollectionResultContract.WalkResult -> CollectionResultContract.StringList` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/10)
- `false -> true` (occurrence 9) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/10)
- `CollectionReceiverContract.ListOrStringReceiver -> CollectionReceiverContract.SequenceReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/11)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/11)
- `true -> false` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/11)
- `CollectionReceiverContract.ListReceiver -> CollectionReceiverContract.MapReceiver` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/12)
- `CollectionResultContract.ReceiverResult -> CollectionResultContract.WalkResult` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/12)
- `true -> false` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/12)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13)
- `CollectionResultContract.LambdaList(0) -> CollectionResultContract.FoldSeed(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13)
- `false -> true` (occurrence 10) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/13)
- `CollectionReceiverContract.StringReceiver -> CollectionReceiverContract.ListOrMapReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14)
- `CollectionResultContract.StringList -> CollectionResultContract.MapKeys` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14)
- `false -> true` (occurrence 11) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/14)
- `CollectionReceiverContract.MapReceiver -> CollectionReceiverContract.MapOrSetReceiver` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15)
- `CollectionResultContract.MapKeys -> CollectionResultContract.MapValues` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15)
- `true -> false` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/15)
- `CollectionReceiverContract.MapOrSetReceiver -> CollectionReceiverContract.StringReceiver` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16)
- `CollectionResultContract.MapValues -> CollectionResultContract.ReduceElement` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16)
- `true -> false` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/16)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17)
- `CollectionResultContract.FoldSeed(0) -> CollectionResultContract.NumericSelector(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17)
- `false -> true` (occurrence 12) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/17)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18)
- `CallbackContract.Reduce(0) -> CallbackContract.Element(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18)
- `CollectionResultContract.ReduceElement -> CollectionResultContract.BooleanResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18)
- `false -> true` (occurrence 13) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/18)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19)
- `CollectionResultContract.BooleanResult -> CollectionResultContract.IntegerResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19)
- `false -> true` (occurrence 14) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/19)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20)
- `CollectionResultContract.BooleanResult -> CollectionResultContract.IntegerResult` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20)
- `false -> true` (occurrence 15) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/20)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21)
- `CollectionResultContract.NumericSelector(0) -> CollectionResultContract.Groups(0)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21)
- `false -> true` (occurrence 16) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/21)
- `CollectionReceiverContract.SequenceReceiver -> CollectionReceiverContract.ListReceiver` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 8) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22)
- `CollectionResultContract.IntegerResult -> CollectionResultContract.ElementOption` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22)
- `false -> true` (occurrence 17) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/22)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 9) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23)
- `CollectionResultContract.ElementOption -> CollectionResultContract.ReceiverResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23)
- `false -> true` (occurrence 18) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/23)
- `CollectionReceiverContract.ListOrMapReceiver -> CollectionReceiverContract.ListOrStringReceiver` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24)
- `CallbackContract.Element(0) -> CallbackContract.Zip(0)` (occurrence 10) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24)
- `CollectionResultContract.ElementOption -> CollectionResultContract.ReceiverResult` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24)
- `false -> true` (occurrence 19) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` ["all emitted collection contracts", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionOperationOf/verify/1/row/24)

<a id="/declarations/function/4973436f6c6c61746564536f7274"></a>

### `private pure IsCollatedSort`(name: `String`, arity: `Integer`): `Boolean`

Whether this call shape is the contextual linguistic sort overload.

**Rule:** `name == "sort" && arity == 2`

**Verified behaviors:**

- **only the collated sort form** _[verified]_ — listed examples checked
  - <a id="/functions/IsCollatedSort/verify/1/row/1"></a>`("sort", 2)` == true _[verified]_ — returned a value
  - <a id="/functions/IsCollatedSort/verify/1/row/2"></a>`("sort", 1)` == false _[verified]_ — returned a value
  - <a id="/functions/IsCollatedSort/verify/1/row/3"></a>`("map", 2)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/2), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/3)
- `== -> !=` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` ["only the collated sort form", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/IsCollatedSort/verify/1/row/2)

<a id="/declarations/function/417267756d656e74734f66"></a>

### `private pure ArgumentsOf`(kind: `String`, member: `String`): [ArgumentLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/417267756d656e744c6f6f6b7570)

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
| `"List"` | `"concat"` | `ArgumentLookup.Found([ArgumentContract.ListOfElement])` | ["every argument-taking member of every kind", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/9) |
| `"List"` | `"indexOf"` | `ArgumentLookup.Found([ArgumentContract.Element])` | ["every argument-taking member of every kind", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/10) |
| `"String"` | `"indexOf"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/11) |
| `"List"` | `"Range"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/12) |
| `"Integer"` | `"tryParse"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/13) |
| `"Decimal"` | `"tryParse"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/14) |
| `"String"` | `"contains"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/15) |
| `"String"` | `"startsWith"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/16) |
| `"String"` | `"endsWith"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/17) |
| `"String"` | `"slice"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/18) |
| `"String"` | `"replace"` | `ArgumentLookup.Found([ArgumentContract.Exact("String"), ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/19) |
| `"String"` | `"equalsIgnoringCase"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/20) |
| `"String"` | `"split"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/21) |
| `"String"` | `"take"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/22) |
| `"String"` | `"drop"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/23) |
| `"String"` | `"toLower"` | `ArgumentLookup.Found([ArgumentContract.Exact("Locale")])` | ["every argument-taking member of every kind", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/24) |
| `"String"` | `"toUpper"` | `ArgumentLookup.Found([ArgumentContract.Exact("Locale")])` | ["every argument-taking member of every kind", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/25) |
| `"List"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Element])` | ["every argument-taking member of every kind", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/26) |
| `"List"` | `"contains"` | `ArgumentLookup.Found([ArgumentContract.Element])` | ["every argument-taking member of every kind", row 27](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/27) |
| `"List"` | `"get"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 28](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/28) |
| `"List"` | `"set"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Element])` | ["every argument-taking member of every kind", row 29](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/29) |
| `"List"` | `"take"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 30](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/30) |
| `"List"` | `"drop"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 31](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/31) |
| `"List"` | `"join"` | `ArgumentLookup.Found([ArgumentContract.Exact("String")])` | ["every argument-taking member of every kind", row 32](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/32) |
| `"Set"` | `"contains"` | `ArgumentLookup.Found([ArgumentContract.Element])` | ["every argument-taking member of every kind", row 33](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/33) |
| `"Set"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Element])` | ["every argument-taking member of every kind", row 34](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/34) |
| `"Set"` | `"remove"` | `ArgumentLookup.Found([ArgumentContract.Element])` | ["every argument-taking member of every kind", row 35](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/35) |
| `"Set"` | `"union"` | `ArgumentLookup.Found([ArgumentContract.SetOfElement])` | ["every argument-taking member of every kind", row 36](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/36) |
| `"Set"` | `"intersect"` | `ArgumentLookup.Found([ArgumentContract.SetOfElement])` | ["every argument-taking member of every kind", row 37](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/37) |
| `"Set"` | `"except"` | `ArgumentLookup.Found([ArgumentContract.SetOfElement])` | ["every argument-taking member of every kind", row 38](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/38) |
| `"Set"` | `"isSubsetOf"` | `ArgumentLookup.Found([ArgumentContract.SetOfElement])` | ["every argument-taking member of every kind", row 39](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/39) |
| `"Map"` | `"containsKey"` | `ArgumentLookup.Found([ArgumentContract.MapKey])` | ["every argument-taking member of every kind", row 40](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/40) |
| `"Map"` | `"get"` | `ArgumentLookup.Found([ArgumentContract.MapKey])` | ["every argument-taking member of every kind", row 41](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/41) |
| `"Map"` | `"set"` | `ArgumentLookup.Found([ArgumentContract.MapKey, ArgumentContract.MapValue])` | ["every argument-taking member of every kind", row 42](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/42) |
| `"Map"` | `"remove"` | `ArgumentLookup.Found([ArgumentContract.MapKey])` | ["every argument-taking member of every kind", row 43](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/43) |
| `"Map"` | `"take"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 44](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/44) |
| `"Map"` | `"drop"` | `ArgumentLookup.Found([ArgumentContract.Exact("Integer")])` | ["every argument-taking member of every kind", row 45](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/45) |
| `"Instant"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Exact("Duration")])` | ["every argument-taking member of every kind", row 46](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/46) |
| `"LocalDateTime"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Exact("Duration")])` | ["every argument-taking member of every kind", row 47](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/47) |
| `"Time"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Exact("Duration")])` | ["every argument-taking member of every kind", row 48](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/48) |
| `"Duration"` | `"add"` | `ArgumentLookup.Found([ArgumentContract.Exact("Duration")])` | ["every argument-taking member of every kind", row 49](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/49) |
| `_` | `_` | `ArgumentLookup.Unknown` | ["every argument-taking member of every kind", row 50](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/50), ["every argument-taking member of every kind", row 51](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/51), ["every argument-taking member of every kind", row 52](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/52) |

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
  - <a id="/functions/ArgumentsOf/verify/1/row/9"></a>`(kind: "List", member: "concat")` == ArgumentLookup.Found([ArgumentContract.ListOfElement]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/10"></a>`(kind: "List", member: "indexOf")` == ArgumentLookup.Found([ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/11"></a>`(kind: "String", member: "indexOf")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/12"></a>`(kind: "List", member: "Range")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/13"></a>`(kind: "Integer", member: "tryParse")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/14"></a>`(kind: "Decimal", member: "tryParse")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/15"></a>`(kind: "String", member: "contains")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/16"></a>`(kind: "String", member: "startsWith")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/17"></a>`(kind: "String", member: "endsWith")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/18"></a>`(kind: "String", member: "slice")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/19"></a>`(kind: "String", member: "replace")` == ArgumentLookup.Found([ArgumentContract.Exact("String"), ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/20"></a>`(kind: "String", member: "equalsIgnoringCase")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/21"></a>`(kind: "String", member: "split")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/22"></a>`(kind: "String", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/23"></a>`(kind: "String", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/24"></a>`(kind: "String", member: "toLower")` == ArgumentLookup.Found([ArgumentContract.Exact("Locale")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/25"></a>`(kind: "String", member: "toUpper")` == ArgumentLookup.Found([ArgumentContract.Exact("Locale")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/26"></a>`(kind: "List", member: "add")` == ArgumentLookup.Found([ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/27"></a>`(kind: "List", member: "contains")` == ArgumentLookup.Found([ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/28"></a>`(kind: "List", member: "get")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/29"></a>`(kind: "List", member: "set")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/30"></a>`(kind: "List", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/31"></a>`(kind: "List", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/32"></a>`(kind: "List", member: "join")` == ArgumentLookup.Found([ArgumentContract.Exact("String")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/33"></a>`(kind: "Set", member: "contains")` == ArgumentLookup.Found([ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/34"></a>`(kind: "Set", member: "add")` == ArgumentLookup.Found([ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/35"></a>`(kind: "Set", member: "remove")` == ArgumentLookup.Found([ArgumentContract.Element]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/36"></a>`(kind: "Set", member: "union")` == ArgumentLookup.Found([ArgumentContract.SetOfElement]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/37"></a>`(kind: "Set", member: "intersect")` == ArgumentLookup.Found([ArgumentContract.SetOfElement]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/38"></a>`(kind: "Set", member: "except")` == ArgumentLookup.Found([ArgumentContract.SetOfElement]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/39"></a>`(kind: "Set", member: "isSubsetOf")` == ArgumentLookup.Found([ArgumentContract.SetOfElement]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/40"></a>`(kind: "Map", member: "containsKey")` == ArgumentLookup.Found([ArgumentContract.MapKey]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/41"></a>`(kind: "Map", member: "get")` == ArgumentLookup.Found([ArgumentContract.MapKey]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/42"></a>`(kind: "Map", member: "set")` == ArgumentLookup.Found([ArgumentContract.MapKey, ArgumentContract.MapValue]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/43"></a>`(kind: "Map", member: "remove")` == ArgumentLookup.Found([ArgumentContract.MapKey]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/44"></a>`(kind: "Map", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/45"></a>`(kind: "Map", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/46"></a>`(kind: "Instant", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/47"></a>`(kind: "LocalDateTime", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/48"></a>`(kind: "Time", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/49"></a>`(kind: "Duration", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")]) _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/50"></a>`(kind: "Map", member: "contains")` == ArgumentLookup.Unknown _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/51"></a>`(kind: "List", member: "map")` == ArgumentLookup.Unknown _[verified]_ — returned a value
  - <a id="/functions/ArgumentsOf/verify/1/row/52"></a>`(kind: "Bytes", member: "take")` == ArgumentLookup.Unknown _[verified]_ — returned a value

**Evidence:** 50 outcomes · 50 by rows · CC 50

**Mutation:** 18 changes · 18 caught by examples

- `(kind: String, member: String) -> (member: String, kind: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/10), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/11), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/12), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/13), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/14), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/15), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/16), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/17), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/18), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/19), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/2), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/20), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/21), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/22), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/23), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/24), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/25), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/26), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 27](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/27), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 28](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/28), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 29](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/29), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/3), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 30](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/30), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 31](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/31), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 32](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/32), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 33](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/33), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 34](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/34), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 35](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/35), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 36](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/36), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 37](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/37), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 38](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/38), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 39](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/39), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/4), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 40](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/40), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 41](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/41), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 42](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/42), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 43](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/43), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 44](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/44), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 45](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/45), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 46](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/46), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 47](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/47), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 48](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/48), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 49](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/49), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/5), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/6), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/7), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/8), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/9)
- `ArgumentContract.ListOfElement -> ArgumentContract.SetOfElement` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/9)
- `ArgumentContract.Element -> ArgumentContract.ListOfElement` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/10)
- `ArgumentContract.Element -> ArgumentContract.ListOfElement` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/26)
- `ArgumentContract.Element -> ArgumentContract.ListOfElement` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 27](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/27)
- `ArgumentContract.Element -> ArgumentContract.ListOfElement` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 29](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/29)
- `ArgumentContract.Element -> ArgumentContract.ListOfElement` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 33](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/33)
- `ArgumentContract.Element -> ArgumentContract.ListOfElement` (occurrence 6) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 34](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/34)
- `ArgumentContract.Element -> ArgumentContract.ListOfElement` (occurrence 7) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 35](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/35)
- `ArgumentContract.SetOfElement -> ArgumentContract.MapKey` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 36](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/36)
- `ArgumentContract.SetOfElement -> ArgumentContract.MapKey` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 37](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/37)
- `ArgumentContract.SetOfElement -> ArgumentContract.MapKey` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 38](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/38)
- `ArgumentContract.SetOfElement -> ArgumentContract.MapKey` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 39](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/39)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 40](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/40)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 41](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/41)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 42](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/42)
- `ArgumentContract.MapValue -> ArgumentContract.Element` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 42](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/42)
- `ArgumentContract.MapKey -> ArgumentContract.MapValue` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` ["every argument-taking member of every kind", row 43](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ArgumentsOf/verify/1/row/43)

<a id="/declarations/function/526573756c744f66"></a>

### `private pure ResultOf`(kind: `String`, member: `String`): [ResultLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/526573756c744c6f6f6b7570)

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
| `"List"` | `"indexOf"` | `ResultLookup.Found(ResultContract.IndexOption)` | ["every result the keyed rows state", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/9) |
| `"String"` | `"indexOf"` | `ResultLookup.Found(ResultContract.IndexOption)` | ["every result the keyed rows state", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/10) |
| `"String"` | `"contains"` | `ResultLookup.Found(ResultContract.Exact("Boolean"))` | ["every result the keyed rows state", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/11) |
| `"String"` | `"toLower"` | `ResultLookup.Found(ResultContract.Exact("String"))` | ["every result the keyed rows state", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/12) |
| `"String"` | `"toUpper"` | `ResultLookup.Found(ResultContract.Exact("String"))` | ["every result the keyed rows state", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/13) |
| `"List"` | `"contains"` | `ResultLookup.Found(ResultContract.Exact("Boolean"))` | ["every result the keyed rows state", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/14) |
| `"List"` | `"get"` | `ResultLookup.Found(ResultContract.OptionOfElement)` | ["every result the keyed rows state", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/15) |
| `"Set"` | `"contains"` | `ResultLookup.Found(ResultContract.Exact("Boolean"))` | ["every result the keyed rows state", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/16) |
| `"Set"` | `"add"` | `ResultLookup.Found(ResultContract.ReceiverResult)` | ["every result the keyed rows state", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/17) |
| `"Set"` | `"remove"` | `ResultLookup.Found(ResultContract.ReceiverResult)` | ["every result the keyed rows state", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/18) |
| `"Set"` | `"union"` | `ResultLookup.Found(ResultContract.ReceiverResult)` | ["every result the keyed rows state", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/19) |
| `"Set"` | `"intersect"` | `ResultLookup.Found(ResultContract.ReceiverResult)` | ["every result the keyed rows state", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/20) |
| `"Set"` | `"except"` | `ResultLookup.Found(ResultContract.ReceiverResult)` | ["every result the keyed rows state", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/21) |
| `"Set"` | `"isSubsetOf"` | `ResultLookup.Found(ResultContract.Exact("Boolean"))` | ["every result the keyed rows state", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/22) |
| `"Map"` | `"containsKey"` | `ResultLookup.Found(ResultContract.Exact("Boolean"))` | ["every result the keyed rows state", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/23) |
| `"Map"` | `"get"` | `ResultLookup.Found(ResultContract.OptionOfMapValue)` | ["every result the keyed rows state", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/24) |
| `"Instant"` | `"add"` | `ResultLookup.Found(ResultContract.Exact("Instant"))` | ["every result the keyed rows state", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/25) |
| `"LocalDateTime"` | `"add"` | `ResultLookup.Found(ResultContract.Exact("LocalDateTime"))` | ["every result the keyed rows state", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/26) |
| `"Time"` | `"add"` | `ResultLookup.Found(ResultContract.Exact("Time"))` | ["every result the keyed rows state", row 27](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/27) |
| `"Duration"` | `"add"` | `ResultLookup.Found(ResultContract.Exact("Duration"))` | ["every result the keyed rows state", row 28](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/28) |
| `_` | `_` | `ResultLookup.Unknown` | ["every result the keyed rows state", row 29](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/29), ["every result the keyed rows state", row 30](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/30) |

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
  - <a id="/functions/ResultOf/verify/1/row/9"></a>`(kind: "List", member: "indexOf")` == ResultLookup.Found(ResultContract.IndexOption) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/10"></a>`(kind: "String", member: "indexOf")` == ResultLookup.Found(ResultContract.IndexOption) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/11"></a>`(kind: "String", member: "contains")` == ResultLookup.Found(ResultContract.Exact("Boolean")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/12"></a>`(kind: "String", member: "toLower")` == ResultLookup.Found(ResultContract.Exact("String")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/13"></a>`(kind: "String", member: "toUpper")` == ResultLookup.Found(ResultContract.Exact("String")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/14"></a>`(kind: "List", member: "contains")` == ResultLookup.Found(ResultContract.Exact("Boolean")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/15"></a>`(kind: "List", member: "get")` == ResultLookup.Found(ResultContract.OptionOfElement) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/16"></a>`(kind: "Set", member: "contains")` == ResultLookup.Found(ResultContract.Exact("Boolean")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/17"></a>`(kind: "Set", member: "add")` == ResultLookup.Found(ResultContract.ReceiverResult) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/18"></a>`(kind: "Set", member: "remove")` == ResultLookup.Found(ResultContract.ReceiverResult) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/19"></a>`(kind: "Set", member: "union")` == ResultLookup.Found(ResultContract.ReceiverResult) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/20"></a>`(kind: "Set", member: "intersect")` == ResultLookup.Found(ResultContract.ReceiverResult) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/21"></a>`(kind: "Set", member: "except")` == ResultLookup.Found(ResultContract.ReceiverResult) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/22"></a>`(kind: "Set", member: "isSubsetOf")` == ResultLookup.Found(ResultContract.Exact("Boolean")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/23"></a>`(kind: "Map", member: "containsKey")` == ResultLookup.Found(ResultContract.Exact("Boolean")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/24"></a>`(kind: "Map", member: "get")` == ResultLookup.Found(ResultContract.OptionOfMapValue) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/25"></a>`(kind: "Instant", member: "add")` == ResultLookup.Found(ResultContract.Exact("Instant")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/26"></a>`(kind: "LocalDateTime", member: "add")` == ResultLookup.Found(ResultContract.Exact("LocalDateTime")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/27"></a>`(kind: "Time", member: "add")` == ResultLookup.Found(ResultContract.Exact("Time")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/28"></a>`(kind: "Duration", member: "add")` == ResultLookup.Found(ResultContract.Exact("Duration")) _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/29"></a>`(kind: "Map", member: "contains")` == ResultLookup.Unknown _[verified]_ — returned a value
  - <a id="/functions/ResultOf/verify/1/row/30"></a>`(kind: "String", member: "get")` == ResultLookup.Unknown _[verified]_ — returned a value

**Evidence:** 29 outcomes · 29 by rows · CC 29

**Mutation:** 10 changes · 10 caught by examples

- `(kind: String, member: String) -> (member: String, kind: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/10), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/11), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/12), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/13), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/14), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/15), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/16), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/17), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/18), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/19), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/2), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/20), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/21), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/22), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/23), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/24), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/25), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/26), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 27](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/27), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 28](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/28), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/3), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/4), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/5), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/6), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/7), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/8), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/9)
- `ResultContract.IndexOption -> ResultContract.OptionOfElement` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/9)
- `ResultContract.IndexOption -> ResultContract.OptionOfElement` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/10)
- `ResultContract.OptionOfElement -> ResultContract.OptionOfMapValue` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/15)
- `ResultContract.ReceiverResult -> ResultContract.IndexOption` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/17)
- `ResultContract.ReceiverResult -> ResultContract.IndexOption` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/18)
- `ResultContract.ReceiverResult -> ResultContract.IndexOption` (occurrence 3) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/19)
- `ResultContract.ReceiverResult -> ResultContract.IndexOption` (occurrence 4) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/20)
- `ResultContract.ReceiverResult -> ResultContract.IndexOption` (occurrence 5) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/21)
- `ResultContract.OptionOfMapValue -> ResultContract.ListOfNestedElement` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` ["every result the keyed rows state", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/ResultOf/verify/1/row/24)

<a id="/declarations/function/486f73745370656c6c696e67"></a>

### `private pure HostSpelling`(name: `String`, comparison: `String`, arguments: `Integer`, onString: `Boolean`): [HostSpellingLookup](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/486f73745370656c6c696e674c6f6f6b7570)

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
| `"First"` | `_` | `_` | `_` | `HostSpellingLookup.Found("FirstOrNone")` | ["every host spelling", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/4) |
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
  - <a id="/functions/HostSpelling/verify/1/row/4"></a>`(name: "First", comparison: "", arguments: 0, onString: false)` == HostSpellingLookup.Found("FirstOrNone") _[verified]_ — returned a value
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

**Mutation:** 4 changes · 4 caught by examples

- `(name: String, comparison: String) -> (comparison: String, name: String)` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/1), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 10](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/10), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 11](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/11), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 12](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/12), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 13](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/13), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 14](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/14), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 15](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/15), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/16), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/17), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/18), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 19](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/19), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/2), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 20](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/20), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/21), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 22](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/22), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 23](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/23), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/3), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/4), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/5), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 6](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/6), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 7](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/7), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 8](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/8), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 9](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/9)
- `HostSpellingLookup.NoTrulicMember -> HostSpellingLookup.Unknown` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 16](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/16), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 17](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/17), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 18](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/18)
- `HostSpellingLookup.NoTrulicMember -> HostSpellingLookup.Unknown` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 21](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/21)
- `HostSpellingLookup.Unknown -> HostSpellingLookup.NoTrulicMember` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 24](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/24), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 25](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/25), `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` ["every host spelling", row 26](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/HostSpelling/verify/1/row/26)

<a id="/declarations/function/436f6c6c656374696f6e4d75746174696f6e"></a>

### `private pure CollectionMutation`(member: `String`): Option\<[MutationContract](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/declarations/union/4d75746174696f6e436f6e7472616374)\>

**Rule:** cases of `member`

| case | result | shown by |
|---|---|---|
| `"concat"` | `Some(MutationContract.ReplaceWithReceiver)` | ["omit a list or its first item", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionMutation/verify/1/row/1) |
| `"groupBy"` | `Some(MutationContract.DropFirst)` | ["omit a list or its first item", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionMutation/verify/1/row/2) |
| `"zip"` | `Some(MutationContract.DropFirst)` | ["omit a list or its first item", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionMutation/verify/1/row/3) |
| `_` | `None` | ["omit a list or its first item", row 4](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionMutation/verify/1/row/4), ["omit a list or its first item", row 5](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionMutation/verify/1/row/5) |

**Verified behaviors:**

- **omit a list or its first item** _[verified]_ — listed examples checked
  - <a id="/functions/CollectionMutation/verify/1/row/1"></a>`"concat"` == Some(MutationContract.ReplaceWithReceiver) _[verified]_ — returned a value
  - <a id="/functions/CollectionMutation/verify/1/row/2"></a>`"groupBy"` == Some(MutationContract.DropFirst) _[verified]_ — returned a value
  - <a id="/functions/CollectionMutation/verify/1/row/3"></a>`"zip"` == Some(MutationContract.DropFirst) _[verified]_ — returned a value
  - <a id="/functions/CollectionMutation/verify/1/row/4"></a>`"Entries"` == None — inferred: `None: Option<MutationContract>` _[verified]_ — returned a value
  - <a id="/functions/CollectionMutation/verify/1/row/5"></a>`"Length"` == None — inferred: `None: Option<MutationContract>` _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 3 changes · 3 caught by examples

- `MutationContract.ReplaceWithReceiver -> MutationContract.ReverseResult` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionMutation` ["omit a list or its first item", row 1](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionMutation/verify/1/row/1)
- `MutationContract.DropFirst -> MutationContract.ReplaceWithEquality` (occurrence 1) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionMutation` ["omit a list or its first item", row 2](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionMutation/verify/1/row/2)
- `MutationContract.DropFirst -> MutationContract.ReplaceWithEquality` (occurrence 2) caught by `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionMutation` ["omit a list or its first item", row 3](Trulic.Compiler.Analysis.IntrinsicCallPolicy.md#/functions/CollectionMutation/verify/1/row/3)

## Verification work

- `Trulic.Compiler.Analysis.IntrinsicCallPolicy.Lookup` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionOperationOf` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.IntrinsicCallPolicy.IsCollatedSort` arguments · routine check · reached the input budget. Distinct inputs 11 of 11, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 3, Boundary 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ArgumentsOf` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.IntrinsicCallPolicy.ResultOf` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.IntrinsicCallPolicy.HostSpelling` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.IntrinsicCallPolicy.CollectionMutation` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Boundary 5, Draw 7. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 7, failures 0, unresolved 7.
- Inputs from the budget 73. Evaluator calls 73, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 151 outcomes · 151 by rows · CC 152

**Mutation:** 186 changes · 186 caught by examples

## Trust

No trust entries.

