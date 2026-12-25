using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Gears.Data.LiteDb;

/// <summary>
/// Creates LiteDB data sources: applies the configuration action of the data source's record interface (its own settings) to a fresh
/// <see cref="LiteDbOptions"/>, then constructs the requested data source through dependency injection.
/// </summary>
public class LiteDbDataSourceFactory : DataSourceFactory, IDataSourceFactory
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LiteDbDataSourceFactory"/> class.
    /// </summary>
    /// <param name="sp">The service provider used to resolve dependencies.</param>
    /// <param name="options">The LiteDB provider options.</param>
    /// <param name="logFactory">The logger factory used to create loggers.</param>
    public LiteDbDataSourceFactory(IServiceProvider sp, LiteDbProviderOptions options, ILoggerFactory logFactory)
        : base(sp, options, logFactory)
    {
    }

    /// <summary>The LiteDB provider options.</summary>
    protected LiteDbProviderOptions Options => (LiteDbProviderOptions)ProviderOptions;

    /// <inheritdoc/>
    public override IDataSource OpenDataSource(Type type)
    {
        // Each record interface's own settings: a LiteDB Project Database and a LiteDB Database
        // Data Source in one app are two files.
        var providerOptions = (LiteDbProviderOptions)OptionsFor(type);
        var options = new LiteDbOptions();
        var settings = providerOptions.Settings;
        providerOptions.OptionsAction(settings, options);
        var logger = LogFactory.CreateLogger(type);
        var source = (IDatabaseSource)ActivatorUtilities.CreateInstance(ServiceProvider, type, [options, settings, logger]);
        // It links its records' File properties in its own file's file store (File-Storage-Plan S5).
        if (source is IFileLinking linking and not IFileStore && FileStoreType is { } fileStore)
            linking.LinksFileStore = () =>
            {
                var storeOptions = new LiteDbOptions();
                providerOptions.OptionsAction(settings, storeOptions);
                return (IFileStore)ActivatorUtilities.CreateInstance(ServiceProvider, fileStore, [storeOptions, settings, LogFactory.CreateLogger(fileStore)]);
            };
        return source;
    }

    /// <summary>The provider's file store type; null when it has none.</summary>
    private static Type? FileStoreType => FileStoreTypeOf.Value;

    private static readonly Lazy<Type?> FileStoreTypeOf = new(() => ITernaryData.GetFileStorageType(typeof(LiteDbDataSourceFactory).Assembly, DataSourceProvider.LiteDb));

    /// <inheritdoc/>
    public override T OpenDataSource<T>()
        => (T)OpenDataSource(typeof(T));

    /// <inheritdoc/>
    public override IFileStore OpenFileStore(Type type)
    {
        InvalidTypeException.ThrowIfNotValid<IFileStore>(type);
        var options = new LiteDbOptions();
        var settings = Options.Settings;
        Options.OptionsAction(settings, options);
        var logger = LogFactory.CreateLogger(type);
        return (IFileStore)ActivatorUtilities.CreateInstance(ServiceProvider, type, [options, settings, logger]);
    }

    /// <inheritdoc/>
    public override T OpenFileStore<T>()
        => (T)OpenFileStore(typeof(T));

}
