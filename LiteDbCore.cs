using LiteDB;
using Gears.Data;

[assembly: TernaryData(DataSourceProvider.LiteDb)]

namespace Gears.Data.LiteDb;

/// <summary>
/// Marker type for the Gears.Data.LiteDb assembly.
/// </summary>
public class LiteDbCore
{
}


//public class LiteKey : Key, IKey
//{
//    public LiteKey(byte[] bytes) : base(bytes) { }
//    public static implicit operator ObjectId(LiteKey key)
//        => new ObjectId(key.ToByteArray());
//    public static implicit operator LiteKey(ObjectId key)
//        => new LiteKey(key.ToByteArray());
//    public ObjectId ToObjectId()
//    {
//        return (ObjectId)this;
//    }
//}
