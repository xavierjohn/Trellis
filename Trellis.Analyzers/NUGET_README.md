# Trellis.Analyzers

[![NuGet Package](https://img.shields.io/nuget/v/Trellis.Analyzers.svg)](https://www.nuget.org/packages/Trellis.Analyzers)

Roslyn analyzers that keep Trellis usage safe, idiomatic, and review-friendly.

## Requirements

Trellis runtime libraries require **.NET SDK 11.0.100 or later**. The analyzers remain
`netstandard2.0` components compiled against Roslyn 5.12 and need a Roslyn 5.12+ compiler
host. Older hosts report `CS9057` and skip the `TRLS` diagnostics.

## Installation

The analyzers are **opt-in** and ship separately — installing `Trellis.Core` does not include them.

```bash
dotnet add package Trellis.Analyzers
```

Prevent the package from flowing transitively to consumers of your library (analyzers are a build-time-only concern):

```xml
<PackageReference Include="Trellis.Analyzers" Version="...">
  <PrivateAssets>all</PrivateAssets>
</PackageReference>
```

Tune any rule's severity per project via `.editorconfig`, e.g. `dotnet_diagnostic.TRLS001.severity = error`.

## Quick Example
```csharp
using Trellis;

Result<int> Parse(string text) => Result.Ok(text.Length);

// TRLS002 recommends Bind instead of Map when the lambda returns Result<T>.
var result = Parse("abc")
    .Bind(length => Result.Ok(length + 1));
```

## Key Features
- Flags unsafe `Maybe.Value` access as an error (TRLS003).
- Catches async misuse, double-wrapped results, and common ROP anti-patterns (TRLS001/004/005/007/009/010).
- Catches unsafe `Result<T>` deconstruction reads, `default(Result/Maybe)` literals, and `[OwnedEntity]` init-only properties (TRLS018, TRLS019, TRLS022).
- Flags composite value objects exposed through request/response DTOs without `CompositeValueObjectJsonConverter<T>` (TRLS020).
- Flags redundant EF Core `HasConversion`, `OwnsOne`, and `Ignore` mappings for Trellis convention-owned properties (TRLS021).
- Warns when a fresh GUID-derived value reaches an error/violation reason code or FluentValidation `WithErrorCode`, while allowing incident/resource IDs and other dynamic application codes (TRLS067).
- Includes fixes for Trellis-specific issues such as `SaveChangesAsync` vs. `SaveChangesResultAsync`.
- See the [API reference](https://xavierjohn.github.io/Trellis/api_reference/trellis-api-analyzers.html) for the full diagnostic list, including TRLS067 and the bundled generator diagnostics.

## Documentation
- [Full documentation](https://xavierjohn.github.io/Trellis/articles/analyzers/index.html)
- [Package API reference](https://xavierjohn.github.io/Trellis/api_reference/trellis-api-analyzers.html)

## Part of Trellis
This package is part of the [Trellis](https://github.com/xavierjohn/Trellis) framework.
