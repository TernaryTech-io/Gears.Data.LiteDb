using System.Linq.Expressions;
using LiteDB;

namespace Gears.Data.LiteDb;

/// <summary>
/// <see cref="IQueryProvider"/> implementation that executes LINQ expression trees against a
/// LiteDB <c>ILiteCollection{T}</c>, pushing down as much of the query as LiteDB natively
/// supports (Where/OrderBy/Select/Skip/Take/Count/etc.) and falling back to LINQ-to-Objects
/// for anything LiteDB cannot translate.
/// </summary>
public sealed class LiteDbQueryProvider : IQueryProvider
{
    private readonly Func<Expression, object?> _executor;

    private LiteDbQueryProvider(Func<Expression, object?> executor)
    {
        _executor = executor;
    }

    /// <summary>
    /// Creates a provider that executes queries against <paramref name="collection"/>.
    /// </summary>
    /// <typeparam name="TRecord">The collection's document type.</typeparam>
    /// <param name="collection">The collection to query.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public static LiteDbQueryProvider Create<TRecord>(ILiteCollection<TRecord> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);

        return new LiteDbQueryProvider(expression => LiteDbExpressionTranslator.Translate(collection, expression));
    }

    /// <inheritdoc/>
    public IQueryable CreateQuery(Expression expression)
    {
        var elementType = TypeHelper.GetElementType(expression.Type);
        var queryableType = typeof(LiteDbQueryable<>).MakeGenericType(elementType);
        return (IQueryable)Activator.CreateInstance(queryableType, this, expression)!;
    }

    /// <inheritdoc/>
    public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
        => new LiteDbQueryable<TElement>(this, expression);

    /// <inheritdoc/>
    public object? Execute(Expression expression) => _executor(expression);

    /// <inheritdoc/>
    public TResult Execute<TResult>(Expression expression) => (TResult)Execute(expression)!;
}
