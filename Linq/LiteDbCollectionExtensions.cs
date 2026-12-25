using LiteDB;

namespace Gears.Data.LiteDb;

/// <summary>
/// Extension methods that expose a traditional, deferred <see cref="IQueryable{T}"/> over a
/// LiteDB <see cref="ILiteCollection{T}"/>, backed by <see cref="LiteDbQueryContext{TRecord}"/>.
/// </summary>
public static class LiteDbCollectionExtensions
{
    /// <summary>
    /// Returns an <see cref="IOrderedQueryable{T}"/> for the collection that pushes down
    /// supported LINQ operators (Where/OrderBy/Select/Skip/Take/Count/etc.) to LiteDB's
    /// native query engine instead of materializing the whole collection into memory.
    /// </summary>
    public static IOrderedQueryable<TRecord> AsQueryable<TRecord>(this ILiteCollection<TRecord> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);

        return new LiteDbQueryContext<TRecord>(collection).Query();
    }
}
