using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>The <c>openapi</c> documentation format (#352): one OpenAPI response for each type that a host can parse.
/// <c>OpenApiParseErrorE2ETests</c> compares its schemas with the generated parsers.</summary>
public sealed class DocsOpenApiTests : IDisposable
{
    private readonly string _root = CliCommandHarness.MakeRoot(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Generated => Path.Combine(_root, "docs", "generated", "openapi.json");

    private void Compile(int exit)
    {
        var (actual, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--no-explore");
        Assert.True(exit == actual, output);
    }

    private const string Shop = """
        module Shop

        type Quantity: Integer
          check value > 0 rejects OutOfRange

          verify "a quantity is positive" {
            (0) rejects Quantity.OutOfRange
            (1) == 1
          }

        shape Line {
          Count: Quantity
          Notes: List<String>
        }

        private shape Draft {
          Count: Quantity
        }

        shape Box<T> {
          Item: T
        }

        """;

    [Fact]
    public void TheDocument_HasAResponseForEachTypeThatAHostCanParse()
    {
        Write("trulic.json", """{ "docs": { "formats": ["markdown", "openapi"] } }""");
        Write("shop.trulic", Shop);

        Compile(exit: 0);

        Assert.Equal("""
            {
              "openapi": "3.1.0",
              "info": {
                "title": "Parse errors",
                "description": "The validation problem for an input that a generated parser refuses. `errors` maps each path into the input to its error codes, as `ToErrorMap(error => error.Code)` gives them.",
                "version": "1"
              },
              "components": {
                "responses": {
                  "Shop.Line": {
                    "description": "The parser of `Shop.Line` refuses the input.",
                    "content": {
                      "application/problem+json": {
                        "schema": {
                          "$ref": "#/components/schemas/Shop.Line.Errors"
                        }
                      }
                    }
                  },
                  "Shop.Quantity": {
                    "description": "The parser of `Shop.Quantity` refuses the input.",
                    "content": {
                      "application/problem+json": {
                        "schema": {
                          "$ref": "#/components/schemas/Shop.Quantity.Errors"
                        }
                      }
                    }
                  }
                },
                "schemas": {
                  "ProblemDetails": {
                    "type": "object",
                    "properties": {
                      "type": {
                        "type": "string"
                      },
                      "title": {
                        "type": "string"
                      },
                      "status": {
                        "type": "integer"
                      },
                      "detail": {
                        "type": "string"
                      },
                      "instance": {
                        "type": "string"
                      }
                    }
                  },
                  "Shop.Line.Errors": {
                    "allOf": [
                      {
                        "$ref": "#/components/schemas/ProblemDetails"
                      }
                    ],
                    "type": "object",
                    "required": [
                      "errors"
                    ],
                    "properties": {
                      "errors": {
                        "type": "object",
                        "minProperties": 1,
                        "properties": {
                          "": {
                            "type": "array",
                            "minItems": 1,
                            "items": {
                              "enum": [
                                "InvalidFormat"
                              ]
                            }
                          },
                          "Count": {
                            "type": "array",
                            "minItems": 1,
                            "items": {
                              "enum": [
                                "InvalidFormat",
                                "MissingRequired",
                                "OutOfRange"
                              ]
                            }
                          },
                          "Notes": {
                            "type": "array",
                            "minItems": 1,
                            "items": {
                              "enum": [
                                "InvalidFormat",
                                "MissingRequired"
                              ]
                            }
                          }
                        },
                        "patternProperties": {
                          "^Notes\\[[0-9]+\\]$": {
                            "type": "array",
                            "minItems": 1,
                            "items": {
                              "enum": [
                                "InvalidFormat",
                                "MissingRequired"
                              ]
                            }
                          }
                        },
                        "additionalProperties": false
                      }
                    }
                  },
                  "Shop.Quantity.Errors": {
                    "allOf": [
                      {
                        "$ref": "#/components/schemas/ProblemDetails"
                      }
                    ],
                    "type": "object",
                    "required": [
                      "errors"
                    ],
                    "properties": {
                      "errors": {
                        "type": "object",
                        "minProperties": 1,
                        "properties": {
                          "": {
                            "type": "array",
                            "minItems": 1,
                            "items": {
                              "enum": [
                                "InvalidFormat",
                                "MissingRequired",
                                "OutOfRange"
                              ]
                            }
                          }
                        },
                        "additionalProperties": false
                      }
                    }
                  }
                }
              }
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(Generated));
    }

    [Fact]
    public void AFailedBuild_LeavesTheDocumentOut()
    {
        Write("trulic.json", """{ "docs": { "formats": ["markdown", "openapi"] } }""");
        Write("shop.trulic", Shop);
        Compile(exit: 0);
        Assert.True(File.Exists(Generated));

        Write("other.trulic", "module Other\n\nshape Order {\n  Id: Missing\n}\n");
        Compile(exit: 1);

        Assert.False(File.Exists(Generated));
        Assert.True(File.Exists(Path.Combine(_root, "docs", "generated", "README.md")));
    }

    /// <summary>The workspace asks for the format, and each member spells its paths with its own casing.</summary>
    [Fact]
    public void AWorkspace_DescribesTheTypesOfItsMembers()
    {
        Write("trulic.json", """{ "projects": ["Lib", "App"], "docs": { "formats": ["markdown", "openapi"] } }""");
        Write("Lib/trulic.json", """{ "boundary": { "casing": "camel" } }""");
        Write("Lib/lib.trulic", "module Lib\n\ntag Secret propagates redacts\n\ntype Card: String\n\nshape Money {\n  Amount: Decimal\n  @Secret\n  Paid: Card\n}\n");
        Write("App/trulic.json", """{ "references": ["../Lib"] }""");
        Write("App/app.trulic", "module App\n\nimport Lib { Money }\n\nshape Order {\n  Total: Money\n  Parts: Map<String, Money>\n}\n");

        Compile(exit: 0);

        var schemas = JsonNode.Parse(File.ReadAllText(Generated))!["components"]!["schemas"]!;
        string[] Paths(string type) => [.. schemas[type]!["properties"]!["errors"]!["properties"]!.AsObject().Select(entry => entry.Key)];
        Assert.Equal(["App.Order.Errors", "Lib.Card.Errors", "Lib.Money.Errors", "ProblemDetails"], schemas.AsObject().Select(entry => entry.Key).Order(StringComparer.Ordinal));
        Assert.Equal(["", "amount", "paid"], Paths("Lib.Money.Errors"));
        Assert.Equal(["", "Parts", "Total", "Total.amount", "Total.paid"], Paths("App.Order.Errors"));
        // The parser of Lib hides a map key of its own, and knows nothing of the key in App.
        const string part = """^Parts\["(?:[^"\\]|\\["\\])*"\]""";
        Assert.Equal([$"{part}$ InvalidFormat, MissingRequired", $"{part}\\.amount$ InvalidFormat, MissingRequired", $"{part}\\.paid$ InvalidFormat, MissingRequired"],
            schemas["App.Order.Errors"]!["properties"]!["errors"]!["patternProperties"]!.AsObject()
                .Select(entry => entry.Key + " " + string.Join(", ", entry.Value!["items"]!["enum"]!.AsArray())));
    }

    /// <summary>The number of ways through types that hold each other grows with their factorial.</summary>
    [Fact]
    public void TypesThatHoldEachOther_HaveOnePatternForEachField()
    {
        Write("trulic.json", """{ "docs": { "formats": ["markdown", "openapi"] } }""");
        Write("a.trulic", "module A\n\nshape One {\n  A: Option<Two>\n  B: Option<Three>\n}\n\nshape Two {\n  C: Option<One>\n  D: Option<Three>\n}\n\n"
            + "shape Three {\n  E: Option<One>\n  F: Option<Two>\n}\n");

        Compile(exit: 0);

        var errors = JsonNode.Parse(File.ReadAllText(Generated))!["components"]!["schemas"]!["A.One.Errors"]!["properties"]!["errors"]!;
        Assert.Equal([""], errors["properties"]!.AsObject().Select(entry => entry.Key));
        Assert.Equal(["""^A(?:[.\[][\s\S]*)?$""", """^B(?:[.\[][\s\S]*)?$"""], errors["patternProperties"]!.AsObject().Select(entry => entry.Key));
    }
}
