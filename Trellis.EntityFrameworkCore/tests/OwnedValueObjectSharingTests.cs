namespace Trellis.EntityFrameworkCore.Tests;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Trellis.EntityFrameworkCore.Tests.Helpers;
using Trellis.Primitives;

/// <summary>
/// Pins a limit of the owned-type mapping used for <see cref="Money"/> and composite value objects:
/// EF Core ties a tracked owned instance to one owner, so reusing one can fail when it is added or saved.
/// The EF Core API reference documents this and the copy workaround.
/// </summary>
public sealed class OwnedValueObjectSharingTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly SharingDbContext _context;

    public OwnedValueObjectSharingTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<SharingDbContext>()
            .UseSqlite(_connection).IgnoreManyServiceProvidersCreatedWarning()
            .Options;
        _context = new SharingDbContext(options);
        _context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public void Add_Money_SameInstanceOnTwoProperties_Throws()
    {
        var price = Money.Create(10m, "USD");

        var act = () => _context.Orders.Add(NewOrder(1, subtotal: price, total: price));

        act.Should().Throw<InvalidOperationException>().WithMessage("*multiple owners*");
    }

    [Fact]
    public void Add_Money_SameInstanceOnTwoNewEntities_Throws()
    {
        var price = Money.Create(10m, "USD");
        _context.Orders.Add(NewOrder(1, subtotal: price));

        var act = () => _context.Orders.Add(NewOrder(2, subtotal: price));

        act.Should().Throw<InvalidOperationException>().WithMessage("*multiple owners*");
    }

    [Fact]
    public void Add_CompositeValueObject_SameInstanceOnTwoProperties_Throws()
    {
        var address = NewAddress();

        var act = () => _context.Orders.Add(NewOrder(1, billing: address, shipping: address));

        act.Should().Throw<InvalidOperationException>().WithMessage("*multiple owners*");
    }

    [Fact]
    public void Add_CompositeCopySharingNestedMoney_OnSecondEntity_Throws()
    {
        var pickup = NewLocation();
        var shallowCopy = new TestAddressWithMoney(pickup.Street, pickup.City, pickup.DeliveryFee);
        _context.Orders.Add(NewOrder(1, pickup: pickup));

        var act = () => _context.Orders.Add(NewOrder(2, pickup: shallowCopy));

        act.Should().Throw<InvalidOperationException>().WithMessage("*multiple owners*");
    }

    [Fact]
    public void SaveChanges_Money_AssignedFromAnotherPropertyOfTrackedEntity_Throws()
    {
        Save(NewOrder(1));
        _context.ChangeTracker.Clear();
        var order = _context.Orders.Single();

        order.Total = order.Subtotal;
        var act = () => _context.SaveChanges();

        act.Should().Throw<InvalidOperationException>().WithMessage("*multiple owners*");
    }

    [Fact]
    public void SaveChanges_Money_AssignedFromAnotherTrackedEntity_Throws()
    {
        Save(NewOrder(1), NewOrder(2));
        _context.ChangeTracker.Clear();
        var orders = _context.Orders.OrderBy(o => o.Id).ToList();

        orders[1].Total = orders[0].Total;
        var act = () => _context.SaveChanges();

        act.Should().Throw<InvalidOperationException>().WithMessage("*part of a key*");
    }

    [Fact]
    public void SaveChanges_CopiedValuesIncludingNestedMoney_SavesBoth()
    {
        Save(NewOrder(1));
        _context.ChangeTracker.Clear();
        var order = _context.Orders.Single();

        order.Total = Money.Create(order.Subtotal.Amount, order.Subtotal.Currency.Value);
        var billing = order.BillingAddress;
        order.ShippingAddress = TestAddress.Create(billing.Street, billing.City, billing.State, billing.ZipCode);
        var pickup = order.Pickup;
        order.Dropoff = TestAddressWithMoney.Create(
            pickup.Street, pickup.City, pickup.DeliveryFee.Amount, pickup.DeliveryFee.Currency.Value);
        _context.SaveChanges();
        _context.ChangeTracker.Clear();

        var saved = _context.Orders.Single();
        saved.Total.Should().Be(saved.Subtotal);
        saved.ShippingAddress.Should().Be(saved.BillingAddress);
        saved.Dropoff.Should().Be(saved.Pickup);
    }

    private void Save(params SharingOrder[] orders)
    {
        _context.Orders.AddRange(orders);
        _context.SaveChanges();
    }

    private static TestAddress NewAddress() => TestAddress.Create("123 Main St", "Springfield", "IL", "62701");

    private static TestAddressWithMoney NewLocation() => TestAddressWithMoney.Create("789 Elm St", "Seattle", 4m, "USD");

    private static SharingOrder NewOrder(
        int id,
        Money? subtotal = null,
        Money? total = null,
        TestAddress? billing = null,
        TestAddress? shipping = null,
        TestAddressWithMoney? pickup = null,
        TestAddressWithMoney? dropoff = null) =>
        new()
        {
            Id = id,
            Subtotal = subtotal ?? Money.Create(5m, "USD"),
            Total = total ?? Money.Create(6m, "USD"),
            BillingAddress = billing ?? NewAddress(),
            ShippingAddress = shipping ?? TestAddress.Create("456 Oak Ave", "Portland", "OR", "97201"),
            Pickup = pickup ?? NewLocation(),
            Dropoff = dropoff ?? NewLocation(),
        };

    private sealed class SharingOrder
    {
        public int Id { get; set; }
        public Money Subtotal { get; set; } = null!;
        public Money Total { get; set; } = null!;
        public TestAddress BillingAddress { get; set; } = null!;
        public TestAddress ShippingAddress { get; set; } = null!;
        public TestAddressWithMoney Pickup { get; set; } = null!;
        public TestAddressWithMoney Dropoff { get; set; } = null!;
    }

    private sealed class SharingDbContext(DbContextOptions<SharingDbContext> options) : DbContext(options)
    {
        public DbSet<SharingOrder> Orders => Set<SharingOrder>();

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
            configurationBuilder.ApplyTrellisConventions(typeof(TestAddress).Assembly);
    }
}
