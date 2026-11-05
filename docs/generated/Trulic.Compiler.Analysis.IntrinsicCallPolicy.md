# Module: Trulic.Compiler.Analysis.IntrinsicCallPolicy

## Rationale

> One policy owns each intrinsic member's receiver shape, argument roles,
> result shape, call form, equality requirement, and collection-lambda binding.
> The C# seam translates these domain rows to TypeRef operations and diagnostics.
> The compiler uses the checked-in bootstrap snapshot from ADR-0018.

## Unions

### `ReceiverContract`

`StringListReceiver` is a `List` whose element is a `String`, or an alias
over one.

- **`Exact`(TypeName: String)**
- **`ListReceiver`**
- **`StringListReceiver`**
- **`NestedListReceiver`**
- **`MapReceiver`**

### `ArgumentContract`

- **`Exact`(TypeName: String)**
- **`MapKey`**
- **`MapValue`**
- **`Element`**

### `ResultContract`

- **`Exact`(TypeName: String)**
- **`ReceiverResult`**
- **`OptionOfElement`**
- **`OptionOfMapValue`**
- **`ListOfNestedElement`**

### `MutationContract`

- **`ReplaceMember`(Name: String)**
- **`ReplaceWithReceiver`**
- **`ReplaceWithHead`**
- **`ReverseResult`**

### `SignatureLookup`

- **`Found`(Value: IntrinsicSignature)**
- **`Unknown`**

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

### `CallbackContract`

- **`NoCallback`**
- **`Element`(ArgumentIndex: Integer)**
- **`Fold`(SeedIndex: Integer, ArgumentIndex: Integer)**
- **`Reduce`(ArgumentIndex: Integer)**

### `CollectionResultContract`

A result contract of a collection operation. `WalkResult` is the
receiver's own type for a `List` or a `String`, and a `List` of its entries
for a `Map`.

- **`ReceiverResult`**
- **`WalkResult`**
- **`LambdaList`(ArgumentIndex: Integer)**
- **`StringList`**
- **`MapKeys`**
- **`MapValues`**
- **`FoldSeed`(ArgumentIndex: Integer)**
- **`ReduceElement`**
- **`BooleanResult`**
- **`IntegerResult`**
- **`NumericSelector`(ArgumentIndex: Integer)**
- **`ElementOption`**

### `CollectionOperationLookup`

- **`Found`(Value: CollectionOperationContract)**
- **`Unknown`**

### `ArgumentLookup`

- **`Found`(Value: List<ArgumentContract>)**
- **`Unknown`**

### `ResultLookup`

- **`Found`(Value: ResultContract)**
- **`Unknown`**

### `HostSpellingLookup`

- **`Found`(Member: String)**
- **`Unknown`**

## Shapes

### `IntrinsicSignature`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Receiver` | `ReceiverContract` | — | — |
| `Arguments` | `List<ArgumentContract>` | — | — |
| `Returns` | `ResultContract` | — | — |
| `AllowsProperty` | `Boolean` | — | — |
| `RequiresDeclaredEquality` | `Boolean` | — | — |
| `Mutation` | `MutationContract` | — | — |

### `CollectionOperationContract`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Receiver` | `CollectionReceiverContract` | — | — |
| `Arity` | `Integer` | — | — |
| `Callback` | `CallbackContract` | — | — |
| `Returns` | `CollectionResultContract` | — | — |
| `AllowsProperty` | `Boolean` | — | — |

## Functions

### `pure Lookup(name: String): SignatureLookup`

**Evidence:** 13 outcomes · 13 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 13

**Mutation:** 22 variants · 22 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **all intrinsic contracts** _[verified]_
  - `"startsWith"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("endsWith") })
  - `"endsWith"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("startsWith") })
  - `"slice"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })
  - `"Trim"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [], Returns: ResultContract.Exact("String"), AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })
  - `"replace"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String"), ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })
  - `"join"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.StringListReceiver, Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseResult })
  - `"Last"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithHead })
  - `"Head"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("Last") })
  - `"FirstOrNone"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("Last") })
  - `"Distinct"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.ReceiverResult, AllowsProperty: true, RequiresDeclaredEquality: true, Mutation: MutationContract.ReplaceWithReceiver })
  - `"Flatten"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NestedListReceiver, Arguments: [], Returns: ResultContract.ListOfNestedElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseResult })
  - `"remove"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.MapReceiver, Arguments: [ArgumentContract.MapKey], Returns: ResultContract.ReceiverResult, AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })
  - `"sort"` == SignatureLookup.Unknown

### `pure CollectionOperationOf(name: String): CollectionOperationLookup`

**Evidence:** 25 outcomes · 25 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 25

**Mutation:** 62 variants · 62 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **all emitted collection contracts** _[verified]_
  - `"add"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false })
  - `"set"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 2, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: false })
  - `"filter"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false })
  - `"sort"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.WalkResult, AllowsProperty: false })
  - `"take"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false })
  - `"drop"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.WalkResult, AllowsProperty: false })
  - `"Reverse"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrStringReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true })
  - `"Distinct"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.ReceiverResult, AllowsProperty: true })
  - `"map"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.LambdaList(0), AllowsProperty: false })
  - `"split"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.StringReceiver, Arity: 1, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.StringList, AllowsProperty: false })
  - `"Keys"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapKeys, AllowsProperty: true })
  - `"Values"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.MapReceiver, Arity: 0, Callback: CallbackContract.NoCallback, Returns: CollectionResultContract.MapValues, AllowsProperty: true })
  - `"fold"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 2, Callback: CallbackContract.Fold { SeedIndex: 0, ArgumentIndex: 1 }, Returns: CollectionResultContract.FoldSeed(0), AllowsProperty: false })
  - `"reduce"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Reduce(0), Returns: CollectionResultContract.ReduceElement, AllowsProperty: false })
  - `"any"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })
  - `"exists"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })
  - `"some"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })
  - `"all"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })
  - `"forall"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })
  - `"every"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.BooleanResult, AllowsProperty: false })
  - `"sum"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.NumericSelector(0), AllowsProperty: false })
  - `"count"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.SequenceReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.IntegerResult, AllowsProperty: false })
  - `"min"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false })
  - `"max"` == CollectionOperationLookup.Found(CollectionOperationContract { Receiver: CollectionReceiverContract.ListOrMapReceiver, Arity: 1, Callback: CallbackContract.Element(0), Returns: CollectionResultContract.ElementOption, AllowsProperty: false })
  - `"Last"` == CollectionOperationLookup.Unknown

### `pure IsCollatedSort(name: String, arity: Integer): Boolean`

Whether this call shape is the contextual linguistic sort overload.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **only the collated sort form** _[verified]_
  - `("sort", 2)` == true
  - `("sort", 1)` == false
  - `("map", 2)` == false

### `pure ArgumentsOf(kind: String, member: String): ArgumentLookup`

The argument types an intrinsic takes, keyed by the receiver kind and the
member: every member that takes an argument and no callback. A member a
kind does not carry, or one whose argument is a callback, is Unknown.

**Evidence:** 29 outcomes · 29 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 29

**Mutation:** 9 variants · 9 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **every argument-taking member of every kind** _[verified]_
  - `(kind: "String", member: "contains")` == ArgumentLookup.Found([ArgumentContract.Exact("String")])
  - `(kind: "String", member: "startsWith")` == ArgumentLookup.Found([ArgumentContract.Exact("String")])
  - `(kind: "String", member: "endsWith")` == ArgumentLookup.Found([ArgumentContract.Exact("String")])
  - `(kind: "String", member: "slice")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")])
  - `(kind: "String", member: "replace")` == ArgumentLookup.Found([ArgumentContract.Exact("String"), ArgumentContract.Exact("String")])
  - `(kind: "String", member: "equalsIgnoringCase")` == ArgumentLookup.Found([ArgumentContract.Exact("String")])
  - `(kind: "String", member: "split")` == ArgumentLookup.Found([ArgumentContract.Exact("String")])
  - `(kind: "String", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")])
  - `(kind: "String", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")])
  - `(kind: "String", member: "toLower")` == ArgumentLookup.Found([ArgumentContract.Exact("Locale")])
  - `(kind: "String", member: "toUpper")` == ArgumentLookup.Found([ArgumentContract.Exact("Locale")])
  - `(kind: "List", member: "add")` == ArgumentLookup.Found([ArgumentContract.Element])
  - `(kind: "List", member: "contains")` == ArgumentLookup.Found([ArgumentContract.Element])
  - `(kind: "List", member: "get")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")])
  - `(kind: "List", member: "set")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer"), ArgumentContract.Element])
  - `(kind: "List", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")])
  - `(kind: "List", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")])
  - `(kind: "List", member: "join")` == ArgumentLookup.Found([ArgumentContract.Exact("String")])
  - `(kind: "Map", member: "containsKey")` == ArgumentLookup.Found([ArgumentContract.MapKey])
  - `(kind: "Map", member: "get")` == ArgumentLookup.Found([ArgumentContract.MapKey])
  - `(kind: "Map", member: "set")` == ArgumentLookup.Found([ArgumentContract.MapKey, ArgumentContract.MapValue])
  - `(kind: "Map", member: "remove")` == ArgumentLookup.Found([ArgumentContract.MapKey])
  - `(kind: "Map", member: "take")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")])
  - `(kind: "Map", member: "drop")` == ArgumentLookup.Found([ArgumentContract.Exact("Integer")])
  - `(kind: "Instant", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")])
  - `(kind: "LocalDateTime", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")])
  - `(kind: "Time", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")])
  - `(kind: "Duration", member: "add")` == ArgumentLookup.Found([ArgumentContract.Exact("Duration")])
  - `(kind: "Map", member: "contains")` == ArgumentLookup.Unknown
  - `(kind: "List", member: "map")` == ArgumentLookup.Unknown
  - `(kind: "Bytes", member: "take")` == ArgumentLookup.Unknown

### `pure ResultOf(kind: String, member: String): ResultLookup`

The result of an intrinsic that takes an argument and no callback, keyed
by the receiver kind and the member, where no named signature and no
collection operation states one. A member a kind does not carry is Unknown.

**Evidence:** 13 outcomes · 13 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 13

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **every result the keyed rows state** _[verified]_
  - `(kind: "String", member: "contains")` == ResultLookup.Found(ResultContract.Exact("Boolean"))
  - `(kind: "String", member: "equalsIgnoringCase")` == ResultLookup.Found(ResultContract.Exact("Boolean"))
  - `(kind: "String", member: "toLower")` == ResultLookup.Found(ResultContract.Exact("String"))
  - `(kind: "String", member: "toUpper")` == ResultLookup.Found(ResultContract.Exact("String"))
  - `(kind: "List", member: "contains")` == ResultLookup.Found(ResultContract.Exact("Boolean"))
  - `(kind: "List", member: "get")` == ResultLookup.Found(ResultContract.OptionOfElement)
  - `(kind: "Map", member: "containsKey")` == ResultLookup.Found(ResultContract.Exact("Boolean"))
  - `(kind: "Map", member: "get")` == ResultLookup.Found(ResultContract.OptionOfMapValue)
  - `(kind: "Instant", member: "add")` == ResultLookup.Found(ResultContract.Exact("Instant"))
  - `(kind: "LocalDateTime", member: "add")` == ResultLookup.Found(ResultContract.Exact("LocalDateTime"))
  - `(kind: "Time", member: "add")` == ResultLookup.Found(ResultContract.Exact("Time"))
  - `(kind: "Duration", member: "add")` == ResultLookup.Found(ResultContract.Exact("Duration"))
  - `(kind: "Map", member: "contains")` == ResultLookup.Unknown
  - `(kind: "String", member: "get")` == ResultLookup.Unknown

### `pure HostSpelling(name: String, comparison: String): HostSpellingLookup`

The Trulic member that does the job of a .NET or LINQ member call, so an
unknown member call names it: edit distance never bridges `Select` to
`map`. `comparison` is the `StringComparison` value the call passes, or
empty when it passes none.

**Evidence:** 18 outcomes · 18 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 18

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **every host spelling** _[verified]_
  - `(name: "Select", comparison: "")` == HostSpellingLookup.Found("map")
  - `(name: "Where", comparison: "")` == HostSpellingLookup.Found("filter")
  - `(name: "Aggregate", comparison: "")` == HostSpellingLookup.Found("fold")
  - `(name: "First", comparison: "")` == HostSpellingLookup.Found("Head")
  - `(name: "FirstOrDefault", comparison: "")` == HostSpellingLookup.Found("FirstOrNone")
  - `(name: "OrderBy", comparison: "")` == HostSpellingLookup.Found("sort")
  - `(name: "Count", comparison: "")` == HostSpellingLookup.Found("Length")
  - `(name: "Append", comparison: "")` == HostSpellingLookup.Found("add")
  - `(name: "Sum", comparison: "")` == HostSpellingLookup.Found("sum")
  - `(name: "Min", comparison: "")` == HostSpellingLookup.Found("min")
  - `(name: "MinBy", comparison: "")` == HostSpellingLookup.Found("min")
  - `(name: "Max", comparison: "")` == HostSpellingLookup.Found("max")
  - `(name: "MaxBy", comparison: "")` == HostSpellingLookup.Found("max")
  - `(name: "Replace", comparison: "Ordinal")` == HostSpellingLookup.Found("replace")
  - `(name: "Join", comparison: "")` == HostSpellingLookup.Found("join")
  - `(name: "EqualsIgnoreCase", comparison: "")` == HostSpellingLookup.Found("equalsIgnoringCase")
  - `(name: "Equals", comparison: "OrdinalIgnoreCase")` == HostSpellingLookup.Found("equalsIgnoringCase")
  - `(name: "Equals", comparison: "Ordinal")` == HostSpellingLookup.Unknown
  - `(name: "Equals", comparison: "")` == HostSpellingLookup.Unknown
  - `(name: "Distinct", comparison: "")` == HostSpellingLookup.Unknown

## Module evidence

**Evidence:** 98 outcomes · 98 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 99

**Mutation:** 100 variants · 100 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 98 outcomes · 98 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 99; mutation: 100 variants · 100 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

