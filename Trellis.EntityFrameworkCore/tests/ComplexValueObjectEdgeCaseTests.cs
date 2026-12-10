namespace Trellis.EntityFrameworkCore.Tests;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Trellis.EntityFrameworkCore.Tests.Helpers;
using Trellis.Primitives;

/// <summary>
/// Shapes where a naive complex-type conversion loses data, collides or fails to build: composites that
/// reference an entity or expose computed members, JSON mapping, a member named like the discriminator,
/// and sibling types in a table-per-hierarchy.
/// </summary>
public sealed class ComplexValueObjectEdgeCaseTests : IDisposable
{
    private readonly SqliteConnection _connection;

    public ComplexValueObjectEdgeCaseTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public void CompositeReferencingAnEntity_KeepsTheRelationship()
    {
        using var context = Create(b => b.Entity<ContractHolder>());

        var script = context.Database.GenerateCreateScript();

        script.Should().Contain("\"Contract_SupplierId\"").And.NotContain("\"Contract_Supplier_Name\"");
    }

    [Fact]
    public void ComputedMembers_DoNotKeepACompositeOwned()
    {
        using var context = Create(b => b.Entity<BoxHolder>());
        context.Database.EnsureCreated();
        var size = new TestDimensions(2, 3);

        context.Add(new BoxHolder { Id = 1, Inner = size, Outer = size });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        context.Set<BoxHolder>().Single().Outer.Rotated.Width.Should().Be(3);
    }

    [Theory]
    [InlineData(JsonShape.Complex)]
    [InlineData(JsonShape.ComplexCollection)]
    [InlineData(JsonShape.Owned)]
    public void JsonMapping_OfValueObjects_BuildsAndRoundTrips(JsonShape shape)
    {
        using var context = new JsonDbContext(Options<JsonDbContext>(), shape);
        context.Database.EnsureCreated();
        var site = new TestSite("a", Money.Create(2m, "USD"), Maybe.From(Money.Create(3m, "USD")));

        context.Add(new JsonHolder { Id = 1, Site = site, Sites = [site] });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        var saved = context.Set<JsonHolder>().Single();
        var value = shape == JsonShape.ComplexCollection ? saved.Sites.Single() : saved.Site;
        value.Fee.Amount.Should().Be(2m);
        value.Deposit.Value.Amount.Should().Be(3m);
    }

    [Fact]
    public void MemberNamedDiscriminator_IsNotOverwritten()
    {
        using var context = Create(b => b.Entity<TaggedHolder>());
        context.Database.EnsureCreated();

        context.Add(new TaggedHolder { Id = 1, Tag = Maybe.From(new TestTagged(null, "note")) });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        var tag = context.Set<TaggedHolder>().Single().Tag.Value;
        tag.Discriminator.Should().BeNull();
        tag.Other.Should().Be("note");
    }

    [Fact]
    public void SiblingsInAHierarchy_WithTheSamePropertyName_GetDistinctColumns()
    {
        using var context = Create(b =>
        {
            b.Entity<Vehicle>();
            b.Entity<Car>();
            b.Entity<Boat>();
        });
        context.Database.EnsureCreated();

        var script = context.Database.GenerateCreateScript();
        script.Should().Contain("\"Car_Price\"").And.Contain("\"Car_PriceCurrency\"")
            .And.Contain("\"Boat_Price\"").And.Contain("\"Boat_PriceCurrency\"");

        context.Add(new Car { Id = 1, Price = Money.Create(111m, "USD") });
        context.Add(new Boat { Id = 2, Price = Money.Create(222m, "EUR") });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        context.Set<Car>().Single().Price.Amount.Should().Be(111m);
        context.Set<Boat>().Single().Price.Amount.Should().Be(222m);
    }

    [Theory]
    [InlineData(typeof(StopListHolder))]
    [InlineData(typeof(AttributedStopListHolder))]
    public void ReadOnlyCollection_OverAFieldEfCoreRecognizes_IsStillPersisted(Type holder)
    {
        using var context = Create(b => b.Entity(holder), holder);

        context.Database.GenerateCreateScript().Should().Contain("\"Route_StopsCurrency\"");
    }

    [Fact]
    public void EntitiesSharingATable_WithTheSamePropertyName_GetDistinctColumns()
    {
        using var context = Create(
            b =>
            {
                b.Entity<SplitOrder>(order =>
                {
                    order.ToTable("Orders");
                    order.HasOne(o => o.Info).WithOne().HasForeignKey<SplitOrderInfo>(i => i.Id);
                    order.Navigation(o => o.Info).IsRequired();
                });
                b.Entity<SplitOrderInfo>().ToTable("Orders");
            },
            "split");
        context.Database.EnsureCreated();

        context.Add(new SplitOrder
        {
            Id = 1,
            Total = Money.Create(1m, "USD"),
            Info = new SplitOrderInfo { Id = 1, Total = Money.Create(2m, "EUR") },
        });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        var saved = context.Set<SplitOrder>().Include(o => o.Info).Single();
        saved.Total.Amount.Should().Be(1m);
        saved.Info.Total.Amount.Should().Be(2m);
    }

    [Fact]
    public void ColumnClaimedByExplicitConfiguration_IsNotSharedWithAComplexValue()
    {
        using var context = Create(b => b.Entity<ClaimedColumnHolder>(), "claimed");
        context.Database.EnsureCreated();

        context.Add(new ClaimedColumnHolder { Id = 1, Elsewhere = "x", Home = new TestTagged("home", "other") });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        var saved = context.Set<ClaimedColumnHolder>().Single();
        saved.Elsewhere.Should().Be("x");
        saved.Home.Discriminator.Should().Be("home");
    }

    [Theory]
    [InlineData(JsonShape.Complex, "Site")]
    [InlineData(JsonShape.ComplexCollection, "Sites")]
    [InlineData(JsonShape.Owned, "Site")]
    public void JsonDocuments_UseThePublicMaybePropertyName(JsonShape shape, string column)
    {
        using var context = new JsonDbContext(Options<JsonDbContext>(), shape);
        context.Database.EnsureCreated();
        var site = new TestSite("a", Money.Create(2m, "USD"), Maybe.From(Money.Create(3m, "USD")));
        context.Add(new JsonHolder { Id = 1, Site = site, Sites = [site] });
        context.SaveChanges();

        var query = column == "Site"
            ? "SELECT \"Site\" AS \"Value\" FROM \"JsonHolder\""
            : "SELECT \"Sites\" AS \"Value\" FROM \"JsonHolder\"";
        var json = context.Database.SqlQueryRaw<string>(query).AsEnumerable().Single();

        json.Should().Contain("\"Deposit\"").And.NotContain("_deposit");
    }

    private DbContextOptions<T> Options<T>()
        where T : DbContext =>
        new DbContextOptionsBuilder<T>().UseSqlite(_connection).IgnoreManyServiceProvidersCreatedWarning().Options;

    private EdgeDbContext Create(Action<ModelBuilder> model, object? key = null) =>
        new(Options<EdgeDbContext>(), model, key ?? model.Method);

    public enum JsonShape
    {
        Complex,
        ComplexCollection,
        Owned,
    }

    private sealed class EdgeDbContext(DbContextOptions<EdgeDbContext> options, Action<ModelBuilder> model, object key)
        : DbContext(options), IModelKey
    {
        public object Key => key;

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
            configurationBuilder.ApplyTrellisConventions(typeof(ComplexValueObjectEdgeCaseTests).Assembly);

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, ModelKeyFactory>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => model(modelBuilder);
    }

    private sealed class JsonDbContext(DbContextOptions<JsonDbContext> options, JsonShape shape)
        : DbContext(options), IModelKey
    {
        public object Key => shape;

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
            configurationBuilder.ApplyTrellisConventions(typeof(ComplexValueObjectEdgeCaseTests).Assembly);

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, ModelKeyFactory>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<JsonHolder>(b =>
            {
                b.Property(e => e.Id).ValueGeneratedNever();
                switch (shape)
                {
                    case JsonShape.Complex:
                        b.ComplexProperty(e => e.Site, s => s.ToJson());
                        b.Ignore(e => e.Sites);
                        break;
                    case JsonShape.ComplexCollection:
                        b.ComplexCollection(e => e.Sites, s => s.ToJson());
                        b.Ignore(e => e.Site);
                        break;
                    default:
                        b.OwnsOne(e => e.Site, s => s.ToJson());
                        b.Ignore(e => e.Sites);
                        break;
                }
            });
    }

    private interface IModelKey
    {
        object Key { get; }
    }

    private sealed class ModelKeyFactory : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((IModelKey)context).Key, designTime);
    }
}

public class Supplier
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

[OwnedEntity]
public partial class TestContract : ValueObject
{
    public string Number { get; private set; }

    public Supplier Supplier { get; private set; }

    public TestContract(string number, Supplier supplier)
    {
        Number = number;
        Supplier = supplier;
    }

    protected override void GetEqualityComponents(ref EqualityComponents components) => components.Add(Number);
}

public class ContractHolder
{
    public int Id { get; set; }

    public TestContract Contract { get; set; } = null!;
}

[OwnedEntity]
public partial class TestDimensions : ValueObject
{
    public int Width { get; private set; }

    public int Height { get; private set; }

    public TestDimensions Rotated => new(Height, Width);

    public IEnumerable<Money> Prices => [Money.Create(Width, "USD")];

    public TestDimensions(int width, int height)
    {
        Width = width;
        Height = height;
    }

    protected override void GetEqualityComponents(ref EqualityComponents components)
    {
        components.Add(Width);
        components.Add(Height);
    }
}

public class BoxHolder
{
    public int Id { get; set; }

    public TestDimensions Inner { get; set; } = null!;

    public TestDimensions Outer { get; set; } = null!;
}

[OwnedEntity]
public partial class TestSite : ValueObject
{
    public string Name { get; private set; }

    public Money Fee { get; private set; }

    public partial Maybe<Money> Deposit { get; private set; }

    public TestSite(string name, Money fee, Maybe<Money> deposit)
    {
        Name = name;
        Fee = fee;
        Deposit = deposit;
    }

    protected override void GetEqualityComponents(ref EqualityComponents components) => components.Add(Name);
}

public class JsonHolder
{
    public int Id { get; set; }

    public TestSite Site { get; set; } = null!;

    public List<TestSite> Sites { get; set; } = [];
}

[OwnedEntity]
public partial class TestTagged : ValueObject
{
    public string? Discriminator { get; private set; }

    public string? Other { get; private set; }

    public TestTagged(string? discriminator, string? other)
    {
        Discriminator = discriminator;
        Other = other;
    }

    protected override void GetEqualityComponents(ref EqualityComponents components)
    {
        components.Add(Discriminator);
        components.Add(Other);
    }
}

public partial class TaggedHolder
{
    public int Id { get; set; }

    public partial Maybe<TestTagged> Tag { get; set; }
}

public abstract class Vehicle
{
    public int Id { get; set; }
}

public class Car : Vehicle
{
    public Money Price { get; set; } = null!;
}

public class Boat : Vehicle
{
    public Money Price { get; set; } = null!;
}

[OwnedEntity]
public partial class TestStopList : ValueObject
{
    private readonly List<Money> stops = [];

    public string Name { get; private set; }

    public IReadOnlyList<Money> Stops => stops;

    public TestStopList(string name) => Name = name;

    protected override void GetEqualityComponents(ref EqualityComponents components) => components.Add(Name);
}

public class StopListHolder
{
    public int Id { get; set; }

    public TestStopList Route { get; set; } = null!;
}

[OwnedEntity]
public partial class TestAttributedStopList : ValueObject
{
    private readonly List<Money> _visited = [];

    public string Name { get; private set; }

    [Microsoft.EntityFrameworkCore.BackingField(nameof(_visited))]
    public IReadOnlyList<Money> Stops => _visited;

    public TestAttributedStopList(string name) => Name = name;

    protected override void GetEqualityComponents(ref EqualityComponents components) => components.Add(Name);
}

public class AttributedStopListHolder
{
    public int Id { get; set; }

    public TestAttributedStopList Route { get; set; } = null!;
}

public class SplitOrder
{
    public int Id { get; set; }

    public Money Total { get; set; } = null!;

    public SplitOrderInfo Info { get; set; } = null!;
}

public class SplitOrderInfo
{
    public int Id { get; set; }

    public Money Total { get; set; } = null!;
}

public class ClaimedColumnHolder
{
    public int Id { get; set; }

    [System.ComponentModel.DataAnnotations.Schema.Column("Home_Other")]
    public string Elsewhere { get; set; } = "";

    public TestTagged Home { get; set; } = null!;
}
