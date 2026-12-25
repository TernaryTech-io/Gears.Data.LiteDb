using LiteDB;
using Gears.Data.Conversion;
using Gears.Data.LiteDb.Utility;

namespace Gears.Data.LiteDb;

/// <summary>
/// Conversions between Gears.Data <see cref="Key"/>s and LiteDB <see cref="ObjectId"/>s.
/// </summary>
public static class LiteDbExtensions
{
    /// <summary>Converts a BSON <see cref="ObjectId"/> value to a <see cref="Key"/>.</summary>
    public static Key FromBsonValue(this BsonValue _this)
        => _this.AsObjectId.ToKey();

    /// <summary>Converts an <see cref="ObjectId"/> to a <see cref="Key"/>.</summary>
    public static Key ToKey(this ObjectId _this)
        => new(_this.ToByteArray());

    /// <summary>Converts a key to an <see cref="ObjectId"/>, or <see cref="ObjectId.Empty"/> when <see langword="null"/>.</summary>
    public static ObjectId ToObjectId(this IKey _this)
    {
        if (_this == null)
            return ObjectId.Empty;
        return new ObjectId(_this.ToByteArray());
    }
    public static BsonValue ToBsonProvider(this IDataTypeConverter _this, object? value)
    {
        return BsonValueConverter.Encode(_this.ConvertToProvider(value));
    }
    public static object? FromBsonProvider(this IDataTypeConverter _this, BsonValue value)
    {
        return _this.ConvertFromProvider(BsonValueConverter.Decode(value));
    }
    public static Dictionary<string, string> FromBsonDocument(this BsonDocument _this)
    {
        Dictionary<string, string> meta = new();
        foreach (var kvp in _this)
        {
            meta.Add(kvp.Key, kvp.Value.AsString);
        }
        return meta;
    }
    public static BsonDocument FromDictionary(this Dictionary<string, string> _this)
    {
        BsonDocument meta = new();
        foreach (var kvp in _this)
        {
            meta.Add(kvp.Key, kvp.Value);
        }
        return meta;
    }
}
