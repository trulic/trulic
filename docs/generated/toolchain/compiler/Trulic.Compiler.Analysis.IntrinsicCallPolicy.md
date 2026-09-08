# Module: Trulic.Compiler.Analysis.IntrinsicCallPolicy

## Rationale

> One policy owns each intrinsic member's receiver shape, argument roles,
> result shape, call form, equality requirement, and collection-lambda binding.
> The C# seam translates these domain rows to TypeRef operations and diagnostics.
> The compiler uses the checked-in bootstrap snapshot from ADR-0018.

## Unions

### `ReceiverContract`

- **`Exact`(TypeName: String)**
- **`ListReceiver`**
- **`NestedListReceiver`**
- **`MapReceiver`**

### `ArgumentContract`

- **`Exact`(TypeName: String)**
- **`MapKey`**

### `ResultContract`

- **`Exact`(TypeName: String)**
- **`ReceiverResult`**
- **`OptionOfElement`**
- **`ListOfNestedElement`**

### `MutationContract`

- **`ReplaceMember`(Name: String)**
- **`ReplaceWithReceiver`**
- **`ReplaceWithHead`**
- **`ReverseResult`**

### `SignatureLookup`

- **`Found`(Value: IntrinsicSignature)**
- **`Unknown`**

### `CollectionResultContract`

- **`SameList`**
- **`LambdaList`**
- **`StringList`**
- **`MapKeys`**
- **`MapValues`**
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

## Functions

### `pure Lookup(name: String): SignatureLookup`

**Verified behaviors:**

- **all intrinsic contracts** _[verified]_
  - `"startsWith"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("endsWith") })
  - `"endsWith"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("String")], Returns: ResultContract.Exact("Boolean"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceMember("startsWith") })
  - `"slice"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.Exact("String"), Arguments: [ArgumentContract.Exact("Integer"), ArgumentContract.Exact("Integer")], Returns: ResultContract.Exact("String"), AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })
  - `"last"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.OptionOfElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithHead })
  - `"distinct"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.ListReceiver, Arguments: [], Returns: ResultContract.ReceiverResult, AllowsProperty: false, RequiresDeclaredEquality: true, Mutation: MutationContract.ReplaceWithReceiver })
  - `"flatten"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.NestedListReceiver, Arguments: [], Returns: ResultContract.ListOfNestedElement, AllowsProperty: true, RequiresDeclaredEquality: false, Mutation: MutationContract.ReverseResult })
  - `"remove"` == SignatureLookup.Found(IntrinsicSignature { Receiver: ReceiverContract.MapReceiver, Arguments: [ArgumentContract.MapKey], Returns: ResultContract.ReceiverResult, AllowsProperty: false, RequiresDeclaredEquality: false, Mutation: MutationContract.ReplaceWithReceiver })
  - `"sort"` == SignatureLookup.Unknown

### `pure BindsElementLambda(name: String): Boolean`

**Verified behaviors:**

- **collection lambda bindings** _[verified]_
  - `"map"` == true
  - `"filter"` == true
  - `"sort"` == true
  - `"any"` == true
  - `"exists"` == true
  - `"some"` == true
  - `"all"` == true
  - `"forall"` == true
  - `"every"` == true
  - `"fold"` == false
  - `"slice"` == false

### `pure CollectionResultOf(name: String): CollectionResultContract`

**Verified behaviors:**

- **collection result contracts** _[verified]_
  - `"add"` == CollectionResultContract.SameList
  - `"set"` == CollectionResultContract.SameList
  - `"filter"` == CollectionResultContract.SameList
  - `"sort"` == CollectionResultContract.SameList
  - `"take"` == CollectionResultContract.SameList
  - `"drop"` == CollectionResultContract.SameList
  - `"reverse"` == CollectionResultContract.SameList
  - `"distinct"` == CollectionResultContract.SameList
  - `"map"` == CollectionResultContract.LambdaList
  - `"split"` == CollectionResultContract.StringList
  - `"keys"` == CollectionResultContract.MapKeys
  - `"values"` == CollectionResultContract.MapValues
  - `"last"` == CollectionResultContract.Unknown

