namespace Gears.Data.LiteDb;

/// <summary>
/// A strongly-typed data source backed by a LiteDB file.
/// </summary>
/// <typeparam name="TRecord">The record interface (or base type) served by this data source.</typeparam>
/// <typeparam name="TKey">The key type used to identify records.</typeparam>
public interface ILiteDbDataSource<TRecord, TKey> : ILiteDbDataSource, IDatabaseSource<TRecord, TKey>, IDataFileSource, IDisposable
    where TRecord : IRecord
    where TKey : class, IKey
{
}

/// <summary>
/// A data source backed by a LiteDB file.
/// </summary>
public interface ILiteDbDataSource : IDatabaseSource
{
    /// <summary>The parsed connection string identifying the LiteDB file.</summary>
    LiteDbConnectionString ConnectionString { get; }

    /// <summary>The names of the collections holding this data source's record types.</summary>
    IReadOnlyList<string> CollectionNames { get; }

    /// <summary>Drops this data source's collections (and their indexes), keeping any others in the file.</summary>
    /// <returns>The number of collections dropped.</returns>
    int DropCollections();
}
