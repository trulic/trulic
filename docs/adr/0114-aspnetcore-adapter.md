---
status: accepted
date: 2026-12-26
---

# ADR-0114. Bind ASP.NET Core requests in a package of its own

ASP.NET Core reads a generated type with its JSON converter. The converter stops at the first error, and the client gets a 400 response without a path or a code.
A host had to read the raw body, call the generated parser and write the response in each endpoint.

`Trulic.AspNetCore` does this for Minimal APIs, MVC controllers and Razor Pages. `Trulic.Runtime` and the generated C# stay free of a web framework, because the same rules also run in workers and tools.

- **An endpoint takes `Parsed<T>`.** ASP.NET Core gives a parameter control over its own binding only through a member of its type, and a generated type has no such member. The wrapper also shows in the signature that the value passed the parser. MVC has a public hook for each type, so an action takes the generated type itself.
- **The endpoint does not run after an error.** All parameters report their errors in one response. A handler cannot forget a check of `IsSuccess`.
- **A request can only create.** The package has no option that restores a value. A saved state in a request would skip the transitions, and [restoration](../guide/integration/README.md#restoring-persisted-values-with-domainrestorer) belongs to the code that reads the store.
- **Codes by default.** The code is the contract that [`openapi.json`](0110-parse-errors-in-openapi.md) describes. A message can change, and can hold text of the rules that a client must not see. One option selects the messages.
- **One set of names.** A form, a query string and an error use the same path, such as `items[0].quantity`. A page can then put an error beside its field.
- **The names of a form and a query string ignore case, as ASP.NET Core does.** The names of a JSON body do not, because the generated parser reads them.
- **The runtime finds the parser.** It already does so for `Input<T>`. A new interface on the generated types would need a second target framework for the runtime.

## Alternatives

Generated binders in the domain library make each worker depend on ASP.NET Core.
An endpoint filter runs after ASP.NET Core has bound the parameters. It can answer for an error, but it cannot give the handler a parsed value of the right type.
A source generator for endpoints would write what one generic type does.

## Limits

The OpenAPI document of ASP.NET Core does not show the fields of a generated type, which has a JSON converter of its own. It does not list a `Parsed<T>` from the route or the query string, because it does not know where the parameter comes from.
A `Parsed<T>` takes no binding attribute, so its name in the request is the name of the parameter.
An endpoint reads its body once, for one parameter.
Reopen this decision if ASP.NET Core can bind a type that it does not own in a Minimal API. The wrapper is then not necessary.
