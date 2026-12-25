namespace Gears.Data.LiteDb;

/// <summary>
/// Small reflection helpers used by the LiteDB IQueryable implementation.
/// </summary>
internal static class TypeHelper
{
    public static Type GetElementType(Type type)
    {
        var enumerableType = FindGenericEnumerable(type);
        return enumerableType?.GetGenericArguments()[0] ?? type;
    }

    private static Type? FindGenericEnumerable(Type type)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            return type;
        }

        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                return iface;
            }
        }

        if (type.BaseType != null && type.BaseType != typeof(object))
        {
            return FindGenericEnumerable(type.BaseType);
        }

        return null;
    }
}
