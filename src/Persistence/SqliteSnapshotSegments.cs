using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Cultivation.Persistence;

internal static class SqliteSnapshotSegments
{
    // Part of the container format. Individual rows stay well below SQLite's value limit.
    internal const int SegmentSize = 4 * 1024 * 1024;

    internal sealed class Writer(NativeSqlite db, Action<string>? checkpoint, bool compress = false) : PayloadStream(compress)
    {
        private NativeSqlite.Statement? insert;
        private long sequence;
        public override bool CanWrite => true;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> source)
        {
            ThrowIfDisposed();
            while (!source.IsEmpty)
            {
                if (Buffered == SegmentSize) WriteSegment();
                int length = Math.Min(source.Length, SegmentSize - Buffered);
                source[..length].CopyTo(Buffer.AsSpan(Buffered));
                Buffered += length;
                Size += length;
                source = source[length..];
            }
        }

        private void WriteSegment()
        {
            if (insert is null)
            {
                db.Exec(CompressionBuffer is not null
                    ? "PRAGMA user_version=3; CREATE TABLE snapshot_segments (sequence INTEGER PRIMARY KEY CHECK(sequence>=0), data BLOB NOT NULL, codec INTEGER NOT NULL CHECK(codec IN (0,1)));"
                    : "PRAGMA user_version=2; CREATE TABLE snapshot_segments (sequence INTEGER PRIMARY KEY CHECK(sequence>=0), data BLOB NOT NULL);");
                insert = db.Prepare(CompressionBuffer is not null ? "INSERT INTO snapshot_segments VALUES(?1,?2,?3);" : "INSERT INTO snapshot_segments VALUES(?1,?2);");
            }
            Hash.AppendData(Buffer, 0, Buffered);
            insert.Bind(1, sequence++);
            if (CompressionBuffer is { } compressed &&
                BrotliEncoder.TryCompress(Buffer.AsSpan(0, Buffered), compressed.AsSpan(0, SegmentSize), out int size, quality: 1, window: 22) &&
                size < Buffered)
            {
                insert.BindBlob(2, compressed, size);
                insert.Bind(3, 1);
            }
            else
            {
                insert.BindBlob(2, Buffer, Buffered);
                if (CompressionBuffer is not null) insert.Bind(3, 0);
            }
            if (insert.Row()) throw new InvalidDataException("Unexpected SQLite segment insert result");
            insert.Reset();
            Buffered = 0;
            if (sequence == 1) checkpoint?.Invoke("AfterFirstSegment");
        }

        internal void Complete(string version, string contentHash, string provider)
        {
            ThrowIfDisposed();
            bool segmented = insert is not null;
            if (segmented)
            {
                WriteSegment();
                db.Exec("CREATE TABLE snapshot (id INTEGER PRIMARY KEY CHECK(id=1), content_version TEXT NOT NULL, content_hash TEXT NOT NULL, payload_size INTEGER NOT NULL, payload_hash TEXT NOT NULL, provider_version TEXT NOT NULL);");
            }
            else
            {
                Hash.AppendData(Buffer, 0, Buffered);
                db.Exec("PRAGMA user_version=1; CREATE TABLE snapshot (id INTEGER PRIMARY KEY CHECK(id=1), content_version TEXT NOT NULL, content_hash TEXT NOT NULL, payload TEXT NOT NULL, payload_hash TEXT NOT NULL, provider_version TEXT NOT NULL);");
            }
            using var metadata = db.Prepare("INSERT INTO snapshot VALUES(1,?1,?2,?3,?4,?5);");
            metadata.Bind(1, version);
            metadata.Bind(2, contentHash);
            if (segmented) metadata.Bind(3, Size);
            else metadata.BindUtf8Text(3, Buffer, Buffered);
            metadata.Bind(4, Convert.ToHexString(Hash.GetHashAndReset()));
            metadata.Bind(5, provider);
            if (metadata.Row()) throw new InvalidDataException("Unexpected SQLite snapshot insert result");
        }

        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing) insert?.Dispose();
            }
            finally
            {
                insert = null;
                base.Dispose(disposing);
            }
        }
    }

    internal sealed class Reader(NativeSqlite.Statement rows, long expectedSize, string expectedHash, bool compressedFormat = false) : PayloadStream(compressedFormat)
    {
        private long sequence;
        private int offset;
        private bool finished;
        public override bool CanRead => true;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> destination)
        {
            ThrowIfDisposed();
            if (destination.IsEmpty || finished) return 0;
            if (offset == Buffered)
            {
                if (Size == expectedSize)
                {
                    if (rows.Row() || Convert.ToHexString(Hash.GetHashAndReset()) != expectedHash)
                        throw new InvalidDataException("SQLite snapshot extra segments or hash mismatch");
                    finished = true;
                    return 0;
                }
                if (!rows.Row() || rows.Integer(0) != sequence++)
                    throw new InvalidDataException("Missing or out-of-order SQLite snapshot segment");
                Buffered = (int)Math.Min(SegmentSize, expectedSize - Size);
                ReadSegment();
                Hash.AppendData(Buffer, 0, Buffered);
                Size += Buffered;
                offset = 0;
            }
            int length = Math.Min(destination.Length, Buffered - offset);
            Buffer.AsSpan(offset, length).CopyTo(destination);
            offset += length;
            return length;
        }

        private void ReadSegment()
        {
            var compressed = CompressionBuffer;
            long codec = compressed is null ? 0 : rows.Integer(2);
            if (codec == 0)
            {
                rows.CopyBlob(1, Buffer, Buffered);
                return;
            }
            int size = rows.BlobSize(1);
            if (codec != 1 || size <= 0 || size >= Buffered)
                throw new InvalidDataException("Invalid compressed SQLite snapshot segment descriptor");
            rows.CopyBlob(1, compressed!, size);
            using var decoder = new BrotliDecoder();
            var status = decoder.Decompress(compressed!.AsSpan(0, size), Buffer.AsSpan(0, Buffered), out int consumed, out int decoded);
            if (status != OperationStatus.Done || consumed != size || decoded != Buffered)
                throw new InvalidDataException("Invalid compressed SQLite snapshot segment data");
        }
    }

    internal abstract class PayloadStream(bool compress) : Stream
    {
        protected readonly IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        protected readonly byte[] Buffer = ArrayPool<byte>.Shared.Rent(SegmentSize);
        protected readonly byte[]? CompressionBuffer = compress ? ArrayPool<byte>.Shared.Rent(SegmentSize) : null;
        protected int Buffered;
        protected long Size;
        private bool disposed;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                Hash.Dispose();
                ArrayPool<byte>.Shared.Return(Buffer, clearArray: true);
                if (CompressionBuffer is not null) ArrayPool<byte>.Shared.Return(CompressionBuffer, clearArray: true);
            }
            base.Dispose(disposing);
        }
    }
}
