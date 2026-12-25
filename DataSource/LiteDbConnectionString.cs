namespace Gears.Data.LiteDb;

/// <summary>
/// A connection string identifying a LiteDB file, e.g. <c>Filename=data/app.db;ReadOnly=true</c>.
/// The full string is also passed to LiteDB, so any LiteDB connection string option may be included.
/// </summary>
/// <remarks>
/// <c>Filename</c> is required. <c>ReadOnly</c> is optional; any value other than <c>false</c>
/// marks the file read-only.
/// </remarks>
public class LiteDbConnectionString : FileConnectionString
{
    private bool _readonly;
    private string _filePath = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="LiteDbConnectionString"/> class.
    /// </summary>
    /// <param name="connectionString">The connection string to parse.</param>
    /// <exception cref="Exception">The connection string has no <c>Filename</c>.</exception>
    public LiteDbConnectionString(string connectionString) : base(connectionString)
    {
    }

    /// <inheritdoc/>
    public override bool IsReadOnly => _readonly;

    /// <inheritdoc/>
    public override FileInfo File => new(_filePath);

    /// <inheritdoc/>
    protected override void ParseConnenctionString()
    {
        base.ParseConnenctionString();
        if (!ValuePairs.TryGetValue("Filename", out var filePath))
            throw new Exception("No Filename element is present in the connection string.");
        _filePath = filePath;
        if (ValuePairs.TryGetValue("ReadOnly", out var readOnly))
            _readonly = !bool.TryParse(readOnly, out var isReadOnly) || isReadOnly;
    }
}
