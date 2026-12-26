# Tag Governance

The signatures show which functions declare a tag on a parameter or return. The guide also hides results that depend on protected inputs. It always hides values with `@Secret`.

## @PII

**Declared in:**
- `Shop.Orders` — redacts — Personal data. Error messages and generated docs do not show it.

**Applied to:**
- `Shop.Orders` — field `Customer` (`Email`)

**Signatures with this propagating tag:** _none_

