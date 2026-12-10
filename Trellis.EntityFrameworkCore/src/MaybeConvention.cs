namespace Trellis.EntityFrameworkCore;

using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Internal;

/// <summary>
/// Convention that automatically maps <see cref="Maybe{T}"/> properties by discovering their
/// source-generated private nullable storage members (<c>_camelCase</c>) and configuring
/// EF Core to use the storage member as a nullable column.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Maybe{T}"/> is a <c>readonly struct</c>, which means EF Core cannot mark it
/// as nullable directly (<c>IsRequired(false)</c> throws <c>InvalidOperationException</c>).
/// This convention works with the <c>MaybePartialPropertyGenerator</c> source generator,
/// which emits private nullable storage members for <c>partial Maybe&lt;T&gt;</c> properties.
/// </para>
/// <para>
/// For each CLR property of type <c>Maybe&lt;T&gt;</c> found on an entity type, this convention:
/// </para>
/// <list type="number">
/// <item>Ignores the <c>Maybe&lt;T&gt;</c> CLR property (EF Core cannot map structs as nullable)</item>
/// <item>Maps the private <c>_camelCase</c> storage member as an EF property</item>
/// <item>Marks the storage member as optional (<c>IsRequired(false)</c>)</item>
/// <item>Configures field-only access mode</item>
/// <item>Sets the column name to the original property name (e.g., <c>Phone</c> instead of <c>_phone</c>)</item>
/// </list>
/// <para>
/// When <c>T</c> is <c>Money</c> or a composite value object, the convention maps the backing field
/// as an optional complex property. Its columns are nullable and are named from the original
/// property name. A composite that has to stay owned (it holds a collection of value objects or an
/// entity) gets an optional ownership navigation instead.
/// </para>
/// <para>
/// User code with the source generator:
/// </para>
/// <code>
/// public partial class Customer
/// {
///     public CustomerId Id { get; set; } = null!;
///     public partial Maybe&lt;PhoneNumber&gt; Phone { get; set; }
///     public partial Maybe&lt;Money&gt; Discount { get; set; }
/// }
/// </code>
/// <para>
/// No <c>MaybeProperty()</c> call is needed in <c>OnModelCreating</c> — the convention handles
/// everything automatically.
/// </para>
/// </remarks>
internal sealed class MaybeConvention(IReadOnlySet<Type> compositeTypes) : IModelFinalizingConvention
{
    /// <summary>
    /// After the model is built, discovers all <see cref="Maybe{T}"/> CLR properties on entity types
    /// and configures their generated storage members as nullable database columns.
    /// </summary>
    public void ProcessModelFinalizing(
        IConventionModelBuilder modelBuilder,
        IConventionContext<IConventionModelBuilder> context)
    {
        // Mapping a Maybe<TOwned> navigation can make EF replace an entity type that is already in the snapshot: when
        // another owned navigation of the same CLR type exists, both become shared-type entity types and the original
        // is removed. So re-read the model until every entity type still in it has been processed exactly once.
        var processed = new HashSet<IConventionEntityType>(ReferenceEqualityComparer.Instance);
        bool foundNew;
        do
        {
            foundNew = false;
            foreach (var entityType in modelBuilder.Metadata.GetEntityTypes().ToList())
            {
                if (processed.Contains(entityType))
                    continue;

                foundNew = true;
                ProcessEntityType(modelBuilder, entityType, processed);
            }
        }
        while (foundNew);
    }

    /// <summary>
    /// Processes all <see cref="Maybe{T}"/> CLR properties on a single entity type,
    /// ignoring the struct property and mapping the generated backing field instead.
    /// </summary>
    private void ProcessEntityType(
        IConventionModelBuilder modelBuilder,
        IConventionEntityType entityType,
        HashSet<IConventionEntityType> processed)
    {
        // An entity type EF removed after it was snapshotted (replaced by a shared-type twin) has no builder; its
        // replacement is picked up by the next pass in ProcessModelFinalizing.
        if (!entityType.IsInModel || !processed.Add(entityType))
            return;

        if (entityType.ClrType is null)
            return;

        foreach (var maybeProperty in MaybePropertyResolver.GetMaybeProperties(entityType.ClrType))
        {
            // Verify the generated storage member exists (source generator should have created it)
            var storageMember = MaybePropertyResolver.FindStorageMember(entityType.ClrType, maybeProperty);

            if (storageMember is null)
                throw new InvalidOperationException(
                    $"Cannot map Maybe<T> property '{maybeProperty.PropertyName}' on entity '{entityType.ClrType.Name}'. " +
                    $"Expected generated storage member '{maybeProperty.StorageMemberName}' was not found. " +
                    "Declare the property as partial so the Trellis.EntityFrameworkCore.Generator can emit the storage member, or configure the storage-member property explicitly before model finalization.");

            if (modelBuilder.Metadata.IsOwned(maybeProperty.InnerType)
                && IsValueComposite(maybeProperty.InnerType)
                && CompositeValueObjectConvention.CanMapAsComplex(maybeProperty.InnerType, compositeTypes, modelBuilder.Metadata)
                && entityType.FindNavigation(maybeProperty.StorageMemberName) is null)
            {
                ConfigureComplexMaybe(entityType, maybeProperty);
                continue;
            }

            // Remaining owned types need ownership navigations, not scalar columns.
            if (modelBuilder.Metadata.IsOwned(maybeProperty.InnerType))
            {
                ConfigureOwnedMaybe(modelBuilder, entityType, maybeProperty, storageMember, processed);
                continue;
            }

            // Always ignore the Maybe<T> CLR property — EF Core cannot map structs as nullable
            entityType.Builder.Ignore(maybeProperty.PropertyName);

            // Reuse an existing property if earlier model-building steps created it (for example via HasIndex).
            var existingBackingProp = entityType.FindProperty(maybeProperty.StorageMemberName);

            // Map or fetch the storage member as a nullable property.
            var propertyBuilder = existingBackingProp?.Builder
                ?? entityType.Builder.Property(maybeProperty.StoreType, maybeProperty.StorageMemberName);
            if (propertyBuilder is null)
                throw new InvalidOperationException(
                    $"Cannot map Maybe<T> property '{maybeProperty.PropertyName}' on entity '{entityType.ClrType.Name}'. " +
                    $"Storage member '{maybeProperty.StorageMemberName}' exists but EF Core could not map it as store type '{maybeProperty.StoreType.Name}'.");

            propertyBuilder.UsePropertyAccessMode(PropertyAccessMode.Field);
            propertyBuilder.IsRequired(false);
            propertyBuilder.HasAnnotation(RelationalAnnotationNames.ColumnName, maybeProperty.PropertyName);
        }

        foreach (var complexProperty in entityType.GetDeclaredComplexProperties())
            ProcessComplexType(complexProperty.ComplexType);
    }

    private static void ConfigureComplexMaybe(IConventionTypeBase declaringType, MaybePropertyDescriptor maybeProperty)
    {
        var storageName = maybeProperty.StorageMemberName;
        IConventionComplexProperty? complexProperty;

        if (declaringType is IConventionEntityType entityType)
        {
            entityType.Builder.Ignore(maybeProperty.PropertyName);
            complexProperty = entityType.FindComplexProperty(storageName)
                ?? entityType.Builder.ComplexProperty(maybeProperty.InnerType, storageName)?.Metadata;
        }
        else
        {
            var complexType = (IConventionComplexType)declaringType;
            complexType.Builder.Ignore(maybeProperty.PropertyName);
            complexProperty = complexType.FindComplexProperty(storageName)
                ?? complexType.Builder.ComplexProperty(maybeProperty.InnerType, storageName)?.Metadata;
        }

        if (complexProperty is null)
            return;

        complexProperty.Builder.IsRequired(false);
        complexProperty.Builder.HasAnnotation(MaybeOwnedPropertyNameAnnotation, maybeProperty.PropertyName);
    }

    // Maybe<T> members of a composite value object that is mapped as a complex type.
    private void ProcessComplexType(IConventionComplexType complexType)
    {
        foreach (var maybeProperty in MaybePropertyResolver.GetMaybeProperties(complexType.ClrType))
        {
            if (IsValueComposite(maybeProperty.InnerType))
            {
                ConfigureComplexMaybe(complexType, maybeProperty);
                continue;
            }

            complexType.Builder.Ignore(maybeProperty.PropertyName);

            var propertyBuilder = complexType.FindProperty(maybeProperty.StorageMemberName)?.Builder
                ?? complexType.Builder.Property(maybeProperty.StoreType, maybeProperty.StorageMemberName)
                ?? throw new InvalidOperationException(
                    $"Cannot map Maybe<T> property '{maybeProperty.PropertyName}' on value object '{complexType.ClrType.Name}'. " +
                    $"EF Core could not map storage member '{maybeProperty.StorageMemberName}' as store type '{maybeProperty.StoreType.Name}'.");

            propertyBuilder.UsePropertyAccessMode(PropertyAccessMode.Field);
            propertyBuilder.IsRequired(false);
            propertyBuilder.HasAnnotation(MaybeOwnedPropertyNameAnnotation, maybeProperty.PropertyName);
        }

        foreach (var nested in complexType.GetDeclaredComplexProperties())
            ProcessComplexType(nested.ComplexType);
    }

    private bool IsValueComposite(Type type) => type == typeof(Primitives.Money) || compositeTypes.Contains(type);

    /// <summary>
    /// Configures a <c>Maybe&lt;T&gt;</c> property where <c>T</c> is an owned type.
    /// Creates an optional ownership navigation via the source-generated backing field.
    /// After creating the owned entity type, recursively processes any <c>Maybe&lt;T&gt;</c>
    /// scalar properties on the owned type — these would otherwise be missed because the
    /// owned entity type was not in the <c>.ToList()</c> snapshot taken at the start of
    /// <see cref="ProcessModelFinalizing"/>.
    /// </summary>
    private void ConfigureOwnedMaybe(
        IConventionModelBuilder modelBuilder,
        IConventionEntityType entityType,
        MaybePropertyDescriptor maybeProperty,
        FieldInfo storageMember,
        HashSet<IConventionEntityType> processed)
    {
        // Ignore the Maybe<T> CLR property — EF Core cannot navigate through a struct
        entityType.Builder.Ignore(maybeProperty.PropertyName);

        // Create ownership navigation via the backing field (e.g., Money? _monetaryFinePaid).
        // Column naming and nullable marking are handled by MoneyConvention (registered after
        // MaybeConvention) using the PropertyName annotation we store here.
        var fkBuilder = entityType.Builder.HasOwnership(maybeProperty.InnerType, storageMember);
        if (fkBuilder is null)
            return;

        // Store the original property name so MoneyConvention can use it for column naming
        var navigation = entityType.FindNavigation(storageMember.Name);
        navigation?.Builder.HasAnnotation(MaybeOwnedPropertyNameAnnotation, maybeProperty.PropertyName);

        // The owned entity type was just created and is not in the outer .ToList() snapshot.
        // Process its Maybe<T> properties now so they don't get missed.
        if (navigation?.TargetEntityType is { } ownedEntityType)
            ProcessEntityType(modelBuilder, ownedEntityType, processed);
    }

    /// <summary>
    /// Annotation key used to pass the original property name from <see cref="MaybeConvention"/>
    /// to <see cref="MoneyConvention"/> for correct column naming of <c>Maybe&lt;Money&gt;</c> properties.
    /// </summary>
    internal const string MaybeOwnedPropertyNameAnnotation = "Trellis:MaybeOwnedPropertyName";
}