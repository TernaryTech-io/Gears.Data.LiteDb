using LiteDB;

namespace Gears.Data.LiteDb;

/// <summary>
/// Entry point that ties a LiteDB collection to a <see cref="LiteDbQueryProvider"/>, mirroring
/// the "QueryContext" role in a traditional IQueryable/IQueryProvider LINQ provider.
/// </summary>
/// <typeparam name="TRecord">The collection's document type.</typeparam>
public sealed class LiteDbQueryContext<TRecord>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LiteDbQueryContext{TRecord}"/> class.
    /// </summary>
    /// <param name="collection">The collection to query.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public LiteDbQueryContext(ILiteCollection<TRecord> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);

        Collection = collection;
        Provider = LiteDbQueryProvider.Create(collection);
    }

    /// <summary>The collection being queried.</summary>
    public ILiteCollection<TRecord> Collection { get; }

    /// <summary>The query provider executing queries against <see cref="Collection"/>.</summary>
    public LiteDbQueryProvider Provider { get; }

    /// <summary>
    /// Returns a fresh <see cref="IOrderedQueryable{TRecord}"/> rooted at this collection.
    /// </summary>
    public IOrderedQueryable<TRecord> Query() => new LiteDbQueryable<TRecord>(Provider);

    /// <summary>
    /// Equivalent to <see cref="Query"/>; kept for parity with <see cref="LiteDbCollectionExtensions.AsQueryable{TRecord}"/>.
    /// </summary>
    public IOrderedQueryable<TRecord> AsQueryable() => Query();
}
