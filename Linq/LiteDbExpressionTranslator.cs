using System.Linq.Expressions;
using LiteDB;

namespace Gears.Data.LiteDb;

/// <summary>
/// Walks a LINQ expression tree (built from calls against a <see cref="LiteDbQueryable{T}"/>)
/// and executes it, pushing operators down onto LiteDB's native <c>ILiteQueryable{T}</c>
/// pipeline (<see cref="ILiteCollection{T}.Query"/>) whenever LiteDB can handle them natively,
/// and transparently falling back to LINQ-to-Objects for anything it cannot (e.g. ThenBy,
/// custom projections that LiteDB's BsonMapper/expression engine cannot translate, etc.).
/// </summary>
internal static class LiteDbExpressionTranslator
{
    /// <summary>
    /// Executes <paramref name="expression"/> against <paramref name="collection"/>.
    /// </summary>
    /// <returns>The query's result: a sequence, or the value of a terminal operator such as <c>Count</c> or <c>First</c>.</returns>
    /// <exception cref="NotSupportedException">The query uses an operator that isn't supported.</exception>
    public static object? Translate<TRecord>(ILiteCollection<TRecord> collection, Expression expression)
    {
        var calls = FlattenCalls(expression);

        object native = collection.Query();
        var elementType = typeof(TRecord);
        object? fallback = null;
        var isNative = true;

        foreach (var call in calls)
        {
            var args = call.Arguments.Skip(1).ToArray();

            if (isNative)
            {
                if (TryApplyNative(call.Method.Name, ref native, elementType, args, out var newElementType, out var terminalResult, out var isTerminal))
                {
                    if (isTerminal)
                    {
                        return terminalResult;
                    }

                    elementType = newElementType;
                    continue;
                }

                fallback = ToDynamicEnumerable(native);
                isNative = false;
            }

            fallback = ApplyFallback(fallback!, call.Method.Name, args, ref elementType, out var fallbackTerminal, out var fallbackResult);
            if (fallbackTerminal)
            {
                return fallbackResult;
            }
        }

        return isNative ? ToDynamicEnumerable(native) : fallback;
    }

    private static List<MethodCallExpression> FlattenCalls(Expression expression)
    {
        var calls = new List<MethodCallExpression>();
        var current = expression;

        while (current is MethodCallExpression call)
        {
            calls.Insert(0, call);
            current = call.Arguments[0];
        }

        return calls;
    }

    private static object ToDynamicEnumerable(object native)
    {
        dynamic query = native;
        return query.ToEnumerable();
    }

    private static bool TryApplyNative(string methodName, ref object native, Type elementType, Expression[] args, out Type newElementType, out object? terminalResult, out bool isTerminal)
    {
        dynamic query = native;
        newElementType = elementType;
        terminalResult = null;
        isTerminal = false;

        switch (methodName)
        {
            case "Where":
                native = query.Where((dynamic)UnwrapLambda(args[0]));
                return true;

            case "OrderBy":
                native = query.OrderBy((dynamic)ConvertToObjectSelector(UnwrapLambda(args[0]), elementType));
                return true;

            case "OrderByDescending":
                native = query.OrderByDescending((dynamic)ConvertToObjectSelector(UnwrapLambda(args[0]), elementType));
                return true;

            case "Skip":
                native = query.Skip((int)((ConstantExpression)args[0]).Value!);
                return true;

            case "Take":
                // LiteDB's queryable calls it Limit.
                native = query.Limit((int)((ConstantExpression)args[0]).Value!);
                return true;

            case "Select":
            {
                var selector = UnwrapLambda(args[0]);
                native = query.Select((dynamic)selector);
                newElementType = selector.ReturnType;
                return true;
            }

            case "Count" when args.Length == 0:
                terminalResult = (int)query.Count();
                isTerminal = true;
                return true;

            case "Count":
                terminalResult = (int)query.Where((dynamic)UnwrapLambda(args[0])).Count();
                isTerminal = true;
                return true;

            case "LongCount" when args.Length == 0:
                terminalResult = (long)query.LongCount();
                isTerminal = true;
                return true;

            case "LongCount":
                terminalResult = (long)query.Where((dynamic)UnwrapLambda(args[0])).LongCount();
                isTerminal = true;
                return true;

            case "Any" when args.Length == 0:
                terminalResult = (bool)query.Exists();
                isTerminal = true;
                return true;

            case "Any":
                terminalResult = (bool)query.Where((dynamic)UnwrapLambda(args[0])).Exists();
                isTerminal = true;
                return true;

            case "First" when args.Length == 0:
                terminalResult = query.First();
                isTerminal = true;
                return true;

            case "First":
                terminalResult = query.Where((dynamic)UnwrapLambda(args[0])).First();
                isTerminal = true;
                return true;

            case "FirstOrDefault" when args.Length == 0:
                terminalResult = query.FirstOrDefault();
                isTerminal = true;
                return true;

            case "FirstOrDefault":
                terminalResult = query.Where((dynamic)UnwrapLambda(args[0])).FirstOrDefault();
                isTerminal = true;
                return true;

            case "Single" when args.Length == 0:
                terminalResult = query.Single();
                isTerminal = true;
                return true;

            case "Single":
                terminalResult = query.Where((dynamic)UnwrapLambda(args[0])).Single();
                isTerminal = true;
                return true;

            case "SingleOrDefault" when args.Length == 0:
                terminalResult = query.SingleOrDefault();
                isTerminal = true;
                return true;

            case "SingleOrDefault":
                terminalResult = query.Where((dynamic)UnwrapLambda(args[0])).SingleOrDefault();
                isTerminal = true;
                return true;

            default:
                return false;
        }
    }

    private static object ApplyFallback(object fallback, string methodName, Expression[] args, ref Type elementType, out bool isTerminal, out object? terminalResult)
    {
        dynamic sequence = fallback;
        isTerminal = false;
        terminalResult = null;

        switch (methodName)
        {
            case "Where":
                return sequence.Where((dynamic)UnwrapLambda(args[0]).Compile());

            case "OrderBy":
                return sequence.OrderBy((dynamic)UnwrapLambda(args[0]).Compile());

            case "OrderByDescending":
                return sequence.OrderByDescending((dynamic)UnwrapLambda(args[0]).Compile());

            case "ThenBy":
                return sequence.ThenBy((dynamic)UnwrapLambda(args[0]).Compile());

            case "ThenByDescending":
                return sequence.ThenByDescending((dynamic)UnwrapLambda(args[0]).Compile());

            case "Select":
            {
                var selector = UnwrapLambda(args[0]);
                var result = sequence.Select((dynamic)selector.Compile());
                elementType = selector.ReturnType;
                return result;
            }

            case "Skip":
                return sequence.Skip((int)((ConstantExpression)args[0]).Value!);

            case "Take":
                return sequence.Take((int)((ConstantExpression)args[0]).Value!);

            case "Count":
                isTerminal = true;
                terminalResult = args.Length == 0 ? (int)sequence.Count() : (int)sequence.Count((dynamic)UnwrapLambda(args[0]).Compile());
                return fallback;

            case "LongCount":
                isTerminal = true;
                terminalResult = args.Length == 0 ? (long)sequence.LongCount() : (long)sequence.LongCount((dynamic)UnwrapLambda(args[0]).Compile());
                return fallback;

            case "Any":
                isTerminal = true;
                terminalResult = args.Length == 0 ? (bool)sequence.Any() : (bool)sequence.Any((dynamic)UnwrapLambda(args[0]).Compile());
                return fallback;

            case "First":
                isTerminal = true;
                terminalResult = args.Length == 0 ? sequence.First() : sequence.First((dynamic)UnwrapLambda(args[0]).Compile());
                return fallback;

            case "FirstOrDefault":
                isTerminal = true;
                terminalResult = args.Length == 0 ? sequence.FirstOrDefault() : sequence.FirstOrDefault((dynamic)UnwrapLambda(args[0]).Compile());
                return fallback;

            case "Single":
                isTerminal = true;
                terminalResult = args.Length == 0 ? sequence.Single() : sequence.Single((dynamic)UnwrapLambda(args[0]).Compile());
                return fallback;

            case "SingleOrDefault":
                isTerminal = true;
                terminalResult = args.Length == 0 ? sequence.SingleOrDefault() : sequence.SingleOrDefault((dynamic)UnwrapLambda(args[0]).Compile());
                return fallback;

            case "ToList":
                isTerminal = true;
                terminalResult = sequence.ToList();
                return fallback;

            case "ToArray":
                isTerminal = true;
                terminalResult = sequence.ToArray();
                return fallback;

            default:
                throw new NotSupportedException($"LiteDbQueryProvider does not support the LINQ operator '{methodName}'.");
        }
    }

    private static LambdaExpression UnwrapLambda(Expression expression) => expression switch
    {
        UnaryExpression { NodeType: ExpressionType.Quote } unary => (LambdaExpression)unary.Operand,
        LambdaExpression lambda => lambda,
        _ => throw new NotSupportedException($"Expected a lambda expression argument but found '{expression.NodeType}'.")
    };

    private static LambdaExpression ConvertToObjectSelector(LambdaExpression original, Type sourceType)
    {
        var body = original.Body.Type == typeof(object)
            ? original.Body
            : Expression.Convert(original.Body, typeof(object));

        var delegateType = typeof(Func<,>).MakeGenericType(sourceType, typeof(object));
        return Expression.Lambda(delegateType, body, original.Parameters);
    }
}
