# Kivo for C#

Standalone managed .NET 8 implementation of Kivo 1.0. The lexer, parser,
resolver, formatter and validation engine are written in C#. No Rust toolchain,
native library or platform-specific runtime is required.

## Build

~~~sh
dotnet build Kivo/Kivo.csproj -c Release
dotnet run --project tests/Smoke -c Release
~~~

## Usage

~~~csharp
using KiTechSoftware.Kivo;

var result = KivoClient.Read("server { port = 8080 }");
if (result.TryGetProperty("diagnostics", out var errors))
    Console.WriteLine(errors);
else
    Console.WriteLine(result.GetProperty("native"));

Console.WriteLine(KivoClient.Canonical("port = 8080").GetProperty("text"));
Console.WriteLine(KivoClient.Format("port = 8080", "compact").GetProperty("text"));
~~~

Methods return an owned JsonElement. Validate accepts inline schemas with
format and inline fields. JSON Schema validation requires the json-compatible
mapping. Execute accepts a JSON request with operation, source and optional
schemas, mapping, authority and resources. External access requires explicit
authority and supplied resources.



JSON Schema supports a subset of Draft 2020-12 and local references. External
JSON Schema references are denied. Unicode 18.0 identifier data is covered
by LICENSE-Unicode.txt. Kivo is licensed under Apache 2.0.
