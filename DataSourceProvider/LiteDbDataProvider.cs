using Microsoft.Extensions.Logging;

namespace Gears.Data.LiteDb;

/// <summary>
/// The base data source provider for LiteDB data sources.
/// </summary>
/// <typeparam name="TData">The LiteDB data source type operations are delegated to.</typeparam>
/// <typeparam name="TRecord">The record interface (or base type) served by this provider.</typeparam>
[DataSourceProvider(DataSourceProvider.LiteDb)]
public abstract class LiteDbDataProvider<TData, TRecord> : DataSourceProvider<TData, TRecord, Key>
    where TRecord : IRecord
    where TData : class, ILiteDbDataSource<TRecord, Key>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LiteDbDataProvider{TData, TRecord}"/> class.
    /// </summary>
    /// <param name="logger">The logger used by the provider.</param>
    /// <param name="contextFactory">The factory used to open data source instances.</param>
    public LiteDbDataProvider(ILogger logger, LiteDbDataSourceFactory contextFactory) : base(logger, contextFactory)
    {
    }
    public override IFileStore OpenFileStore()
    => ProviderFactory.OpenFileStore<LiteDbFileStore>();
}
