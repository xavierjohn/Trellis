---
package: Trellis.EntityFrameworkCore
namespaces: [Trellis.EntityFrameworkCore]
types: [DbContextExtensions, DbContextIdempotencyExtensions, DbContextOptionsBuilderExtensions, DbContextRetryExtensions, DbExceptionClassifier, "EfUnitOfWork<TContext>", EntityTimestampInterceptor, GeoCoordinateExpressions, IUnitOfWork, MaybeColumnMapping, MaybeEntityTypeBuilderExtensions, MaybeModelExtensions, MaybePropertyMapping, MaybeStorageKind, MaybeQueryableExtensions, MaybeQueryInterceptor, MaybeUpdateExtensions, ModelConfigurationBuilderExtensions, OwnedEntityAttribute, QueryableExtensions, PaginationQueryableExtensions, SeekDefinition, "SeekDefinition<T,TState>", "RepositoryBase<TAggregate,TId>", ScalarValueQueryInterceptor, "TransactionalCommandBehavior<TMessage,TResponse>", TrellisPersistenceMappingException, "TrellisScalarConverter<TModel,TProvider>", UnitOfWorkServiceCollectionExtensions]
version: v3
last_verified: 2026-10-20
audience: [llm]
agent_usage: onDemand
agent_description: "Open when using Trellis.EntityFrameworkCore for persistence, Maybe queries, conventions, unit of work, seek pagination, or translated spherical nearby queries."
---
# Trellis.EntityFrameworkCore

**Package:** `Trellis.EntityFrameworkCore` (bundles the `Trellis.EntityFrameworkCore.Generator.dll` source generator at `analyzers/dotnet/cs/` — installing `Trellis.EntityFrameworkCore` attaches the `Maybe<T>` / `[OwnedEntity]` generator automatically; there is no separate `Trellis.EntityFrameworkCore.Generator` NuGet package).
**Namespace:** `Trellis.EntityFrameworkCore`  
**Purpose:** EF Core conventions, interceptors, converters, and query/update helpers for Trellis aggregates, value objects, `Maybe<T>`, and spherical nearby searches.

## .NET 11 / EF Core 11 upgrade boundary

This package targets `net11.0` and uses EF Core 11. Keep matching provider major versions.
EF11 can remove no-op SQL casts over value-converted columns; Trellis's scalar/Maybe
expression rewriting remains required for its supported query shapes. This is not a
blanket removal of casts: converting a scalar value object to its primitive can still
produce a SQL `CAST`, including widening a bounded string to `nvarchar(max)`. Keep typed
value-object comparisons/projections when no primitive conversion is needed, and inspect
provider SQL rather than assuming every conversion is a no-op. `Money` and composite
value objects are mapped as complex types; if you are upgrading an existing database, review
[Value object storage and migrations](#value-object-storage-and-migrations).

SQL Server now defaults to compatibility level 160. For an older database, explicitly
configure the provider, for example `UseSqlServer(connectionString, sql => sql.UseCompatibilityLevel(150))`,
after checking the database's actual level. Version 7 of the SQL Server client driver moves Azure/Entra authentication
support to the optional [Microsoft.Data.SqlClient.Extensions.Azure](https://www.nuget.org/packages/Microsoft.Data.SqlClient.Extensions.Azure) package; hosts using
those authentication modes must add it. EF11 migration APIs throw when no migrations
exist: deploy a real migration assembly rather than relying on an empty migration run.
Review generated model/schema differences before applying any migration.

See also: [trellis-start-here.md](trellis-start-here.md#task---recipe-lookup) — recipes using this package.

## Use this file when

- You are persisting aggregates with `RepositoryBase<TAggregate, TId>`.
- You are querying `Maybe<T>` properties with `MaybeQueryableExtensions` or raw expressions that require `MaybeQueryInterceptor`.
- You are applying EF Core conventions with `ApplyTrellisConventions` or registering transactional command behavior with `AddTrellisUnitOfWork<TContext>`.
- You need idempotent inserts via `DbContextIdempotencyExtensions` or retry-on-collision helpers via `DbContextRetryExtensions`.
- You need provider-translatable spherical bounds, exact distance, or radius expressions over latitude/longitude columns.

## Patterns Index

Use this table to find the canonical Trellis API for the most common EF Core tasks. Search this section first before writing custom expressions over `Maybe<T>` properties or hand-rolled `SaveChangesAsync` wrappers — the helpers below are interceptor-aware and analyzer-checked.

| Goal | Use this | See |
|---|---|---|
| Filter an `IQueryable<T>` by a `Maybe<TInner>` property (`<`, `<=`, `>`, `>=`, string methods, presence, equality) | `WhereHasValue(x => x.M, value => value < cutoff)` / `WhereHasValue(x => x.M)` / `WhereEquals` / `WhereNone` | [`MaybeQueryableExtensions`](#maybequeryableextensions) |
| Order an `IQueryable<T>` by a `Maybe<TInner>` property | `OrderByMaybe` / `OrderByMaybeDescending` / `ThenByMaybe` / `ThenByMaybeDescending` | [`MaybeQueryableExtensions`](#maybequeryableextensions) |
| Make `Maybe<T>.GetValueOrDefault(d)` and similar expressions translate in EF queries (alternative to the helpers above when you must write a raw expression) | Register `AddTrellisInterceptors()` on the `DbContextOptionsBuilder`. The `MaybeQueryInterceptor` rewrites supported `Maybe<T>` calls to SQL. Prefer the `WhereXxx` helpers above when available. | [`DbContextOptionsBuilderExtensions`](#dbcontextoptionsbuilderextensions), [`MaybeQueryInterceptor`](#maybequeryinterceptor) |
| Index a `Maybe<T>` property (avoids TRLS016 by mapping to the storage member) | `entityTypeBuilder.HasTrellisIndex(x => x.M)` (or composite `x => new { x.M, x.Other }`) | [`MaybeEntityTypeBuilderExtensions`](#maybeentitytypebuilderextensions) |
| Save changes and get a `Result<int>` / `Result<Unit>` instead of throwing | `db.SaveChangesResultAsync()` / `db.SaveChangesResultUnitAsync()` (analyzer TRLS015 enforces in non-UoW contexts) | [`DbContextExtensions`](#dbcontextextensions) |
| Save with retry-on-collision for system-generated unique keys (short codes, slugs, tokens) — detaches only the conflicting entries, calls back to regenerate the key in place, re-Adds, retries | `db.SaveChangesWithRetryAsync(shouldRetry, regenerate, maxAttempts: 3)` (only `Added` entries; sibling aggregates and entries promoted via `entry.State = Added` are preserved; concurrency exceptions bypass `shouldRetry`) | [`DbContextRetryExtensions`](#dbcontextretryextensions) |
| Insert a row idempotently on a unique constraint (worker outboxes, "save unless exists" deduplication, redelivered events) — converts a unique-key violation into a failed `Result<TEntity>` carrying an `Error.Conflict` with reason code `"duplicate.key"` and provider-extracted `ConstraintName` / `ConstraintTableName`, and detaches the introduced graph on the duplicate path | `db.TryInsertUniqueAsync(entity, ct)` (requires a clean change tracker; FK / concurrency / cancellation / connection exceptions propagate) | [`DbContextIdempotencyExtensions`](#dbcontextidempotencyextensions) |
| Update a `Maybe<T>` property via EF Core `ExecuteUpdate` | `MaybeUpdateExtensions.SetMaybeValue(...)` (set Some) / `SetMaybeNone(...)` (clear) | [`MaybeUpdateExtensions`](#maybeupdateextensions) |
| Map a composite value object (no `OwnsOne` / `ComplexProperty` boilerplate) | Inherit `ValueObject` and add `[OwnedEntity]` for the materialization constructor. Init-only setters are flagged by TRLS022 — use `{ get; private set; }`. | [`OwnedEntityAttribute`](#ownedentityattribute), [Value object storage](#value-object-storage-and-migrations) |
| Rename or index a `Money` or composite column, or upgrade an existing database | `ComplexProperty(...)` and `HasIndex(x => x.Value.Member)`; review the migration | [Value object storage and migrations](#value-object-storage-and-migrations) |
| Wire Trellis EF conventions in `ConfigureConventions` (preferred — compile-time, no reflection) | `configurationBuilder.ApplyTrellisConventionsFor<TContext>()` (source-generated) | [`GeneratedTrellisConventions`](#generatedtrellisconventions-source-generated) |
| Wire Trellis EF conventions via runtime assembly scan (fallback) | `configurationBuilder.ApplyTrellisConventions(typeof(TContext).Assembly)` | [`ModelConfigurationBuilderExtensions`](#modelconfigurationbuilderextensions) |
| Wire `MaybeQueryInterceptor`, `EntityTimestampInterceptor`, ETag, and scalar-value interceptors in one call | `optionsBuilder.AddTrellisInterceptors()` (overloads accept a `TimeProvider`) | [`DbContextOptionsBuilderExtensions`](#dbcontextoptionsbuilderextensions) |
| Inspect / debug discovered `Maybe<T>` storage strategies, tables, all columns, and known convention reasons | `dbContext.GetMaybePropertyMappings()` / `dbContext.ToMaybeMappingDebugString()` | [`MaybeModelExtensions`](#maybemodelextensions) |
| Project an aggregate to a DTO and unwrap `Maybe<T>` safely (avoids TRLS013) | Filter with `.Where(x => x.M.HasValue)` *before* the projection (TRLS013 recognises this exact prior-Where shape). For EF query composition over `Maybe<T>`, prefer `MaybeQueryableExtensions.WhereHasValue` / `WhereXxx` so the SQL is correct, then project. | [`MaybeQueryableExtensions`](#maybequeryableextensions) |
| Classify an EF/DB exception | `DbExceptionClassifier.IsDuplicateKey(ex)` / `IsForeignKeyViolation(ex)` / `ExtractConstraintDetail(ex)` / `ExtractConstraintIdentity(ex)`. To map DB exceptions to a Trellis `Error` automatically, use `db.SaveChangesResultAsync()` / `SaveChangesResultUnitAsync()` (or, for idempotent inserts, `db.TryInsertUniqueAsync()`) instead of catching and classifying by hand. | [`DbExceptionClassifier`](#dbexceptionclassifier), [`DbContextExtensions`](#dbcontextextensions), [`DbContextIdempotencyExtensions`](#dbcontextidempotencyextensions) |
| Wrap an aggregate-store repository with `Result<T>` returns | Inherit `RepositoryBase<TAggregate, TId>` | [`RepositoryBase<TAggregate, TId>`](#repositorybasetaggregate-tid) |
| Stage commands in a unit of work and flush once per request | `IUnitOfWork` + `EfUnitOfWork<TContext>` + `TransactionalCommandBehavior<,>` (registered via `AddTrellisUnitOfWork<TContext>()`) | [`IUnitOfWork`](#iunitofwork), [`EfUnitOfWork<TContext>`](#efunitofworktcontext), [`TransactionalCommandBehavior<TMessage, TResponse>`](#transactionalcommandbehaviortmessage-tresponse) |
| Stage audit records after a handler but before the same save | `AddInsideTransactionBehavior(typeof(RequiredAuditBehavior<,>))` with application-owned recorder checkpoints | [Placement contract](trellis-api-mediator.md#insidetransactionbehaviorservicecollectionextensions), [Recipe 16](recipes/recipe-16-unit-of-work.md#same-commit-audit-staging) |
| Paginate an `IQueryable<T>` with a typed, single/composite, ascending/descending seek | `PageRequest.TryCreate(...)` then `source.ToPageAsync(request, seek, ...)`; define ordering with `SeekDefinition.Ascending` / `Descending` and `ThenAscending` / `ThenDescending` | [`SeekDefinition`](#seekdefinition), [`PaginationQueryableExtensions`](#paginationqueryableextensions) |
| Filter by a spherical radius and order/page by computed distance | Validate `GeoBounds`, compose `GeoCoordinateExpressions.WithinRadius(...)` and `DistanceMetersTo(...)`, then use the distance expression in `SeekDefinition.Ascending(...)` | [`GeoCoordinateExpressions`](#geocoordinateexpressions), [`PaginationQueryableExtensions`](#paginationqueryableextensions) |

## Common traps

- Do not hide overdue/date predicates inside repositories when the domain needs a reusable concept. Put the predicate in a `Specification<T>` and let repositories consume it.
- For EF `IQueryable` predicates over `Maybe<T>`, prefer `MaybeQueryableExtensions.WhereXxx` helpers over sentinel `GetValueOrDefault(...)` expressions when there is a matching helper.
- Under `AddTrellisUnitOfWork<TContext>()`, repositories stage changes only; the mediator transaction behavior commits.
- `WithinBounds` is only a conservative rectangular prefilter. Use `WithinRadius` when exact spherical membership matters; it combines that prefilter with an exact distance predicate.
- A distance cursor is valid only for the same origin, radius, filters, sort directions, and distance-algorithm version. Replace the seek definition's codec with a query-bound codec via `WithCodec`; do not accept a default `(distance, id)` cursor across changed query context.
- **Composite value objects need a parameterless constructor for EF Core materialization.** `[OwnedEntity]` (on a `partial` class with `{ get; private set; }` properties) generates a private one. `[OwnedEntity]` is **optional** (and, despite its name, does not make the type owned): composite value objects are mapped as complex types by convention (from `ValueObject` inheritance), not by the attribute — the attribute exists *only* to generate the parameterless constructor. So you have two equivalent options: annotate with `[OwnedEntity]`, **or** declare a private parameterless constructor yourself (as `Money` does). A mapped composite value object with neither fails fast at model-build with an actionable `TrellisPersistenceMappingException` naming the type — replacing EF Core's cryptic "No suitable constructor was found".
  - **`[OwnedEntity]` is convenient but not EF-free; the hand-written constructor is.** The attribute is a type in `Trellis.EntityFrameworkCore`, so a class that *applies* `[OwnedEntity]` makes its assembly reference `Trellis.EntityFrameworkCore` — and EF Core comes along as a transitive dependency. `ReferenceOutputAssembly="false"` does not strip a reference to a type you actually use, so it does not change this. Referencing the package **analyzer-only** (`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`) is still the right way to pull *just the bundled generators* — the `[OwnedEntity]` constructor generator and the `partial Maybe<T>` generator — into a domain layer, and is required if that layer uses `partial Maybe<T>` properties; but a layer that *applies* `[OwnedEntity]` is not EF-free regardless. For a domain value object that must stay genuinely free of any EF Core dependency, declare the `private` parameterless constructor by hand (as `Money` does) — that uses no type from `Trellis.EntityFrameworkCore` and needs no reference to it at all.
- **`Maybe<T>` natural-form equality (`c.Phone == Maybe.From(value)`, `c.Phone == Maybe<T>.None`).** Translates correctly when `AddTrellisInterceptors()` is registered. The companion `MaybeEvaluatableExpressionFilterPlugin` keeps the three literal operand shapes — `Maybe<T>.None`, `default(Maybe<T>)`, and `Maybe.From(value)` — un-funcletized so `MaybeExpressionRewriter` translates `== Maybe.From(value)` to `_field = @p` and `== Maybe<T>.None` to `_field IS NULL`. **Do not** compare against a captured `Maybe<T>` local (e.g., `var m = Maybe.From(value); .Where(c => c.Phone == m)`); funcletization extracts the local to a `QueryParameterExpression` and the rewriter throws `InvalidOperationException` (a strict improvement over the historic silent `IS NULL` miss-query). Inline `Maybe.From(value)` at the comparison site, or use `MaybeQueryableExtensions.WhereEquals(c => c.Phone, value)`.
- **Do not project a bare `Maybe<T>` property in a `.Select(c => c.Phone)` clause inside EF queries.** `MaybeQueryInterceptor` rewrites bare `c.Phone` to `EF.Property<T?>(c, "_phone")`, which changes the projection's lambda return type from `Maybe<T>` to `T?` and produces an EF translation error. Project the storage value instead via `.Select(c => c.Phone.GetValueOrDefault(default))` (with `AddTrellisInterceptors()` registered) or fetch the entity and read `Phone` after materialization.

### `Maybe<T>` query shape decision table

Use this table before writing predicates over `Maybe<T>` so fake repositories, EF SQL translation, and analyzers agree.

| Code location | Preferred shape | Required setup / caveat |
|---|---|---|
| Reusable `Specification<T>.ToExpression()` used by both EF and `FakeRepository<T,TId>` | Use a natural expression that does not duplicate fake-only logic, usually `x.M.GetValueOrDefault(sentinel) < value` or a parenthesized immediate guard `(x.M.HasValue && x.M.Value < value)`. | EF translation requires `ApplyTrellisConventions(...)` or `ApplyTrellisConventionsFor<TContext>()` plus `optionsBuilder.AddTrellisInterceptors()`. |
| Ad-hoc EF `IQueryable<T>` filtering or ordering | Prefer `WhereHasValue(x => x.M, value => value < cutoff)`, `WhereHasValue(x => x.M)`, `WhereNone`, `WhereEquals`, `OrderByMaybe`, etc. | These helpers target the mapped storage member directly and do not require the `MaybeQueryInterceptor` for that specific predicate. Scalar value-object `.Value` access still requires `ScalarValueQueryInterceptor` (included in `AddTrellisInterceptors()`). |
| Projection after filtering for presence | Filter first with `.Where(x => x.M.HasValue)` or `.WhereHasValue(x => x.M)`, then project the value. | This is the shape TRLS013 can recognize; projecting `.Value` before a presence filter is unsafe. |
| `ExecuteUpdate` over `Maybe<T>` | Use `SetMaybeValue(...)` or `SetMaybeNone(...)`. | Works for scalar and composite values. Composites that stay owned are not supported (EF Core reports a `SetProperty` translation error), and `SetMaybeValue` fails for a value stored with a [discriminator](#value-object-storage-and-migrations). |

Never write a different predicate for `FakeRepository` than for EF. If a reusable concept matters to the domain, put it in a `Specification<T>` and run the same expression in both paths.

## Types

### `DbContextOptionsBuilderExtensions`

```csharp
public static class DbContextOptionsBuilderExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static DbContextOptionsBuilder<TContext> AddTrellisInterceptors<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder) where TContext : DbContext` | `DbContextOptionsBuilder<TContext>` | Registers singleton `MaybeQueryInterceptor`, `ScalarValueQueryInterceptor`, internal `AggregateETagInterceptor`, and singleton `EntityTimestampInterceptor`. |
| `public static DbContextOptionsBuilder AddTrellisInterceptors(this DbContextOptionsBuilder optionsBuilder)` | `DbContextOptionsBuilder` | Non-generic overload for the same singleton interceptor set. |
| `public static DbContextOptionsBuilder<TContext> AddTrellisInterceptors<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder, TimeProvider? timeProvider) where TContext : DbContext` | `DbContextOptionsBuilder<TContext>` | Registers the same interceptor set, but creates a **new** `EntityTimestampInterceptor(timeProvider)` for this call. |
| `public static DbContextOptionsBuilder AddTrellisInterceptors(this DbContextOptionsBuilder optionsBuilder, TimeProvider? timeProvider)` | `DbContextOptionsBuilder` | Non-generic overload that creates a new `EntityTimestampInterceptor(timeProvider)` for this call. |

Repeated calls with the same (or default) `TimeProvider` are idempotent; a subsequent call with a conflicting `TimeProvider` throws `InvalidOperationException`. Calling `AddTrellisInterceptors` multiple times on the same options builder registers each Trellis interceptor exactly once. Consumer-supplied interceptors registered separately via `optionsBuilder.AddInterceptors(...)` are preserved.

### `ModelConfigurationBuilderExtensions`

```csharp
public static class ModelConfigurationBuilderExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static ModelConfigurationBuilder ApplyTrellisConventions(this ModelConfigurationBuilder configurationBuilder, params Assembly[] assemblies)` | `ModelConfigurationBuilder` | Scans the supplied assemblies plus `Trellis.Core`, `Trellis.Primitives`, and `Trellis.Authorization`, registers scalar converters (including `ActorId` so `CreatedByActorId` audit fields work with no extra hand-in), collects composite value objects from those assemblies only, and adds internal conventions for `Maybe<T>`, composite value objects, `Money`, aggregate ETags, transient aggregate properties, and constructor-bound value-object properties (scalar and symbolic enum). |
| `public static ModelConfigurationBuilder ApplyTrellisConventionsCore(this ModelConfigurationBuilder configurationBuilder, IEnumerable<(Type ClrType, Type ProviderType)> scalars, IEnumerable<Type> composites)` | `ModelConfigurationBuilder` | Low-level helper used by the reflection-based `ApplyTrellisConventions` overload. Registers the supplied scalar converters via `Type.MakeGenericType`, then delegates to `AddTrellisCoreConventions`. |
| `public static ModelConfigurationBuilder AddTrellisScalarConverter<TClr, TProvider>(this ModelConfigurationBuilder configurationBuilder) where TClr : class where TProvider : notnull` | `ModelConfigurationBuilder` | Reflection-free strongly typed helper that registers `TrellisScalarConverter<TClr, TProvider>` for `TClr` properties. Emitted by the source generator; no `MakeGenericType` at runtime. |
| `public static ModelConfigurationBuilder AddTrellisCoreConventions(this ModelConfigurationBuilder configurationBuilder, IEnumerable<Type> composites)` | `ModelConfigurationBuilder` | Adds the fixed Trellis conventions (`ScalarValueObjectPropertyConvention`, `MaybeConvention`, `CompositeValueObjectConvention`, `MoneyConvention`, `AggregateETagConvention`, `AggregateTransientPropertyConvention`, `ValueObjectMappingGuardConvention`). `composites` is an array of pre-closed `Type` tokens supplied by the caller. |

### `GeneratedTrellisConventions` (source-generated)

Installing `Trellis.EntityFrameworkCore` also attaches the bundled `Trellis.EntityFrameworkCore.Generator.dll` analyzer. In the consuming project, that generator emits:

```csharp
namespace Trellis.EntityFrameworkCore;

public static class GeneratedTrellisConventions
{
    public static ModelConfigurationBuilder ApplyTrellisConventionsFor<TContext>(
        this ModelConfigurationBuilder configurationBuilder)
        where TContext : DbContext;
}
```

Use it from `ConfigureConventions` when you want compile-time discovery instead of runtime assembly scanning:

```csharp
protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
    configurationBuilder.ApplyTrellisConventionsFor<AppDbContext>();
```

The generator walks every concrete `DbContext` in the current compilation, follows instance `DbSet<T>` properties (any accessibility — `public`, `internal`, `private`, etc., as long as the entity type is accessible to the generator), recursively discovers reachable Trellis value objects through entity properties, unwraps `Maybe<T>`, nullable types, arrays, and common collection navigations, and emits explicit calls to `AddTrellisScalarConverter<TClr, TProvider>` plus `AddTrellisCoreConventions(...)`.

Scope limits:

- `TContext` must be a concrete, accessible `DbContext` defined in the current compilation.
- The reachability walk starts at that context's accessible `DbSet<T>` properties.
- Calling `ApplyTrellisConventionsFor<TContext>()` for a skipped context throws `InvalidOperationException`.
- This removes Trellis' assembly scan and `MakeGenericType` path, but the EF Core package itself still opts out of NativeAOT/trimming support.

### `DbContextExtensions`

Persistence conflict codes come from Core's frozen `FaultCodes` vocabulary:
`DuplicateKey` (`duplicate.key`), `ReferentialIntegrity` (`referential.integrity`),
`RetryAborted` (`retry.aborted`), and `RetryExhausted` (`retry.exhausted`). Match these constants,
not `Detail`. A losing unique-index insert race surfaces as `Error.Conflict` with
`FaultCodes.DuplicateKey` (409 under the default ASP mapping). This is distinct from a stale
rowversion's `FaultCodes.ConcurrentModification`. `TryInsertUniqueAsync` only converts duplicate-key
violations; foreign-key and concurrency exceptions still propagate.

```csharp
public static class DbContextExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static Task<Result<int>> SaveChangesResultAsync(this DbContext context, CancellationToken cancellationToken = default)` | `Task<Result<int>>` | Convenience overload for `SaveChangesResultAsync(context, true, cancellationToken)`. |
| `public static Task<Result<int>> SaveChangesResultAsync(this DbContext context, bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)` | `Task<Result<int>>` | Wraps `SaveChangesAsync`; maps `DbUpdateConcurrencyException` to `new Error.Conflict(Resource: null, Code: FaultCodes.ConcurrentModification)`, duplicate-key `DbUpdateException` to `new Error.Conflict(Resource: null, Code: FaultCodes.DuplicateKey)`, and foreign-key `DbUpdateException` to `new Error.Conflict(Resource: null, Code: FaultCodes.ReferentialIntegrity)`. |
| `public static Task<Result<Unit>> SaveChangesResultUnitAsync(this DbContext context, CancellationToken cancellationToken = default)` | `Task<Result<Unit>>` | Saves changes and discards the row count. |
| `public static Task<Result<Unit>> SaveChangesResultUnitAsync(this DbContext context, bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)` | `Task<Result<Unit>>` | Saves changes with explicit `acceptAllChangesOnSuccess`. |

### `DbContextRetryExtensions`

```csharp
public static class DbContextRetryExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static Task<Result<Unit>> SaveChangesWithRetryAsync(this DbContext db, Func<DbUpdateException, bool> shouldRetry, Func<IReadOnlyList<EntityEntry>, int, CancellationToken, ValueTask<bool>> regenerate, int maxAttempts = 3, CancellationToken cancellationToken = default)` | `Task<Result<Unit>>` | Saves changes. On `DbUpdateException` classified retryable by `shouldRetry`, detaches **only** the entries reported by `DbUpdateException.Entries` (never the full change tracker — sibling aggregates pending in the change tracker, including entries promoted via `entry.State = Added`, are preserved), invokes `regenerate(entries, attempt, ct)` so the caller can mutate the conflicting entities' natural keys in place, re-`Add`s them, and retries up to `maxAttempts` total attempts (initial + retries). `DbUpdateConcurrencyException` is mapped to `new Error.Conflict(Resource: null, Code: FaultCodes.ConcurrentModification)` **without** calling `shouldRetry` (regenerating a natural key cannot resolve a stale rowversion). When `shouldRetry` returns false, non-retryable `DbUpdateException`s are mapped exactly like `SaveChangesResultAsync`: duplicate → `FaultCodes.DuplicateKey`, FK → `FaultCodes.ReferentialIntegrity`, unrecognised → rethrown. Only `Added` entries are supported — if `ex.Entries` contains a non-`Added` entry, throws `InvalidOperationException` (Modified retries lose original values, `IsModified` flags, and temporary-value metadata across the detach/re-attach cycle). When `regenerate` returns false, conflicting entries remain detached and the method returns `Error.Conflict` with reason code `FaultCodes.RetryAborted`. When `maxAttempts` is exhausted, no detach is performed on the final attempt and the method returns `Error.Conflict` with reason code `FaultCodes.RetryExhausted`. The helper's exhaust/abort paths use these neutral reason codes (distinct from the caller-classifier-related `FaultCodes.DuplicateKey` / `FaultCodes.ReferentialIntegrity` codes) so a broader `shouldRetry` classifier does not surface a misleading duplicate-key code on exhaust/abort. `attempt` is 1-based and equals the regenerate-call number. The duplicate-key / foreign-key `Error.Conflict` values returned by this helper carry `ConstraintName` / `ConstraintTableName` telemetry fields populated by `DbExceptionClassifier.ExtractConstraintIdentity` (see [`DbExceptionClassifier`](#dbexceptionclassifier)). |

### `DbContextIdempotencyExtensions`

```csharp
public static class DbContextIdempotencyExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static Task<Result<TEntity>> TryInsertUniqueAsync<TEntity>(this DbContext context, TEntity entity, CancellationToken cancellationToken = default) where TEntity : class` | `Task<Result<TEntity>>` | Adds `entity` to `context` and persists it; converts a unique-constraint violation into `Result.Fail<TEntity>(new Error.Conflict(Resource: null, Code: FaultCodes.DuplicateKey) { Detail = "A record with the same unique value already exists.", ConstraintName, ConstraintTableName })`. On the duplicate path, every entry the call newly attached as `Added` (root plus any owned / dependent entries from the navigation graph) is detached, and any already-tracked entry that `context.Add` flipped to `Added` (e.g., a row the context loaded earlier) is restored to its prior state — so the change tracker is left exactly as the caller saw it on entry. On success, returns `Result.Ok(entity)` with EF-populated generated values (PK, row version, sequence columns) in place on the same instance. Foreign-key violations, `DbUpdateConcurrencyException`, connection-level exceptions, and `OperationCanceledException` propagate so retry policies see them. The helper requires a clean `DbContext` on entry: throws `InvalidOperationException` when `context.ChangeTracker.HasChanges()` is `true` so a duplicate-key violation cannot be mis-attributed to the inserted entity. Constraint identity comes from `DbExceptionClassifier.ExtractConstraintIdentity`. |

### `QueryableExtensions`

```csharp
public static class QueryableExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static Task<Maybe<T>> FirstOrDefaultMaybeAsync<T>(this IQueryable<T> query, CancellationToken cancellationToken = default) where T : class` | `Task<Maybe<T>>` | Returns the first match or `Maybe<T>.None`. |
| `public static Task<Maybe<T>> FirstOrDefaultMaybeAsync<T>(this IQueryable<T> query, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : class` | `Task<Maybe<T>>` | Returns the first predicate match or `Maybe<T>.None`. |
| `public static Task<Maybe<T>> SingleOrDefaultMaybeAsync<T>(this IQueryable<T> query, CancellationToken cancellationToken = default) where T : class` | `Task<Maybe<T>>` | Returns the single match or `Maybe<T>.None`; throws if more than one element matches. |
| `public static Task<Maybe<T>> SingleOrDefaultMaybeAsync<T>(this IQueryable<T> query, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : class` | `Task<Maybe<T>>` | Returns the single predicate match or `Maybe<T>.None`; throws if more than one element matches. |
| `public static Task<Result<T>> FirstOrDefaultResultAsync<T>(this IQueryable<T> query, Error notFoundError, CancellationToken cancellationToken = default) where T : class` | `Task<Result<T>>` | Returns the first match or **the exact `notFoundError` supplied by the caller**. |
| `public static Task<Result<T>> FirstOrDefaultResultAsync<T>(this IQueryable<T> query, Expression<Func<T, bool>> predicate, Error notFoundError, CancellationToken cancellationToken = default) where T : class` | `Task<Result<T>>` | Returns the first predicate match or **the exact `notFoundError` supplied by the caller**. |
| `public static IQueryable<T> Where<T>(this IQueryable<T> query, Specification<T> specification) where T : class` | `IQueryable<T>` | Applies a Trellis specification expression to the query. |

### `GeoCoordinateExpressions`

```csharp
public static class GeoCoordinateExpressions
```

Builds storage-layout-neutral expression trees for spherical nearby queries. Callers supply
separate latitude and longitude selectors, so the entity can use scalar columns, an owned
coordinate, or another translatable projection. Selector bodies are inlined into one entity
parameter; the generated tree contains no `Expression.Invoke`.
All three methods constrain `TEntity : class`.

| Signature | Returns | Description |
| --- | --- | --- |
| `public static Expression<Func<TEntity, double>> DistanceMetersTo<TEntity>(Expression<Func<TEntity, double>> latitudeSelector, Expression<Func<TEntity, double>> longitudeSelector, GeoCoordinate origin)` | `Expression<Func<TEntity, double>>` | Great-circle distance in meters using the same haversine calculation and `GeoCoordinate.MeanEarthRadiusMeters` constant as the in-memory primitive. Handles antimeridian endpoint equivalence and same-pole coordinates. |
| `public static Expression<Func<TEntity, bool>> WithinBounds<TEntity>(Expression<Func<TEntity, double>> latitudeSelector, Expression<Func<TEntity, double>> longitudeSelector, GeoBounds bounds)` | `Expression<Func<TEntity, bool>>` | Inclusive conservative prefilter over the one or two non-wrapping boxes in `bounds`. It can return false positives and never performs the exact radius check. |
| `public static Expression<Func<TEntity, bool>> WithinRadius<TEntity>(Expression<Func<TEntity, double>> latitudeSelector, Expression<Func<TEntity, double>> longitudeSelector, GeoBounds bounds)` | `Expression<Func<TEntity, bool>>` | Combines `WithinBounds` with provider-evaluated `DistanceMetersTo <= bounds.RadiusMeters`, preserving the cheap broad filter and spherical membership in one translatable predicate. |

All selectors, `origin`, and `bounds` are required; null is a programming error and throws
`ArgumentNullException`. Coordinate/radius input should be validated with
`GeoCoordinate.TryCreate` and `GeoBounds.TryCreate` before building an expression.
Search-specific origins, radii, and box endpoints are emitted as captured member accesses
so EF Core parameterizes them instead of creating one query/SQL shape per search value.
The structural shape still differs between ordinary/pole bounds (one box) and an
antimeridian crossing (two boxes).

```csharp
using Microsoft.EntityFrameworkCore;
using Trellis;
using Trellis.EntityFrameworkCore;
using Trellis.Primitives;

GeoBounds bounds = GeoBounds.Create(origin, radiusMeters);

var withinRadius = GeoCoordinateExpressions.WithinRadius<Venue>(
    venue => venue.Latitude,
    venue => venue.Longitude,
    bounds);
var distance = GeoCoordinateExpressions.DistanceMetersTo<Venue>(
    venue => venue.Latitude,
    venue => venue.Longitude,
    bounds.Center);

var seek = SeekDefinition.Ascending(distance)
    .ThenAscending(venue => venue.Id);

Result<Page<Venue>> page = await db.Venues
    .AsNoTracking()
    .Where(withinRadius)
    .ToPageAsync(request, seek, cancellationToken: ct);
```

**Translation contract.** `WithinBounds` uses ordinary comparisons. The exact helpers also
use provider mappings for `Math.Sin`, `Math.Cos`, `Math.Sqrt`, `Math.Asin`, and conditional
expressions. SQLite and SQL Server execution is covered by this package's integration tests;
verify the complete filter, ordering, boundary projection, and seek query for any other
provider. Translation failures propagate — Trellis does not switch to client evaluation.
These helpers use spherical arithmetic over ordinary numeric columns; they do not use or
create spatial indexes. For ellipsoidal or provider-native spatial semantics, use the
provider's spatial APIs. Provider transcendental functions can round differently from the
in-memory `SinPi`/`CosPi` calculation at an exactly represented radius boundary. When the
application requires a physical inclusion tolerance, add that tolerance to the radius
before creating `GeoBounds`; do not assume provider and client results are bit-identical.

**Cursor context is caller-owned.** The default codec above serializes only
`(distance, id)`. Before exposing such a cursor, replace it with `seek.WithCodec(...)` and
bind canonical identity for the origin, radius, all other filters, sort directions, and an
algorithm/version marker. A cursor from a different nearby query must fail decoding rather
than resume against changed semantics. See
[Recipe 40](recipes/recipe-40-computed-pagination.md).

### `PaginationQueryableExtensions`

```csharp
public static class PaginationQueryableExtensions
```

Forward pagination over an authorized, pre-filtered `IQueryable<T>`. A typed seek definition owns ordering, boundary extraction, and the matching lexicographic predicate; `ToPageAsync` decodes state, applies that definition, fetches `Applied + 1` rows, and assembles `Page<T>`. It does not honor a conflicting caller-supplied `OrderBy`: put the complete ordering in the definition.

**Database-projected boundaries.** The definition retains the key selector expressions and projects their values alongside each row in the database query. The next cursor uses that projected state from the last retained row; selectors are not compiled or re-evaluated against materialized entities. The same expressions drive ordering, seeking, and state projection, so provider-translated functions (for example `EF.Functions.Collate`) can participate when the provider supports the complete query. Never assume that a C# recomputation of a SQL expression has equivalent semantics.

| Signature | Returns | Description |
| --- | --- | --- |
| `public static Task<Result<Page<T>>> ToPageAsync<T, TState>(this IQueryable<T> source, PageSize pageSize, Cursor? cursor, SeekDefinition<T, TState> seek, string? cursorFieldName = null, CancellationToken cancellationToken = default) where T : class where TState : notnull` | `Task<Result<Page<T>>>` | Decodes with `seek.Codec`; null cursor means no boundary. Invalid input fails before database execution. A continuation is encoded from the last retained row only when over-fetch proves there is another page. |
| `public static Task<Result<Page<T>>> ToPageAsync<T, TState>(this IQueryable<T> source, PageRequest request, SeekDefinition<T, TState> seek, string? cursorFieldName = null, CancellationToken cancellationToken = default) where T : class where TState : notnull` | `Task<Result<Page<T>>>` | Uses validated `request.Size` and `request.Cursor`. Pass the same custom cursor field name used at request validation; `PageRequest` does not retain field-name overrides. |
| `public static Task<Result<Page<T>>> ToPageAsync<T, TKey>(this IQueryable<T> source, PageSize pageSize, Cursor? cursor, Expression<Func<T, TKey>> keySelector, string? cursorFieldName = null, CancellationToken cancellationToken = default) where T : class where TKey : notnull, IComparable<TKey>, IParsable<TKey>` | `Task<Result<Page<T>>>` | Retained single-key ascending convenience; wraps `SeekDefinition.Ascending(keySelector)`. The built-in scalar codec also requires `IFormattable` or `string`, checked at factory creation. |

**Failure boundary.** Built-in codec failures return `Error.InvalidInput` with reason `cursor.malformed` on `cursorFieldName ?? "cursor"`. Optional decoding uses `CursorCodec.TryDecodeOptional`: only an absent cursor means the first page; a custom codec returning successful null state throws `InvalidOperationException` rather than silently restarting pagination. Null source/size/request/seek/key arguments are programming errors (`ArgumentNullException`). `PageSize` is now a sealed record class: there is no default-struct size to repair. Cancellation, provider translation/connection failures, and codec exceptions caused by invalid server state propagate; they are not relabeled malformed client input.

**Value-object Id projection** (`c => c.Id.Value`) requires `AddTrellisInterceptors()` on the `DbContextOptionsBuilder` so the `ScalarValueQueryInterceptor` rewrites the projection for EF translation. See [`DbContextOptionsBuilderExtensions`](#dbcontextoptionsbuilderextensions) and [`ScalarValueQueryInterceptor`](#scalarvaluequeryinterceptor).

### `SeekDefinition`

```csharp
public static class SeekDefinition
{
    public static SeekDefinition<T, TKey> Ascending<T, TKey>(
        Expression<Func<T, TKey>> key)
        where T : class where TKey : notnull, IComparable<TKey>, IParsable<TKey>;
    public static SeekDefinition<T, TKey> Ascending<T, TKey>(
        Expression<Func<T, TKey>> key, ICursorCodec<TKey> codec)
        where T : class where TKey : notnull, IComparable<TKey>;
    public static SeekDefinition<T, TKey> Descending<T, TKey>(
        Expression<Func<T, TKey>> key)
        where T : class where TKey : notnull, IComparable<TKey>, IParsable<TKey>;
    public static SeekDefinition<T, TKey> Descending<T, TKey>(
        Expression<Func<T, TKey>> key, ICursorCodec<TKey> codec)
        where T : class where TKey : notnull, IComparable<TKey>;
}
```

Factories start a definition with a scalar or explicit codec. Custom codecs remove the `IParsable<TKey>` requirement, not the need for provider-translatable comparisons. The helpers require no DI registration.

A key may be a scalar value object directly (`SeekDefinition.Ascending<Dish, DishId>(d => d.Id)`) or its provider value (`d => d.Id.Value`); both page identically, and `.Value` remains the documented spelling in the cookbook. For a scalar value object or `RequiredEnum` key, the seek predicate converts both sides to the provider value (for example `Guid` or `string`) through the type's implicit conversion before comparing, because the database orders the provider value and no provider translates `CompareTo(object)`. A `RequiredEnum` key therefore seeks by its stored string, which matches the database order but not its declaration-order `CompareTo`.

### `SeekDefinition<T, TState>`

```csharp
public sealed class SeekDefinition<T, TState> where T : class where TState : notnull
{
    public ICursorCodec<TState> Codec { get; }
    public SeekDefinition<T, TState> WithCodec(ICursorCodec<TState> codec);

    public SeekDefinition<T, (TState Primary, TKey Secondary)> ThenAscending<TKey>(
        Expression<Func<T, TKey>> key)
        where TKey : notnull, IComparable<TKey>, IParsable<TKey>;
    public SeekDefinition<T, (TState Primary, TKey Secondary)> ThenAscending<TKey>(
        Expression<Func<T, TKey>> key, ICursorCodec<TKey> codec)
        where TKey : notnull, IComparable<TKey>;
    public SeekDefinition<T, (TState Primary, TKey Secondary)> ThenDescending<TKey>(
        Expression<Func<T, TKey>> key)
        where TKey : notnull, IComparable<TKey>, IParsable<TKey>;
    public SeekDefinition<T, (TState Primary, TKey Secondary)> ThenDescending<TKey>(
        Expression<Func<T, TKey>> key, ICursorCodec<TKey> codec)
        where TKey : notnull, IComparable<TKey>;
}
```

Each `ThenAscending` / `ThenDescending` returns a new definition, combines the ordering and seek predicate, and composes codecs. State nests: two keys produce `(first, second)`; three produce `((first, second), third)`. `WithCodec` returns a definition with unchanged ordering/extraction and a replacement codec for the **same** `TState`; use it to bind context or protect tokens. It does not add query filters or validate authorization automatically.

```csharp
using Microsoft.EntityFrameworkCore;
using Trellis;
using Trellis.EntityFrameworkCore;

var seek = SeekDefinition.Descending<Order, DateTimeOffset>(o => o.CreatedAt)
    .ThenAscending(o => o.Id.Value);

Result<Page<Order>> page = await PageRequest.TryCreate(cursor, limit)
    .BindAsync(request => db.Orders.AsNoTracking()
        .ToPageAsync(request, seek, cancellationToken: ct));
```

For descending time / ascending ID, the continuation predicate is `CreatedAt < boundaryTime || (CreatedAt == boundaryTime && Id > boundaryId)` using the provider's equivalent ID comparison. All-equal rows are excluded.

**Ordering contract.** End with a stable, unique key; a non-unique final ordering skips rows tied at the boundary. Null keys are unsupported. Mutable sort values or concurrent writes can still change membership between requests — pagination creates no snapshot. Descending is forward traversal in a descending order, **not** a previous-page operation; `Previous` remains null.

**Provider contract.** Numeric/date-like keys use relational expressions where supported; other comparable keys (including GUID/string) use `CompareTo`. Verify translation of ordering, seeking, and boundary projection, and that `ORDER BY`, equality, and seek comparisons have matching semantics for your provider/collation/key type. Trellis does not fall back to client-side filtering or boundary recomputation. A value converter alone does not guarantee that a provider can translate an arbitrary comparison method.

For translated spherical distance, compose
[`GeoCoordinateExpressions`](#geocoordinateexpressions) directly with the seek definition.
For computed ordering that cannot be translated, use a caller-owned, bounded algorithm and
Core's typed codec/page assembly; see
[Recipe 40](recipes/recipe-40-computed-pagination.md).
Do not materialize an unbounded table just to bypass translation.

### `RepositoryBase<TAggregate, TId>`

```csharp
public abstract class RepositoryBase<TAggregate, TId>
    where TAggregate : Aggregate<TId>
    where TId : notnull
```

Abstract generic repository base class for EF Core aggregate persistence. Provides standard read and staging methods. Repositories stage changes to the change tracker; the `IUnitOfWork` (typically driven by a pipeline behavior) is responsible for committing staged changes.

#### Properties

| Name | Type | Description |
| --- | --- | --- |
| `protected DbSet<TAggregate> DbSet` | `DbSet<TAggregate>` | The EF Core `DbSet` for this aggregate type. |
| `protected DbContext Context` | `DbContext` | The underlying `DbContext`. Use sparingly — prefer repository methods. |

#### Read Methods

| Signature | Returns | Description |
| --- | --- | --- |
| `public virtual Task<Maybe<TAggregate>> FindByIdAsync(TId id, CancellationToken ct = default)` | `Task<Maybe<TAggregate>>` | Finds a tracked aggregate by ID. Returns `Maybe<T>.None` if not found. |
| `public virtual Task<IReadOnlyList<TAggregate>> QueryAsync(Specification<TAggregate> spec, CancellationToken ct = default)` | `Task<IReadOnlyList<TAggregate>>` | Queries aggregates matching the specification (no-tracking by default). |
| `public virtual Task<bool> ExistsAsync(TId id, CancellationToken ct = default)` | `Task<bool>` | Lightweight check for existence by ID (no-tracking, no materialization). |
| `public virtual Task<bool> ExistsAsync(Specification<TAggregate> spec, CancellationToken ct = default)` | `Task<bool>` | Checks whether any aggregate matches the specification. |
| `public virtual Task<int> CountAsync(Specification<TAggregate> spec, CancellationToken ct = default)` | `Task<int>` | Counts aggregates matching the specification. |

`FindByIdAsync` uses `BuildFindByIdQuery`; `ExistsAsync(TId, ...)` uses `BuildQueryBase`. Both respect the configured ID value converter.

#### Staging Methods (never call SaveChanges)

| Signature | Returns | Description |
| --- | --- | --- |
| `public virtual void Add(TAggregate aggregate)` | `void` | Stages a new aggregate for insertion. No-op if already tracked. |
| `public virtual void Remove(TAggregate aggregate)` | `void` | Stages an aggregate for deletion. |
| `public virtual Task<Result<Unit>> RemoveByIdAsync(TId id, CancellationToken ct = default)` | `Task<Result<Unit>>` | Looks up by ID via `DbSet.FindAsync` (avoids Include graphs) and stages for deletion. Returns not-found if absent. |

#### Virtual Hooks

| Signature | Description |
| --- | --- |
| `protected virtual IQueryable<TAggregate> BuildFindByIdQuery()` | Override to add `.Include()` or filters to the find-by-ID query. Defaults to `DbSet`. |
| `protected virtual IQueryable<TAggregate> BuildQueryBase()` | Override to add `.Include()` or filters to specification queries. Defaults to `DbSet.AsNoTracking()`. |
| `public virtual Task<IReadOnlyList<TAggregate>> QueryAsync(Specification<TAggregate> spec, CancellationToken ct)` | Override the public method itself when you need to add `.OrderBy(...)` / paging / `.AsSplitQuery()` etc. on top of the spec. **Use the `override` keyword** — declaring a same-named method without `override` triggers `CS0108: hides inherited member`. Inherited from the public method table above. |

#### Usage

```csharp
public class OrderRepository(DbContext context) : RepositoryBase<Order, OrderId>(context)
{
    protected override IQueryable<Order> BuildFindByIdQuery() =>
        DbSet.Include(o => o.LineItems);
}

// In a command handler (pipeline auto-commits on success):
var maybe = await _orders.FindByIdAsync(cmd.OrderId, ct);
return maybe
    .ToResult(() => new Error.NotFound(ResourceRef.For<Order>(cmd.OrderId)) { Detail = "Order not found." })
    .Bind(order => order.Ship());
// Tracked changes are committed automatically by TransactionalCommandBehavior.
```

### `IUnitOfWork`

```csharp
namespace Trellis; // Trellis.Persistence.Abstractions

public interface IUnitOfWork
```

> **Defined in `Trellis.Persistence.Abstractions`, not this package** — it is provider-neutral so non-EF stores can implement the same commit boundary. `Trellis.EntityFrameworkCore` references that package, so consumers get the interface transitively and need no extra `PackageReference`. The canonical contract lives in [`trellis-api-persistence-abstractions.md`](trellis-api-persistence-abstractions.md#iunitofwork); it is restated here because EF Core is where most consumers meet it.

Abstraction over the commit boundary for staged changes. Repositories stage changes; calling `CommitAsync` persists them. In the standard Trellis pipeline, commit is handled automatically by `TransactionalCommandBehavior`. Inject `IUnitOfWork` directly only in non-pipeline scenarios (background jobs, integration tests).

| Signature | Returns | Description |
| --- | --- | --- |
| `Task<Result<Unit>> CommitAsync(CancellationToken ct = default)` | `Task<Result<Unit>>` | Persists staged changes or defers at depth > 1. Surfaces concurrency, duplicate-key, and FK errors as `Error`. |
| `IUnitOfWorkScope BeginScope()` | `IUnitOfWorkScope` | Begins a depth-aware scope; only the outermost accepted commit persists. An ignored inner failure can still leave changes that the owner saves; scopes do not provide rollback. |

### `EfUnitOfWork<TContext>`

```csharp
public class EfUnitOfWork<TContext> : IUnitOfWork, ITrackedAggregateSource
    where TContext : DbContext
```

EF Core implementation of `IUnitOfWork`. Delegates to `DbContextExtensions.SaveChangesResultUnitAsync` which maps `DbUpdateConcurrencyException` → `new Error.Conflict(Resource: null, Code: FaultCodes.ConcurrentModification)`, duplicate-key → `new Error.Conflict(Resource: null, Code: FaultCodes.DuplicateKey)`, and FK violations → `new Error.Conflict(Resource: null, Code: FaultCodes.ReferentialIntegrity)`. Tracks scope depth via an internal counter; `CommitAsync` defers when depth > 1.

Also implements [`ITrackedAggregateSource`](trellis-api-core.md#itrackedaggregatesource): captures the `IAggregate` instances tracked by the `ChangeTracker` immediately before each `SaveChangesAsync` call. The snapshot is cleared before save and only assigned on success, so `CommittedAggregates` is empty before any commit, empty after a failed or thrown commit, unchanged during accepted deferred nested commits, and replaced on the next successful outer commit. Consumed by `Trellis.Mediator.TrackedAggregateDomainEventDispatchBehavior<,>`.

| Signature | Returns | Description |
| --- | --- | --- |
| `public EfUnitOfWork(TContext context)` | — | Captures the resolved `TContext` instance. Throws `ArgumentNullException` when `context` is null. Registered as scoped by `AddTrellisUnitOfWork<TContext>()`. |
| `public Task<Result<Unit>> CommitAsync(CancellationToken cancellationToken = default)` | `Task<Result<Unit>>` | At depth 0/1, snapshots tracked aggregates and assigns them only after a successful save. At depth > 1, returns success without writing or changing the snapshot. |
| `public IUnitOfWorkScope BeginScope()` | `IUnitOfWorkScope` | Increments the scope-depth counter and captures `IsOwner` (true only at depth 1); `Dispose()` decrements the counter without committing. Counter operations use `Interlocked`, but concurrent commands sharing the context/unit of work remain unsupported. |
| `public IReadOnlyList<IAggregate> CommittedAggregates { get; }` | `IReadOnlyList<IAggregate>` | Snapshot of aggregates the most recent successful commit persisted. Empty by default. |

### `TransactionalCommandBehavior<TMessage, TResponse>`

```csharp
namespace Trellis.Mediator; // Trellis.Mediator

public sealed class TransactionalCommandBehavior<TMessage, TResponse>
    : IPipelineBehavior<TMessage, TResponse>
    where TMessage : ICommand<TResponse>
    where TResponse : IResult, IFailureFactory<TResponse>
```

> **Defined in `Trellis.Mediator`, not this package.** It depends only on `IUnitOfWork`, so it works over any store, not just EF Core; `AddTransactionalCommandBehavior()` in `Trellis.Mediator` is the provider-neutral registration, and `AddTrellisUnitOfWork<TContext>()` below is the EF-specific helper that calls it. `Trellis.EntityFrameworkCore` references `Trellis.Mediator`, so no extra `PackageReference` is needed. See [`trellis-api-mediator.md`](trellis-api-mediator.md#trellismediatortransactionalcommandbehaviorservicecollectionextensions) for the registration surface.

Pipeline behavior that opens a unit-of-work scope, awaits the handler and any selected
inside-transaction behaviors, then commits their final success or explicit
`IPersistOnFailure { PersistOnFailure: true }` response. Queries are skipped.
Commit failures replace that response. EF Core's implicit transaction around the
single save atomically persists all staged changes sharing the context.

Use `AddInsideTransactionBehavior` for application work that must finish before the
commit decision. Behaviors own their result checks and cleanup, and stage rather than
save independently. Returning an ordinary failure skips this invocation's commit; it
does not roll back tracked state or permanently prevent an outer/later commit.
See the [placement contract](trellis-api-mediator.md#insidetransactionbehaviorservicecollectionextensions)
and [checkpoint recipe](recipes/recipe-16-unit-of-work.md#same-commit-audit-staging).

> **Important:** This behavior is **not** registered by `Trellis.Mediator.ServiceCollectionExtensions.AddTrellisBehaviors()`. Consumers of `Trellis.EntityFrameworkCore` must register it explicitly via `AddTrellisUnitOfWork<TContext>()` (see below). Ordering is independent versus `AddTrellisBehaviors()` and domain-event dispatch helpers: the transaction behavior is rehomed inside outer behaviors and around explicitly selected inside-transaction behaviors — so commit failures remain visible to outer logging/tracing/exception behaviors.

The authorization dispatch context wraps static and direct/via resource gates before
validation, event dispatch, and this commit behavior. Actor-aware handlers therefore
receive the actor/resource checked by that dispatch before any commit. This does not open
a database transaction around authorization reads or close ownership TOCTOU windows.
Typed/scanned resource registration before or after unit-of-work registration preserves
authorization-before-commit order.

| Signature | Returns | Description |
| --- | --- | --- |
| `public TransactionalCommandBehavior(IUnitOfWork unitOfWork)` | Captures the scoped unit of work resolved alongside the handler. Throws `ArgumentNullException` for null `unitOfWork`. |
| `public async ValueTask<TResponse> Handle(TMessage message, MessageHandlerDelegate<TMessage, TResponse> next, CancellationToken cancellationToken)` | `ValueTask<TResponse>` | Opens `BeginScope`, awaits the enclosed application behaviors and handler, then commits on their final success or explicit persist-on-failure response. A commit error replaces that response. Ordinary failure or exception skips this commit. |

### `UnitOfWorkServiceCollectionExtensions`

```csharp
public static class UnitOfWorkServiceCollectionExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static IServiceCollection AddTrellisUnitOfWork<TContext>(this IServiceCollection services) where TContext : DbContext` | `IServiceCollection` | Registers `EfUnitOfWork<TContext>` as `IUnitOfWork` (and forwards it as `ITrackedAggregateSource` for `Trellis.Mediator.TrackedAggregateDomainEventDispatchBehavior<,>`) and adds the open-generic `TransactionalCommandBehavior<,>` pipeline behavior. See *Behavioral notes: AddTrellisUnitOfWork<TContext>* below. |
| `public static IServiceCollection AddTrellisUnitOfWorkWithoutBehavior<TContext>(this IServiceCollection services) where TContext : DbContext` | `IServiceCollection` | Registers `EfUnitOfWork<TContext>` without the pipeline behavior (also forwarded as `ITrackedAggregateSource`). Use for manual commit control or non-Mediator scenarios. |

### Behavioral notes: `AddTrellisUnitOfWork<TContext>`

`AddTrellisUnitOfWork<TContext>()` places `TransactionalCommandBehavior<,>` after ordinary outer behaviors and before explicitly selected inside-transaction application behaviors. Without the latter, it remains closest to the handler.

| Situation | Result |
|---|---|
| An open-generic `TransactionalCommandBehavior<,>` is already registered | Does not duplicate it; restores the transaction envelope around explicitly selected inside-transaction behaviors |
| Called before or after `AddTrellisBehaviors()` or the domain-event dispatch helpers | Same canonical order either way: those helpers relocate pre-existing transaction descriptors, keeping commit failures visible to outer behaviors such as logging and tracing |
| A **closed**-generic `IPipelineBehavior<TMessage,TResponse> → TransactionalCommandBehavior<TMessage,TResponse>` is already registered (with or without an open-generic registration) | Throws `InvalidOperationException` — installing the open generic alongside would resolve both descriptors for matching commands and commit twice per command |

The exception message names the two supported resolutions: remove the closed registration and let the helper install the open generic, or call `AddTrellisUnitOfWorkWithoutBehavior<TContext>()` to keep the explicit closed registrations and skip open-generic installation.

### `EntityTimestampInterceptor`

```csharp
public sealed class EntityTimestampInterceptor : SaveChangesInterceptor
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public EntityTimestampInterceptor(TimeProvider? timeProvider = null)` | — | Uses the supplied `TimeProvider`, or `TimeProvider.System` when `null`. |
| `public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)` | `InterceptionResult<int>` | Sets `CreatedAt` and `LastModified` for added entities, sets `LastModified` for modified entities, and also updates `LastModified` on unchanged aggregate roots when loaded dependents are added, modified, or deleted. |
| `public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)` | `ValueTask<InterceptionResult<int>>` | Async equivalent of `SavingChanges`; includes unchanged aggregate-root promotion when loaded dependents change. |

> **Note:** `EntityTimestampInterceptor` writes the CLR property values, but the column mapping for the stored representation is still the Acl's responsibility. See [Provider-specific column mapping](#provider-specific-column-mapping) when a provider cannot translate `DateTimeOffset` (or any other CLR type) on `CreatedAt` / `LastModified`.

### `MaybeQueryableExtensions`

```csharp
public static class MaybeQueryableExtensions
```

**Typed predicates, not inferred comparison capabilities.** Use `WhereHasValue(propertySelector, predicate)` for comparisons and other value conditions. The predicate is an `Expression<Func<TInner, bool>>`: C# validates its operators and methods against the actual inner type. No `IComparable<TInner>` or generic-math constraint is required. Trellis inlines the expression against the nullable storage member and adds an `IS NOT NULL` guard. Even constant-true predicates and reference-type inequalities exclude absent values.

**Provider contract.** A valid C# expression does not guarantee SQL translation. Numeric/date operators, string methods, GUID comparisons, and custom value-object expressions must be supported by the configured provider. For example, SQLite translates `int` and `DateTime` relational predicates but rejects a `DateTimeOffset` relational predicate; SQL Server translates the latter. String comparisons follow database collation, not necessarily CLR culture/ordering. GUID ordering can also differ across providers. Choose an explicit comparison expression that matches the database ordering instead of assuming `IComparable<T>` provides that guarantee. Translation failures propagate; the helper never compiles the predicate or filters on the client. Scalar value-object `.Value` access still needs `AddTrellisInterceptors()`; a value converter alone does not promise arbitrary method translation.

**Breaking migration.** The four operator-specific comparison helpers have been removed. Move the comparison into the second lambda; use `<`, `<=`, `>`, or `>=` there. Presence, equality, and ordering overloads are unchanged. All selectors must remain direct `Maybe<TInner>` property accesses; a null source, selector, or predicate throws `ArgumentNullException`, and an unsupported selector shape throws `ArgumentException`.

```csharp
var overdue = orders.WhereHasValue(o => o.SubmittedAt, submittedAt => submittedAt < cutoff);

// Reusable expression variables are supported; compiled Func<TInner, bool> delegates are not.
Expression<Func<DateTime, bool>> inWindow = value => value >= start && value < end;
var recent = orders.WhereHasValue(o => o.SubmittedAt, inWindow);
```

For a shared domain specification evaluated both in memory and by EF, keep using the natural `o.SubmittedAt.HasValueWhere(value => value < cutoff)` shape with `AddTrellisInterceptors()`. The explicit query helper does not replace that Core API and does not require the Maybe interceptor for its own storage access.

| Signature | Returns | Description |
| --- | --- | --- |
| `public static IQueryable<TEntity> WhereNone<TEntity, TInner>(this IQueryable<TEntity> source, Expression<Func<TEntity, Maybe<TInner>>> propertySelector) where TEntity : class where TInner : notnull` | `IQueryable<TEntity>` | Filters to rows whose mapped `Maybe<TInner>` storage member is `NULL`. |
| `public static IQueryable<TEntity> WhereHasValue<TEntity, TInner>(this IQueryable<TEntity> source, Expression<Func<TEntity, Maybe<TInner>>> propertySelector) where TEntity : class where TInner : notnull` | `IQueryable<TEntity>` | Filters to rows whose mapped `Maybe<TInner>` storage member is not `NULL`. |
| `public static IQueryable<TEntity> WhereHasValue<TEntity, TInner>(this IQueryable<TEntity> source, Expression<Func<TEntity, Maybe<TInner>>> propertySelector, Expression<Func<TInner, bool>> predicate) where TEntity : class where TInner : notnull` | `IQueryable<TEntity>` | Filters to present values satisfying the typed predicate. Accepts inline lambdas or reusable expression trees, never compiled delegates. |
| `public static IQueryable<TEntity> WhereEquals<TEntity, TInner>(this IQueryable<TEntity> source, Expression<Func<TEntity, Maybe<TInner>>> propertySelector, TInner value) where TEntity : class where TInner : notnull` | `IQueryable<TEntity>` | Matches `value` using the configured storage mapping and value converter. A null `value` throws `ArgumentNullException`; use `WhereNone` for missing values. |
| `public static IOrderedQueryable<TEntity> OrderByMaybe<TEntity, TInner>(this IQueryable<TEntity> source, Expression<Func<TEntity, Maybe<TInner>>> propertySelector) where TEntity : class where TInner : notnull` | `IOrderedQueryable<TEntity>` | Orders by the mapped `Maybe<TInner>` storage member ascending. |
| `public static IOrderedQueryable<TEntity> OrderByMaybeDescending<TEntity, TInner>(this IQueryable<TEntity> source, Expression<Func<TEntity, Maybe<TInner>>> propertySelector) where TEntity : class where TInner : notnull` | `IOrderedQueryable<TEntity>` | Orders by the mapped `Maybe<TInner>` storage member descending. |
| `public static IOrderedQueryable<TEntity> ThenByMaybe<TEntity, TInner>(this IOrderedQueryable<TEntity> source, Expression<Func<TEntity, Maybe<TInner>>> propertySelector) where TEntity : class where TInner : notnull` | `IOrderedQueryable<TEntity>` | Adds a secondary ascending ordering for the mapped `Maybe<TInner>` storage member. |
| `public static IOrderedQueryable<TEntity> ThenByMaybeDescending<TEntity, TInner>(this IOrderedQueryable<TEntity> source, Expression<Func<TEntity, Maybe<TInner>>> propertySelector) where TEntity : class where TInner : notnull` | `IOrderedQueryable<TEntity>` | Adds a secondary descending ordering for the mapped `Maybe<TInner>` storage member. |

### `MaybeUpdateExtensions`

```csharp
public static class MaybeUpdateExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static UpdateSettersBuilder<TEntity> SetMaybeValue<TEntity, TInner>(this UpdateSettersBuilder<TEntity> updateSettersBuilder, Expression<Func<TEntity, Maybe<TInner>>> propertySelector, TInner value) where TEntity : class where TInner : notnull` | `UpdateSettersBuilder<TEntity>` | Sets a mapped scalar or complex `Maybe<TInner>` property inside `ExecuteUpdate`; not supported for composites that stay owned. |
| `public static UpdateSettersBuilder<TEntity> SetMaybeNone<TEntity, TInner>(this UpdateSettersBuilder<TEntity> updateSettersBuilder, Expression<Func<TEntity, Maybe<TInner>>> propertySelector) where TEntity : class where TInner : notnull` | `UpdateSettersBuilder<TEntity>` | Writes SQL `NULL` to a mapped scalar or complex `Maybe<TInner>` property inside `ExecuteUpdate`; not supported for composites that stay owned. |

### `MaybeEntityTypeBuilderExtensions`

```csharp
public static class MaybeEntityTypeBuilderExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static IndexBuilder<TEntity> HasTrellisIndex<TEntity>(this EntityTypeBuilder<TEntity> entityTypeBuilder, Expression<Func<TEntity, object?>> propertySelector) where TEntity : class` | `IndexBuilder<TEntity>` | Creates an index using CLR selectors and resolves any `Maybe<T>` selectors to the actual generated storage-member mapping. |

### `MaybeModelExtensions`

```csharp
public static class MaybeModelExtensions
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static IReadOnlyList<MaybePropertyMapping> GetMaybePropertyMappings(this IModel model)` | `IReadOnlyList<MaybePropertyMapping>` | Returns all discovered `Maybe<T>` mappings from an EF Core model. |
| `public static IReadOnlyList<MaybePropertyMapping> GetMaybePropertyMappings(this DbContext dbContext)` | `IReadOnlyList<MaybePropertyMapping>` | Convenience overload for `dbContext.Model`. |
| `public static string ToMaybeMappingDebugString(this IModel model)` | `string` | Produces a multi-line debug summary of `Maybe<T>` mappings. |
| `public static string ToMaybeMappingDebugString(this DbContext dbContext)` | `string` | Convenience overload for `dbContext.Model`. |

### `MaybePropertyMapping`

```csharp
public sealed record MaybePropertyMapping(
    string EntityTypeName,
    Type EntityClrType,
    string PropertyName,
    string MappedBackingFieldName,
    Type InnerType,
    Type StoreType,
    bool IsMapped,
    bool IsNullable,
    string? ColumnName,
    Type? ProviderClrType);
```

Diagnostic record describing how a `Maybe<T>` property resolved to an EF Core mapped backing field. Returned by `MaybeModelExtensions.GetMaybePropertyMappings(...)` and rendered by `ToMaybeMappingDebugString(...)`.

| Name | Type | Description |
| --- | --- | --- |
| `EntityTypeName` | `string` | EF Core entity type name. |
| `EntityClrType` | `Type` | CLR type for the entity. |
| `PropertyName` | `string` | Original `Maybe<T>` CLR property name. |
| `MappedBackingFieldName` | `string` | Generated or configured storage-member (private backing field) name used by the EF model. |
| `InnerType` | `Type` | `T` from `Maybe<T>`. |
| `StoreType` | `Type` | CLR type EF Core persists for the storage member. |
| `IsMapped` | `bool` | `true` when a backing field, complex property or owned navigation mapping exists. |
| `IsNullable` | `bool` | `true` when the EF mapping is nullable/optional. |
| `ColumnName` | `string?` | Representative relational column name, if available. |
| `ProviderClrType` | `Type?` | Provider CLR type after conversion, if available. |
| `StorageKind` | `MaybeStorageKind` | Finalized storage classification: `Unmapped`, `Scalar`, `Owned` (no relational table), `TableSplit`, `SeparateTable`, or `Complex` (no relational table). Table sharing compares both table name and schema with the immediate owner. |
| `TableName` | `string?` | Primary table for the scalar or owned root, or null without a table mapping. |
| `Schema` | `string?` | Root table schema, or null for the provider's default. |
| `Columns` | `EquatableArray<MaybeColumnMapping>` | All table-column mappings, including ownership keys and recursively nested complex and owned values. Nested values may target other tables. Use `.Items` for LINQ; sequence equality preserves record value semantics. |
| `StorageReason` | `string?` | Reason recorded when Trellis selects the separate-table fallback for a composite that stays owned, naming nested owned navigations and/or non-nullable value-type properties. Null when no convention reason is known, including explicit table overrides and the specialized `Maybe<Money>` mapping. |

The original positional constructor and deconstruction remain unchanged; the new properties
are init-only diagnostics populated by `GetMaybePropertyMappings`. Existing `ColumnName`
remains representative, not exhaustive; it now resolves the actual store name including
owned-navigation prefixes. `IsNullable` describes the optional value; `Columns.Items`
reports each physical column's nullability, which can be false for a separate-table value.
Names, schemas, column types, and nullability come from the finalized relational model, not
from guessed CLR conventions. Non-table mappings have an empty `Columns` array.

`ToMaybeMappingDebugString()` keeps the existing backing-field summary and adds `storage`,
qualified `table`, any recorded `reason`, and one line per column (property path, qualified
store name, type, nullability). This is an inspection helper, not a migration or schema-diff
engine. It does not compare the model with a previous version.

| Signature | Returns | Description |
| --- | --- | --- |
| `public MaybePropertyMapping(string EntityTypeName, Type EntityClrType, string PropertyName, string MappedBackingFieldName, Type InnerType, Type StoreType, bool IsMapped, bool IsNullable, string? ColumnName, Type? ProviderClrType)` | — | Positional record constructor. Instances are produced by `MaybeModelExtensions`; consumer code typically reads them rather than constructing them. |
| — | — | No additional methods beyond compiler-generated record members (`Equals`, `GetHashCode`, `ToString`, `Deconstruct`, `with`-clone). |

### `MaybeStorageKind`

```csharp
public enum MaybeStorageKind { Unmapped, Scalar, Owned, TableSplit, SeparateTable, Complex }
```

`Scalar` denotes a mapped scalar backing field. `Owned` denotes a mapped owned navigation
without a relational table. `TableSplit` (complex and table-split owned values) shares the immediate owner's table/schema;
`SeparateTable` differs in either. `Complex` denotes a complex property without a relational table.
`Unmapped` means no mapping was found.

### `MaybeColumnMapping`

```csharp
public sealed record MaybeColumnMapping(
    string PropertyPath, string TableName, string? Schema,
    string ColumnName, string ColumnType, bool IsNullable);
```

`PropertyPath` is the EF property name prefixed by nested ownership navigation names
(for example `DeliveryFee.Amount`); backing-field and shadow-key names are retained.
`TableName` / `Schema` identify that column's destination, `ColumnName` is the actual store
name, `ColumnType` is the provider SQL type, and `IsNullable` is the physical column's
nullability. Multiple property paths may share one physical ownership-key column.
Columns are sorted by property path, schema, table, and column using ordinal comparison.

### `DbExceptionClassifier`

```csharp
public static class DbExceptionClassifier
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public static bool IsDuplicateKey(DbUpdateException ex)` | `bool` | Detects duplicate-key violations across SQL Server (errors 2601/2627), PostgreSQL (SQLSTATE 23505), SQLite (`UNIQUE constraint failed` / `PRIMARY KEY constraint failed`), MySQL/MariaDB (error 1062 or `Duplicate entry` message — works with both `MySql.Data.MySqlClient` and `MySqlConnector`), and generic message-based fallbacks. Provider exception types are detected by name, so consumers do not take a transitive dependency on any particular driver. SQLSTATE 23000 is intentionally **not** trusted on its own for MySQL because that code is reused for foreign-key violations. |
| `public static bool IsForeignKeyViolation(DbUpdateException ex)` | `bool` | Detects foreign-key violations across SQL Server (error 547), PostgreSQL (SQLSTATE 23503), SQLite (`FOREIGN KEY constraint failed`), MySQL/MariaDB (errors 1451/1452 or `Cannot add or update a child row` / `Cannot delete or update a parent row` message), and generic message-based fallbacks. Provider exception types are detected by name. The MySQL message-prefix detection runs unconditionally rather than gated on SQLSTATE 23000 (which is shared with duplicate-key violations and so is unreliable on its own). |
| `public static string? ExtractConstraintDetail(DbUpdateException ex)` | `string?` | Returns a logging-oriented detail string such as the PostgreSQL constraint name or the provider message. |
| `public static (string? ConstraintName, string? TableName) ExtractConstraintIdentity(DbUpdateException ex)` | `(string?, string?)` | Returns the constraint name and the qualified table the violated constraint belongs to, parsed from the inner provider exception. Typed extraction first for PostgreSQL (`Npgsql.PostgresException.ConstraintName` / `TableName` / `SchemaName` via reflection so the package stays provider-agnostic; output is `"schema.table"` when both are present), then message-based parsing for SQL Server 2627 / 2601 / FK 547 (both `FOREIGN KEY` and parent-side `REFERENCE` constraint forms), SQLite `UNIQUE constraint failed: <Table>.<Column>` / `PRIMARY KEY` (constraint name is `null` because SQLite does not name the constraint), and MySQL `Duplicate entry '...' for key '<table>.<key>'`. Returns `(null, null)` on any unexpected exception so telemetry extraction never breaks the caller. Used by `SaveChangesResultAsync`, `SaveChangesWithRetryAsync`, and `TryInsertUniqueAsync` to populate `Error.Conflict.ConstraintName` / `ConstraintTableName`. |

> **Provider drift is guarded by tests, not by types.** Matching exceptions by name keeps the
> package free of driver dependencies, but it fails open: a provider that renames its exception
> type would silently turn a duplicate-key violation into an unhandled `DbUpdateException`.
> `DbExceptionClassifierProviderContractTests` references the real drivers (test-only) and pins
> the type names and the properties read by reflection, so a rename breaks the build instead.
> PostgreSQL and SQLite are additionally classified end to end against real exception instances.
>
> Properties are resolved by walking the type hierarchy most-derived first rather than by name
> alone, because a driver may shadow a base property with a different type — `MySqlConnector`'s
> `MySqlException` re-declares `ErrorCode` as an enum over `ExternalException.ErrorCode`, and a
> plain name lookup raises `AmbiguousMatchException`. These helpers run inside `catch` blocks, so
> an escaping reflection failure would convert a `409 Conflict` into a `500`.

### `TrellisPersistenceMappingException`

```csharp
public sealed class TrellisPersistenceMappingException : InvalidOperationException
```

| Name | Type | Description |
| --- | --- | --- |
| `ValueObjectType` | `Type` | Value object type that failed materialization. |
| `PersistedValue` | `object?` | Database value that could not be materialized. |
| `FactoryMethod` | `string` | Factory method name used during materialization. |
| `Detail` | `string` | Validation or mapping detail that explains the failure. |

| Signature | Returns | Description |
| --- | --- | --- |
| `public TrellisPersistenceMappingException()` | — | Initializes an empty exception. |
| `public TrellisPersistenceMappingException(string message)` | — | Initializes the exception with a message. |
| `public TrellisPersistenceMappingException(string message, Exception innerException)` | — | Initializes the exception with a message and inner exception. |
| `public TrellisPersistenceMappingException(Type valueObjectType, object? persistedValue, string factoryMethod, string detail, Exception? innerException = null)` | — | Initializes the exception with full materialization context. |

### `TrellisScalarConverter<TModel, TProvider>`

```csharp
public class TrellisScalarConverter<TModel, TProvider> : ValueConverter<TModel, TProvider>
where TModel : class
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public TrellisScalarConverter()` | — | Builds expressions that persist `Value` and materialize via `TryCreate`; invalid persisted data throws `TrellisPersistenceMappingException`. |

### `OwnedEntityAttribute`

```csharp
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class OwnedEntityAttribute : Attribute;
```

### `MaybeQueryInterceptor`

```csharp
public sealed class MaybeQueryInterceptor : IQueryExpressionInterceptor
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)` | `Expression` | Rewrites query expressions so natural `Maybe<T>` access translates to mapped storage members. Supported patterns inside `Where`/`Select`/`Specification.ToExpression()`: `o.X.HasValue`, `o.X.HasNoValue`, `o.X.Value`, `o.X.GetValueOrDefault(d)`, `o.X == Maybe<T>.None` / `o.X != Maybe<T>.None` (and converse operand order), `o.X == Maybe.From(value)` / `o.X != Maybe.From(value)` (and converse operand order), `o.X == default(Maybe<T>)`, and `o.X.HasValueWhere(t => ...predicate-body-on-t...)`. `HasValueWhere` requires an inline expression-bodied lambda; captured `Func<T,bool>` variables and method-group conversions fall through and EF Core reports the translation failure. See cookbook [Recipe 8](recipes/recipe-08-maybe-ef-mapping.md) for the Specification walkthrough. |

### `ScalarValueQueryInterceptor`

```csharp
public sealed class ScalarValueQueryInterceptor : IQueryExpressionInterceptor
```

| Signature | Returns | Description |
| --- | --- | --- |
| `public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)` | `Expression` | Rewrites scalar value object expressions so comparisons, ordering, and string/property access translate without explicit `.Value`. |

## Extension methods

### `DbContextOptionsBuilderExtensions`

```csharp
public static DbContextOptionsBuilder<TContext> AddTrellisInterceptors<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder) where TContext : DbContext
public static DbContextOptionsBuilder AddTrellisInterceptors(this DbContextOptionsBuilder optionsBuilder)
public static DbContextOptionsBuilder<TContext> AddTrellisInterceptors<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder, TimeProvider? timeProvider) where TContext : DbContext
public static DbContextOptionsBuilder AddTrellisInterceptors(this DbContextOptionsBuilder optionsBuilder, TimeProvider? timeProvider)
```

### `ModelConfigurationBuilderExtensions`

```csharp
public static ModelConfigurationBuilder ApplyTrellisConventions(this ModelConfigurationBuilder configurationBuilder, params Assembly[] assemblies)
```

### `DbContextExtensions`

```csharp
public static Task<Result<int>> SaveChangesResultAsync(this DbContext context, CancellationToken cancellationToken = default)
public static Task<Result<int>> SaveChangesResultAsync(this DbContext context, bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
public static Task<Result<Unit>> SaveChangesResultUnitAsync(this DbContext context, CancellationToken cancellationToken = default)
public static Task<Result<Unit>> SaveChangesResultUnitAsync(this DbContext context, bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
```

### `DbContextRetryExtensions`

```csharp
public static Task<Result<Unit>> SaveChangesWithRetryAsync(
    this DbContext db,
    Func<DbUpdateException, bool> shouldRetry,
    Func<IReadOnlyList<EntityEntry>, int, CancellationToken, ValueTask<bool>> regenerate,
    int maxAttempts = 3,
    CancellationToken cancellationToken = default)
```

### `DbContextIdempotencyExtensions`

```csharp
public static Task<Result<TEntity>> TryInsertUniqueAsync<TEntity>(
    this DbContext context,
    TEntity entity,
    CancellationToken cancellationToken = default)
    where TEntity : class
```

### `QueryableExtensions`

```csharp
public static Task<Maybe<T>> FirstOrDefaultMaybeAsync<T>(this IQueryable<T> query, CancellationToken cancellationToken = default) where T : class
public static Task<Maybe<T>> FirstOrDefaultMaybeAsync<T>(this IQueryable<T> query, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : class
public static Task<Maybe<T>> SingleOrDefaultMaybeAsync<T>(this IQueryable<T> query, CancellationToken cancellationToken = default) where T : class
public static Task<Maybe<T>> SingleOrDefaultMaybeAsync<T>(this IQueryable<T> query, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : class
public static Task<Result<T>> FirstOrDefaultResultAsync<T>(this IQueryable<T> query, Error notFoundError, CancellationToken cancellationToken = default) where T : class
public static Task<Result<T>> FirstOrDefaultResultAsync<T>(this IQueryable<T> query, Expression<Func<T, bool>> predicate, Error notFoundError, CancellationToken cancellationToken = default) where T : class
public static IQueryable<T> Where<T>(this IQueryable<T> query, Specification<T> specification) where T : class
```

### `PaginationQueryableExtensions`

The complete overloads and ordering contract are documented [above](#paginationqueryableextensions).

```csharp
public static Task<Result<Page<T>>> ToPageAsync<T, TState>(
    this IQueryable<T> source,
    PageRequest request,
    SeekDefinition<T, TState> seek,
    string? cursorFieldName = null,
    CancellationToken cancellationToken = default)
    where T : class
    where TState : notnull

public static Task<Result<Page<T>>> ToPageAsync<T, TState>(
    this IQueryable<T> source,
    PageSize pageSize,
    Cursor? cursor,
    SeekDefinition<T, TState> seek,
    string? cursorFieldName = null,
    CancellationToken cancellationToken = default)
    where T : class
    where TState : notnull

public static Task<Result<Page<T>>> ToPageAsync<T, TKey>(
    this IQueryable<T> source,
    PageSize pageSize,
    Cursor? cursor,
    Expression<Func<T, TKey>> keySelector,
    string? cursorFieldName = null,
    CancellationToken cancellationToken = default)
    where T : class
    where TKey : notnull, IComparable<TKey>, IParsable<TKey>
```

### `MaybeQueryableExtensions`

See [`MaybeQueryableExtensions`](#maybequeryableextensions) above for the full type reference.

### `MaybeUpdateExtensions`

```csharp
public static UpdateSettersBuilder<TEntity> SetMaybeValue<TEntity, TInner>(this UpdateSettersBuilder<TEntity> updateSettersBuilder, Expression<Func<TEntity, Maybe<TInner>>> propertySelector, TInner value) where TEntity : class where TInner : notnull
public static UpdateSettersBuilder<TEntity> SetMaybeNone<TEntity, TInner>(this UpdateSettersBuilder<TEntity> updateSettersBuilder, Expression<Func<TEntity, Maybe<TInner>>> propertySelector) where TEntity : class where TInner : notnull
```

### `MaybeEntityTypeBuilderExtensions`

```csharp
public static IndexBuilder<TEntity> HasTrellisIndex<TEntity>(this EntityTypeBuilder<TEntity> entityTypeBuilder, Expression<Func<TEntity, object?>> propertySelector) where TEntity : class
```

### `MaybeModelExtensions`

```csharp
public static IReadOnlyList<MaybePropertyMapping> GetMaybePropertyMappings(this IModel model)
public static IReadOnlyList<MaybePropertyMapping> GetMaybePropertyMappings(this DbContext dbContext)
public static string ToMaybeMappingDebugString(this IModel model)
public static string ToMaybeMappingDebugString(this DbContext dbContext)
```

## Internal types

- `AggregateETagConvention` is internal. `ApplyTrellisConventions` uses it to mark `IAggregate.ETag` as a concurrency token and set `HasMaxLength(50)`.
- `ScalarValueObjectPropertyConvention` is internal. It maps **constructor-bound** (get-only) Trellis value-object properties — both scalar value objects and symbolic enum (`RequiredEnum<T>`) value objects — the idiomatic aggregate/entity shape where the value object is supplied only through the constructor (e.g. `public CustomerId CustomerId { get; }` set in the constructor). EF Core discovers a *settable* value-object property through its setter, but a get-only one is not auto-discovered, so EF Core's constructor binding fails with `Cannot bind '<param>' in '<Type>(...)'`. This convention adds the matching property at entity-type-added time so the registered scalar converter applies and the constructor parameter binds — the automated equivalent of an explicit `builder.Property(x => x.CustomerId).HasConversion(...)` in `OnModelCreating`.
- `AggregateETagInterceptor` is internal. `AddTrellisInterceptors()` uses it to generate new `Guid.NewGuid().ToString("N")` ETags for `Added` and `Modified` aggregates, promote `Unchanged` aggregate roots when loaded dependents are `Added`, `Modified`, or `Deleted`, and sync `OriginalValue` after save when `acceptAllChangesOnSuccess` is `false` (including async post-commit hooks where cancellation is requested after the database commit is already durable).
- `AggregateTransientPropertyConvention` is internal. It explicitly ignores `IAggregate.IsChanged`.
- `MaybeConvention` is internal. It ignores the `Maybe<T>` CLR property, requires the generated `_camelCase` storage member, maps scalar `Maybe<T>` properties to nullable backing-field columns, and maps `Maybe<T>` where `T` is `Money` or a composite value object as an optional complex property (an optional ownership navigation for composites that stay owned).
- `CompositeValueObjectConvention` is internal. It registers the composite value objects discovered by `ApplyTrellisConventions` so EF Core finds them, then replaces each single-valued navigation with a complex property as it is added. Collections, composites that contain a collection of value objects or an entity, and explicit `OwnsOne` configuration stay owned. It names complex columns from the public property path and adds a discriminator to an optional value that has no required member. All of this uses the convention configuration source, so explicit configuration wins. See [Value object storage and migrations](#value-object-storage-and-migrations).
- `MoneyConvention` is internal. It sets `decimal(18,3)` precision/scale for `Amount` and maximum length 3 for `Currency`, and names the columns of `Money` values that stay owned (`{PropertyName}`, `{PropertyName}Currency`). The amount facets are deliberate framework configuration, so SQL Server does not emit `DecimalTypeDefaultWarning`; unrelated unconfigured `decimal` properties still warn, and explicit application `HasPrecision(...)` configuration remains authoritative.
- `ValueObjectMappingGuardConvention` is internal. Runs after `MaybeConvention` and `MoneyConvention` during model finalization and throws an actionable `InvalidOperationException` when an entity still has a scalar property whose CLR type is `Money` or `Maybe<T>` — the typical cause is an explicit `builder.Property(x => x.SomeMoneyOrMaybe)` call in `OnModelCreating` that bypasses the auto-mapping conventions. Replaces EF Core's cryptic "*property could not be mapped because the database provider does not support this type*" error with a message that names the offending entity + property and points to the correct pattern (do nothing for `Money`; declare `partial Maybe<T>` for Maybe).
- `OwnedCollectionKeyConvention` is internal. For an owned collection (`OwnsMany`) whose child declares its **own** primary key — a domain-assigned key such as `Guid Id` or `long SequenceNumber`, as opposed to the surrogate key EF Core synthesizes for a keyless owned type — it marks that key `ValueGenerated.Never` so the application-supplied value is persisted as-is. It applies the setting while the model is built (when ownership is established and when the child's primary key changes) rather than at finalization, so provider conventions — notably SQL Server's IDENTITY strategy — observe it before deciding store generation. This keeps an integer key from becoming an `IDENTITY` column (whose explicit insert throws `SqlException 544`) and stops a non-default key on a child added to an already-loaded parent from being mis-tracked as an `UPDATE` (zero rows ⇒ a spurious `DbUpdateConcurrencyException`). EF Core's synthesized shadow surrogate keys and the foreign-key columns linking a child to its owner are left untouched, and an explicit `ValueGeneratedOnAdd()` in `OnModelCreating` opts out (the setting uses the convention configuration source).
- `MaybePartialPropertyGenerator`, `OwnedEntityGenerator`, and `ApplyTrellisConventionsForGenerator` are compiler-time helpers shipped in the `Trellis.EntityFrameworkCore.Generator.dll` assembly, which is bundled inside `Trellis.EntityFrameworkCore.nupkg` at `analyzers/dotnet/cs/` — there is no separate `Trellis.EntityFrameworkCore.Generator` NuGet package. `TRLS035` is reported only for non-partial auto-properties of type `Maybe<T>` whose containing type is partial. `TRLS036`, `TRLS037`, and `TRLS038` come from `[OwnedEntity]` validation and generation. (These IDs were `TRLSGEN100`–`TRLSGEN103` in v1; the unified `TRLS###` namespace is canonical — see `TrellisDiagnosticIds`.)

## Behavioral notes

### Source-generator state

`Trellis.EntityFrameworkCore` ships with a Roslyn source generator (`Trellis.EntityFrameworkCore.Generator.dll`, bundled at `analyzers/dotnet/cs/`). The current generator emits:

- `Maybe<T>` partial-property bodies with private `_camelCase` backing fields that EF Core can map through reflection-free conventions.
- `[OwnedEntity]` validation/generation diagnostics (`TRLS035`–`TRLS038`).
- `GeneratedTrellisConventions.ApplyTrellisConventionsFor<TContext>()`, which calls `AddTrellisScalarConverter<TClr, TProvider>` and `AddTrellisCoreConventions(...)` for value-object types reachable from the current compilation's accessible `DbSet<T>` roots.

`ApplyTrellisConventionsFor<TContext>()` is the reflection-free convention path. `ApplyTrellisConventions(typeof(SomeRootType).Assembly)` remains the broadest runtime scan and is still the right fallback when the context is private, generic, abstract, or otherwise skipped by source generation. The generated path removes Trellis' assembly scan and `MakeGenericType` converter construction; it does not make EF Core itself NativeAOT-supported.

### Value object storage and migrations

`Money` and composite value objects are mapped as EF Core **complex types**. They keep value semantics:
one instance can be assigned to any number of properties and entities, and assigning an equal value
leaves the entity unchanged. Their columns live in the declaring type's table.

| Property | Columns |
|---|---|
| `Money Total` | `Total` (`decimal(18,3)`), `TotalCurrency` |
| `Address ShippingAddress` | `ShippingAddress_{Member}` |
| Nested value, e.g. a `DeliveryFee` inside a composite | `{Property}_DeliveryFee`, `{Property}_DeliveryFeeCurrency` |
| `partial Maybe<Money> Discount` | nullable `Discount`, `DiscountCurrency` |
| `partial Maybe<Address> BillingAddress` | nullable `BillingAddress_{Member}`; all `NULL` means none |
| Optional composite with no required member of its own (all optional, or made only of other values) | the same, plus `{Property}_Discriminator` (the value type's class name when present), which tells an empty value from none. A value with its own `Discriminator` member uses `{Property}_TrellisDiscriminator`. |
| Same property name on unrelated types sharing one table (hierarchy siblings, table splitting) | prefixed with the type, e.g. `Car_Price`, `Boat_Price`. Adding such a type later therefore renames the existing type's columns. |
| Value declared on an owned type that shares its owner's table | prefixed with the owned property, e.g. `Details_Price` |

Two shapes stay **owned**, because EF Core complex types cannot express them:

- **Collections of value objects.** Each element is a row in its own table, as before.
- **A composite that contains a collection of value objects, or an entity** (a configured entity type, an
  `IEntity`, or a class with an `Id`, `{Type}Id` or `[Key]` property). It keeps the earlier owned mapping:
  required, it table-splits into its owner; as `Maybe<T>`, it can use a separate
  `{OwnerTypeName}_{PropertyName}` table.

EF Core ties a tracked owned instance to one owner, so for these two shapes only, assign a copy rather
than reusing an instance. Computed properties (no setter or backing field) do not count.

**JSON.** `ComplexProperty(...).ToJson()` stores a value in a JSON column, and `ComplexCollection(...).ToJson()`
stores a collection of values with value semantics.

**Customizing.** Configure a complex value with `ComplexProperty`, and index its members from the entity:

```csharp
builder.ComplexProperty(c => c.ShippingAddress, address =>
    address.Property(a => a.PostalCode).HasColumnName("PostalCode").HasMaxLength(20));
builder.HasIndex(c => c.ShippingAddress.Country);
```

`OwnsOne` still works, but turns that property back into an owned type with the one-owner limit.

**EF Core limits on complex types** that differ from owned types:

- `Include` is neither needed nor allowed; the value loads with its owner.
- The property is not a navigation. Remove configuration such as `builder.Navigation(o => o.ShippingAddress).IsRequired()`,
  which now fails at model building.
- `HasData` cannot seed an entity that has a complex property. Seed with `UseSeeding` / `UseAsyncSeeding`.
- A required value that is `null` makes `SaveChanges` throw `InvalidOperationException`. A value whose
  members are all optional is the exception: `null` saves and reads back as an empty value.
- A value stored with a discriminator cannot be used as a whole in `ExecuteUpdate` or in equality: `SetMaybeValue`,
  `SetProperty`, `WhereEquals` and `==` throw `InvalidOperationException` ("No backing field could be found ...
  Discriminator"). `SetMaybeNone`, `WhereHasValue`, `WhereNone` and member comparisons work. Give the value a
  required member to avoid the discriminator, or load and save the entity.
- The in-memory provider (`UseInMemoryDatabase`) cannot store or read complex types as of EF Core 11.0.1; it
  throws `KeyNotFoundException`. Use SQLite in-memory for tests.

**Upgrading a database created by an earlier version.** Review the generated migration before applying
it; EF Core cannot move data for you.

| Earlier schema | Now | In the migration |
|---|---|---|
| `Maybe<T>` member inside a value: `{Property}__{field}` (for example `Contact__nickname`) | `{Property}_{Member}` (`Contact_Nickname`) | Rename the column. |
| Separate `{OwnerTypeName}_{PropertyName}` table for an optional composite with nested values or value-type members | Nullable columns on the owner's table | Add the columns, copy the rows, then drop the table. If the value also gets a discriminator (below), set it. |
| Optional composite with no required member of its own | Adds `{Property}_Discriminator` | Set it to the value type's class name on rows where the value is present. Without it the value reads as none. |
| `Maybe<T>` value inside another value: `{Member}` (`Fee`, `Where_City`) | `{Property}_{Member}` (`Quote_Fee`, `Quote_Where_City`) | Rename the columns. |
| `Money` or `Maybe<T>` value inside an owned type that shares its owner's table: `{Member}` (`Price`) | `{OwnedProperty}_{Member}` (`Details_Price`) | Rename the columns. |
| Unrelated types with the same property name in one table: `Price` plus an EF-generated name | `{Type}_{Property}` for each | Check which old column holds which type's data and copy it explicitly; the scaffolded renames can pair them wrongly. |

Other columns normally keep their names. Earlier versions also named some optional columns after the
storage field (for example `_billing_Street`), depending on the shape of the model, so compare the generated
migration with your database rather than relying on this table alone.

**Indexes and inspection.** Use `HasTrellisIndex` for any index selector that includes a scalar
`Maybe<T>` property; plain `HasIndex` is correct for ordinary members, including members of a complex
value. Call `db.GetMaybePropertyMappings()` (or `db.ToMaybeMappingDebugString()`) to check each
`Maybe<T>` property's `StorageKind`, `TableName`, `Schema` and `Columns` before generating a migration.

- **Scalar `Maybe<T>`** (for example `Maybe<DateTimeOffset>` or `Maybe<EmailAddress>`): the CLR property
  is ignored and the generated `_camelCase` field is mapped as a nullable column named after the property.
  Arrays such as `Maybe<byte[]>` map the same way, subject to provider support.

### Configure conventions, interceptors, and `Maybe<T>` querying

```csharp
using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using Trellis;
using Trellis.EntityFrameworkCore;

[OwnedEntity]
public partial class Address : ValueObject
{
    public string Street { get; private set; } = null!;
    public string City   { get; private set; } = null!;

    private Address(string street, string city)
    {
        Street = street;
        City   = city;
    }

    public static Result<Address> TryCreate(string street, string city, string? fieldName = null)
    {
        var violations = new List<FieldViolation>(2);
        var prefix = string.IsNullOrWhiteSpace(fieldName) ? null : fieldName;
        if (string.IsNullOrWhiteSpace(street))
            violations.Add(new FieldViolation(Pointer(prefix, "street"), ValidationCodes.ValueNotEmpty) { Detail = "Street is required." });
        if (string.IsNullOrWhiteSpace(city))
            violations.Add(new FieldViolation(Pointer(prefix, "city"), ValidationCodes.ValueNotEmpty) { Detail = "City is required." });
        return violations.Count > 0
            ? Result.Fail<Address>(new Error.InvalidInput(EquatableArray.Create(violations.ToArray())))
            : Result.Ok(new Address(street.Trim(), city.Trim()));
    }

    private static InputPointer Pointer(string? owner, string leaf) =>
        (owner is null ? InputPointer.Root : InputPointer.ForProperty(owner))
            .AppendProperty(leaf);

    protected override void GetEqualityComponents(ref EqualityComponents components)
    {
        components.Add(Street);
        components.Add(City);
    }
}

public sealed class CustomerId : ScalarValueObject<CustomerId, Guid>, IScalarValue<CustomerId, Guid>
{
    private CustomerId(Guid value) : base(value) { }

    public static Result<CustomerId> TryCreate(Guid value, string? fieldName = null) =>
        value == Guid.Empty
            ? Result.Fail<CustomerId>(new Error.InvalidInput(EquatableArray.Create(new FieldViolation(InputPointer.ForProperty(fieldName ?? "customerId"), ValidationCodes.ValueNotDefault) { Detail = "Customer ID is required." })))
            : Result.Ok(new CustomerId(value));

    public static Result<CustomerId> TryCreate(string? value, string? fieldName = null) =>
        Guid.TryParse(value, out var guid)
            ? TryCreate(guid, fieldName)
            : Result.Fail<CustomerId>(new Error.InvalidInput(EquatableArray.Create(new FieldViolation(InputPointer.ForProperty(fieldName ?? "customerId"), ValidationCodes.FormatGuid) { Detail = "Customer ID must be a GUID." })));
}

public partial class Customer : Aggregate<CustomerId>
{
    public string Name { get; private set; }
    public Address ShippingAddress { get; private set; }
    public partial Maybe<DateTimeOffset> SubmittedAt { get; set; }

    private Customer(CustomerId id, string name, Address shippingAddress) : base(id)
    {
        Name = name;
        ShippingAddress = shippingAddress;
    }

    public static Customer Create(string name, Address shippingAddress) =>
        new(CustomerId.Create(Guid.NewGuid()), name, shippingAddress);
}

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.ApplyTrellisConventions(typeof(Customer).Assembly);

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Customer>(builder =>
        {
            builder.HasKey(x => x.Id);
            builder.HasTrellisIndex(x => new { x.Name, x.SubmittedAt });
        });
}

var options = new DbContextOptionsBuilder<AppDbContext>()
    .UseSqlite("Data Source=customers.db")
    .AddTrellisInterceptors()
    .Options;

await using var db = new AppDbContext(options);

var result = await db.Customers.FirstOrDefaultResultAsync(
    x => x.Name == "missing",
    new Error.NotFound(ResourceRef.For("Customer")) { Detail = "Customer not found." });

var submittedCustomers = await db.Customers
    .WhereHasValue(x => x.SubmittedAt)
    .OrderByMaybe(x => x.SubmittedAt)
    .ToListAsync();
```

### Inspect `Maybe<T>` mappings

```csharp
using Microsoft.EntityFrameworkCore;
using Trellis.EntityFrameworkCore;

IReadOnlyList<MaybePropertyMapping> mappings = db.GetMaybePropertyMappings();
string debug = db.ToMaybeMappingDebugString();
```

### Provider-specific column mapping

The Acl layer owns storage-provider compatibility for every persisted column — **including columns Trellis writes via interceptors**, such as `CreatedAt`, `LastModified`, `ETag`, and any property inherited from `Aggregate<TId>` or `Entity<TId>`. `ApplyTrellisConventions(...)` (and its source-generated equivalent `ApplyTrellisConventionsFor<TContext>()`) defines the domain-to-EF shape for Trellis-known types, but it does not make every CLR type natively queryable, sortable, or projectable on every storage provider.

When a provider rejects a translated operation on one of these properties — for example a runtime translation exception of the shape *"`<Provider>` does not support expressions of type 'X' in ORDER BY clauses"*, or a comparison/predicate translation failure — the layer-correct fix is to register a `ValueConverter` on the affected property in `DbContext.OnModelCreating(...)` **after** `base.OnModelCreating(modelBuilder)`. Trellis stays provider-agnostic on purpose; provider quirks are absorbed in the Acl.

Manual `Property(...).HasConversion(...)` is **discouraged** when it duplicates Trellis-supported value-object conventions (those are handled by `ApplyTrellisConventions`), but **appropriate** when it adapts an already-mapped property to a provider-specific storage or query capability that Trellis intentionally leaves to the Acl. Choose a converter target that preserves the property's intended semantic and is sortable/comparable on the provider — for instant-only audit columns like `CreatedAt` / `LastModified`, a UTC-normalized scalar (ISO-8601 text or Unix-epoch `long`) preserves the instant and sorts correctly across rows written from different timezones; for columns where the original `DateTimeOffset.Offset` carries semantic meaning, that normalization is the wrong choice and you should pick a different storage shape (a side column for the offset, or a provider with native `datetimeoffset` support).

```csharp
using System;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

// Example: SQLite cannot ORDER BY DateTimeOffset. Convert the framework-written
// audit columns to UTC ISO-8601 TEXT so server-side ordering on CreatedAt /
// LastModified works without materializing the result set first.
//
// NOTE: This converter normalizes every value to UTC on write. Round-trips
// preserve the instant but read back with Offset == TimeSpan.Zero, not the
// original offset. That trade-off is intentional for audit columns written by
// EntityTimestampInterceptor (which always writes a UTC DateTimeOffset via
// TimeProvider.GetUtcNow()) and is required for correct cross-row ordering
// when writes may come from clients in different timezones. Do not reuse this
// converter for columns where the original DateTimeOffset.Offset is
// semantically required.
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var dtoConverter = new ValueConverter<DateTimeOffset, string>(
            v => v.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var name in new[] { "CreatedAt", "LastModified" })
            {
                var property = entityType.FindProperty(name);
                if (property?.ClrType == typeof(DateTimeOffset))
                    property.SetValueConverter(dtoConverter);
            }
        }
    }
}
```

The same pattern applies to other CLR-type / provider mismatches — for example `decimal` on a provider that only supports `double`, or a value object on a document store that cannot project nested types. Identify a sortable/comparable scalar that preserves the value, register the converter in the Acl, and keep the repository query server-side rather than falling back to `ToListAsync()` + in-memory ordering.

The same Acl boundary applies to [`PaginationQueryableExtensions.ToPageAsync`](#paginationqueryableextensions). [`SeekDefinition`](#seekdefinition) emits relational comparisons for supported numeric/date-like keys and `CompareTo` expressions for other comparable keys such as `Guid` and `string`, applied to the provider value when the key is a scalar value object. The application must verify translation and agreement between ordering, equality, and comparison semantics for its provider. There is no automatic client-side fallback, and a `ValueConverter` alone does not make an unsupported `CompareTo` shape translatable. Use a verified sortable projection/provider mapping or an explicitly bounded caller-owned algorithm instead.

### Provider-specific behavior: owned collections on SQLite

> **Note:** This documents a stock EF Core + SQLite interaction, **not** a Trellis behavior. It is included here only because Trellis projects commonly test against SQLite while deploying to SQL Server, so the symptom can surface in a Trellis test suite.

An owned collection (`OwnsMany`) whose per-row key is a **store-generated integer** — the default when the owned type is keyless and EF Core synthesizes a key for it — fails to insert on **SQLite** with:

```text
Microsoft.Data.Sqlite.SqliteException: SQLite Error 19: 'NOT NULL constraint failed: <OwnedTable>.Id'
```

**Why.** EF Core identifies each owned-collection row by a *composite* primary key `(<OwnerForeignKey>, <Id>)`, where the synthesized `<Id>` is an `int` marked `ValueGenerated.OnAdd`. On **SQL Server** that column is emitted as `int NOT NULL IDENTITY`, which auto-increments even as part of a composite key, so inserts succeed. **SQLite** only auto-increments a *single-column* `INTEGER PRIMARY KEY` (the rowid alias); an integer that is merely *part of* a composite primary key is never auto-populated, so it stays `NULL` and the `NOT NULL` constraint fails. The same failure reproduces with a plain non-Trellis POCO owned collection and no Trellis conventions registered — confirming it is provider behavior, not a framework defect — and **SQL Server (the provider the production schema targets) is unaffected.**

**Fix.** Give the owned collection an explicit **client-generated** key so row identity does not depend on database identity. A `Guid` key is generated client-side by EF Core on every provider (sequential on SQL Server, random on SQLite), so the INSERT carries a value on SQLite and SQL Server alike:

```csharp
builder.OwnsMany(o => o.Addresses, a =>
{
    // Client-generated Guid key: no dependency on database IDENTITY/rowid, so the
    // owned-collection row inserts on SQLite as well as on SQL Server.
    a.Property<Guid>("Id").ValueGeneratedOnAdd();
    a.HasKey("Id");
});
```

Alternatively, run integration tests against the same provider you deploy to (for example SQL Server LocalDB), which sidesteps the SQLite-only rowid limitation entirely.

### Owned collections with a domain-assigned key

The SQLite caveat above concerns a **keyless** owned type, where EF Core synthesizes a store-generated surrogate key. When the owned type instead declares its **own** primary key that the domain assigns — for example `public Guid Id { get; private set; }` or `public long SequenceNumber { get; private set; }` on an `OwnsMany` child — `OwnedCollectionKeyConvention` (registered by `ApplyTrellisConventions`) automatically marks that key `ValueGenerated.Never`. EF Core otherwise treats every key as store-generated, which is wrong for a key the application supplies and breaks persistence in two provider-specific ways:

- On **SQL Server**, an integer key is emitted as an `IDENTITY` column, so saving the domain-assigned value throws `SqlException 544` ("Cannot insert explicit value for identity column … when IDENTITY_INSERT is set to OFF").
- On **any provider**, a child carrying a non-default key that is added to an already-loaded parent is read as an existing row, so EF Core emits `UPDATE … WHERE Id = @id`, matches zero rows, and throws a spurious `DbUpdateConcurrencyException` (which `SaveChangesResultAsync` maps to `Error.Conflict` ⇒ HTTP 409).

Marking the key `ValueGenerated.Never` tells EF Core the application owns the value, fixing both — so you do **not** need to call `ValueGeneratedNever()` by hand for a domain-keyed owned collection. This default applies to **any** key the owned child declares as a CLR (or field-backed) property — including an integer key you might otherwise expect EF Core to generate — so on the rare owned collection whose row key really is store-generated, opt out with an explicit `ValueGeneratedOnAdd()` (or `[DatabaseGenerated(DatabaseGeneratedOption.Identity)]`) in `OnModelCreating`. EF Core's synthesized shadow surrogate key for a keyless owned type is left untouched and keeps store generation.

## Cross-references

- [Trellis DDD primitives in `Trellis.Core` (API reference)](trellis-api-core.md#domain-driven-design) — `IEntity`, `IAggregate`, `Aggregate<TId>`, `Entity<TId>`, `ValueObject`, `ScalarValueObject<TSelf, T>`, and `Specification<T>`
- [Trellis.Core API reference](trellis-api-core.md#patterns-index) — `Result`, `Result<T>`, `Maybe<T>`, `Error`, `IScalarValue<TSelf, TPrimitive>`, and `EntityTagValue`
- [Trellis.Primitives API reference](trellis-api-primitives.md#built-in-primitives-table) — `Money`, `RequiredEnum<T>`, and built-in value objects commonly scanned by `ApplyTrellisConventions`
