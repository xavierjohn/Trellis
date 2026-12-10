namespace Trellis.EntityFrameworkCore;

using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Trellis.Primitives;

/// <summary>
/// Convention that maps <see cref="Money"/> and composite <see cref="ValueObject"/> types
/// (types deriving from <see cref="ValueObject"/> but not implementing <c>IScalarValue</c>)
/// as EF Core complex types.
/// </summary>
/// <remarks>
/// <para>
/// Value objects have value semantics, which EF Core's complex types preserve: one instance can be
/// assigned to any number of properties and entities. Owned types cannot, because EF Core ties each
/// tracked owned instance to a single owner.
/// </para>
/// <para>
/// The types are still registered as owned during model initialization, which is how EF Core discovers
/// them. Each single-valued ownership navigation is then replaced by a complex property as it is added.
/// </para>
/// <para>
/// Two shapes stay owned because EF Core complex types cannot express them: collections of value
/// objects (each element is a row in its own table), and composites that themselves contain a
/// collection of value objects or an entity.
/// </para>
/// <para>
/// Complex values are stored in their owner's table with <c>{PropertyName}_{Member}</c> columns
/// (<see cref="Money"/> uses <c>{PropertyName}</c> and <c>{PropertyName}Currency</c>). An optional
/// composite with no required member also gets a <c>{PropertyName}_Discriminator</c> column, which
/// distinguishes an empty value from <see cref="Maybe{T}"/> none.
/// </para>
/// <para>
/// Explicit <c>OwnsOne</c> or <c>ComplexProperty</c> configuration in <c>OnModelCreating</c> takes
/// precedence; convention-level annotations never override explicit-level configuration.
/// </para>
/// </remarks>
internal sealed class CompositeValueObjectConvention(IReadOnlySet<Type> compositeTypes)
    : IModelInitializedConvention, INavigationAddedConvention, IForeignKeyRemovedConvention, IComplexPropertyAddedConvention,
        IModelFinalizingConvention
{
    private static readonly Type s_moneyType = typeof(Money);
    internal const string MaybeStorageReasonAnnotation = "Trellis:MaybeStorageReason";

    /// <summary>
    /// Registers all discovered composite value object types as owned so that EF Core's
    /// built-in <c>NavigationDiscoveryConvention</c> creates ownership relationships
    /// instead of regular navigations.
    /// </summary>
    public void ProcessModelInitialized(
        IConventionModelBuilder modelBuilder,
        IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var type in compositeTypes)
            modelBuilder.Owned(type);
    }

    /// <summary>
    /// Fails fast when a composite value object has no parameterless constructor, then replaces a
    /// single-valued ownership navigation with a complex property.
    /// </summary>
    public void ProcessNavigationAdded(
        IConventionNavigationBuilder navigationBuilder,
        IConventionContext<IConventionNavigationBuilder> context)
    {
        var navigation = navigationBuilder.Metadata;
        var target = navigation.TargetEntityType;
        var targetType = target.ClrType;
        if (!target.IsOwned() || !IsValueComposite(targetType))
            return;

        ThrowIfNotMaterializable(targetType);

        // A collection navigation's CLR type is the collection, not the target.
        if (navigation.ClrType != targetType || !CanMapAsComplex(targetType, compositeTypes, navigation.DeclaringEntityType.Model))
            return;

        var owner = navigation.DeclaringEntityType;
        var name = navigation.Name;
        var foreignKey = navigation.ForeignKey;

        // Refused when the application configured the ownership explicitly, which then stands.
        if (foreignKey.DeclaringEntityType.Builder.HasNoRelationship(foreignKey) is null)
            return;

        if (target.IsInModel)
            owner.Model.Builder.HasNoEntityType(target);

        owner.Builder.ComplexProperty(targetType, name);
        context.StopProcessing();
    }

    /// <summary>
    /// Removes a value object type as soon as explicit configuration replaces its ownership (for example
    /// with <c>ComplexCollection</c>). EF Core would otherwise keep it until the model is finalized, and its
    /// nested complex types would collide with the ones being configured.
    /// </summary>
    public void ProcessForeignKeyRemoved(
        IConventionEntityTypeBuilder entityTypeBuilder,
        IConventionForeignKey foreignKey,
        IConventionContext<IConventionForeignKey> context)
    {
        var dependent = foreignKey.DeclaringEntityType;
        if (foreignKey.IsOwnership && dependent.IsInModel && IsValueComposite(dependent.ClrType)
            && dependent.FindOwnership() is null)
        {
            dependent.Model.Builder.HasNoEntityType(dependent);
        }
    }

    /// <summary>
    /// Fails fast on a nested composite EF Core cannot materialize, and ignores computed and
    /// <see cref="Maybe{T}"/> members before EF Core discovers them as nested complex types.
    /// <see cref="MaybeConvention"/> maps the storage members of the latter.
    /// </summary>
    public void ProcessComplexPropertyAdded(
        IConventionComplexPropertyBuilder propertyBuilder,
        IConventionContext<IConventionComplexPropertyBuilder> context)
    {
        var complexType = propertyBuilder.Metadata.ComplexType;
        var clrType = complexType.ClrType;
        if (!IsValueComposite(clrType))
            return;

        ThrowIfNotMaterializable(clrType);

        foreach (var member in InstanceProperties(clrType).Where(p => !IsStored(p)))
            complexType.Builder.Ignore(member.Name);

        foreach (var maybeProperty in MaybePropertyResolver.GetMaybeProperties(clrType))
            complexType.Builder.Ignore(maybeProperty.PropertyName);
    }

    internal static bool CanMapAsComplex(Type type, IReadOnlySet<Type> composites, IReadOnlyModel model) =>
        CanMapAsComplex(type, composites, model, []);

    private static bool CanMapAsComplex(
        Type type, IReadOnlySet<Type> composites, IReadOnlyModel model, HashSet<Type> visited)
    {
        if (!visited.Add(type))
            return false;

        foreach (var member in InstanceProperties(type).Where(IsStored))
        {
            var memberType = member.PropertyType;
            if (memberType.IsGenericType && memberType.GetGenericTypeDefinition() == typeof(Maybe<>))
                memberType = memberType.GetGenericArguments()[0];

            var element = ElementType(memberType);
            if (element is not null && (element == s_moneyType || composites.Contains(element)))
                return false;

            if (IsEntity(element ?? memberType, composites, model))
                return false;

            if ((memberType == s_moneyType || composites.Contains(memberType))
                && !CanMapAsComplex(memberType, composites, model, visited))
                return false;
        }

        visited.Remove(type);
        return true;
    }

    private static IEnumerable<PropertyInfo> InstanceProperties(Type type) =>
        type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.GetIndexParameters().Length == 0);

    // A computed property has neither a setter nor a backing field, so there is nothing to persist.
    // The field names are the ones EF Core's backing-field convention recognizes: missing one would
    // silently drop a persisted member.
    private static bool IsStored(PropertyInfo property)
    {
        const BindingFlags Declared =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        if (property.DeclaringType!.GetProperty(property.Name, Declared)?.SetMethod is not null
            || property.IsDefined(typeof(BackingFieldAttribute), inherit: true))
            return true;

        var camel = char.ToLowerInvariant(property.Name[0]) + property.Name[1..];
        string[] fieldNames =
        [
            $"<{property.Name}>k__BackingField", camel, "_" + camel, "_" + property.Name, "m_" + camel,
            "m_" + property.Name,
        ];

        for (var type = property.DeclaringType; type is not null; type = type.BaseType)
        {
            if (fieldNames.Any(name => type.GetField(name, Declared) is not null))
                return true;
        }

        return false;
    }

    private static bool IsEntity(Type type, IReadOnlySet<Type> composites, IReadOnlyModel model) =>
        type.IsClass
        && type != typeof(string)
        && type != s_moneyType
        && !composites.Contains(type)
        && (typeof(IEntity).IsAssignableFrom(type)
            || (model.FindEntityType(type) is { } entityType && !entityType.IsOwned())
            || HasConventionalKey(type));

    private static bool HasConventionalKey(Type type) =>
        type.IsDefined(typeof(PrimaryKeyAttribute), inherit: true)
        || InstanceProperties(type).Any(p =>
            p.Name.Equals("Id", StringComparison.OrdinalIgnoreCase)
            || p.Name.Equals(type.Name + "Id", StringComparison.OrdinalIgnoreCase)
            || p.IsDefined(typeof(KeyAttribute), inherit: true));

    private static Type? ElementType(Type type) =>
        type == typeof(string)
            ? null
            : type.GetInterfaces().Append(type)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ?.GetGenericArguments()[0];

    private bool IsValueComposite(Type type) => type == s_moneyType || compositeTypes.Contains(type);

    private static void ThrowIfNotMaterializable(Type type)
    {
        if (type != s_moneyType && !HasParameterlessConstructor(type))
            throw new TrellisPersistenceMappingException(MissingConstructorMessage(type));
    }

    private static bool HasParameterlessConstructor(Type type) =>
        type.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            Type.EmptyTypes,
            modifiers: null) is not null;

    private static string MissingConstructorMessage(Type type) =>
        $"The composite value object '{type.FullName}' is mapped by Trellis " +
        "conventions, but it has no parameterless constructor for EF Core to materialize it. Either " +
        "annotate it with [OwnedEntity] (Trellis.EntityFrameworkCore generates a private parameterless " +
        "constructor), or declare a private parameterless constructor on the type yourself — the latter " +
        "keeps the value object free of any Entity Framework Core dependency. See the composite " +
        "value object recipe (Recipe 13) in recipe-13-composite-value-object.md.";

    /// <summary>
    /// After the model is built, reconciles composite value object owned navigations with EF Core's
    /// table-splitting column naming. EF Core already prefixes owned columns with the owner
    /// navigation name (e.g., <c>ShippingAddress_City</c>); this convention removes the bare column
    /// names <see cref="MaybeConvention"/> stamps on <see cref="Maybe{T}"/> scalar backing fields
    /// (which would otherwise bypass that prefix), marks <see cref="Maybe{T}"/> composites nullable,
    /// and hands nested <see cref="Money"/> navigations the chained prefix for <see cref="MoneyConvention"/>.
    /// </summary>
    public void ProcessModelFinalizing(
        IConventionModelBuilder modelBuilder,
        IConventionContext<IConventionModelBuilder> context)
    {
        var processed = new HashSet<IConventionEntityType>();

        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes().ToList())
        {
            foreach (var navigation in entityType.GetDeclaredNavigations())
            {
                if (!navigation.TargetEntityType.IsOwned())
                    continue;

                // Only act on types we discovered as composite VOs
                if (!compositeTypes.Contains(navigation.TargetEntityType.ClrType)
                    || navigation.TargetEntityType.IsMappedToJson())
                    continue;

                // Skip Money — MoneyConvention handles it with specialized column naming
                if (navigation.TargetEntityType.ClrType == s_moneyType)
                    continue;

                // Already handled by a parent composite's recursive prefixing
                if (processed.Contains(navigation.TargetEntityType))
                    continue;

                // Check if this is a Maybe<T> navigation (created by MaybeConvention).
                var maybePropertyName = navigation.FindAnnotation(
                    MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value as string;

                if (maybePropertyName is null)
                {
                    // Required composite: EF Core prefixes the owned columns; clear any bare
                    // Maybe<T> names and hand nested Money its chained prefix.
                    ConfigureOwnedColumns(
                        navigation.TargetEntityType, navigation.Name, optional: false, processed);
                    continue;
                }

                // EF Core validation rejects optional dependents with nested owned types in
                // table-splitting because all-null columns make entity existence ambiguous.
                // Also, IsRequired(false) throws on non-nullable value-type properties.
                // In both cases, split to a separate table where the row's existence
                // indicates presence — no need to mark columns nullable.
                var hasNestedOwned = navigation.TargetEntityType.GetDeclaredNavigations()
                    .Any(n => n.TargetEntityType.IsOwned());
                var hasNonNullableValueType = navigation.TargetEntityType.GetDeclaredProperties()
                    .Any(p => !p.IsShadowProperty() && p.ClrType.IsValueType && Nullable.GetUnderlyingType(p.ClrType) is null);
                if (hasNestedOwned || hasNonNullableValueType)
                {
                    var ownerTypeName = entityType.ClrType?.Name ?? entityType.Name;
                    var tableName = $"{ownerTypeName}_{maybePropertyName}";
                    var target = navigation.TargetEntityType;
                    var tableSource = target.FindAnnotation(RelationalAnnotationNames.TableName)?.GetConfigurationSource();
                    var configured = target.Builder.HasAnnotation(
                        RelationalAnnotationNames.TableName, tableName);
                    if (configured is not null && tableSource is null or ConfigurationSource.Convention)
                    {
                        var reasons = new List<string>();
                        if (hasNestedOwned)
                            reasons.Add("nested owned navigations: " + string.Join(", ",
                                target.GetDeclaredNavigations().Where(n => n.TargetEntityType.IsOwned())
                                    .Select(n => n.Name).Order(StringComparer.Ordinal)));
                        if (hasNonNullableValueType)
                            reasons.Add("non-nullable value-type properties: " + string.Join(", ",
                                target.GetDeclaredProperties()
                                    .Where(p => !p.IsShadowProperty() && p.ClrType.IsValueType
                                        && Nullable.GetUnderlyingType(p.ClrType) is null)
                                    .Select(p => p.Name).Order(StringComparer.Ordinal)));
                        target.Builder.HasAnnotation(MaybeStorageReasonAnnotation, string.Join("; ", reasons));
                    }

                    continue;
                }

                ConfigureOwnedColumns(
                    navigation.TargetEntityType, maybePropertyName, optional: true, processed);
            }
        }

        // A complex value's prefix depends on its owned declaring type's table, so name it only after
        // every owned type above has been assigned one.
        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes())
        {
            if (entityType.IsMappedToJson())
            {
                UseJsonNames(entityType);
                foreach (var navigation in entityType.GetDeclaredNavigations())
                {
                    if (navigation.FindAnnotation(MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value is { } name)
                        navigation.TargetEntityType.Builder.HasAnnotation(RelationalAnnotationNames.JsonPropertyName, name);
                }

                continue;
            }

            var tablePrefix = TablePrefix(entityType);
            foreach (var complexProperty in entityType.GetDeclaredComplexProperties())
            {
                var shared = SharesNameInTable(entityType, PublicName(complexProperty));
                var prefix = shared ? $"{tablePrefix}{entityType.ClrType.Name}_" : tablePrefix;
                ConfigureComplexColumns(complexProperty, prefix, shared);
            }
        }
    }

    /// <summary>
    /// Names a complex property's columns from the public property path (never a <see cref="Maybe{T}"/>
    /// backing field), and adds a discriminator to an optional value that has no required column.
    /// </summary>
    private static void ConfigureComplexColumns(
        IConventionComplexProperty complexProperty, string parentPrefix, bool qualifiedByType)
    {
        var prefix = parentPrefix + PublicName(complexProperty);
        var complexType = complexProperty.ComplexType;

        if (complexType.IsMappedToJson())
        {
            UseJsonName(complexProperty);
            UseJsonNames(complexType);
            return;
        }

        if (complexProperty.IsNullable && complexType.GetDeclaredProperties().All(p => p.IsNullable))
        {
            // EF Core would reuse a member of the same name as the discriminator and overwrite its value.
            var name = complexType.ClrType.GetProperty("Discriminator") is null
                ? "Discriminator"
                : "TrellisDiscriminator";
            complexType.Builder.HasDiscriminator(name, typeof(string));
        }

        var isMoney = complexType.ClrType == s_moneyType;

        foreach (var property in complexType.GetDeclaredProperties())
        {
            var member = property.FindAnnotation(MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value as string
                ?? property.Name;
            var column = isMoney && member == nameof(Money.Amount) ? prefix
                : isMoney && member == nameof(Money.Currency) ? prefix + nameof(Money.Currency)
                : $"{prefix}_{member}";
            property.Builder.HasAnnotation(RelationalAnnotationNames.ColumnName, column);

            // EF Core's column de-duplication runs first and records per-table names that would win. Replace
            // them only for the clash resolved above; any other still protects a column someone else claimed.
            if (qualifiedByType
                && StoreObjectIdentifier.Create(complexType, StoreObjectType.Table) is { } table
                && property.FindOverrides(table) is not null)
                property.Builder.HasColumnName(column, table);
        }

        foreach (var nested in complexType.GetDeclaredComplexProperties())
            ConfigureComplexColumns(nested, prefix + "_", qualifiedByType);
    }

    // JSON documents have no columns: give Maybe<T> storage members their public names instead.
    private static void UseJsonNames(IConventionTypeBase type)
    {
        foreach (var property in type.GetDeclaredProperties())
        {
            var name = property.FindAnnotation(MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value
                ?? property.FindAnnotation(RelationalAnnotationNames.ColumnName)?.Value;
            if (name is null)
                continue;

            property.Builder.HasNoAnnotation(RelationalAnnotationNames.ColumnName);
            property.Builder.HasAnnotation(RelationalAnnotationNames.JsonPropertyName, name);
        }

        foreach (var complexProperty in type.GetDeclaredComplexProperties())
        {
            UseJsonName(complexProperty);
            UseJsonNames(complexProperty.ComplexType);
        }
    }

    // EF Core reads a nested document's name from its type, not from the property that holds it.
    private static void UseJsonName(IConventionComplexProperty complexProperty)
    {
        if (complexProperty.FindAnnotation(MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value is { } name)
            complexProperty.ComplexType.Builder.HasAnnotation(RelationalAnnotationNames.JsonPropertyName, name);
    }

    // Unrelated types in one table (hierarchy siblings, table splitting) that use the same property name
    // would otherwise compete for a column, leaving EF Core to rename one of them unpredictably. Owned
    // types are already told apart by their ownership path.
    private static bool SharesNameInTable(IConventionEntityType entityType, string name)
    {
        if (entityType.IsOwned() || StoreObjectIdentifier.Create(entityType, StoreObjectType.Table) is not { } table)
            return false;

        return entityType.Model.GetEntityTypes()
            .Where(other => !other.IsOwned()
                && !other.IsAssignableFrom(entityType)
                && !entityType.IsAssignableFrom(other)
                && StoreObjectIdentifier.Create(other, StoreObjectType.Table) == table)
            .Any(other =>
                other.GetDeclaredComplexProperties().Any(p => PublicName(p) == name)
                || other.GetDeclaredProperties().Any(p =>
                    (p.FindAnnotation(RelationalAnnotationNames.ColumnName)?.Value as string ?? p.Name) == name));
    }

    private static string PublicName(IConventionComplexProperty property) =>
        property.FindAnnotation(MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value as string
        ?? property.Name;

    // An owned type that shares its owner's table keeps the ownership path in its column names.
    private static string TablePrefix(IConventionEntityType entityType)
    {
        var ownership = entityType.FindOwnership();
        if (ownership is null || !SharesTableWithOwner(entityType) || ownership.PrincipalToDependent is not { } navigation)
            return "";

        var name = navigation.FindAnnotation(MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value as string
            ?? navigation.Name;
        return TablePrefix(ownership.PrincipalEntityType) + name + "_";
    }

    /// <summary>
    /// Reconciles a composite owned type with EF Core's table-splitting column naming. For
    /// <b>required</b> composites that table-split into their owner (navigated by the public property
    /// name) EF Core already prefixes owned columns with the owner navigation name (e.g.,
    /// <c>ShippingAddress_Street</c>), chaining through nested owners, so this method only removes the
    /// bare column names <see cref="MaybeConvention"/> stamps on <see cref="Maybe{T}"/> scalar backing
    /// fields (which would otherwise bypass that prefix) and leaves plain scalars to EF Core. A
    /// composite that maps to its <b>own</b> table (owned collection, <c>ToTable</c>, or the
    /// nested-owned separate-table fallback) is left untouched — no prefix applies there and
    /// <see cref="MaybeConvention"/>'s clean <c>{PropertyName}</c> is already correct (clearing it
    /// would leak the raw <c>_camelCase</c> backing-field name). For <b>optional</b> table-splitting
    /// composites (<paramref name="optional"/> is <see langword="true"/>) the navigation is a
    /// <see cref="Maybe{T}"/> backing field, so EF Core would prefix with the field name; this
    /// method instead sets the clean public-name prefix explicitly and marks the columns nullable.
    /// Nested <see cref="Money"/> navigations receive the chained <paramref name="prefix"/> via an
    /// annotation that <see cref="MoneyConvention"/> reads. Removal uses the convention configuration
    /// source, so user-configured column names survive.
    /// </summary>
    private void ConfigureOwnedColumns(
        IConventionEntityType ownedEntityType, string prefix, bool optional,
        HashSet<IConventionEntityType> processed)
    {
        if (!processed.Add(ownedEntityType))
            return;

        var sharesOwnerTable = SharesTableWithOwner(ownedEntityType);

        foreach (var property in ownedEntityType.GetDeclaredProperties())
        {
            if (property.IsShadowProperty())
                continue;

            if (optional)
            {
                // Optional composites table-split through a Maybe<T> backing-field navigation, so
                // EF Core would prefix columns with the field name (e.g. _shippingAddress_City).
                // Set the clean public-name prefix explicitly and mark the column nullable.
                property.Builder.IsRequired(false);
                property.Builder.HasAnnotation(
                    RelationalAnnotationNames.ColumnName,
                    $"{prefix}_{property.Name}");
            }
            else if (sharesOwnerTable)
            {
                // Required composite that table-splits into its owner: EF Core already produces the
                // right {nav}_ prefix once any bare name is gone, so drop the bare column name
                // MaybeConvention stamps on a Maybe<T> backing field (which would otherwise bypass
                // that prefix). No-op for plain scalars (no annotation) and for user-configured
                // names (higher config source).
                property.Builder.HasNoAnnotation(RelationalAnnotationNames.ColumnName);
            }
            // else: the owned VO maps to its OWN table (owned collection, ToTable, or the
            // nested-owned separate-table fallback). EF Core's navigation prefix does not apply
            // there, and MaybeConvention's clean {PropertyName} for a Maybe<T> backing field is
            // already the correct column — leave it untouched. Clearing it would leak the raw
            // _camelCase backing-field name (e.g. _phone instead of Phone).
        }

        foreach (var nestedNavigation in ownedEntityType.GetDeclaredNavigations())
        {
            if (!nestedNavigation.TargetEntityType.IsOwned())
                continue;

            // A nested Maybe<owned> navigation already carries MaybeConvention's annotation and is
            // mapped (nullable columns / separate-table fallback / Maybe<Money>) by the outer loop
            // and the dedicated conventions. Leave it to them — do not force it through the parent's
            // required/optional flag or add it to the processed set.
            if (nestedNavigation.FindAnnotation(MaybeConvention.MaybeOwnedPropertyNameAnnotation)?.Value is not null)
                continue;

            // At a table boundary (this composite owns its own table) the column namespace resets:
            // nested Money / composites table-split into THIS table and are named relative to it,
            // not the cross-table owner chain (which would wrongly yield e.g. Contact_Fee in the
            // separate table instead of the table-local Fee).
            var nestedPrefix = sharesOwnerTable
                ? $"{prefix}_{nestedNavigation.Name}"
                : nestedNavigation.Name;

            if (nestedNavigation.TargetEntityType.ClrType == s_moneyType)
            {
                // MoneyConvention runs after this convention and reads the prefix annotation.
                // For optional graphs the Maybe annotation additionally marks Money nullable.
                nestedNavigation.Builder.HasAnnotation(
                    optional
                        ? MaybeConvention.MaybeOwnedPropertyNameAnnotation
                        : OwnedColumnPrefixAnnotation,
                    nestedPrefix);
                continue;
            }

            if (compositeTypes.Contains(nestedNavigation.TargetEntityType.ClrType))
                ConfigureOwnedColumns(nestedNavigation.TargetEntityType, nestedPrefix, optional, processed);
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="ownedEntityType"/> table-splits into its
    /// owner (shares the owner's table). Owned collections, <c>ToTable</c>-separated owned types, and
    /// the nested-owned separate-table fallback map to their own table, where EF Core's
    /// <c>{navigation}_</c> prefix does not apply and the convention must leave the existing column
    /// names (including <see cref="MaybeConvention"/>'s clean <c>{PropertyName}</c>) untouched.
    /// </summary>
    private static bool SharesTableWithOwner(IConventionEntityType ownedEntityType)
    {
        var owner = ownedEntityType.FindOwnership()?.PrincipalEntityType;
        return owner is not null
            && StoreObjectIdentifier.Create(ownedEntityType, StoreObjectType.Table) is { } ownedTable
            && StoreObjectIdentifier.Create(owner, StoreObjectType.Table) is { } ownerTable
            && ownedTable == ownerTable;
    }

    /// <summary>
    /// Annotation key used to pass a chained column-name prefix for a <b>required</b> nested
    /// <see cref="Money"/> navigation from this convention to <see cref="MoneyConvention"/>,
    /// without implying optionality (unlike <see cref="MaybeConvention.MaybeOwnedPropertyNameAnnotation"/>).
    /// </summary>
    internal const string OwnedColumnPrefixAnnotation = "Trellis:OwnedColumnPrefix";
}