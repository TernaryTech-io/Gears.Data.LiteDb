using LiteDB;
using LiteDB.Engine;
using System.Reflection;
using Gears.Data.Conversion;
using Gears.Data.LiteDb.Utility;

namespace Gears.Data.LiteDb;

/// <summary>
/// A non-generic wrapper over LiteDB's <c>EntityBuilder&lt;T&gt;</c>, so a record type known only
/// at runtime can be mapped. Each call is dispatched to the generic builder via reflection.
/// </summary>
public class EntityBuilder : ILiteDbBuilder
{
    private readonly Type _type;
    private readonly object _builder;

    /// <summary>
    /// Initializes a new instance of the <see cref="EntityBuilder"/> class.
    /// </summary>
    /// <param name="genericBuilder">The LiteDB <c>EntityBuilder&lt;T&gt;</c> to wrap.</param>
    /// <param name="type">The entity type <paramref name="genericBuilder"/> maps.</param>
    public EntityBuilder(object genericBuilder, Type type)
    {
        _type = type;
        _builder = genericBuilder;
    }

    private Type BuilderType => _builder.GetType();

    /// <summary>Excludes a property from the document.</summary>
    /// <returns>This builder, for chaining.</returns>
    public EntityBuilder Ignore(PropertyInfo property)
    {
        var ignore = this.MakeGenericMethod(BuilderType, property.PropertyType, nameof(EntityBuilder<>.Ignore));
        var lambda = this.BuildMemberLambda(_type, property);
        ignore.Invoke(_builder, [lambda]);
        return this;
    }

    /// <summary>Maps a property as the document id.</summary>
    /// <param name="property">The id property.</param>
    /// <param name="autoId">Let LiteDB generate the id on insert.</param>
    /// <returns>This builder, for chaining.</returns>
    public EntityBuilder HasId(PropertyInfo property, bool autoId = true)
    {
        var id = this.MakeGenericMethod(BuilderType, property.PropertyType, nameof(EntityBuilder<>.Id));
        var lambda = this.BuildMemberLambda(_type, property);
        id.Invoke(_builder, [lambda, autoId]);
        return this;
    }

    /// <summary>Maps a property to a document field.</summary>
    /// <param name="property">The property to map.</param>
    /// <param name="name">The field name; defaults to the property name.</param>
    /// <returns>This builder, for chaining.</returns>
    public EntityBuilder HasField(PropertyInfo property, string? name = null)
    {
        var field = this.MakeGenericMethod(BuilderType, property.PropertyType, nameof(EntityBuilder<>.Field));
        var lambda = this.BuildMemberLambda(_type, property);
        field.Invoke(_builder, [lambda, name ?? property.Name]);
        return this;
    }

    /// <summary>
    /// Maps a property as a reference (<c>{ $id, $ref }</c>) into another collection rather than an embedded document.
    /// </summary>
    /// <param name="property">The reference property.</param>
    /// <param name="collection">The referenced collection; defaults to LiteDB's name for the property's type.</param>
    /// <returns>This builder, for chaining.</returns>
    public EntityBuilder HasDbRef(PropertyInfo property, string? collection = null)
    {
        var dbref = this.MakeGenericMethod(BuilderType, property.PropertyType, nameof(EntityBuilder<>.DbRef));
        var lambda = this.BuildMemberLambda(_type, property);
        dbref.Invoke(_builder, [lambda, collection]);
        return this;
    }
}

/// <summary>
/// Builds the LiteDB model for a data source: entity mappings on a <see cref="BsonMapper"/>
/// (with <see cref="Key"/> stored as an <see cref="ObjectId"/>), indexes, and the
/// <see cref="LiteDatabase"/> itself.
/// </summary>
public class ModelBuilder : ILiteDbBuilder
{
    private LiteDatabase? _db;
    private readonly LiteDbOptions _options;
    private readonly BsonMapper _mapper;
    private readonly DatabaseSettings _settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelBuilder"/> class.
    /// </summary>
    /// <param name="settings">The settings; <see cref="DataSourceSettings.ConnectionString"/> is passed to LiteDB.</param>
    /// <param name="options">LiteDB-specific options.</param>
    public ModelBuilder(DatabaseSettings settings, LiteDbOptions options)
    {
        _options = options;
        _mapper = _options.CustomMapper ?? new BsonMapper();
        _mapper.RegisterType<Key>(
            k => new ObjectId(k.ToByteArray()),
            v => new Key(v.AsObjectId.ToByteArray()));
        _mapper.RegisterType<Dictionary<string, string>>(k => k.FromDictionary(), v => v.AsDocument.FromBsonDocument());
        // LiteDB has no date or time of day: a date is kept as its midnight (local, as LiteDB reads
        // its dates back) and a time as its ticks, so they compare, sort and filter. Values kept
        // before as documents still read.
        _mapper.RegisterType<DateOnly>(
            d => new BsonValue(d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)),
            v => v.IsDocument ? new DateOnly(v["Year"].AsInt32, v["Month"].AsInt32, v["Day"].AsInt32) : DateOnly.FromDateTime(v.AsDateTime.ToLocalTime()));
        _mapper.RegisterType<TimeOnly>(
            t => new BsonValue(t.Ticks),
            v => v.IsDocument ? (v["Ticks"].IsNumber ? new TimeOnly(v["Ticks"].AsInt64) : new TimeOnly(v["Hour"].AsInt32, v["Minute"].AsInt32, v["Second"].AsInt32))
                : new TimeOnly(v.AsInt64));

        _mapper.ResolveCollectionName = CollectionName;
        var resolve = _mapper.ResolveMember;
        _mapper.ResolveMember = (type, member, mapped) =>
        {
            resolve?.Invoke(type, member, mapped);
            ResolveColumn(member, mapped);
        };
        _settings = settings;
    }

    /// <summary>
    /// Applies a member's <see cref="DbColumnAttribute"/> wherever the mapper meets it, so the
    /// types a record embeds keep an existing document's names too: its
    /// <see cref="DbColumnAttribute.Name"/> (never over the document's <c>_id</c>), and
    /// <see cref="DbColumnAttribute.ObjectId"/> text stored as an <c>ObjectId</c>.
    /// </summary>
    private static void ResolveColumn(MemberInfo member, MemberMapper mapped)
    {
        // An external record's Id, KeyText, Version and TimeStamp aren't in its document.
        if (member.DeclaringType == typeof(ExternalRecord))
        {
            mapped.IsIgnore = true;
            return;
        }
        var column = member.GetCustomAttribute<DbColumnAttribute>();
        if (column is null)
            return;
        if (column.Name is { } name && mapped.FieldName != "_id")
            mapped.FieldName = name;
        if (column.IsObjectId && mapped.DataType == typeof(string))
        {
            mapped.Serialize = (value, _) => ObjectIdOf(value as string);
            mapped.Deserialize = (value, _) => TextOf(value);
        }
    }

    /// <summary>An <see cref="DbColumnAttribute.ObjectId"/> property's text as stored: an <c>ObjectId</c>, or null when empty.</summary>
    internal static BsonValue ObjectIdOf(string? text)
        => string.IsNullOrEmpty(text) ? BsonValue.Null : new BsonValue(new ObjectId(text));

    /// <summary>A stored <c>ObjectId</c> (or text) as an <see cref="DbColumnAttribute.ObjectId"/> property's text.</summary>
    internal static string? TextOf(BsonValue value)
        => value.IsObjectId ? value.AsObjectId.ToString() : value.IsNull ? null : value.RawValue?.ToString();
    /// <summary>
    /// The collection name for a record type: its <see cref="DbTableAttribute.Name"/>, else the type
    /// name with <see cref="NamingSettings.TableCasing"/> applied. Also used as the mapper's
    /// <see cref="BsonMapper.ResolveCollectionName"/>.
    /// </summary>
    public string CollectionName(Type type)
        => _settings.Naming.TableName(type.Name, type.TableAttribute()?.Name);

    /// <summary>
    /// The document field name for a property: its <see cref="DbColumnAttribute.Name"/>, else the
    /// property name with <see cref="NamingSettings.ColumnCasing"/> applied.
    /// </summary>
    public string FieldName(PropertyInfo property)
        => _settings.Naming.ColumnName(property.Name, property.GetCustomAttribute<DbColumnAttribute>()?.Name);

    /// <summary>
    /// The database, opened on first access and shared by every later access.
    /// </summary>
    public LiteDatabase Database => BuildDb();

    /// <summary>
    /// Gets the entity builder for <paramref name="type"/>.
    /// </summary>
    /// <exception cref="Exception">LiteDB's entity builder could not be created.</exception>
    public EntityBuilder Entity(Type type)
    {
        var genericEntity = this.MakeGenericMethod<BsonMapper>(nameof(BsonMapper.Entity), type);
        var builder = genericEntity.Invoke(_mapper, null)
            ?? throw new Exception("Could not build generic Entity Builder");
        return new EntityBuilder(builder, type);
    }

    public ModelBuilder HasConversion(PropertyInfo property, DbHasConversionAttribute conv)
    {        
        if(conv.ConverterType != null)
        {
            var converter = (IDataTypeConverter)Activator.CreateInstance(conv.ConverterType)!;
            _mapper.RegisterType(property.PropertyType, converter.ToBsonProvider, converter.FromBsonProvider);
        }
        //else
        //{
        //    _mapper.RegisterType(conv.ConvertToType, BsonValueConverter.Encode, BsonValueConverter.Decode);
        //}
        return this;
    }

    /// <summary>
    /// Ensures an index on <paramref name="property"/> in <paramref name="type"/>'s collection.
    /// </summary>
    /// <param name="type">The record type.</param>
    /// <param name="property">The indexed property.</param>
    /// <param name="name">The index name; an unnamed index is named by LiteDB.</param>
    /// <param name="unique">Whether the index enforces uniqueness.</param>
    /// <returns>This builder, for chaining.</returns>
    public ModelBuilder HasIndex(Type type, PropertyInfo property, string? name = null, bool unique = false)
    {
        if (string.IsNullOrEmpty(name))
        {
            var getColl = this.MakeGenericMethod(Database.GetType(), type, nameof(LiteDatabase.GetCollection));
            var col = getColl.Invoke(Database, [CollectionName(type), null])!;
            var indexM = this.MakeGenericMethod(col.GetType(), property.PropertyType, nameof(LiteCollection<>.EnsureIndex));
            var lambda = this.BuildMemberLambda(type, property);
            indexM.Invoke(col, [lambda, unique]);
        }
        else
            Database.GetCollection(CollectionName(type)).EnsureIndex(name, $"$.{FieldName(property)}", unique);
        return this;
    }

    /// <summary>
    /// Ensures one index over several properties of <paramref name="type"/>'s collection. LiteDB
    /// indexes a single expression, so the fields are joined into one string key
    /// (<c>STRING($.A) + '|' + STRING($.B)</c>), which also enforces <paramref name="unique"/> across them.
    /// </summary>
    /// <param name="type">The record type.</param>
    /// <param name="name">The index name.</param>
    /// <param name="properties">The indexed properties, in key order.</param>
    /// <param name="unique">Whether the combination must be unique.</param>
    /// <returns>This builder, for chaining.</returns>
    public ModelBuilder HasCompositeIndex(Type type, string name, IEnumerable<PropertyInfo> properties, bool unique = false)
    {
        var expression = string.Join(" + '|' + ", properties.Select(p => $"STRING($.{FieldName(p)})"));
        Database.GetCollection(CollectionName(type)).EnsureIndex(name, expression, unique);
        return this;
    }

    /// <summary>
    /// Opens the database with the configured mapper and options on first call, and returns the
    /// same instance afterwards. When <see cref="LiteDbOptions.UpdatePassword"/> is set the file is
    /// rebuilt with that password.
    /// </summary>
    internal LiteDatabase BuildDb()
    {
        if (_db != null)
            return _db;
        // Each provider call opens its own data source, so the file is opened in shared mode unless
        // the connection string says otherwise; direct mode locks it to one LiteDatabase at a time.
        var connection = new ConnectionString(_settings.ConnectionString);
        if (!_settings.ConnectionString.Contains("Connection=", StringComparison.OrdinalIgnoreCase))
            connection.Connection = ConnectionType.Shared;
        _db = new LiteDatabase(connection, _mapper)
        {
            UtcDate = _options.UseUTCDate,
            CheckpointSize = _options.CheckPointSize,
            Timeout = TimeSpan.FromSeconds(_settings.ExecutionTimeout),
            LimitSize = _options.LimitSize
        };
        if (_options.UpdatePassword != null)
            _db.Rebuild(new RebuildOptions { IncludeErrorReport = true, Password = _options.UpdatePassword });
        return _db;
    }

    /// <summary>
    /// Creates a new <see cref="ModelBuilder"/>.
    /// </summary>
    public static ModelBuilder Create(DatabaseSettings settings, LiteDbOptions options)
        => new(settings, options);
}

/// <summary>
/// Marker for the LiteDB model-building types, used to scope their reflection helpers.
/// </summary>
public interface ILiteDbBuilder
{
}
