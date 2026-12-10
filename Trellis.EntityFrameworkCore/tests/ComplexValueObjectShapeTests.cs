namespace Trellis.EntityFrameworkCore.Tests;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Trellis.EntityFrameworkCore.Tests.Helpers;
using Trellis.Primitives;

/// <summary>
/// Model shapes around the complex-type mapping that are easy to get wrong: inheritance, optional
/// composites inside composites, nullable composites, a type used both singly and in a collection,
/// explicit column names, change detection on aggregates and <see cref="Maybe{T}"/> member queries.
/// </summary>
public sealed class ComplexValueObjectShapeTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ShapeDbContext _context;

    public ComplexValueObjectShapeTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _context = new ShapeDbContext(
            new DbContextOptionsBuilder<ShapeDbContext>().UseSqlite(_connection).AddTrellisInterceptors().Options);
        _context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public void DerivedEntity_InTablePerHierarchy_RoundTripsItsValues()
    {
        _context.Add(new ShapeDerived { Id = 1, Price = Money.Create(3m, "USD") });
        _context.Add(new ShapeBase { Id = 2 });
        Save();

        _context.Set<ShapeBase>().OfType<ShapeDerived>().Single().Price.Amount.Should().Be(3m);
        _context.Set<ShapeBase>().Count().Should().Be(2);
    }

    [Fact]
    public void OptionalComposite_InsideAComposite_RoundTripsSomeAndNone()
    {
        _context.Add(new ShapeHolder { Id = 1, Quote = new TestQuote("a", Maybe.From(Money.Create(9m, "USD"))) });
        _context.Add(new ShapeHolder { Id = 2, Quote = new TestQuote("b", Maybe<Money>.None) });
        Save();

        var saved = _context.Set<ShapeHolder>().OrderBy(h => h.Id).ToList();
        saved[0].Quote.Fee.Value.Amount.Should().Be(9m);
        saved[1].Quote.Fee.HasValue.Should().BeFalse();
        _context.Database.GenerateCreateScript().Should().Contain("\"Quote_Fee\"").And.Contain("\"Quote_FeeCurrency\"");
    }

    [Fact]
    public void NullableCompositeProperty_RoundTripsNull()
    {
        _context.Add(new ShapeHolder { Id = 1, Quote = new TestQuote("a", Maybe<Money>.None) });
        Save();

        _context.Set<ShapeHolder>().Single().Alternate.Should().BeNull();
    }

    [Fact]
    public void SameType_AsPropertyAndCollection_KeepsTheCollectionInItsOwnTable()
    {
        var address = TestAddress.Create("123 Main St", "Springfield", "IL", "62701");
        var holder = new ShapeHolder
        {
            Id = 1,
            Quote = new TestQuote("a", Maybe<Money>.None),
            Alternate = address,
        };
        holder.Visited.Add(TestAddress.Create("1 Elm St", "Seattle", "WA", "98101"));
        _context.Add(holder);
        Save();

        var model = _context.Model.FindEntityType(typeof(ShapeHolder))!;
        model.GetNavigations().Select(n => n.Name).Should().Equal(["Visited"]);
        _context.Set<ShapeHolder>().Single().Visited.Should().ContainSingle();
    }

    [Fact]
    public void ExplicitColumnName_OverridesTheConvention()
    {
        var script = _context.Database.GenerateCreateScript();

        script.Should().Contain("\"quote_label\"").And.NotContain("\"Quote_Label\"");
    }

    [Fact]
    public void ChangingOnlyAValueObject_ChangesTheAggregateETag()
    {
        var aggregate = new ShapeAggregate(ShapeId.Create(1), Money.Create(1m, "USD"));
        _context.Add(aggregate);
        Save();
        var loaded = _context.Set<ShapeAggregate>().Single();
        var before = loaded.ETag;

        loaded.Reprice(Money.Create(2m, "USD"));
        Save();

        _context.Set<ShapeAggregate>().Single().ETag.Should().NotBe(before);
    }

    [Fact]
    public void Maybe_NaturalExpressions_Translate()
    {
        _context.Add(new ShapeAggregate(ShapeId.Create(1), Money.Create(1m, "USD")) { Discount = Maybe.From(Money.Create(5m, "USD")) });
        _context.Add(new ShapeAggregate(ShapeId.Create(2), Money.Create(1m, "USD")));
        Save();
        var set = _context.Set<ShapeAggregate>();

        set.Count(a => a.Discount.HasValue).Should().Be(1);
        set.Count(a => a.Discount.HasValue && a.Discount.Value.Amount > 1m).Should().Be(1);
        set.Count(a => a.Discount == Maybe.From(Money.Create(5m, "USD"))).Should().Be(1);
        set.WhereEquals(a => a.Discount, Money.Create(5m, "USD")).Count().Should().Be(1);
    }

    [Fact]
    public void CompositeThatStaysOwned_NamesItsNestedValuesFromItsOwnTable()
    {
        var script = _context.Database.GenerateCreateScript();

        // Required: shares the entity's table, so the property path prefixes the nested columns.
        script.Should().Contain("\"Route_Fee\"").And.Contain("\"Route_FeeCurrency\"");
        // Optional: a composite holding a collection moves to its own table, which resets the prefix.
        var optional = script[script.IndexOf("CREATE TABLE \"AaaRouteHolder_Detour\"", StringComparison.Ordinal)..];
        optional = optional[..optional.IndexOf(");", StringComparison.Ordinal)];
        optional.Should().Contain("\"Fee\"").And.Contain("\"FeeCurrency\"").And.NotContain("Detour_Fee");
    }

    [Fact]
    public void CompositeThatStaysOwned_InItsOwnTable_WhenTheOwnerIsProcessedLater()
    {
        var script = _context.Database.GenerateCreateScript();

        var table = script[script.IndexOf("CREATE TABLE \"ZzzTripHolder_Trip\"", StringComparison.Ordinal)..];
        table = table[..table.IndexOf(");", StringComparison.Ordinal)];
        table.Should().Contain("\"Fee\"").And.Contain("\"FeeCurrency\"").And.NotContain("Trip_Fee");
    }

    private void Save()
    {
        _context.SaveChanges();
        _context.ChangeTracker.Clear();
    }
}

public class ShapeBase
{
    public int Id { get; set; }
}

public class ShapeDerived : ShapeBase
{
    public Money Price { get; set; } = null!;
}

[OwnedEntity]
public partial class TestQuote : ValueObject
{
    public string Label { get; private set; }

    public partial Maybe<Money> Fee { get; private set; }

    public TestQuote(string label, Maybe<Money> fee)
    {
        Label = label;
        Fee = fee;
    }

    protected override void GetEqualityComponents(ref EqualityComponents components)
    {
        components.Add(Label);
        components.Add(Fee.HasValue ? Fee.Value : null);
    }
}

[OwnedEntity]
public partial class TestRoute : ValueObject
{
    private readonly List<TestAddress> _stops = [];

    public Money Fee { get; private set; }

    public IReadOnlyList<TestAddress> Stops => _stops;

    public TestRoute(Money fee) => Fee = fee;

    protected override void GetEqualityComponents(ref EqualityComponents components) => components.Add(Fee);
}

// Named to sort before the owned types it declares.
public partial class AaaRouteHolder
{
    public int Id { get; set; }

    public TestRoute Route { get; set; } = null!;

    public partial Maybe<TestRoute> Detour { get; set; }
}

[OwnedEntity]
public partial class TestAaaTrip : ValueObject
{
    private readonly List<TestAddress> _stops = [];

    public Money Fee { get; private set; }

    public IReadOnlyList<TestAddress> Stops => _stops;

    public TestAaaTrip(Money fee) => Fee = fee;

    protected override void GetEqualityComponents(ref EqualityComponents components) => components.Add(Fee);
}

// Used once, so EF names the owned type by its CLR name, which sorts before this owner.
public partial class ZzzTripHolder
{
    public int Id { get; set; }

    public partial Maybe<TestAaaTrip> Trip { get; set; }
}

public class ShapeHolder
{
    public int Id { get; set; }

    public TestQuote Quote { get; set; } = null!;

    public TestAddress? Alternate { get; set; }

    public List<TestAddress> Visited { get; set; } = [];
}

public partial class ShapeId : RequiredInt<ShapeId>;

public partial class ShapeAggregate : Aggregate<ShapeId>
{
    public Money Price { get; private set; }

    public partial Maybe<Money> Discount { get; set; }

    public ShapeAggregate(ShapeId id, Money price)
        : base(id) => Price = price;

    private ShapeAggregate()
        : base(null!) => Price = null!;

    public void Reprice(Money price) => Price = price;
}

internal sealed class ShapeDbContext(DbContextOptions<ShapeDbContext> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.ApplyTrellisConventions(typeof(ShapeDbContext).Assembly);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ShapeBase>(b => b.Property(e => e.Id).ValueGeneratedNever());
        modelBuilder.Entity<ShapeDerived>();
        modelBuilder.Entity<ShapeHolder>(b =>
        {
            b.Property(e => e.Id).ValueGeneratedNever();
            b.ComplexProperty(e => e.Quote, q => q.Property(v => v.Label).HasColumnName("quote_label"));
            b.OwnsMany(e => e.Visited, v =>
            {
                v.Property<Guid>("Key").ValueGeneratedOnAdd();
                v.HasKey("Key");
            });
        });
        modelBuilder.Entity<AaaRouteHolder>();
        modelBuilder.Entity<ZzzTripHolder>();
        modelBuilder.Entity<ShapeAggregate>(b =>
        {
            b.HasKey(e => e.Id);
            b.Property(e => e.Id).ValueGeneratedNever();
        });
    }
}
