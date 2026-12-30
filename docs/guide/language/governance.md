# Data governance: which values can appear on a public badge?

A member gives the shop a name. The badge must say “Member” even when
the directory knows the name. Use a made-up name to test the rule.

```trulic emit
module Shop.Badges

tag PII propagates

tag Public

shape Badge {
    @Public
    Label: String
}

pure DisplayName(_name: @PII String): @Public String {
    return "Member"

    verify "hide the name" { ("Ada") == "Member" }
}

pure MakeBadge(name: @PII String): Badge {
    return Badge { Label: DisplayName(name) }

    verify "only the public label leaves the directory" { ("Ada") is { Label: "Member" } }
}
```

## Follow the value

`tag PII propagates` declares a tag for personally identifiable information.
`@PII` marks each name parameter. The tag follows the value through a
local name, a text operation or a call that returns that data.
Removing spaces from a name still leaves a name.

`@Public` on the return of `DisplayName` declares a contract. Trulic checks
every return path for propagating tags that the contract omits. The literal
`"Member"` carries no such tag. The function can accept a private input
because its result is independent of that input.

## Try two leaks

Run `trulic compile` after each edit. Undo each edit before the next one.

1. In `MakeBadge`, replace `DisplayName(name)` with `name.Trim`.
   The compiler warns that `@PII` reaches `Label` (`TRULIC2023`). The
   example also fails because the badge says “Ada”. By default the warning
   alone would let the build pass.
2. In `DisplayName`, replace `return "Member"` with `return _name.Trim`.
   The compiler rejects the return itself (`TRULIC2046`). A declaration
   of `@Public` cannot remove `@PII` from a value.

Check other destinations too. A `with` update, an event payload or a
rejection can copy private data into a field that lacks the tag.
Give a field `@PII` only if it may hold that data.

## Decide what the host must guarantee

If a public value must depend on private data, agree on the transformation
with the policy owner. An `extern` declaration such as
`extern Redact(input: @PII String): @Public String` puts that decision in
the host. Trulic trusts the declared result. Test the actual transformation
in the host, including cases where it cannot produce a safe value.
See `trulic guide stdlib` for the boundary.

Find “Ada” in `docs/generated/Shop.Badges.md`. Change the tag declaration
to `tag PII propagates redacts` and compile again. The page now hides
the name in both examples. The host can still read the data.
Review comments and examples before publication.
See `trulic guide tags` for protection of a whole rule.
