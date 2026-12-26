# Gears.Data.LiteDb

LiteDB provider for Gears.Framework, built on [LiteDB](https://www.litedb.org/) (not Entity Framework Core).

LiteDB is document based, so this provider implements `IDatabaseSource` directly rather than going through EF Core. Record types are mapped through LiteDB's `BsonMapper`, and queries go through a hand-rolled LINQ provider that pushes `Where`, `OrderBy`, `Select`, `Skip`, `Take`, `Count`, `Any`, `First` and `Single` down to LiteDB and falls back to LINQ-to-Objects for anything else (e.g. `ThenBy`).

## Usage

Derive a data source and a provider for your record interface:

```csharp
public class CustomerDb : LiteDbDataSource<CustomerDb, ICustomerRecord>
{
    public CustomerDb(LiteDbOptions options, DatabaseSettings settings, ILogger logger)
        : base(options, settings, logger) { }
}

[DataSourceProvider(DataSourceProvider.LiteDb)]
public class CustomerProvider : LiteDbDataProvider<CustomerDb, ICustomerRecord>
{
    public CustomerProvider(ILogger<CustomerProvider> logger, LiteDbDataSourceFactory factory)
        : base(logger, factory) { }
}
```

Then register them:

```csharp
services.UseLiteDbDataSource<ICustomerRecord>(
    s => s.UseConnection("Filename=data/customers.db")
          .UseCasing(table: CasingOption.SnakeCase, column: CasingOption.SnakeCase),
    options =>
    {
        options.UseUTCDate = true;
        options.ConfigureMapper(mapper => { /* custom BsonMapper configuration */ });
    });

// or from appsettings.json (TernaryData:DataSources:Customers):
services.UseLiteDbDataSource<ICustomerRecord>(configuration, "Customers");
```

`ICustomerRecord` is your record interface (extending `IRecord`). Concrete record types implementing it are discovered and mapped automatically when `AutoConfigure` is on.

## Mapping

- `Id` is the document id. `Key` values are stored as LiteDB `ObjectId`s.
- `[DbHasOne]` / `[DbHasMany]` properties are stored as LiteDB references (`{ $id: ..., $ref: "collection" }`). Owned types are embedded.
- `[DbIndex]` creates an index, named when `Name` is set, and unique when `Unique` is set. Properties sharing a `GroupId` get one composite index over their combined values (LiteDB indexes a single expression, so the fields are joined into one string key).
- `[DbHasOne]`/`[DbHasMany]` are stored as LiteDB `DbRef`s. Unsaved records a record references are inserted with it. There is no `Include`, inverse-collection maintenance or cascade delete, so load related records with their own queries.
- `[DbIgnore]`, `[NotMapped]` and `[BsonIgnore]` properties typed `object` are excluded from the document.

## Options

The engine timeout comes from `ExecutionTimeout`, and bulk inserts use `MaxBatchSize`. Collection and field names follow `Naming` (explicit `[DbTable]`/`[DbColumn]` names are used as-is). `LiteDbOptions` covers the remaining LiteDB engine settings: `LimitSize`, `UseUTCDate`, `CheckPointSize`, `UpdatePassword` (rebuilds the file encrypted with that password) and `CustomMapper`. The connection string is passed straight to LiteDB, so LiteDB's own connection string options also work. `Filename` is required; `ReadOnly` marks the file read-only.

`LiteDbDataSourceBuilder<TData>` creates (`CreateDatabase`, which also ensures the indexes) and deletes (`DeleteDatabase`) the database file, and drops the data source's own collections (`DeleteTables`, also `DeleteSchema`). Protection settings apply as in the other providers: `DeleteDatabase` is refused unless destructive changes are allowed, and an `ExistingDatabase` is never dropped. LiteDB has no schemas.

The file is opened in LiteDB's shared mode unless the connection string sets `Connection=`, because each provider call opens its own data source. `Fetch` throws `RecordNotFoundException` for a missing key, like the other providers. File storage uses LiteDB's own storage: `UpdateFile` with `replaceExisting` swaps the content under the same record, and without it stores a new record.

## Part of Gears.Framework

This library is one piece of [Gears.Framework](https://github.com/TernaryTech-io/Gears.Framework), a framework that simplifies working with data from multiple sources (files, databases and APIs) behind one CRUD-style API (`Fetch`, `Insert`, `Update`, `Upsert`, `Delete`, `AsQueryable`) with attribute-driven auto-configuration.

## Existing collections

A collection another application owns is read and written through `ExternalRecord` models, in
`ExistingDatabase` mode, with the file opened shared:

- `[DbTable("orders")]` names the collection, and the record's one `[Key]` property is its `_id`.
  LiteDB numbers a whole-number key unless it's `Generated = KeyGeneration.None`.
- `[DbColumn(TypeName = DbColumnAttribute.ObjectId)]` on a `string` holds an ObjectId as its 24 hex
  digits; a key with it is made on insert.
- Embedded documents are `[DbOwnsOne]` and `[DbOwnsMany]` classes; `[DbColumn]` names apply inside
  them too.
- An update merges into the stored document: fields the model doesn't map are kept, embedded
  documents included; arrays are written whole.
- Each record interface registered keeps its own settings, so a LiteDB data source and a LiteDB
  external data source in one app open their own files.

Targets `net10.0`. Early and actively evolving; APIs may change.

## License

See [LICENSE](https://github.com/TernaryTech-io/Gears.Data.LiteDb/blob/main/LICENSE).
