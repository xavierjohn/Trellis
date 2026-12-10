namespace Trellis.EntityFrameworkCore.Tests;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Trellis.Primitives;
using Trellis.Testing;

/// <summary>
/// Tests for <see cref="Maybe{T}"/> with composite ValueObjects like <see cref="Money"/>.
/// <para>
/// Level 1: <see cref="MaybeConvention"/> should not crash when encountering
/// <c>Maybe&lt;Money&gt;</c> — a composite ValueObject that is not a scalar type.
/// </para>
/// <para>
/// Level 2: <c>Maybe&lt;Money&gt;</c> should auto-configure as an optional owned type,
/// producing nullable Amount and Currency columns that follow <see cref="MoneyConvention"/>
/// naming, and round-trip through EF Core with both <c>Some</c> and <c>None</c> values.
/// </para>
/// </summary>
public partial class MaybeMoneyTests : IDisposable
{
    private MaybeMoneyDbContext? _context;
    private SqliteConnection? _connection;

    private MaybeMoneyDbContext Context
    {
        get
        {
            if (_context is not null)
                return _context;
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
            var options = new DbContextOptionsBuilder<MaybeMoneyDbContext>()
                .UseSqlite(_connection).IgnoreManyServiceProvidersCreatedWarning()
                .Options;
            _context = new MaybeMoneyDbContext(options);
            _context.Database.EnsureCreated();
            return _context;
        }
    }

    public void Dispose()
    {
        _context?.Dispose();
        _connection?.Dispose();
        GC.SuppressFinalize(this);
    }

    #region Level 1: MaybeConvention does not crash on Maybe<Money>

    [Fact]
    public void MaybeMoney_DiagnosticsApi_ReportsAsMapped()
    {
        var mappings = Context.GetMaybePropertyMappings();

        var fineMapping = mappings.SingleOrDefault(m => m.PropertyName == "MonetaryFinePaid");
        fineMapping.Should().NotBeNull();
        fineMapping!.IsMapped.Should().BeTrue("Maybe<Money> should report as mapped in diagnostics");
        fineMapping.IsNullable.Should().BeTrue("Maybe<Money> should report as nullable in diagnostics");
        fineMapping.ColumnName.Should().Be("MonetaryFinePaid");
    }

    #endregion

    #region Level 2: Maybe<Money> auto-configures as optional owned type

    [Fact]
    public void MaybeMoney_IsMappedAsOptionalComplexProperty()
    {
        var entityType = Context.Model.FindEntityType(typeof(PenaltyEntity))!;

        var property = entityType.FindComplexProperty("_monetaryFinePaid");
        property.Should().NotBeNull("Maybe<Money> should produce a complex property via backing field");
        property!.IsNullable.Should().BeTrue();
    }

    [Fact]
    public void MaybeMoney_ColumnNaming_FollowsMoneyConvention()
    {
        var entityType = Context.Model.FindEntityType(typeof(PenaltyEntity))!;
        var moneyType = entityType.FindComplexProperty("_monetaryFinePaid")!.ComplexType;

        // Column names use the original property name (MonetaryFinePaid), not the field name
        moneyType.FindProperty(nameof(Money.Amount))!.GetColumnName()
            .Should().Be("MonetaryFinePaid");
        moneyType.FindProperty(nameof(Money.Currency))!.GetColumnName()
            .Should().Be("MonetaryFinePaidCurrency");
    }

    [Fact]
    public void RequiredMoney_CoexistsWithOptionalMoney()
    {
        var entityType = Context.Model.FindEntityType(typeof(PenaltyEntity))!;

        var required = entityType.FindComplexProperty("MonetaryFine");
        required.Should().NotBeNull();
        required!.IsNullable.Should().BeFalse();

        var requiredAmount = required.ComplexType.FindProperty(nameof(Money.Amount))!;
        requiredAmount.IsNullable.Should().BeFalse("required Money amount should not be nullable");
    }

    [Fact]
    public async Task MaybeMoney_RequiredAndOptional_RoundTrip_PreservesDistinctAmountsAndCurrencies()
    {
        var ct = TestContext.Current.CancellationToken;
        var penalty = new PenaltyEntity
        {
            Id = 3,
            Description = "Fine with partial payment",
            MonetaryFine = Money.Create(1000.00m, "EUR"),
            MonetaryFinePaid = Maybe.From(Money.Create(250.00m, "USD"))
        };

        Context.Penalties.Add(penalty);
        await Context.SaveChangesAsync(ct);
        Context.ChangeTracker.Clear();

        var loaded = await Context.Penalties.FindAsync([3], ct);
        loaded.Should().NotBeNull();
        loaded!.MonetaryFine.Amount.Should().Be(1000.00m);
        loaded.MonetaryFine.Currency.Value.Should().Be("EUR");
        loaded.MonetaryFinePaid.Should().HaveValue().Which.Amount.Should().Be(250.00m);
        loaded.MonetaryFinePaid.Value.Currency.Value.Should().Be("USD");
    }

    [Fact]
    public async Task MaybeMoney_RequiredPresent_OptionalNone_RoundTrip()
    {
        var ct = TestContext.Current.CancellationToken;
        var penalty = new PenaltyEntity
        {
            Id = 4,
            Description = "Fine issued, not yet paid",
            MonetaryFine = Money.Create(750.00m, "EUR")
            // MonetaryFinePaid stays None
        };

        Context.Penalties.Add(penalty);
        await Context.SaveChangesAsync(ct);
        Context.ChangeTracker.Clear();

        var loaded = await Context.Penalties.FindAsync([4], ct);
        loaded.Should().NotBeNull();
        loaded!.MonetaryFine.Amount.Should().Be(750.00m);
        loaded.MonetaryFine.Currency.Value.Should().Be("EUR");
        loaded.MonetaryFinePaid.HasValue.Should().BeFalse();
    }

    [Fact]
    public async Task MaybeMoney_Update_SomeToNone()
    {
        var ct = TestContext.Current.CancellationToken;
        var penalty = new PenaltyEntity
        {
            Id = 5,
            Description = "Refunded fine",
            MonetaryFine = Money.Create(500.00m, "USD"),
            MonetaryFinePaid = Maybe.From(Money.Create(500.00m, "USD"))
        };

        Context.Penalties.Add(penalty);
        await Context.SaveChangesAsync(ct);
        Context.ChangeTracker.Clear();

        // Update: clear the payment
        var tracked = await Context.Penalties.FindAsync([5], ct);
        tracked!.MonetaryFinePaid = Maybe<Money>.None;
        await Context.SaveChangesAsync(ct);
        Context.ChangeTracker.Clear();

        var reloaded = await Context.Penalties.FindAsync([5], ct);
        reloaded.Should().NotBeNull();
        reloaded!.MonetaryFinePaid.HasValue.Should().BeFalse();
    }

    [Fact]
    public async Task MaybeMoney_Update_NoneToSome()
    {
        var ct = TestContext.Current.CancellationToken;
        var penalty = new PenaltyEntity
        {
            Id = 6,
            Description = "Payment received later",
            MonetaryFine = Money.Create(300.00m, "GBP")
            // MonetaryFinePaid starts as None
        };

        Context.Penalties.Add(penalty);
        await Context.SaveChangesAsync(ct);
        Context.ChangeTracker.Clear();

        // Update: record the payment
        var tracked = await Context.Penalties.FindAsync([6], ct);
        tracked!.MonetaryFinePaid = Maybe.From(Money.Create(300.00m, "GBP"));
        await Context.SaveChangesAsync(ct);
        Context.ChangeTracker.Clear();

        var reloaded = await Context.Penalties.FindAsync([6], ct);
        reloaded.Should().NotBeNull();
        reloaded!.MonetaryFinePaid.Should().HaveValue().Which.Amount.Should().Be(300.00m);
        reloaded.MonetaryFinePaid.Value.Currency.Value.Should().Be("GBP");
    }

    #endregion

    #region ExecuteUpdate guard for owned Maybe<T>

    private void SavePenalty(Maybe<Money> paid)
    {
        Context.Penalties.Add(new PenaltyEntity
        {
            Id = 1,
            Description = "Fine",
            MonetaryFine = Money.Create(10m, "USD"),
            MonetaryFinePaid = paid,
        });
        Context.SaveChanges();
        Context.ChangeTracker.Clear();
    }

    [Fact]
    public void SetMaybeValue_OnMoney_UpdatesBothColumns()
    {
        SavePenalty(Maybe<Money>.None);
        Context.Penalties
            .ExecuteUpdate(b => b.SetMaybeValue(
                p => p.MonetaryFinePaid,
                Money.Create(100m, "USD")));

        Context.Penalties.AsNoTracking().ToList()
            .Should().OnlyContain(p => p.MonetaryFinePaid.HasValue && p.MonetaryFinePaid.Value.Amount == 100m);
    }

    [Fact]
    public void SetMaybeNone_OnMoney_ClearsTheValue()
    {
        SavePenalty(Maybe.From(Money.Create(1m, "USD")));
        Context.Penalties
            .ExecuteUpdate(b => b.SetMaybeNone<PenaltyEntity, Money>(p => p.MonetaryFinePaid));

        Context.Penalties.AsNoTracking().ToList().Should().OnlyContain(p => !p.MonetaryFinePaid.HasValue);
    }

    #endregion

    public partial class PenaltyEntity
    {
        public int Id { get; set; }
        public string Description { get; set; } = null!;
        public Money MonetaryFine { get; set; } = null!;
        public partial Maybe<Money> MonetaryFinePaid { get; set; }
    }

    private class MaybeMoneyDbContext : DbContext
    {
        public DbSet<PenaltyEntity> Penalties => Set<PenaltyEntity>();

        public MaybeMoneyDbContext(DbContextOptions<MaybeMoneyDbContext> options) : base(options) { }

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
            configurationBuilder.ApplyTrellisConventions();
    }
}