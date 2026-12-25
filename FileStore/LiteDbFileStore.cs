using LiteDB;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using Gears.Data.Conversion.Extensions;

namespace Gears.Data.LiteDb;

/// <summary>
/// The LiteDB file store: <see cref="FileRecord"/>s are documents, and their content goes to
/// LiteDB's own file storage (the <c>_file_record</c> and <c>_file_recordchunks</c> collections)
/// rather than the shared <see cref="DataChunk"/> engine the EF providers use.
/// </summary>
[DataSourceProvider(DataSourceProvider.LiteDb)]
public class LiteDbFileStore : LiteDbDataSource<LiteDbFileStore, IFileStorage>, IFileStore
{
    /// <summary>Initializes a new instance of the <see cref="LiteDbFileStore"/> class.</summary>
    /// <param name="options">LiteDB-specific options.</param>
    /// <param name="settings">The settings; <see cref="DataSourceSettings.ConnectionString"/> identifies the LiteDB file.</param>
    /// <param name="logger">The logger used by the file store.</param>
    public LiteDbFileStore(LiteDbOptions options, DatabaseSettings settings, ILogger logger) : base(options, settings, logger)
    {
    }

    /// <summary>
    /// Stores the record's stream as new content (read from the start when seekable), then saves
    /// the record with its <see cref="FileRecord.StorageId"/> and <see cref="FileRecord.Size"/>.
    /// </summary>
    /// <exception cref="FileStorageException">The record has no content stream.</exception>
    public FileRecord Upload(FileRecord fileRecord)
    {
        var sw = Stopwatch.StartNew();
        var length = WriteContent(fileRecord);
        fileRecord = Update(fileRecord);
        LogTransfer("Uploaded", fileRecord, length, sw.Elapsed);
        return fileRecord;
    }

    /// <summary>Loads the record with <paramref name="recordId"/> and its content.</summary>
    /// <exception cref="RecordNotFoundException">No file record has the key.</exception>
    public FileRecord Download(Key recordId)
    {
        var sw = Stopwatch.StartNew();
        var record = Fetch<FileRecord>(recordId);
        var content = new MemoryStream();
        Execute(() => Storage().Download(record.StorageId.ToObjectId(), content));
        content.Position = 0;
        record.Stream = content;
        LogTransfer("Downloaded", record, content.Length, sw.Elapsed);
        return record;
    }

    /// <summary>Deletes the record with <paramref name="recordId"/> and its content.</summary>
    /// <exception cref="RecordNotFoundException">No file record has the key.</exception>
    public void DeleteFile(Key recordId)
    {
        var record = Fetch<FileRecord>(recordId);
        Execute(() => Storage().Delete(record.StorageId.ToObjectId()));
        Delete(record);
    }

    /// <summary>
    /// Stores the record's stream as new content. With <paramref name="replaceExisting"/> the same
    /// record points at it and the previous content is deleted; otherwise a new record is stored
    /// alongside the original, which is left as it was.
    /// </summary>
    /// <exception cref="FileStorageException">The record has no content stream.</exception>
    public FileRecord UpdateFile(FileRecord record, bool replaceExisting = true)
    {
        if (!replaceExisting)
        {
            record.Id = null!;
            return Upload(record);
        }
        var previous = record.StorageId;
        record = Upload(record);
        if (previous is { IsNull: false })
            Execute(() => Storage().Delete(previous.ToObjectId()));
        return record;
    }

    /// <inheritdoc cref="Upload"/>
    public virtual Task<FileRecord> UploadAsync(FileRecord fileRecord, CancellationToken token = default)
        => Task.Run(() => Upload(fileRecord), token);

    /// <inheritdoc cref="Download"/>
    public virtual Task<FileRecord> DownloadAsync(Key id, CancellationToken token = default)
        => Task.Run(() => Download(id), token);

    /// <inheritdoc cref="DeleteFile"/>
    public virtual Task DeleteFileAsysnc(Key id, CancellationToken token = default)
        => Task.Run(() => DeleteFile(id), token);

    /// <inheritdoc cref="UpdateFile"/>
    public virtual Task<FileRecord> UpdateFileAsync(FileRecord fileRecord, bool replaceExisting = true, CancellationToken token = default)
        => Task.Run(() => UpdateFile(fileRecord, replaceExisting), token);

    /// <summary>The LiteDB file metadata key holding the content's SHA-256 (lowercase hex).</summary>
    public const string Sha256Metadata = "_sha256";

    private NativeContent? _content;

    /// <inheritdoc/>
    public IFileContentStore Content => _content ??= new NativeContent(this);

    /// <summary>Writes the record's stream under a new <see cref="FileRecord.StorageId"/> and sets its size.</summary>
    private long WriteContent(FileRecord fileRecord)
    {
        var stream = fileRecord.Stream
            ?? throw new FileStorageException($"The file record '{fileRecord.FileName}' has no content stream to upload.");
        if (stream.CanSeek)
            stream.Position = 0;
        var metadata = new BsonDocument();
        foreach (var (key, value) in fileRecord.Metadata)
            metadata.Add(key, value);
        fileRecord.StorageId = Key.NewKey();
        var info = Store(fileRecord.StorageId.ToObjectId(), fileRecord.FileName, stream, metadata);
        fileRecord.Size = info.Length;
        // The content was just written: an upload, or a replacement of the content.
        fileRecord.UploadedAt = DateTime.UtcNow;
        return info.Length;
    }

    /// <summary>Uploads the stream to LiteDB's file storage, hashing it on the way, and keeps the hash in the file's metadata.</summary>
    private LiteFileInfo<ObjectId> Store(ObjectId id, string name, Stream stream, BsonDocument metadata)
    {
        using var hashing = new Sha256ReadStream(stream);
        var info = Execute(() => Storage().Upload(id, name, hashing, metadata));
        metadata[Sha256Metadata] = hashing.Sha256;
        Execute(() => Storage().SetMetadata(id, metadata));
        info.Metadata[Sha256Metadata] = hashing.Sha256;
        return info;
    }

    /// <summary>
    /// The store's content (LiteDB's own file storage) apart from its file records. Content
    /// written by an older version has no hash, so it isn't checked when it's read.
    /// </summary>
    private sealed class NativeContent(LiteDbFileStore store) : IFileContentStore
    {
        public async Task<StoredContent> WriteContentAsync(Stream content, string name, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            // LiteDB reads the content synchronously, which a request's body refuses: content that
            // can't seek (a network stream) is spooled to a temporary file first, read asynchronously.
            Stream source = content;
            FileStream? spooled = null;
            if (!content.CanSeek)
            {
                spooled = new FileStream(Path.Combine(Path.GetTempPath(), $"gears-litedb-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
                await content.CopyToAsync(spooled, token);
                spooled.Position = 0;
                source = spooled;
            }
            try
            {
                return await Task.Run(() =>
                {
                    var sw = Stopwatch.StartNew();
                    var info = store.Store(ObjectId.NewObjectId(), name, source, new BsonDocument());
                    var stored = ToContent(info);
                    store.Logger.LogInformation("Stored {Name} as content {ContentId} ({Bytes} bytes) in {ElapsedMs:F1} ms.",
                        name, stored.Id.ToString(), stored.Length, sw.Elapsed.TotalMilliseconds);
                    return stored;
                }, token);
            }
            finally
            {
                if (spooled is not null)
                    await spooled.DisposeAsync();
            }
        }

        public Task<StoredContent?> FindContentAsync(Key id, CancellationToken token = default)
            => Task.Run(() => store.Execute(() =>
            {
                var oid = id.ToObjectId();
                if (store.Storage().FindById(oid) is { } info)
                    return ToContent(info);
                return Pending().FindById(oid) is { } pending
                    ? new StoredContent(id, pending[LengthField].AsInt64, null, pending[StartedField].AsDateTime.ToUniversalTime(), Pending: true)
                    : null;
            }), token);

        public Task<StoredContentPage> ListContentAsync(string? cursor, int pageSize, CancellationToken token = default)
            => Task.Run(() =>
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
                var skip = string.IsNullOrEmpty(cursor) ? 0
                    : int.TryParse(cursor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value
                    : throw new ArgumentException($"'{cursor}' isn't a cursor this listing gave.", nameof(cursor));
                // FindAll reads the files collection in _id order.
                var infos = store.Execute(() => store.Storage().FindAll().Skip(skip).Take(pageSize + 1).ToList());
                var more = infos.Count > pageSize;
                return new StoredContentPage([.. infos.Take(pageSize).Select(ToContent)],
                    more ? (skip + pageSize).ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
            }, token);

        public Stream OpenContent(StoredContent content, long offset = 0, long? length = null)
        {
            var (start, count) = StorageStreams.Clamp(content.Length, offset, length);
            Stream stream = store.Execute(() => store.Storage().OpenRead(content.Id.ToObjectId()));
            if (start != 0 || count != content.Length)
                return StorageStreams.Range(stream, start, count);
            return store.Settings.FileStorage.VerifyHash && content.Sha256 is { } sha256
                ? StorageStreams.VerifySha256(stream, sha256, content.Length, content.Id.ToString())
                : stream;
        }

        public Task<bool> DeleteContentAsync(Key id, CancellationToken token = default)
            => Task.Run(() => store.Execute(() =>
            {
                var oid = id.ToObjectId();
                var pending = Pending().Delete(oid);
                Parts().DeleteMany(LiteDB.Query.EQ(ContentField, oid));
                return store.Storage().Delete(oid) || pending;
            }), token);

        // Pending content lives apart from LiteDB's file storage, which can't append: a document
        // per upload (its length so far) and its parts, at most PartSize bytes each.
        private const string PendingCollection = "_upload_pending";
        private const string PartsCollection = "_upload_parts";
        private const string ContentField = "content";
        private const string OrderField = "order";
        private const string DataField = "data";
        private const string LengthField = "length";
        private const string StartedField = "started";
        private const int PartSize = 1024 * 1024;

        private ILiteCollection<BsonDocument> Pending() => store.db.GetCollection(PendingCollection);

        private ILiteCollection<BsonDocument> Parts()
        {
            var parts = store.db.GetCollection(PartsCollection);
            parts.EnsureIndex(ContentField);
            return parts;
        }

        public Task<StoredContent> StartContentAsync(string name, CancellationToken token = default)
            => Task.Run(() => store.Execute(() =>
            {
                var id = ObjectId.NewObjectId();
                var started = DateTime.UtcNow;
                Pending().Insert(new BsonDocument { ["_id"] = id, [LengthField] = 0L, [StartedField] = started, ["name"] = name });
                return new StoredContent(id.ToKey(), 0, null, started, Pending: true);
            }), token);

        public Task<StoredContent> AppendContentAsync(Key id, long offset, Stream part, CancellationToken token = default)
            => Task.Run(() =>
            {
                ArgumentNullException.ThrowIfNull(part);
                ArgumentOutOfRangeException.ThrowIfNegative(offset);
                return store.Execute(() =>
                {
                    var oid = id.ToObjectId();
                    var pending = Pending().FindById(oid) ?? throw NotPending(id);
                    var length = pending[LengthField].AsInt64;
                    if (offset > length)
                        throw new FileStorageException($"The part starts at {offset}, but only {length} bytes of {id} have been received.");
                    var skip = length - offset;
                    var order = Parts().Count(LiteDB.Query.EQ(ContentField, oid));
                    var buffer = new byte[PartSize];
                    List<BsonDocument> added = [];
                    int read;
                    while ((read = part.ReadAtLeast(buffer, PartSize, throwOnEndOfStream: false)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        var start = (int)Math.Min(skip, read);
                        skip -= start;
                        if (start == read)
                            continue;
                        added.Add(new BsonDocument { [ContentField] = oid, [OrderField] = order++, [DataField] = buffer.AsSpan(start, read - start).ToArray() });
                        length += read - start;
                    }
                    if (added.Count > 0)
                    {
                        // The part's documents and the new length go in together.
                        store.db.BeginTrans();
                        try
                        {
                            Parts().InsertBulk(added);
                            pending[LengthField] = length;
                            Pending().Update(pending);
                            store.db.Commit();
                        }
                        catch
                        {
                            store.db.Rollback();
                            throw;
                        }
                    }
                    return new StoredContent(id, length, null, pending[StartedField].AsDateTime.ToUniversalTime(), Pending: true);
                });
            }, token);

        public Task<StoredContent> FinishContentAsync(Key id, string? sha256, CancellationToken token = default)
            => Task.Run(() => store.Execute(() =>
            {
                var oid = id.ToObjectId();
                var pending = Pending().FindById(oid) ?? throw NotPending(id);
                var name = pending["name"].IsString ? pending["name"].AsString : id.ToString();
                string actual;
                using (var hashing = new Sha256ReadStream(new PartStream(Parts(), oid)))
                {
                    hashing.CopyTo(Stream.Null);
                    actual = hashing.Sha256;
                }
                if (sha256 != null && !string.Equals(actual, sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new FileStorageException($"The content {id} doesn't have the SHA-256 it was sent with, so it wasn't kept as it is.");
                var info = store.Storage().Upload(oid, name, new PartStream(Parts(), oid), new BsonDocument { [Sha256Metadata] = actual });
                Parts().DeleteMany(LiteDB.Query.EQ(ContentField, oid));
                Pending().Delete(oid);
                return ToContent(info);
            }), token);

        private static FileStorageException NotPending(Key id)
            => new($"There's no content {id} being uploaded in parts (it's finished, or it was never started).");

        /// <summary>The parts of pending content, read in order, one document at a time.</summary>
        private sealed class PartStream(ILiteCollection<BsonDocument> parts, ObjectId content) : Stream
        {
            private int _order;
            private byte[] _current = [];
            private int _offset;

            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                while (_offset == _current.Length)
                {
                    var next = parts.FindOne(LiteDB.Query.And(LiteDB.Query.EQ(ContentField, content), LiteDB.Query.EQ(OrderField, _order)));
                    if (next is null)
                        return 0;
                    _order++;
                    _current = next[DataField].AsBinary;
                    _offset = 0;
                }
                var count = Math.Min(buffer.Length, _current.Length - _offset);
                _current.AsSpan(_offset, count).CopyTo(buffer);
                _offset += count;
                return count;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static StoredContent ToContent(LiteFileInfo<ObjectId> info)
            => new(info.Id.ToKey(), info.Length,
                info.Metadata is { } metadata && metadata.TryGetValue(Sha256Metadata, out var sha) && sha.IsString ? sha.AsString : null,
                info.UploadDate == default ? null : info.UploadDate.ToUniversalTime(),
                ChunkCount: info.Chunks);
    }

    private ILiteStorage<ObjectId> Storage()
    {
        var name = $"_{nameof(FileRecord).ToSnakeCase()}";
        return db.GetStorage<ObjectId>(name, $"{name}chunks");
    }

    private void LogTransfer(string verb, FileRecord record, long bytes, TimeSpan elapsed)
        => Logger.LogInformation("{Verb} {FileName} ({Bytes} bytes) in {ElapsedMs:F1} ms ({MBps:F2} MB/s).",
            verb, record.FileName, bytes, elapsed.TotalMilliseconds,
            elapsed.TotalSeconds > 0 ? bytes / 1_048_576d / elapsed.TotalSeconds : 0);
}
