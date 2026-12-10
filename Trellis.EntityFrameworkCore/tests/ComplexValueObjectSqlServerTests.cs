namespace Trellis.EntityFrameworkCore.Tests;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Trellis.EntityFrameworkCore.Tests.Helpers;
using Trellis.Primitives;

/// <summary>
/// SQL Server round-trip for value objects mapped as complex types: shared instances, optional and
/// nested values, the discriminator for an all-optional value, member queries and bulk updates.
/// </summary>
public class ComplexValueObjectSqlServerTests(SqlServerTestcontainersFixture sqlServerFixture)
{
    private const string LocalDbConnectionString =
        "Server=(localdb)\\MSSQLLocalDB;Database=TrellisComplexVoTests;Trusted_Connection=True;TrustServerCertificate=True";

    [Fact]
    public async Task SharedOptionalAndNestedValues_RoundTrip_OnSqlServer()
    {
        if (!sqlServerFixture.IsEnabled && !SqlServerAvailable())
        {
            Assert.Skip("SQL Server (LocalDB) is not available");
            return;
        }

        var ct = TestContext.Current.CancellationToken;
        var connectionString = sqlServerFixture.IsEnabled
            ? await sqlServerFixture.CreateConnectionStringAsync()
            : LocalDbConnectionString;
        await using var context = CreateContext(connectionString);
        await context.Database.EnsureDeletedAsync(ct);
        try
        {
            await context.Database.EnsureCreatedAsync(ct);
            var amount = Money.Create(12.345m, "BHD");
            var address = TestAddress.Create("123 Main St", "Springfield", "IL", "62701");
            var location = TestAddressWithMoney.Create("789 Elm St", "Seattle", 4m, "USD");
            var some = Order(1, amount, address, location);
            some.Discount = Maybe.From(amount);
            some.Dropoff = Maybe.From(location);
            some.Period = Maybe.From(TestDateRange.Create(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1), "Q1"));
            some.Remarks = Maybe.From(new TestRemarks(null, null));

            context.Orders.AddRange(some, Order(2, amount, address, location));
            await context.SaveChangesAsync(ct);
            context.ChangeTracker.Clear();

            var saved = await context.Orders.AsNoTracking().OrderBy(o => o.Id).ToListAsync(ct);
            saved[0].Total.Amount.Should().Be(12.345m);
            saved[0].Dropoff.Value.Should().Be(location);
            saved[0].Period.Value.Label.Should().Be("Q1");
            saved[0].Remarks.HasValue.Should().BeTrue();
            saved[1].Discount.HasValue.Should().BeFalse();
            saved[1].Dropoff.HasValue.Should().BeFalse();
            saved[1].Remarks.HasValue.Should().BeFalse();

            (await context.Orders.WhereHasValue(o => o.Discount).CountAsync(ct)).Should().Be(1);
            (await context.Orders.CountAsync(o => o.Total.Amount > 10m, ct)).Should().Be(2);

            await context.Orders.Where(o => o.Id == 2).ExecuteUpdateAsync(
                s => s.SetMaybeValue(o => o.Discount, Money.Create(3m, "USD")), ct);
            (await context.Orders.WhereHasValue(o => o.Discount).CountAsync(ct)).Should().Be(2);
        }
        finally
        {
            await context.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private static ComplexDbContext CreateContext(string connectionString) => new(
        new DbContextOptionsBuilder<ComplexDbContext>()
            .UseSqlServer(connectionString)
            .AddTrellisInterceptors()
            .Options);

    private static ComplexOrder Order(int id, Money amount, TestAddress address, TestAddressWithMoney location) => new()
    {
        Id = id,
        Subtotal = amount,
        Total = amount,
        BillingAddress = address,
        ShippingAddress = address,
        Pickup = location,
    };

    private static bool SqlServerAvailable()
    {
        try
        {
            using var connection = new SqlConnection(
                "Server=(localdb)\\MSSQLLocalDB;Database=master;Trusted_Connection=True;TrustServerCertificate=True");
            connection.Open();
            return true;
        }
        catch (SqlException)
        {
            return false;
        }
        catch (PlatformNotSupportedException)
        {
            return false;
        }
    }
}
