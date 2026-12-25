using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text;

namespace Gears.Data.LiteDb;

/// <summary>
/// Creates and deletes the LiteDB file behind a data source. Collections play the part of tables:
/// opening the data source creates the file and ensures each collection's indexes, and
/// <see cref="DeleteTables"/> drops the data source's own collections. LiteDB has no schemas.
/// Protection settings are honored as by the other providers.
/// </summary>
/// <typeparam name="TData">The LiteDB data source type.</typeparam>
[DataSourceProvider(DataSourceProvider.LiteDb)]
public class LiteDbDataSourceBuilder<TData> : DataSourceBuilder<TData>
    where TData : class, ILiteDbDataSource
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LiteDbDataSourceBuilder{TData}"/> class.
    /// </summary>
    /// <param name="logger">The logger used by the builder.</param>
    /// <param name="contextFactory">The factory used to open data source instances.</param>
    public LiteDbDataSourceBuilder(ILogger<LiteDbDataSourceBuilder<TData>> logger, LiteDbDataSourceFactory contextFactory)
        : base(logger, contextFactory)
    {
    }

    /// <summary>The LiteDB file, from the settings' connection string.</summary>
    public FileInfo DatabaseFile => new LiteDbConnectionString(Settings.ConnectionString).File;

    /// <summary>
    /// Creates the LiteDB file and the data source's indexes. With <paramref name="dropIfExists"/>
    /// the file is deleted first when <see cref="DatabaseSettings.AllowsDestructiveChanges"/>; for a
    /// new database that may not be deleted, this data source's collections are dropped instead;
    /// for an existing database it's ignored.
    /// </summary>
    /// <inheritdoc/>
    public override BuildResult CreateDatabase(bool dropIfExists)
    {
        try
        {
            if (dropIfExists)
            {
                if (Settings.AllowsDestructiveChanges)
                {
                    var deleted = DeleteDatabase();
                    if (!deleted.IsSuccess)
                        return deleted;
                }
                else if (Settings.Mode == DataSourceMode.NewDatabase)
                    DeleteTables();
                else
                    Logger.LogWarning("'dropIfExists' was ignored: {DataSource} is configured as an existing database.", typeof(TData).Name);
            }
            var sw = Stopwatch.StartNew();
            var existed = DatabaseFile.Exists;
            DatabaseFile.Directory?.Create();
            using var db = ProviderFactory.OpenDataSource<TData>();
            if (!db.TestConnection())
                return BuildResult.Failed($"Couldn't open the LiteDB database {DatabaseFile.FullName}.");
            if (existed)
                return BuildResult.NoChanges($"The LiteDB database {DatabaseFile.FullName} already exists; its indexes are ensured.");
            Logger.LogInformation("Created LiteDB database for {DataSource} at {Path} in {ElapsedMs:F1} ms.",
                typeof(TData).Name, DatabaseFile.FullName, sw.Elapsed.TotalMilliseconds);
            return BuildResult.Success($"Created the LiteDB database for {typeof(TData).Name} at {DatabaseFile.FullName}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to create the LiteDB database for {typeof(TData).Name}.");
        }
    }

    /// <summary>Does nothing: LiteDB has no schemas.</summary>
    /// <returns><see cref="BuildResultStatus.NoChanges"/>.</returns>
    public override BuildResult CreateSchema()
        => BuildResult.NoChanges(NoSchemasMessage);

    /// <summary>Does nothing: LiteDB has no schemas.</summary>
    /// <returns><see cref="BuildResultStatus.NoChanges"/>.</returns>
    public override BuildResult UpdateSchema()
        => BuildResult.NoChanges(NoSchemasMessage);

    /// <summary>Same as <see cref="DeleteTables"/>: LiteDB has no schemas.</summary>
    /// <inheritdoc/>
    public override BuildResult DeleteSchema()
        => DeleteTables();

    private const string NoSchemasMessage = "LiteDB doesn't support schemas, so this does nothing.";

    /// <summary>
    /// Ensures the data source's indexes by opening it (LiteDB creates collections on first use).
    /// Creates the file if it doesn't exist.
    /// </summary>
    /// <inheritdoc/>
    public override BuildResult CreateTables()
    {
        try
        {
            DatabaseFile.Directory?.Create();
            using var db = ProviderFactory.OpenDataSource<TData>();
            return db.TestConnection()
                ? BuildResult.Success($"Ensured the collections and indexes of {typeof(TData).Name}.")
                : BuildResult.Failed($"Couldn't open the LiteDB database {DatabaseFile.FullName}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to create the collections of {typeof(TData).Name}.");
        }
    }

    /// <summary>Same as <see cref="CreateTables"/>.</summary>
    /// <inheritdoc/>
    public override BuildResult UpdateTables()
        => CreateTables();

    /// <summary>Same as <see cref="CreateTables"/>.</summary>
    /// <inheritdoc/>
    public override BuildResult UpdateDatabase()
        => CreateTables();

    /// <summary>
    /// Deletes the LiteDB file (and its <c>-log</c> file). Refused unless
    /// <see cref="DatabaseSettings.AllowsDestructiveChanges"/>.
    /// </summary>
    /// <inheritdoc/>
    public override BuildResult DeleteDatabase()
    {
        if (!Settings.AllowsDestructiveChanges)
            return Refuse(DeleteRefusedMessage);
        try
        {
            var file = DatabaseFile;
            var log = new FileInfo(Path.Combine(file.DirectoryName ?? string.Empty, $"{Path.GetFileNameWithoutExtension(file.Name)}-log{file.Extension}"));
            if (!file.Exists)
            {
                Logger.LogDebug("LiteDB database {Path} did not exist; nothing to delete.", file.FullName);
                return BuildResult.NoChanges($"The LiteDB database {file.FullName} didn't exist; there was nothing to delete.");
            }
            file.Delete();
            if (log.Exists)
                log.Delete();
            Logger.LogInformation("Deleted LiteDB database {Path}.", file.FullName);
            return BuildResult.Success($"Deleted the LiteDB database {file.FullName}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to delete the LiteDB database {DatabaseFile.FullName}. Is it open in another process?");
        }
    }

    /// <summary>
    /// Drops the data source's collections (other collections in the file are kept). Refused for
    /// an existing database. A no-op when the file doesn't exist.
    /// </summary>
    /// <inheritdoc/>
    public override BuildResult DeleteTables()
    {
        if (Settings.Mode == DataSourceMode.ExistingDatabase)
            return Refuse($"Refusing to drop collections: {typeof(TData).Name} is configured as an existing database.");
        try
        {
            if (!DatabaseFile.Exists)
                return BuildResult.NoChanges($"The LiteDB database {DatabaseFile.FullName} doesn't exist, so there are no collections to drop.");
            using var db = ProviderFactory.OpenDataSource<TData>();
            var dropped = db.DropCollections();
            Logger.LogInformation("Dropped {Count} collections of {DataSource}.", dropped, typeof(TData).Name);
            return dropped == 0
                ? BuildResult.NoChanges($"None of the collections of {typeof(TData).Name} exist; there was nothing to drop.")
                : BuildResult.Success($"Dropped {dropped} collections of {typeof(TData).Name}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to drop the collections of {typeof(TData).Name}.");
        }
    }

    /// <summary>Lists the LiteDB file and the collections the data source maps to.</summary>
    public override string GenerateCreateScript()
    {
        using var db = ProviderFactory.OpenDataSource<TData>();
        var text = new StringBuilder();
        text.AppendLine($"LiteDB database: {DatabaseFile.FullName}");
        foreach (var collection in db.CollectionNames)
            text.AppendLine($"  collection {collection}");
        return text.ToString();
    }
}
