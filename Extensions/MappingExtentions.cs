using LiteDB;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Linq.Expressions;
using System.Reflection;
using Gears.Data.Conversion;
using Gears.Data.Conversion.Extensions;
using Gears.Data.LiteDb.Utility;
using Gears.Data.Types;

namespace Gears.Data.LiteDb;

/// <summary>
/// Registration and mapping helpers for the LiteDB provider. The registration overloads differ
/// only in where the settings come from (configured in code, an instance, or configuration).
/// </summary>
public static class LiteDbExtentions
{   
    /// <summary>Gets the collection name for a record: its type name, pluralized and cased.</summary>
    internal static string GetCollectionName(this IRecord record, CasingOption casing = CasingOption.SnakeCase)
        => record.GetType().GetCollectionNameFromType(casing);

    /// <summary>Gets the collection name for a type (or a collection's element type): its name, pluralized and cased.</summary>
    internal static string GetCollectionNameFromType(this Type type, CasingOption casing = CasingOption.SnakeCase)
    {
        if (type.IsEnumerableOrCollection())
            type = type.GetCollectionTypeVariable();
        return type.Name.PluralizeSimple().ToCase(casing);
    }

    /// <summary>
    /// Gets the collection name for a property: its element type's collection name for
    /// collection properties, otherwise the property name, pluralized and cased.
    /// </summary>
    internal static string GetCollectionNameFromProperty(this PropertyInfo prop, CasingOption casing = CasingOption.SnakeCase)
    {
        if (prop.PropertyType.IsEnumerableOrCollection())
            return prop.PropertyType.GetCollectionTypeVariable().GetCollectionNameFromType(casing);
        return prop.Name.PluralizeSimple().ToCase(casing);
    }

    #region Configured in code
    /// <summary>Registers a LiteDB data source for <typeparamref name="TInterface"/>, configuring its settings in code.</summary>
    /// <typeparam name="TInterface">The record interface served by the data source.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="configureSettings">Configures the data source's settings.</param>
    /// <param name="configureProvider">Optionally adds to or overrides the <see cref="LiteDbOptions"/>.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="TernaryDataSettingsException">The settings have validation errors.</exception>
    public static IServiceCollection UseLiteDbDataSource<TInterface>(this IServiceCollection services,
        Action<DatabaseSettings> configureSettings, Action<DatabaseSettings, LiteDbOptions>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseLiteDbDataSource(typeof(TInterface), DependenctInjectionExtentions.CreateSettings(configureSettings), configureProvider);

    /// <inheritdoc cref="UseLiteDbDataSource{TInterface}(IServiceCollection, Action{DatabaseSettings}, Action{DatabaseSettings, LiteDbOptions}?)"/>
    public static IServiceCollection UseLiteDbDataSource<TInterface>(this IServiceCollection services,
        Action<DatabaseSettings> configureSettings, Action<LiteDbOptions> configureOptions)
        where TInterface : class, IRecord
        => services.UseLiteDbDataSource<TInterface>(configureSettings, DependenctInjectionExtentions.Adapt(configureOptions));

    /// <inheritdoc cref="UseLiteDbDataSource{TInterface}(IServiceCollection, Action{DatabaseSettings}, Action{DatabaseSettings, LiteDbOptions}?)"/>
    public static IServiceCollection UseLiteDbDataSource(this IServiceCollection services, Type interfaceType,
        Action<DatabaseSettings> configureSettings, Action<DatabaseSettings, LiteDbOptions>? configureProvider = null)
        => services.UseLiteDbDataSource(interfaceType, DependenctInjectionExtentions.CreateSettings(configureSettings), configureProvider);
    #endregion
    #region Settings instance
    /// <summary>Registers a LiteDB data source for <typeparamref name="TInterface"/> using existing settings.</summary>
    /// <typeparam name="TInterface">The record interface served by the data source.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="settings">The data source's settings.</param>
    /// <param name="configureProvider">Optionally adds to or overrides the <see cref="LiteDbOptions"/>.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="TernaryDataSettingsException">The settings have validation errors.</exception>
    public static IServiceCollection UseLiteDbDataSource<TInterface>(this IServiceCollection services,
        DatabaseSettings settings, Action<DatabaseSettings, LiteDbOptions>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseLiteDbDataSource(typeof(TInterface), settings, configureProvider);

    /// <inheritdoc cref="UseLiteDbDataSource{TInterface}(IServiceCollection, DatabaseSettings, Action{DatabaseSettings, LiteDbOptions}?)"/>
    public static IServiceCollection UseLiteDbDataSource<TInterface>(this IServiceCollection services,
        DatabaseSettings settings, Action<LiteDbOptions> configureOptions)
        where TInterface : class, IRecord
        => services.UseLiteDbDataSource(typeof(TInterface), settings, DependenctInjectionExtentions.Adapt(configureOptions));

    /// <inheritdoc cref="UseLiteDbDataSource{TInterface}(IServiceCollection, DatabaseSettings, Action{DatabaseSettings, LiteDbOptions}?)"/>
    public static IServiceCollection UseLiteDbDataSource(this IServiceCollection services, Type interfaceType,
        DatabaseSettings settings, Action<DatabaseSettings, LiteDbOptions>? configureProvider = null)
        => services.AddDataSource<LiteDbProviderOptions, LiteDbOptions>(
            interfaceType, DataSourceProvider.LiteDb, settings, ApplyDefaults, configureProvider);
    #endregion
    #region Configuration
    /// <summary>
    /// Registers a LiteDB data source for <typeparamref name="TInterface"/> using the settings
    /// named <paramref name="name"/> in the <c>TernaryData:DataSources</c> configuration section.
    /// </summary>
    /// <typeparam name="TInterface">The record interface served by the data source.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The configuration root (or the <c>TernaryData</c> section).</param>
    /// <param name="name">The data source's name under <c>DataSources</c>.</param>
    /// <param name="configureProvider">Optionally adds to or overrides the <see cref="LiteDbOptions"/>.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="KeyNotFoundException">No data source has that name.</exception>
    /// <exception cref="TernaryDataSettingsException">The settings have validation errors.</exception>
    public static IServiceCollection UseLiteDbDataSource<TInterface>(this IServiceCollection services,
        IConfiguration configuration, string name, Action<DatabaseSettings, LiteDbOptions>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseLiteDbDataSource(typeof(TInterface), DependenctInjectionExtentions.ReadSettings(configuration, name), configureProvider);

    /// <inheritdoc cref="UseLiteDbDataSource{TInterface}(IServiceCollection, IConfiguration, string, Action{DatabaseSettings, LiteDbOptions}?)"/>
    public static IServiceCollection UseLiteDbDataSource<TInterface>(this IServiceCollection services,
        IConfiguration configuration, string name, Action<LiteDbOptions> configureOptions)
        where TInterface : class, IRecord
        => services.UseLiteDbDataSource<TInterface>(configuration, name, DependenctInjectionExtentions.Adapt(configureOptions));

    /// <inheritdoc cref="UseLiteDbDataSource{TInterface}(IServiceCollection, IConfiguration, string, Action{DatabaseSettings, LiteDbOptions}?)"/>
    public static IServiceCollection UseLiteDbDataSource(this IServiceCollection services, Type interfaceType,
        IConfiguration configuration, string name, Action<DatabaseSettings, LiteDbOptions>? configureProvider = null)
        => services.UseLiteDbDataSource(interfaceType, DependenctInjectionExtentions.ReadSettings(configuration, name), configureProvider);
    #endregion

    /// <summary>
    /// LiteDB is configured from the settings directly (connection string, timeout, batch size),
    /// so there is nothing to apply to <see cref="LiteDbOptions"/> by default.
    /// </summary>
    public static void ApplyDefaults(DatabaseSettings settings, LiteDbOptions options)
    {
    }


    /// <summary>
    /// Closes the first generic method named <paramref name="methodName"/> on <paramref name="source"/>
    /// over <paramref name="type"/>.
    /// </summary>
    internal static MethodInfo MakeGenericMethod(this ILiteDbBuilder _this, Type source, Type type, string methodName, BindingFlags? bindingFlags = null)
    {
        var methods = bindingFlags.HasValue
            ? source.GetMethods(bindingFlags.Value)
            : source.GetMethods();
        var method = methods.First(m => m.Name == methodName && m.IsGenericMethodDefinition);
        return method.MakeGenericMethod(type);
    }

    /// <summary>
    /// Closes the first generic method named <paramref name="methodName"/> on <typeparamref name="T"/>
    /// over <paramref name="type"/>.
    /// </summary>
    internal static MethodInfo MakeGenericMethod<T>(this ILiteDbBuilder _this, string methodName, Type type, BindingFlags? bindingFlags = null)
        => _this.MakeGenericMethod(typeof(T), type, methodName, bindingFlags);

    /// <summary>
    /// Builds a <c>x =&gt; x.Property</c> lambda over <paramref name="type"/>.
    /// </summary>
    internal static LambdaExpression BuildMemberLambda(this ILiteDbBuilder _this, Type type, PropertyInfo prop)
    {
        var param = Expression.Parameter(type, "x");
        var propertyAccess = Expression.Property(param, prop);
        var delegateType = typeof(Func<,>).MakeGenericType(type, prop.PropertyType);
        return Expression.Lambda(delegateType, propertyAccess, param);
    }
}
