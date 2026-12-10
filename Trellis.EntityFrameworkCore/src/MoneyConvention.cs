namespace Trellis.EntityFrameworkCore;

using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Trellis.Primitives;

/// <summary>
/// Convention that applies standardized column facets to <see cref="Money"/>, and column naming to
/// the <see cref="Money"/> values that stay owned (collections, or explicit <c>OwnsOne</c>).
/// </summary>
/// <remarks>
/// <para>
/// For a property named <c>{Name}</c> of type <see cref="Money"/>, two columns are generated:
/// </para>
/// <list type="bullet">
/// <item><c>{Name}</c> column — <c>decimal(18,3)</c> for the monetary amount (scale 3 covers all ISO 4217 minor units)</item>
/// <item><c>{Name}Currency</c> column — <c>nvarchar(3)</c> for the ISO 4217 currency code</item>
/// </list>
/// <para>
/// Money is registered as an owned type during model initialization
/// (<see cref="IModelInitializedConvention"/>) so that EF Core discovers it.
/// <see cref="CompositeValueObjectConvention"/> then maps single values as complex types.
/// Column naming and facets are applied during model finalization
/// (<see cref="IModelFinalizingConvention"/>).
/// </para>
/// <para>
/// This applies to <see cref="Money"/> properties declared directly on entities and to
/// <see cref="Money"/> properties declared on owned entity types, including items inside
/// <c>OwnsMany</c> collections.
/// </para>
/// <para>
/// Explicit <c>OwnsOne</c> configuration in <c>OnModelCreating</c> takes precedence;
/// convention-level annotations never override explicit-level configuration.
/// </para>
/// </remarks>
internal sealed class MoneyConvention : IModelInitializedConvention, IModelFinalizingConvention
{
    private static readonly Type s_moneyType = typeof(Money);

    /// <summary>
    /// Marks <see cref="Money"/> as an owned type so that EF Core's built-in
    /// <c>NavigationDiscoveryConvention</c> creates ownership relationships
    /// instead of regular navigations.
    /// </summary>
    public void ProcessModelInitialized(
        IConventionModelBuilder modelBuilder,
        IConventionContext<IConventionModelBuilder> context) =>
        modelBuilder.Owned(s_moneyType);

    /// <summary>
    /// After the model is built, configures column names, precision, and max-length
    /// for all owned <see cref="Money"/> entity types.
    /// </summary>
    public void ProcessModelFinalizing(
        IConventionModelBuilder modelBuilder,
        IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes().ToList())
        {
            ConfigureComplexMoney(entityType);

            foreach (var navigation in entityType.GetDeclaredNavigations())
            {
                if (navigation.TargetEntityType.ClrType != s_moneyType || !navigation.TargetEntityType.IsOwned())
                    continue;

                // Check if this navigation was created by MaybeConvention for a Maybe<Money> property.
                // If so, use the original property name for column naming and mark columns nullable.
                var maybePropertyName = navigation.FindAnnotation(MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value as string;
                // A required Money nested inside a composite value object carries a chained prefix
                // (set by CompositeValueObjectConvention) without implying optionality.
                var requiredPrefix = navigation.FindAnnotation(CompositeValueObjectConvention.OwnedColumnPrefixAnnotation)?.Value as string;
                var columnPrefix = maybePropertyName ?? requiredPrefix ?? navigation.Name;

                ConfigureMoneyColumns(navigation.TargetEntityType, columnPrefix, isOptional: maybePropertyName is not null);
            }
        }
    }

    private static void ConfigureComplexMoney(IConventionTypeBase type)
    {
        foreach (var complexProperty in type.GetDeclaredComplexProperties())
        {
            var complexType = complexProperty.ComplexType;
            if (complexType.ClrType == s_moneyType)
                ConfigureMoneyFacets(complexType);
            else
                ConfigureComplexMoney(complexType);
        }
    }

    private static void ConfigureMoneyFacets(IConventionTypeBase type)
    {
        // Scale 3 accommodates all ISO 4217 minor units: 0 (JPY), 2 (USD), 3 (BHD/KWD/OMR/TND).
        // SQL Server warns for convention-strength decimal facets. DataAnnotation marks this
        // framework default as deliberate while explicit application configuration still wins.
        var amount = type.FindProperty(nameof(Money.Amount));
        amount?.Builder.HasPrecision(18, fromDataAnnotation: true);
        amount?.Builder.HasScale(3, fromDataAnnotation: true);
        type.FindProperty(nameof(Money.Currency))?.Builder.HasMaxLength(3);
    }

    private static void ConfigureMoneyColumns(IConventionEntityType entityType, string navigationName, bool isOptional)
    {
        ConfigureMoneyFacets(entityType);

        // Amount → column "{NavigationName}"
        var amount = entityType.FindProperty(nameof(Money.Amount));
        if (amount is not null)
        {
            amount.Builder.HasAnnotation(RelationalAnnotationNames.ColumnName, navigationName);
            if (isOptional)
                amount.Builder.IsRequired(false);
        }

        // Currency → column "{NavigationName}Currency", max-length 3
        var currency = entityType.FindProperty(nameof(Money.Currency));
        if (currency is not null)
        {
            currency.Builder.HasAnnotation(RelationalAnnotationNames.ColumnName, navigationName + "Currency");
            if (isOptional)
                currency.Builder.IsRequired(false);
        }
    }
}