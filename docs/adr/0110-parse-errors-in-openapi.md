---
status: accepted
date: 2026-12-26
---

# ADR-0110. Describe the errors of a parser in an OpenAPI file of its own

A generated parser reports each error with a path and a [stable code](../parse-codes.md), and a host returns them as a validation problem.
The type decides every path and code, but the client of the API had to learn them from failures. OpenAPI tools know the shape of a validation problem and nothing of its content.

The documentation format `"openapi"` writes `openapi.json`: one response for each type that a host can parse, and its schema.

- **Only components.** Trulic does not know a route or a status code. The document of the API refers to the response of the type that the endpoint reads.
- **Codes, not messages.** The code is the contract. A message is English text that can change.
- **Closed.** The schema refuses a path or a code that the parser cannot give, and it lists only errors that the parser has a branch for. A client that covers the list misses none. Types that hold each other are less exact: one pattern covers every path below the place where the type leads back, with each code found there. Their paths have no end, and a list to a fixed depth grows with the factorial of the number of types.
- **No protected value.** A path below a protected map ends at the map, as it does in the runtime. The parser of a referenced project knows only its own part of a path, so its tags leave the keys above it.
- **Nothing from a failed build.** The build can lack a module, and an OpenAPI document has no place that says so.

## Alternatives

The same data in `docs.json` reaches no OpenAPI tool, and makes the file larger for each reader that needs something else.
A schema that lists the usual paths and allows any other is easier to keep true, but a client cannot rely on it.
A format that is on by default adds a file to each project that has no HTTP boundary.

## Limits

A host that returns messages, renames a path or adds errors of its own does not match the schema.
The host answers for JSON that it cannot read at all, because the parser does not see that input.
A generic type has no response. Its paths and codes follow from its arguments, and OpenAPI has no generic schema.
Reopen this decision if a host needs another description language, or if the message becomes part of the contract.
