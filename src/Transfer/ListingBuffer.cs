using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Transfer;

public sealed partial class TransferJob
{
    // Normal workloads and the first entries always flow straight through.
    // When enumeration is far ahead of I/O, pack only relative child records.
    // This extends look-ahead for large jobs without a second scan, unbounded
    // allocations or a disk file containing the user's paths.
    private const int PackingThreshold = 1024;
    private const long PackedBudget = 32L * 1024 * 1024;
    private long packedBytes;
    internal long PackedEntries { get; private set; }

    private sealed class ListingBuffer(TransferJob owner, bool copyMove)
    {
        private const int RowsPerBlock = 1024;
        private readonly List<Work> pending = [];

        public void Add(Work row)
        {
            if (row.Error != null || !owner.firstDispatched || owner.queue.Count < PackingThreshold ||
                Interlocked.Read(ref owner.packedBytes) >= PackedBudget)
            {
                Flush();
                owner.Enqueue(row, copyMove);
                return;
            }
            if (row.Step != Step.Leave) owner.meter.Found(row.Size, copyMove);
            pending.Add(row);
            if (pending.Count == RowsPerBlock) Flush();
        }

        public void Flush()
        {
            if (pending.Count == 0) return;
            if (pending.Count < 32)
            {
                foreach (var row in pending) owner.queue.Add(row, owner.stop.Token);
            }
            else
            {
                byte[] data = Pack(pending);
                owner.PackedEntries += pending.Count;
                Interlocked.Add(ref owner.packedBytes, data.Length);
                owner.queue.Add(new Work(Step.Block, Empty, Packed: data), owner.stop.Token);
            }
            pending.Clear();
        }
    }

    private static readonly Entry Empty = new("", null);

    private static byte[] Pack(List<Work> rows)
    {
        using var output = new MemoryStream();
        using (var encoder = new DeflateStream(output, CompressionLevel.Fastest, true))
        using (var writer = new BinaryWriter(encoder))
        {
            writer.Write(rows.Count);
            foreach (var row in rows)
            {
                writer.Write((byte)row.Step);
                if (row.Step == Step.Leave) continue;
                string name = row.Entry.Source;
                writer.Write(checked((ushort)name.Length));
                writer.Write(MemoryMarshal.AsBytes(name.AsSpan()));
                if (row.Step == Step.Item) writer.Write(row.Size);
            }
        }
        return output.ToArray();
    }

    private void ConsumeBlock(byte[] data)
    {
        using var input = new MemoryStream(data, false);
        using var decoder = new DeflateStream(input, CompressionMode.Decompress);
        using var reader = new BinaryReader(decoder);
        int count = reader.ReadInt32();
        Span<byte> bytes = stackalloc byte[510];
        for (int i = 0; i < count; i++)
        {
            Checkpoint();
            Step step = (Step)reader.ReadByte();
            if (step == Step.Leave) { Leave(null); continue; }
            if (step is not (Step.Item or Step.Enter)) throw new InvalidDataException("一覧を読み取れません。");
            int length = reader.ReadUInt16() * 2;
            decoder.ReadExactly(bytes[..length]);
            var name = new string(MemoryMarshal.Cast<byte, char>(bytes[..length]));
            Paths.ValidateName(name);
            long size = step == Step.Item ? reader.ReadInt64() : 0;
            Process(new Work(step, new Entry(name, null, IsDirectory: step == Step.Enter), size));
        }
        Interlocked.Add(ref packedBytes, -data.Length);
    }
}
