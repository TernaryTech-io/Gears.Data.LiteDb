using LiteDB;

namespace Gears.Data.LiteDb;

/// <summary>
/// LiteDB provider options: database settings plus the action that configures the
/// <see cref="LiteDbOptions"/> each data source is opened with.
/// </summary>
public class LiteDbProviderOptions : DataSourceProviderOptions<DatabaseSettings, LiteDbOptions>
{
}

/// <summary>
/// Options for opening a LiteDB database.
/// </summary>
public class LiteDbOptions
{
    /// <summary>
    /// Maximum size (in bytes) that the datafile can grow to. Cannot be smaller than the current datafile size.
    /// Cannot be smaller than 4 pages (32768 bytes)
    /// </summary>
    public long LimitSize { get; set; } = long.MaxValue;

    /// <summary>
    /// If false, dates are converted to local time on retrieval. Storage format is not affected (always in UTC)
    /// </summary>
    public bool UseUTCDate { get; set; } = false;

    /// <summary>
    /// Maximum number of pages to be stored in the log before a soft checkpoint.
    /// If set to 0, auto-checkpoint and shutdown checkpoint are disabled.
    /// </summary>
    public int CheckPointSize { get; set; } = 1000;

    /// <summary>
    /// When set, the datafile is rebuilt on open and encrypted with this password.
    /// </summary>
    public string? UpdatePassword { get; set; }

    /// <summary>
    /// A custom <see cref="BsonMapper"/> to map records with. A new mapper is used when <see langword="null"/>.
    /// </summary>
    public BsonMapper? CustomMapper { get; set; }

    /// <summary>
    /// Configures <see cref="CustomMapper"/>, creating it first if needed.
    /// </summary>
    /// <param name="mapper">The configuration to apply.</param>
    public void ConfigureMapper(Action<BsonMapper> mapper)
    {
        CustomMapper ??= new BsonMapper();
        mapper(CustomMapper);
    }
}
