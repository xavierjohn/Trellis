namespace Trellis.EntityFrameworkCore.Tests;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Trellis.EntityFrameworkCore.Tests.Helpers;
using Trellis.Primitives;

/// <summary>
/// <see cref="Money"/> and composite value objects are mapped as EF Core complex types, so they keep
/// value semantics: one instance can be assigned to any number of properties and entities.
/// </summary>
public class ComplexValueObjectMappingTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ComplexDbContext _context;

    public ComplexValueObjectMappingTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _context = CreateContext();
        _context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Model_SingleValuedValueObjects_AreComplexProperties()
    {
        var order = _context.Model.FindEntityType(typeof(ComplexOrder))!;

        order.GetNavigations().Should().BeEmpty();
        order.GetComplexProperties().Select(p => p.Name).Should().BeEquivalentTo(
            "Subtotal", "Total", "BillingAddress", "ShippingAddress", "Pickup",
            "_discount", "_giftAddress", "_dropoff", "_period", "_remarks");
    }

    [Fact]
    public void Add_SameInstances_OnSeveralPropertiesAndEntities_SavesAll()
    {
        var amount = Money.Create(10m, "USD");
        var address = NewAddress();
        var location = NewLocation();

        Save(
            NewOrder(1, amount, amount, address, address, location),
            NewOrder(2, amount, amount, address, address, location));

        var saved = _context.Orders.OrderBy(o => o.Id).ToList();
        saved.Select(o => o.Total.Amount).Should().Equal([10m, 10m]);
        saved.Select(o => o.ShippingAddress.City).Should().Equal(["Springfield", "Springfield"]);
        saved.Select(o => o.Pickup.DeliveryFee.Amount).Should().Equal([4m, 4m]);
    }

    [Fact]
    public void SaveChanges_ValueAssignedFromAnotherTrackedEntity_UpdatesOnlyTheTarget()
    {
        Save(NewOrder(1, total: Money.Create(5m, "USD")), NewOrder(2, total: Money.Create(7m, "EUR")));
        var orders = _context.Orders.OrderBy(o => o.Id).ToList();

        orders[1].Total = orders[0].Total;
        orders[0].Subtotal = orders[0].Total;
        orders[1].ShippingAddress = orders[0].BillingAddress;
        _context.SaveChanges();
        _context.ChangeTracker.Clear();

        var saved = _context.Orders.OrderBy(o => o.Id).ToList();
        saved[0].Subtotal.Amount.Should().Be(5m);
        saved[1].Total.Amount.Should().Be(5m);
        saved[1].Total.Currency.Value.Should().Be("USD");
        saved[1].ShippingAddress.Should().Be(saved[0].BillingAddress);
    }

    [Fact]
    public void SaveChanges_EqualReplacement_LeavesEntityUnchanged()
    {
        Save(NewOrder(1));
        var order = _context.Orders.Single();

        order.Total = Money.Create(order.Total.Amount, order.Total.Currency.Value);
        order.BillingAddress = NewAddress();
        _context.ChangeTracker.DetectChanges();

        _context.Entry(order).State.Should().Be(EntityState.Unchanged);
    }

    [Fact]
    public void Columns_KeepTrellisNaming()
    {
        var script = _context.Database.GenerateCreateScript();

        foreach (var column in new[]
        {
            "\"Total\"", "\"TotalCurrency\"", "\"BillingAddress_City\"", "\"Pickup_City\"",
            "\"Pickup_DeliveryFee\"", "\"Pickup_DeliveryFeeCurrency\"", "\"Discount\"", "\"DiscountCurrency\"",
            "\"GiftAddress_City\"", "\"Dropoff_City\"", "\"Dropoff_DeliveryFee\"", "\"Dropoff_DeliveryFeeCurrency\"",
            "\"Period_Start\"", "\"Remarks_First\"",
        })
            script.Should().Contain(column);

        script.Should().NotContain("\"_");
        script.Should().NotContain("CREATE TABLE \"ComplexOrder_");
    }

    [Fact]
    public void Maybe_CompositeValues_RoundTripSomeAndNone()
    {
        var some = NewOrder(1);
        some.Discount = Maybe.From(some.Total);
        some.GiftAddress = Maybe.From(some.BillingAddress);
        some.Dropoff = Maybe.From(some.Pickup);
        some.Period = Maybe.From(TestDateRange.Create(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1), "Q1"));
        Save(some, NewOrder(2));

        var saved = _context.Orders.OrderBy(o => o.Id).ToList();

        saved[0].Discount.Value.Should().Be(saved[0].Total);
        saved[0].GiftAddress.Value.Should().Be(saved[0].BillingAddress);
        saved[0].Dropoff.Value.Should().Be(saved[0].Pickup);
        saved[0].Period.Value.Label.Should().Be("Q1");
        saved[1].Discount.HasValue.Should().BeFalse();
        saved[1].GiftAddress.HasValue.Should().BeFalse();
        saved[1].Dropoff.HasValue.Should().BeFalse();
        saved[1].Period.HasValue.Should().BeFalse();
    }

    [Fact]
    public void Maybe_CompositeWithOnlyOptionalMembers_DistinguishesEmptyFromNone()
    {
        var empty = NewOrder(1);
        empty.Remarks = Maybe.From(new TestRemarks(null, null));
        Save(empty, NewOrder(2));

        var saved = _context.Orders.OrderBy(o => o.Id).ToList();

        saved[0].Remarks.HasValue.Should().BeTrue();
        saved[1].Remarks.HasValue.Should().BeFalse();
    }

    [Fact]
    public void Queries_FilterOnMembersAndPresence()
    {
        var some = NewOrder(1, total: Money.Create(50m, "USD"));
        some.Discount = Maybe.From(Money.Create(5m, "USD"));
        Save(some, NewOrder(2, total: Money.Create(1m, "USD")));

        _context.Orders.Where(o => o.Total.Amount > 10m).Select(o => o.Id).Should().Equal([1]);
        _context.Orders.WhereHasValue(o => o.Discount).Select(o => o.Id).Should().Equal([1]);
        _context.Orders.WhereNone(o => o.Discount).Select(o => o.Id).Should().Equal([2]);
    }

    [Fact]
    public async Task ExecuteUpdate_MaybeComposite_SetsAndClears()
    {
        var ct = TestContext.Current.CancellationToken;
        Save(NewOrder(1));

        await _context.Orders.ExecuteUpdateAsync(
            s => s.SetMaybeValue(o => o.Discount, Money.Create(3m, "USD")), ct);
        (await _context.Orders.AsNoTracking().SingleAsync(ct)).Discount.Value.Amount.Should().Be(3m);

        await _context.Orders.ExecuteUpdateAsync(s => s.SetMaybeNone(o => o.Discount), ct);
        (await _context.Orders.AsNoTracking().SingleAsync(ct)).Discount.HasValue.Should().BeFalse();
    }

    [Fact]
    public void ExplicitOwnsOne_StillMapsAnOwnedType()
    {
        using var context = new ExplicitOwnedDbContext(
            new DbContextOptionsBuilder<ExplicitOwnedDbContext>().UseSqlite(_connection).Options);

        var holder = context.Model.FindEntityType(typeof(PriceHolder))!;

        holder.GetNavigations().Select(n => n.Name).Should().Equal(["Price"]);
        holder.GetComplexProperties().Should().BeEmpty();
    }

    [Fact]
    public void Index_OverACompositeMember_CanBeDeclared()
    {
        using var context = new IndexedDbContext(
            new DbContextOptionsBuilder<IndexedDbContext>().UseSqlite(_connection).Options);

        context.Database.GenerateCreateScript().Should().Contain("(\"Price\")");
    }

    private ComplexDbContext CreateContext() => new(
        new DbContextOptionsBuilder<ComplexDbContext>().UseSqlite(_connection).AddTrellisInterceptors().Options);

    private void Save(params ComplexOrder[] orders)
    {
        _context.Orders.AddRange(orders);
        _context.SaveChanges();
        _context.ChangeTracker.Clear();
    }

    private static TestAddress NewAddress() => TestAddress.Create("123 Main St", "Springfield", "IL", "62701");

    private static TestAddressWithMoney NewLocation() => TestAddressWithMoney.Create("789 Elm St", "Seattle", 4m, "USD");

    private static ComplexOrder NewOrder(
        int id,
        Money? subtotal = null,
        Money? total = null,
        TestAddress? billing = null,
        TestAddress? shipping = null,
        TestAddressWithMoney? pickup = null) => new()
        {
            Id = id,
            Subtotal = subtotal ?? Money.Create(1m, "USD"),
            Total = total ?? Money.Create(2m, "USD"),
            BillingAddress = billing ?? NewAddress(),
            ShippingAddress = shipping ?? NewAddress(),
            Pickup = pickup ?? NewLocation(),
        };
}

public partial class ComplexOrder
{
    public int Id { get; set; }

    public Money Subtotal { get; set; } = null!;

    public Money Total { get; set; } = null!;

    public TestAddress BillingAddress { get; set; } = null!;

    public TestAddress ShippingAddress { get; set; } = null!;

    public TestAddressWithMoney Pickup { get; set; } = null!;

    public partial Maybe<Money> Discount { get; set; }

    public partial Maybe<TestAddress> GiftAddress { get; set; }

    public partial Maybe<TestAddressWithMoney> Dropoff { get; set; }

    public partial Maybe<TestDateRange> Period { get; set; }

    public partial Maybe<TestRemarks> Remarks { get; set; }
}

[OwnedEntity]
public partial class TestRemarks : ValueObject
{
    public string? First { get; private set; }

    public string? Second { get; private set; }

    public TestRemarks(string? first, string? second)
    {
        First = first;
        Second = second;
    }

    protected override void GetEqualityComponents(ref EqualityComponents components)
    {
        components.Add(First);
        components.Add(Second);
    }
}

public class PriceHolder
{
    public int Id { get; set; }

    public Money Price { get; set; } = null!;
}

internal sealed class ComplexDbContext(DbContextOptions<ComplexDbContext> options) : DbContext(options)
{
    public DbSet<ComplexOrder> Orders => Set<ComplexOrder>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.ApplyTrellisConventions(typeof(TestAddress).Assembly);

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<ComplexOrder>(b => b.Property(o => o.Id).ValueGeneratedNever());
}

internal sealed class ExplicitOwnedDbContext(DbContextOptions<ExplicitOwnedDbContext> options) : DbContext(options)
{
    public DbSet<PriceHolder> Holders => Set<PriceHolder>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.ApplyTrellisConventions(typeof(TestAddress).Assembly);

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<PriceHolder>().OwnsOne(h => h.Price);
}

internal sealed class IndexedDbContext(DbContextOptions<IndexedDbContext> options) : DbContext(options)
{
    public DbSet<PriceHolder> Holders => Set<PriceHolder>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.ApplyTrellisConventions(typeof(TestAddress).Assembly);

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<PriceHolder>().HasIndex(h => h.Price.Amount);
}
