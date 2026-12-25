using System.Collections;
using System.Linq.Expressions;

namespace Gears.Data.LiteDb;

/// <summary>
/// A traditional <see cref="IOrderedQueryable{T}"/> that defers execution to a
/// <see cref="LiteDbQueryProvider"/>, which in turn translates the expression tree into
/// LiteDB's native <c>ILiteQueryable{T}</c> pipeline whenever possible.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
public sealed class LiteDbQueryable<T> : IOrderedQueryable<T>
{
    /// <summary>
    /// Creates the root queryable for a query, i.e. the entry point equivalent to
    /// <c>collection.Query()</c>.
    /// </summary>
    /// <param name="provider">The provider executing the query.</param>
    public LiteDbQueryable(LiteDbQueryProvider provider)
    {
        Provider = provider ?? throw new ArgumentNullException(nameof(provider));
        Expression = Expression.Constant(this);
    }

    /// <summary>
    /// Creates a queryable representing a composed expression (e.g. after a Where/Select call).
    /// </summary>
    /// <param name="provider">The provider executing the query.</param>
    /// <param name="expression">The expression representing the query.</param>
    public LiteDbQueryable(LiteDbQueryProvider provider, Expression expression)
    {
        Provider = provider ?? throw new ArgumentNullException(nameof(provider));
        Expression = expression ?? throw new ArgumentNullException(nameof(expression));
    }

    /// <inheritdoc/>
    public Type ElementType => typeof(T);

    /// <inheritdoc/>
    public Expression Expression { get; }

    /// <inheritdoc/>
    public IQueryProvider Provider { get; }

    /// <summary>Executes the query and enumerates its results.</summary>
    public IEnumerator<T> GetEnumerator()
        => ((IEnumerable<T>)Provider.Execute(Expression)!).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
