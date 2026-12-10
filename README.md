# Trellis

[![Build](https://github.com/xavierjohn/Trellis/actions/workflows/build.yml/badge.svg)](https://github.com/xavierjohn/Trellis/actions/workflows/build.yml)
[![codecov](https://codecov.io/gh/xavierjohn/Trellis/branch/main/graph/badge.svg)](https://codecov.io/gh/xavierjohn/Trellis)
[![NuGet](https://img.shields.io/nuget/v/Trellis.Core.svg)](https://www.nuget.org/packages/Trellis.Core)
[![NuGet Downloads](https://img.shields.io/nuget/dt/Trellis.Core.svg)](https://www.nuget.org/packages/Trellis.Core)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-11.0-purple.svg)](https://dotnet.microsoft.com/download)
[![C#](https://img.shields.io/badge/C%23-15.0-blue.svg)](https://docs.microsoft.com/en-us/dotnet/csharp/)
[![GitHub Stars](https://img.shields.io/github/stars/xavierjohn/Trellis?style=social)](https://github.com/xavierjohn/Trellis/stargazers)
[![YouTube Channel](https://img.shields.io/badge/YouTube-%40trellisdev-red?style=social&logo=youtube)](https://www.youtube.com/@trellisdev)
[![Documentation](https://img.shields.io/badge/docs-online-blue.svg)](https://xavierjohn.github.io/Trellis/)

<p align="center">
  <img src="docs/images/hero-banner.png" alt="Trellis — Compiler-enforced guardrails for .NET." />
</p>

> **Compiler-enforced guardrails for .NET.**

Trellis is an opinionated .NET service framework with compiler and analyzer guardrails that make generated code more predictable. It turns typed errors, validated value objects, and composable application pipelines into structure the compiler can enforce — so a whole class of common mistakes fails at build time, whether the code is written by a human or an AI assistant.

📺 **Watch the series:** [youtube.com/@trellisdev](https://www.youtube.com/@trellisdev) — Railway-Oriented Programming, Domain-Driven Design, and more.

## Before / After

**Without Trellis**

```csharp
if (string.IsNullOrWhiteSpace(request.Email))
    return Results.BadRequest(new { code = "email.required", detail = "Email is required." });

if (!request.Email.Contains('@'))
    return Results.BadRequest(new { code = "email.invalid", detail = "Email is invalid." });

return Results.Ok(new User(request.Email.Trim().ToLowerInvariant()));
```

**With Trellis**

```csharp
using Trellis.Asp;
using Trellis.Primitives;

return EmailAddress.TryCreate(request.Email)
    .Map(email => new User(email))
    .ToHttpResponse();
```

## What You Get

- **Compiler-enforced guardrails** — Roslyn analyzers and types so a whole class of illegal states won't compile; humans and AI stay on the happy path.
- `Result<T>` and `Maybe<T>` pipelines that make failures explicit — no exceptions for control flow.
- Strongly typed value objects that eliminate primitive obsession.
- DDD building blocks: `Aggregate`, `Entity`, `ValueObject`, `Specification`, and domain & integration events.
- Reliable, crash-safe event delivery via a transactional outbox — events persist atomically with state and relay after commit.
- ASP.NET Core, EF Core, Mediator, HttpClient, FluentValidation, and state-machine integrations.
- AOT-friendly, allocation-conscious APIs built for modern .NET.

> **AOT:** per-package APIs are trim- and AOT-safe; `Trellis.ServiceDefaults` exposes both AOT-safe per-type overloads and assembly-scanning overloads (annotated so the AOT analyzer flags the choice). `Trellis.EntityFrameworkCore` follows EF Core's own AOT policy. See the [docs](https://xavierjohn.github.io/Trellis/) for details.

## Requirements

Trellis requires the **.NET SDK 11.0.100 or later** and **.NET 11**. Runtime libraries target
`net11.0` only; .NET 10 assets are no longer published. The repository explicitly selects C# 15.

`Error`, `HttpError`, `WriteOutcome<T>`, and `IdempotencyReservationOutcome` use C# 15
`closed` records for compiler-checked exhaustive switch expressions. Their cases, payloads,
equality, and HTTP representations are unchanged. Changing a published case catalog is a
breaking change, requiring a major version after a stable release and a consumer rebuild.
A precompiled exhaustive switch can throw `SwitchExpressionException` when given a new
case; replacing only the runtime package is not sufficient.

Source generators and analyzers remain `netstandard2.0` compiler-host components built
against Roslyn 5.12. Older compiler hosts report `CS9057` and skip them. This host target
does not lower the runtime libraries' .NET 11 requirement.

## Quick Start

**Add the library:**

```bash
dotnet add package Trellis.Core
```

```csharp
using Trellis;

var result = Result.Ok("ada@example.com")
    .Ensure(email => email.Contains('@'),
        _ => Error.InvalidInput.ForField(field: "email", code: ValidationCodes.StringEmail, detail: "Email is invalid."))
    .Map(email => email.Trim().ToLowerInvariant());
```

**Or scaffold a full production-ready service** — Clean Architecture, API versioning, EF Core, OpenAPI, and tests — with the [`trellis-asp`](https://github.com/xavierjohn/Trellis.AspTemplate) template:

```bash
dotnet new trellis-asp -n MyService
```

## Set Up API References for Coding Agents

`Trellis.Core` ships version-aligned API references for the entire Trellis family. The optional
[`Trellis.AgentDocs`](https://www.nuget.org/packages/Trellis.AgentDocs) local tool installs them under
Git-root `.agentdocs/` and adds lightweight pointers to `AGENTS.md` and
`.github/copilot-instructions.md`, so coding agents use exact signatures and recipes instead of
guessing from training data. Trellis works normally without this setup.

Run the following commands from the Git root, replacing `<solution-or-project>` with the path to your
solution or project:

```bash
dotnet new tool-manifest --output .config
dotnet tool install Trellis.AgentDocs --version 1.0.3 --tool-manifest .config/dotnet-tools.json
dotnet restore <solution-or-project>
dotnet tool run agentdocs init <solution-or-project>
```

If `.config/dotnet-tools.json` already exists, skip `dotnet new tool-manifest`. The `init` command
creates `.agentdocs/policy.json` and reports pending packages. Add `Trellis.Core` to its
`approvedPackages`, then install and verify the references:

```bash
dotnet tool run agentdocs sync
dotnet tool run agentdocs check
```

Start agents at `.agentdocs/README.md`; it points to the required `trellis-start-here.md` router and
the task-specific references to open on demand. One `Trellis.Core` approval covers every first-party
package that depends on Core; an analyzer-only project receives no guidance, and packages published
from other repositories may require separate approval. After upgrading Trellis, run `dotnet restore`
followed by `dotnet tool run agentdocs sync`, and commit the tool manifest, managed instruction
pointers, `.agentdocs/policy.json`, and `.agentdocs/` with the package update.

`init` adds the same pointer to an existing `CLAUDE.md`, which Claude Code reads instead of `AGENTS.md`, and `sync`
writes one Agent Skill stub per listed guide (68 for `Trellis.Core`, 39 of them recipes, one task guide each) to `.agents/skills`, the folder GitHub Copilot and
other agents scan. Claude Code reads `.claude/skills` instead: add `"skillDirectories": [".agents/skills",
".claude/skills"]` to `.agentdocs/policy.json`, or link `.claude/skills` to `.agents/skills`; see the
[`Trellis.AgentDocs` README](https://github.com/xavierjohn/Trellis.AgentDocs.Packaging/blob/main/Trellis.AgentDocs/README.md#agent-skills). Skills are an extra route for agents that load them; agents that
follow the pointer use the index.

## Packages

Start with `Trellis.Core`; add only the integrations your application uses. `Trellis.ServiceDefaults` is the opinionated composition root for web services.

### Foundation

| Package | Use it for |
| --- | --- |
| [Trellis.Core](https://www.nuget.org/packages/Trellis.Core) | `Result<T>`, `Maybe<T>`, typed errors, DDD building blocks, pagination, and source-generated value-object bases |
| [Trellis.Primitives](https://www.nuget.org/packages/Trellis.Primitives) | Ready-to-use value objects such as `EmailAddress`, `Money`, and `Url` |
| [Trellis.Analyzers](https://www.nuget.org/packages/Trellis.Analyzers) | Compile-time guidance for Result, Maybe, EF Core, and value-object usage |
| [Trellis.AgentDocs](https://www.nuget.org/packages/Trellis.AgentDocs) | Independently versioned optional local tool (`agentdocs`) for installing and checking package guidance; published `1.0.3` |

### Application and web integration

| Package | Use it for |
| --- | --- |
| [Trellis.Asp](https://www.nuget.org/packages/Trellis.Asp) | Result-to-HTTP mapping, Problem Details, scalar validation, idempotency middleware, and actor providers |
| [Trellis.Asp.ApiVersioning](https://www.nuget.org/packages/Trellis.Asp.ApiVersioning) | Destination-aware versioned `Location` and pagination URLs |
| [Trellis.Asp.OpenApi](https://www.nuget.org/packages/Trellis.Asp.OpenApi) | Optional native OpenAPI documentation for cursor pagination metadata |
| [Trellis.Authorization](https://www.nuget.org/packages/Trellis.Authorization) | Actors, permissions, attributes, and resource-authorization contracts |
| [Trellis.FluentValidation](https://www.nuget.org/packages/Trellis.FluentValidation) | Standalone FluentValidation-to-Result conversion |
| [Trellis.Mediator](https://www.nuget.org/packages/Trellis.Mediator) | Result-aware validation, authorization, tracing, logging, and transaction behaviors for [Mediator](https://github.com/martinothamar/Mediator) |
| [Trellis.Mediator.FluentValidation](https://www.nuget.org/packages/Trellis.Mediator.FluentValidation) | FluentValidation inside the Trellis Mediator validation stage |
| [Trellis.ServiceDefaults](https://www.nuget.org/packages/Trellis.ServiceDefaults) | Canonically ordered composition of Trellis web-service modules |
| [Trellis.StateMachine](https://www.nuget.org/packages/Trellis.StateMachine) | Stateless transitions that return `Result<TState>` |

### HTTP, persistence, and messaging

| Package | Use it for |
| --- | --- |
| [Trellis.Http.Abstractions](https://www.nuget.org/packages/Trellis.Http.Abstractions) | Shared HTTP faults, ETags, preconditions, retry values, and write outcomes |
| [Trellis.Http](https://www.nuget.org/packages/Trellis.Http) | `HttpClient` calls that stay inside Result and Maybe pipelines |
| [Trellis.Persistence.Abstractions](https://www.nuget.org/packages/Trellis.Persistence.Abstractions) | Store-neutral unit-of-work, inbox-store, and checkpoint contracts |
| [Trellis.EntityFrameworkCore](https://www.nuget.org/packages/Trellis.EntityFrameworkCore) | EF Core conventions, converters, Maybe queries, pagination, and safe persistence |
| [Trellis.EntityFrameworkCore.Outbox](https://www.nuget.org/packages/Trellis.EntityFrameworkCore.Outbox) | Crash-safe transactional domain and integration-event delivery |
| [Trellis.EntityFrameworkCore.Inbox](https://www.nuget.org/packages/Trellis.EntityFrameworkCore.Inbox) | Idempotent integration-event consumption within an EF Core unit of work |
| [Trellis.Asp.Idempotency.Cosmos](https://www.nuget.org/packages/Trellis.Asp.Idempotency.Cosmos) | Distributed Cosmos DB store for the ASP idempotency middleware |
| [Trellis.Messaging.AzureServiceBus](https://www.nuget.org/packages/Trellis.Messaging.AzureServiceBus) | Azure Service Bus transport between the transactional outbox and inbox |

### Testing

| Package | Use it for |
| --- | --- |
| [Trellis.Testing](https://www.nuget.org/packages/Trellis.Testing) | FluentAssertions extensions, repository/unit-of-work fakes, and test actor providers |
| [Trellis.Testing.AspNetCore](https://www.nuget.org/packages/Trellis.Testing.AspNetCore) | `WebApplicationFactory`, dependency replacement, fake time, and `.http` replay helpers |
| [Trellis.Testing.Idempotency](https://www.nuget.org/packages/Trellis.Testing.Idempotency) | Executable conformance tests for custom `IIdempotencyStore` implementations |
| [Trellis.Testing.Worker](https://www.nuget.org/packages/Trellis.Testing.Worker) | Deterministic integration testing for `BackgroundService` workers |

## Performance

On .NET 11, single successful `Bind`, `Map`, and `Tap` benchmarks measure about 4-5 ns with no managed allocations. Complete pipeline costs depend on validation, callbacks, and tracing. [Benchmarks](BENCHMARKS.md)

## Learn

- 📺 **YouTube — [@trellisdev](https://www.youtube.com/@trellisdev):** the Trellis video series covering Railway-Oriented Programming, Domain-Driven Design, and more.
- [Full documentation](https://xavierjohn.github.io/Trellis/)
- [Getting started](https://xavierjohn.github.io/Trellis/articles/intro.html)
- [With vs without Trellis](https://xavierjohn.github.io/Trellis/articles/with-vs-without-trellis.html)
- [API reference](https://xavierjohn.github.io/Trellis/api/index.html)
- [Training lab + AI consistency benchmark](https://github.com/xavierjohn/trellis-training) — hand an AI model Trellis, a template, and a spec; let it ship a service in one shot; score against **66 criteria across 6 quality levels**.

## Related repositories

The Trellis family extends the core framework into multi-service topologies, ready-to-scaffold templates, and operational telemetry. All packages live on nuget.org; all repos share the same MIT license, branch-protected `main`, and analyzer gates.

- [`xavierjohn/Trellis.Microservices`](https://github.com/xavierjohn/Trellis.Microservices) — microservice trust-boundary packages: YARP gateway that mints internal-network JWTs + consumer-side actor provider enforcing a strict claim contract that defends multi-tenant ABAC. Ships `Trellis.Microservices.Abstractions`, `Trellis.Microservices.AspNetCore`, `Trellis.Yarp`.
- [`xavierjohn/Trellis.Microservices.Template`](https://github.com/xavierjohn/Trellis.Microservices.Template) — `dotnet new trellis-microservices` template scaffolding a multi-tenant Project Tracker (YARP gateway + Projects + Members + Aspire AppHost) that demonstrates resource auth, the HideExistence pattern, and the deny-overrides-allow JWT contract.
- [`xavierjohn/Trellis.AspTemplate`](https://github.com/xavierjohn/Trellis.AspTemplate) — `dotnet new trellis-asp` template scaffolding a production-ready single-service ASP.NET application with Clean Architecture layout (API + Application + Domain + ACL), API versioning, EF Core, OpenAPI, and test infrastructure.
- [`xavierjohn/Trellis.ServiceLevelIndicators`](https://github.com/xavierjohn/Trellis.ServiceLevelIndicators) — latency SLI metrics library for emitting operation-duration histograms via `System.Diagnostics.Metrics` + OpenTelemetry, with rich dimensions (`CustomerResourceId`, `LocationId`, `Operation`, `Outcome`) and ASP.NET Core + API-versioning integrations.
- [`xavierjohn/trellis-training`](https://github.com/xavierjohn/trellis-training) — training lab + AI consistency benchmark: give an AI model Trellis, a template, and a business spec; let it ship a service in one shot; score against 66 criteria across 6 quality levels.

## Contributing

Contributions are welcome. For major changes, please open an issue first and run `dotnet test` before sending a PR.

### Optional integration backends

Integration tests that need SQL Server, Azure Service Bus or Cosmos DB skip visibly when no backend is reachable. The `build` workflow runs the SQL Server and Service Bus cases with owned containers and treats skips as failures. These variables select a backend locally:

| Variable | Values | Effect |
|---|---|---|
| `TRELLIS_TEST_SQLSERVER` | `testcontainers` | SQL Server specification and convention tests share one on-demand owned container, with an isolated database per case. |
| `TRELLIS_TEST_SQLSERVER` | `true` | Use LocalDB, or the server named by `TRELLIS_TEST_SQLSERVER_CONNECTION`. |
| `TRELLIS_TEST_SQLSERVER_CONNECTION` | connection string | External SQL Server; do not combine with `testcontainers`. |
| `TRELLIS_TEST_SERVICEBUS` | `testcontainers` | The transport tests start their own emulator and SQL backend. |
| `TRELLIS_TEST_SERVICEBUS_CONNECTION` | connection string | Use an emulator on another port; unreachable means failure, not skip. Do not combine with `testcontainers`. |
| `TRELLIS_TEST_COSMOS_ENDPOINT` | HTTPS URL | Use a Cosmos emulator on another endpoint; unreachable means failure, not skip. |

Unset variables keep the defaults: the local emulators are probed and the cases skip when absent. Setup details are in [`Trellis.EntityFrameworkCore`](Trellis.EntityFrameworkCore/README.md), [`Trellis.Messaging.AzureServiceBus`](Trellis.Messaging.AzureServiceBus/README.md) and [`Trellis.Asp.Idempotency.Cosmos`](Trellis.Asp.Idempotency.Cosmos/README.md).

## License

[MIT](LICENSE)
