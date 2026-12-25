using LiteDB;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;

namespace Gears.Data.LiteDb;

/// <summary>
/// The base for LiteDB data sources. Opens the LiteDB file named by the connection string,
/// maps the record types through LiteDB's <see cref="BsonMapper"/> (from the <c>Db*</c>
/// attributes when <see cref="DataSourceSettings.AutoConfigure"/> is set), and implements the
/// CRUD operations against LiteDB collections. Every operation is serialized with a lock.
/// </summary>
/// <typeparam name="TData">The concrete data source type deriving from this class.</typeparam>
/// <typeparam name="TRecord">The record interface (or base type) served by this data source.</typeparam>
[DataSourceProvider(DataSourceProvider.LiteDb)]
public abstract class LiteDbDataSource<TData, TRecord> : DatabaseSource<TRecord, Key>,
    ILiteDbDataSource<TRecord, Key>, IDatabaseSource, IDataSource, IFileLinking
    where TRecord : IRecord
    where TData : class, ILiteDbDataSource<TRecord, Key>
{
    /// <summary>LiteDB has no schemas.</summary>
    public override string Schema => string.Empty;

    private readonly LiteDbConnectionString _connectionString;
    private readonly object _lock = new();
    private readonly Dictionary<Type, List<PropertyInfo>> _references = [];

    /// <summary>The settings the data source was created with.</summary>
    public readonly DatabaseSettings Settings;

    /// <summary>The builder used to map record types to LiteDB.</summary>
    public readonly ModelBuilder ModelBuilder;

    /// <summary>The open LiteDB database.</summary>
    public readonly LiteDatabase db;

    /// <summary>
    /// Initializes a new instance of the <see cref="LiteDbDataSource{TData, TRecord}"/> class,
    /// builds the model and opens the database.
    /// </summary>
    /// <param name="options">LiteDB-specific options.</param>
    /// <param name="settings">The settings; <see cref="DataSourceSettings.ConnectionString"/> identifies the LiteDB file.</param>
    /// <param name="logger">The logger used by the data source.</param>
    public LiteDbDataSource(LiteDbOptions options, DatabaseSettings settings, ILogger logger) : base(logger)
    {        
        _connectionString = new LiteDbConnectionString(settings.ConnectionString);
        Settings = settings;
        ModelBuilder = ModelBuilder.Create(settings, options);
        try
        {
            OnModelCreating(ModelBuilder);
            db = ModelBuilder.BuildDb();
        }
        catch
        {
            // Building the model opens the file (for indexes); release it so a failed model
            // doesn't leave the file locked.
            ModelBuilder.Database.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> CollectionNames
        => [.. GetType().RecordInterfaceType()!.GetRecordTypesForInterface().Where(IsValidType).Select(ModelBuilder.CollectionName).Distinct()];

    /// <inheritdoc/>
    public int DropCollections()
        => Execute(() => CollectionNames.Count(db.DropCollection));

    IFileConnectionString IDataFileSource.ConnectionString => _connectionString;

    /// <inheritdoc/>
    public LiteDbConnectionString ConnectionString => _connectionString;

    /// <inheritdoc cref="TestConnection"/>
    public override Task<bool> TestConnectionAsync(CancellationToken token = default)
        => Task.Run(TestConnection, token);

    /// <summary>
    /// Whether the LiteDB file exists, touching the database first if it doesn't so LiteDB can create it.
    /// </summary>
    public override bool TestConnection()
    {
        try
        {
            if (ConnectionString.Exists)
                return true;
            db.GetCollectionNames();
            return ConnectionString.Exists;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public override string GetConnectionString()
        => ConnectionString.ConnectionString;

    /// <summary>
    /// Returns a queryable over the collection that pushes supported operators down to LiteDB
    /// (see <see cref="LiteDbCollectionExtensions.AsQueryable{TRecord}"/>).
    /// </summary>
    /// <inheritdoc/>
    public override IQueryable<T> AsQueryable<T>()
        => Execute(() => db.GetCollection<T>().AsQueryable());

    /// <inheritdoc cref="IFileLinking.LinksFileStore"/>
    public Func<IFileStore>? LinksFileStore { get; set; }

    /// <summary>Whether writes of <typeparamref name="T"/> link their File properties (File-Storage-Plan S5 step 1).</summary>
    private bool Links<T>() => LinksFileStore is not null && this is not IFileStore && FileLinks.HasFiles(typeof(T));

    /// <summary>The record as it's stored, for its File properties' links; null when there's none, or nothing to link.</summary>
    private T? Stored<T>(ILiteCollection<T> collection, Key? id) where T : class, TRecord
        => Links<T>() && id is not null && !id.IsNull ? collection.FindById(IdOf<T>(id)) : null;

    /// <summary>Links and unlinks the files the records' File properties name now and no longer name.</summary>
    private void Link<T>(IEnumerable<(T? Before, T? After)> records) where T : class, TRecord
    {
        if (!Links<T>())
            return;
        FileLinks.Apply(LinksFileStore!, [.. records.SelectMany(r => FileLinks.Of(r.Before, r.After))], Logger);
    }

    /// <inheritdoc/>
    public override void Delete<T>(Key id)
        => Execute(() =>
        {
            var coll = db.GetCollection<T>();
            var before = Stored(coll, id);
            coll.Delete(IdOf<T>(id));
            Link<T>([(before, null)]);
        });

    /// <inheritdoc/>
    public override void Delete<T>(IEnumerable<Key> ids)
    {
        Execute(() =>
        {
            var coll = db.GetCollection<T>();
            List<(T?, T?)> gone = [];
            foreach (var id in ids)
            {
                gone.Add((Stored(coll, id), null));
                coll.Delete(IdOf<T>(id));
            }
            Link(gone);
        });
    }

    /// <inheritdoc/>
    public override void Delete<T>(T record)
        => Delete<T>(record.Id);

    /// <inheritdoc/>
    public override void Delete<T>(IEnumerable<T> records)
        => Delete<T>(records.Select(r => r.Id).ToList());

    /// <inheritdoc/>
    /// <exception cref="RecordNotFoundException">No record has the key.</exception>
    public override T Fetch<T>(Key id)
        => Execute(() => db.GetCollection<T>().FindById(IdOf<T>(id)))
            ?? throw new RecordNotFoundException(typeof(T), id);

    /// <summary>Inserts a record under a newly generated key.</summary>
    /// <inheritdoc/>
    public override T Insert<T>(T record)
    {
        return Execute(() =>
        {
            PrepareWrite(record, true);
            db.GetCollection<T>().Insert(record);
            Link<T>([(null, record)]);
            return record;
        });
    }

    /// <summary>Inserts each record under a newly generated key, in batches of <see cref="DataSourceSettings.MaxBatchSize"/>.</summary>
    /// <inheritdoc/>
    public override int Insert<T>(IEnumerable<T> records)
    {
        return Execute(() =>
        {
            var list = records as IReadOnlyCollection<T> ?? [.. records];
            foreach (var record in list)
                PrepareWrite(record, true);
            var count = db.GetCollection<T>().InsertBulk(list, Settings.MaxBatchSize);
            Link(list.Select(r => ((T?)null, (T?)r)));
            return count;
        });
    }

    /// <summary>Updates the record, or inserts it under a newly generated key if it has none.</summary>
    /// <inheritdoc/>
    public override T Update<T>(T record)
    {
        return Execute(() =>
        {
            if (record is ExternalRecord)
            {
                WriteExternal(record, insertIfMissing: false);
                return record;
            }
            var coll = db.GetCollection<T>();
            T? before = null;
            if (record.IdIsNull())
            {
                PrepareWrite(record, true);
                coll.Insert(record);
            }
            else
            {
                before = Stored(coll, record.Id);
                PrepareWrite(record, false);
                coll.Update(record);
            }
            Link<T>([(before, record)]);
            return record;
        });
    }

    /// <summary>Updates each record, inserting any not yet stored.</summary>
    /// <inheritdoc/>
    public override int Update<T>(IEnumerable<T> records)
    {
        return Execute(() =>
        {
            if (ExternalKeys.IsExternal(typeof(T)))
                return records.Count(r => WriteExternal(r, insertIfMissing: true));
            var coll = db.GetCollection<T>();
            var list = records as IReadOnlyCollection<T> ?? [.. records];
            var before = list.Select(r => Stored(coll, r.Id)).ToList();
            foreach (var record in list)
                PrepareWrite(record);
            var count = coll.Upsert(list);
            Link(before.Zip(list, (b, a) => (b, (T?)a)));
            return count;
        });
    }

    /// <inheritdoc/>
    public override T Upsert<T>(T record)
    {
        return Execute(() =>
        {
            if (record is ExternalRecord)
            {
                WriteExternal(record, insertIfMissing: true);
                return record;
            }
            var coll = db.GetCollection<T>();
            var before = Stored(coll, record.Id);
            PrepareWrite(record, record.IdIsNull());
            coll.Upsert(record);
            Link<T>([(before, record)]);
            return record;
        });
    }

    /// <inheritdoc/>
    public override int Upsert<T>(IEnumerable<T> records)
    {
        return Execute(() =>
        {
            if (ExternalKeys.IsExternal(typeof(T)))
                return records.Count(r => WriteExternal(r, insertIfMissing: true));
            var coll = db.GetCollection<T>(BsonAutoId.ObjectId);
            var list = records as IReadOnlyCollection<T> ?? [.. records];
            var before = list.Select(r => Stored(coll, r.Id)).ToList();
            foreach (var record in list)
                PrepareWrite(record, record.IdIsNull());
            var count = coll.Upsert(list);
            Link(before.Zip(list, (b, a) => (b, (T?)a)));
            return count;
        });
    }

    /// <inheritdoc/>
    public override Task<T> InsertAsync<T>(T record, CancellationToken token = default)
        => Task.Run(() => Insert<T>(record), token);
    /// <inheritdoc/>
    public override Task<int> InsertAsync<T>(IEnumerable<T> records, CancellationToken token = default)
        => Task.Run(() => Insert<T>(records), token);
    /// <inheritdoc/>
    public override Task DeleteAsync<T>(Key id, CancellationToken token = default)
        => Task.Run(() => Delete<T>(id), token);
    /// <inheritdoc/>
    public override Task DeleteAsync<T>(IEnumerable<Key> ids, CancellationToken token = default)
        => Task.Run(() => Delete<T>(ids), token);
    /// <inheritdoc/>
    public override Task DeleteAsync<T>(T record, CancellationToken token = default)
        => Task.Run(() => Delete(record), token);
    /// <inheritdoc/>
    public override Task DeleteAsync<T>(IEnumerable<T> records, CancellationToken token = default)
        => Task.Run(() => Delete(records), token);
    /// <inheritdoc/>
    public override Task<T> FetchAsync<T>(Key id, CancellationToken token = default)
        => Task.Run(() => Fetch<T>(id), token);
    /// <inheritdoc/>
    public override Task<T> UpsertAsync<T>(T record, CancellationToken token = default)
        => Task.Run(() => Upsert<T>(record), token);
    /// <inheritdoc/>
    public override Task<int> UpsertAsync<T>(IEnumerable<T> records, CancellationToken token = default)
        => Task.Run(() => Upsert(records), token);
    /// <inheritdoc/>
    public override Task<T> UpdateAsync<T>(T record, CancellationToken token = default)
        => Task.Run(() => Update<T>(record), token);
    /// <inheritdoc/>
    public override Task<int> UpdateAsync<T>(IEnumerable<T> records, CancellationToken token = default)
        => Task.Run(() => Update<T>(records), token);

    /// <summary>Closes the LiteDB database.</summary>
    public override void Dispose()
    {
        db.Dispose();
    }

    /// <summary>
    /// Configures the model. Builds it from the record types' <c>Db*</c> attributes when
    /// <see cref="DataSourceSettings.AutoConfigure"/> is enabled.
    /// </summary>
    /// <param name="modelBuilder">The builder used to map record types.</param>
    protected virtual void OnModelCreating(ModelBuilder modelBuilder)
    {
        if (Settings.AutoConfigure)
            AutoBuildModel(modelBuilder);
    }

    /// <summary>
    /// Discovers every concrete record type implementing the data source's record interface and
    /// maps each one via <see cref="BuildEntity"/>.
    /// </summary>
    /// <param name="builder">The builder used to map record types.</param>
    /// <exception cref="Exception">The data source does not declare a record interface.</exception>
    protected virtual void AutoBuildModel(ModelBuilder builder)
    {
        var interfaceType = GetType().RecordInterfaceType()
            ?? throw new Exception("Record Interface is null.");
        var types = interfaceType.Assembly.GetTypesByInterface(interfaceType);
        BuildModel(builder, types);
    }

    /// <summary>
    /// Maps each valid record type in <paramref name="types"/> via <see cref="BuildEntity"/>.
    /// </summary>
    /// <param name="builder">The builder used to map record types.</param>
    /// <param name="types">The candidate record types.</param>
    /// <returns>The same builder, for chaining.</returns>
    protected ModelBuilder BuildModel(ModelBuilder builder, IEnumerable<Type> types)
    {
        foreach (var t in types)
        {
            if (!IsValidType(t))
                continue;
            BuildEntity(builder, t);
        }
        return builder;
    }
    /// <summary>
    /// Maps a record type: <c>Id</c> as the document id, each property as a field (or a
    /// <c>DbRef</c> for <see cref="DbHasOneAttribute"/>/<see cref="DbHasManyAttribute"/>), and
    /// indexes from <see cref="DbIndexAttribute"/>.
    /// </summary>
    /// <param name="builder">The builder used to map record types.</param>
    /// <param name="recordType">The record type to map.</param>
    /// <returns>The builder for the mapped entity.</returns>
    /// <exception cref="ArgumentException"><paramref name="recordType"/> is not a concrete record type.</exception>
    /// <exception cref="Exception"><paramref name="recordType"/> has no <c>Id</c> property.</exception>
    protected EntityBuilder BuildEntity(ModelBuilder builder, Type recordType)
    {
        if (!IsValidType(recordType))
            throw new ArgumentException("The record type cannot be configured as it does not derive from the IRecord interface");

        if (ExternalKeys.IsExternal(recordType))
            return BuildExternalEntity(builder, recordType);
        var idProp = recordType.GetProperty("Id")
            ?? throw new Exception($"The type '{recordType.Name}' does not contain an Id property");
        var entb = builder.Entity(recordType)
            .HasId(idProp, false);
        foreach (var property in recordType.GetProperties())
        {
            if (property.Name == "Id")
                continue;
            if (Ignore(property) || property.PropertyType == typeof(object) || property.PropertyType == typeof(Stream))
            {
                entb.Ignore(property);
                continue;
            }            
            if (HasRelationshipAttribute(property))
                BuildRelationship(entb, property);
            entb.HasField(property, builder.FieldName(property));
            var conv = property.GetCustomAttribute<DbHasConversionAttribute>();
            if(conv != null)
                builder.HasConversion(property, conv);
        }
        BuildIndexes(builder, recordType);
        return entb;
    }

    /// <summary>
    /// Maps an <see cref="ExternalRecord"/>: an existing document. Its key property is the
    /// document's <c>_id</c> (LiteDB numbers a whole-number one on insert unless its
    /// <see cref="KeyAttribute.Generated"/> is <see cref="KeyGeneration.None"/>); without one it's
    /// read only. Its other properties are fields by their <see cref="DbColumnAttribute"/> names.
    /// </summary>
    /// <exception cref="NotSupportedException">It has a composite key, which a document's <c>_id</c> doesn't hold here.</exception>
    protected EntityBuilder BuildExternalEntity(ModelBuilder builder, Type recordType)
    {
        var keys = ExternalKeys.Properties(recordType);
        if (keys.Count > 1)
            throw new NotSupportedException($"{recordType.Name} has a composite key; LiteDB documents are keyed by one _id here.");
        var entity = builder.Entity(recordType);
        if (keys.Count == 1)
        {
            var type = Nullable.GetUnderlyingType(keys[0].PropertyType) ?? keys[0].PropertyType;
            var numbered = (type == typeof(int) || type == typeof(long))
                && keys[0].GetCustomAttribute<KeyAttribute>(true)!.Generated != KeyGeneration.None;
            entity.HasId(keys[0], numbered);
        }
        foreach (var property in recordType.GetProperties())
        {
            if (keys.Contains(property))
                continue;
            // ExternalRecord's own members are left out by the mapper (ModelBuilder.ResolveColumn).
            if (property.DeclaringType == typeof(ExternalRecord))
                continue;
            if (Ignore(property) || property.PropertyType == typeof(object) || property.PropertyType == typeof(Stream))
            {
                entity.Ignore(property);
                continue;
            }
            if (HasRelationshipAttribute(property))
                BuildRelationship(entity, property);
            entity.HasField(property, builder.FieldName(property));
        }
        BuildIndexes(builder, recordType);
        return entity;
    }

    /// <summary>
    /// A record's key as the document's <c>_id</c>: a <see cref="Key"/> as an <c>ObjectId</c>, or an
    /// <see cref="ExternalRecord"/>'s key value as its property stores it.
    /// </summary>
    /// <exception cref="ReadOnlyDataSourceException">The external record has no key.</exception>
    private BsonValue IdOf<T>(Key id)
    {
        if (!ExternalKeys.IsExternal(typeof(T)))
            return id.ToObjectId();
        if (ExternalKeys.IsKeyless(typeof(T)))
            throw new ReadOnlyDataSourceException($"{typeof(T).Name} has no key, so it can only be read.");
        var value = ExternalKeys.Values(typeof(T), id)[0];
        return ExternalKeys.Properties(typeof(T))[0].GetCustomAttribute<DbColumnAttribute>()?.IsObjectId == true
            ? ModelBuilder.ObjectIdOf((string)value)
            : db.Mapper.Serialize(value.GetType(), value);
    }

    /// <summary>
    /// Writes an <see cref="ExternalRecord"/> into its existing document, keeping what the model
    /// doesn't map: its fields are set (a null one cleared), embedded documents merged the same way,
    /// and fields it has no property for left as they are. Arrays are written whole.
    /// </summary>
    /// <returns>Always <see langword="true"/>, for counting.</returns>
    /// <exception cref="RecordNotFoundException">There's no such document and <paramref name="insertIfMissing"/> is false.</exception>
    /// <exception cref="ReadOnlyDataSourceException">The record has no key.</exception>
    private bool WriteExternal<T>(T record, bool insertIfMissing) where T : class, TRecord
    {
        if (ExternalKeys.IsKeyless(typeof(T)))
            throw new ReadOnlyDataSourceException($"{typeof(T).Name} has no key, so it can only be read.");
        var documents = db.GetCollection(ModelBuilder.CollectionName(typeof(T)));
        var existing = record.IdIsNull() ? null : documents.FindById(IdOf<T>(record.Id));
        if (existing is null)
        {
            if (!insertIfMissing)
                throw new RecordNotFoundException(typeof(T), record.Id);
            PrepareWrite(record, true);
            db.GetCollection<T>().Insert(record);
            return true;
        }
        PrepareWrite(record);
        Merge(existing, db.Mapper.ToDocument(typeof(T), record), typeof(T));
        documents.Update(existing);
        return true;
    }

    /// <summary>Sets <paramref name="type"/>'s mapped fields of <paramref name="target"/> from <paramref name="source"/>, merging embedded documents.</summary>
    private void Merge(BsonDocument target, BsonDocument source, Type type)
    {
        foreach (var member in MembersOf(type))
        {
            if (member.FieldName == "_id" || member.IsIgnore)
                continue;
            if (!source.TryGetValue(member.FieldName, out var value))
            {
                if (target.ContainsKey(member.FieldName))
                    target[member.FieldName] = BsonValue.Null;
                continue;
            }
            var stored = target.ContainsKey(member.FieldName) ? target[member.FieldName] : BsonValue.Null;
            if (value.IsDocument && stored.IsDocument && !member.IsDbRef && !member.IsEnumerable)
                Merge(stored.AsDocument, value.AsDocument, member.DataType);
            else
                target[member.FieldName] = value;
        }
    }

    // LiteDB 5 keeps BsonMapper.GetEntityMapper internal; it's what ToDocument uses, so the names match.
    private static readonly MethodInfo s_entityMapper = typeof(BsonMapper).GetMethod("GetEntityMapper", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, [typeof(Type)])
        ?? throw new MissingMethodException(nameof(BsonMapper), "GetEntityMapper");

    /// <summary>The members <see cref="BsonMapper"/> maps for <paramref name="type"/>, with their field names.</summary>
    private IEnumerable<MemberMapper> MembersOf(Type type)
        => ((EntityMapper)s_entityMapper.Invoke(db.Mapper, [type])!).Members;

    /// <summary>
    /// Ensures an index per ungrouped <see cref="DbIndexAttribute"/> property and one composite
    /// index per <see cref="DbIndexAttribute.GroupId"/> (unique if any member is, named by the
    /// first member that names it).
    /// </summary>
    /// <param name="builder">The builder used to map record types.</param>
    /// <param name="recordType">The record type being mapped.</param>
    protected void BuildIndexes(ModelBuilder builder, Type recordType)
    {
        var indexed = recordType.GetProperties()
            .Select(p => (Property: p, Index: p.GetCustomAttribute<DbIndexAttribute>()))
            .Where(p => p.Index != null && !Ignore(p.Property))
            .ToList();
        foreach (var (property, index) in indexed.Where(p => p.Index!.GroupId < 0))
            builder.HasIndex(recordType, property, index!.Name, index.Unique);
        foreach (var group in indexed.Where(p => p.Index!.GroupId >= 0).GroupBy(p => p.Index!.GroupId))
        {
            var name = group.Select(p => p.Index!.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n))
                ?? $"ix_{string.Join("_", group.Select(p => p.Property.Name))}";
            builder.HasCompositeIndex(recordType, IndexName(name), group.Select(p => p.Property), group.Any(p => p.Index!.Unique));
        }
    }

    /// <summary>The longest index name LiteDB takes.</summary>
    public const int MaxIndexNameLength = 32;

    /// <summary>
    /// An index name LiteDB takes: the name itself when it's short enough, else its start and a
    /// hash of the whole name, so the same name always shortens the same way.
    /// </summary>
    /// <param name="name">The index's name.</param>
    public static string IndexName(string name)
    {
        if (name.Length <= MaxIndexNameLength)
            return name;
        uint hash = 2166136261;
        foreach (var c in name)
            hash = (hash ^ c) * 16777619;
        var suffix = "_" + hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
        return name[..(MaxIndexNameLength - suffix.Length)] + suffix;
    }

    /// <summary>
    /// Maps a <see cref="DbHasOneAttribute"/>/<see cref="DbHasManyAttribute"/> property as a
    /// LiteDB <c>DbRef</c> into the related type's collection. Owned types are embedded and need
    /// no configuration.
    /// </summary>
    /// <param name="builder">The entity being configured.</param>
    /// <param name="property">The relationship property.</param>
    /// <returns>The same builder, for chaining.</returns>
    protected EntityBuilder BuildRelationship(EntityBuilder builder, PropertyInfo property)
    {
        var dbRef = property.GetCustomAttribute<DbRelationAttribute>();
        if (dbRef is DbHasOneAttribute || dbRef is DbHasManyAttribute)
        {
            if (dbRef.InverseRelation == DbRelationType.SingleSided)
                return builder;
            var coll = property.PropertyType.IsEnumerableOrCollection()
                ? ModelBuilder.CollectionName(property.PropertyType.GetCollectionTypeVariable())
                : ModelBuilder.CollectionName(property.PropertyType);
            builder.HasDbRef(property, coll);
            var recordType = property.ReflectedType!;
            if (!_references.TryGetValue(recordType, out var references))
                _references[recordType] = references = [];
            references.Add(property);
        }
        return builder;
    }

    /// <summary>
    /// Stamps a record about to be written (see <see cref="UpdateTimeStamps"/>), then inserts the
    /// unsaved records it references: a <c>DbRef</c> only stores the referenced record's key, and
    /// LiteDB doesn't cascade, so a graph of new records would otherwise fail to serialize.
    /// Referenced records that already have a key are left as they are.
    /// </summary>
    private void PrepareWrite<T>(T record, bool created = false) where T : class, TRecord
    {
        UpdateTimeStamps(record, created);
        SaveReferences(record, new HashSet<object>(ReferenceEqualityComparer.Instance) { record });
    }

    /// <summary>
    /// Inserts the unsaved records <paramref name="record"/> references, depth first, giving each a
    /// key before its own references are saved so references back to it serialize. Records already
    /// in <paramref name="visited"/> are skipped, which breaks cycles.
    /// </summary>
    private void SaveReferences(object record, HashSet<object> visited)
    {
        if (!_references.TryGetValue(record.GetType(), out var properties))
            return;
        foreach (var property in properties)
        {
            var value = property.GetValue(record);
            IEnumerable<object> related = value switch
            {
                null => [],
                System.Collections.IEnumerable items and not string => items.Cast<object>(),
                _ => [value]
            };
            foreach (var item in related.OfType<IRecord>())
            {
                if (!visited.Add(item) || !item.IdIsNull())
                    continue;
                item.Id = Key.NewKey();
                item.Version = DateTime.UtcNow;
                SaveReferences(item, visited);
                db.GetCollection(ModelBuilder.CollectionName(item.GetType())).Insert(db.Mapper.ToDocument(item.GetType(), item));
            }
        }
    }

    /// <summary>Whether <paramref name="type"/> is a concrete implementation of the data source's record interface.</summary>
    protected bool IsValidType(Type type)
        => (!type.IsInterface && !type.IsAbstract && type.IsAssignableTo(GetType().RecordInterfaceType()!) || type == typeof(StorageMetadata));

    /// <summary>
    /// Stamps a record before it is written: new records (or records without a key) get a new
    /// <see cref="Key"/> and a fresh <see cref="Version"/>; others have their version incremented.
    /// </summary>
    protected override TRecord UpdateTimeStamps<T>(T record, bool created = false)
    {
        // An existing document's key is its own (see BuildExternalEntity), and it has no Version.
        if (record is ExternalRecord)
        {
            if (created)
                NewExternalKey(record);
            return record;
        }
        // A file type's record is keyed by its file (DbFileType): a new one keeps the key it's given.
        if (created && record.Id is not null && !record.Id.IsNull && record.GetType().IsDefined(typeof(DbFileTypeAttribute), inherit: false))
            record.Version = DateTime.UtcNow;
        else if (created || record.Id is null)
        {
            record.Id = Key.NewKey();
            record.Version = DateTime.UtcNow;
        }
        else
            record.Version++;
        return record;
    }

    /// <summary>
    /// Gives a new <see cref="ExternalRecord"/> a key where it has none and one is made for it: a
    /// new <c>ObjectId</c> for <see cref="DbColumnAttribute.ObjectId"/> text, a new
    /// <see cref="Guid"/>. LiteDB numbers whole-number keys itself.
    /// </summary>
    /// <exception cref="ReadOnlyDataSourceException">The record has no key.</exception>
    private static void NewExternalKey(IRecord record)
    {
        var keys = ExternalKeys.Properties(record.GetType());
        if (keys.Count == 0)
            throw new ReadOnlyDataSourceException($"{record.GetType().Name} has no key, so it can only be read.");
        var key = keys[0];
        if (key.GetCustomAttribute<KeyAttribute>(true)!.Generated == KeyGeneration.None)
            return;
        var value = key.GetValue(record);
        var type = Nullable.GetUnderlyingType(key.PropertyType) ?? key.PropertyType;
        if (type == typeof(string) && string.IsNullOrEmpty((string?)value)
            && key.GetCustomAttribute<DbColumnAttribute>()?.IsObjectId == true)
            key.SetValue(record, ObjectId.NewObjectId().ToString());
        else if (type == typeof(Guid) && (value is null || (Guid)value == Guid.Empty))
            key.SetValue(record, Guid.NewGuid());
    }

    /// <summary>
    /// Runs <paramref name="action"/> under the data source's lock, logging and rethrowing any failure.
    /// </summary>
    protected TResult Execute<TResult>(Func<TResult> action)
    {
        bool lockTaken = false;
        try
        {
            var timeout = TimeSpan.FromSeconds(Settings.ExecutionTimeout);
            Monitor.TryEnter(_lock, timeout, ref lockTaken);
            if (lockTaken)
            {
                return action();
            }
            else
                throw new TimeoutException("Could not acquire a lock within the timeout period.");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "{Message}", ex.Message);
            throw;
        }
        finally
        {
            if(lockTaken)
            {
                Monitor.Exit(_lock);
            }
        }
    }

    /// <inheritdoc cref="Execute{TResult}(Func{TResult})"/>
    private void Execute(Action action)
        => Execute(() => { action(); return true; });

    private static bool Ignore(PropertyInfo property)
        => property.GetCustomAttribute<NotMappedAttribute>() != null
        || property.GetCustomAttribute<BsonIgnoreAttribute>() != null;

    private static bool HasRelationshipAttribute(PropertyInfo property)
        => property.GetCustomAttribute<DbRelationAttribute>() != null;
}
