using System.Security.Cryptography;

namespace WorkerKit.Sql.Queues;

/// <summary>
/// Thread-safe monotonic UUID version 7 generator for SQL queue item ids.
/// Sequential ids stay strictly increasing when two values share a millisecond,
/// so claim order by <c>(available_at, id)</c> matches enqueue order.
/// </summary>
internal static class SqlQueueUuid
{
    private const int SequenceMask = 0x0FFF;
    private static readonly object Gate = new();
    private static long _lastUnixMs;
    private static int _sequence;
    private static readonly byte[] Entropy = new byte[8];

    /// <summary>Creates the next queue id as 32 lowercase hex characters.</summary>
    /// <returns>A monotonic UUID version 7 in <c>N</c> format.</returns>
    public static string NewId() => CreateVersion7().ToString("n");

    /// <summary>Creates the next monotonic UUID version 7.</summary>
    /// <returns>The generated identifier.</returns>
    public static Guid CreateVersion7()
    {
        lock (Gate)
        {
            var unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (unixMs > _lastUnixMs)
            {
                _lastUnixMs = unixMs;
                _sequence = 0;
                FillEntropy();
            }
            else
            {
                // Same millisecond, or the clock moved backwards: keep the last
                // timestamp and bump the 12-bit sequence so the id still increases.
                _sequence++;
                if (_sequence > SequenceMask)
                {
                    _lastUnixMs++;
                    _sequence = 0;
                    FillEntropy();
                }
            }

            Span<byte> bytes = stackalloc byte[16];
            bytes[0] = (byte)(_lastUnixMs >> 40);
            bytes[1] = (byte)(_lastUnixMs >> 32);
            bytes[2] = (byte)(_lastUnixMs >> 24);
            bytes[3] = (byte)(_lastUnixMs >> 16);
            bytes[4] = (byte)(_lastUnixMs >> 8);
            bytes[5] = (byte)_lastUnixMs;
            bytes[6] = (byte)(0x70 | ((_sequence >> 8) & 0x0F));
            bytes[7] = (byte)_sequence;
            bytes[8] = (byte)(0x80 | (Entropy[0] & 0x3F));
            Entropy.AsSpan(1).CopyTo(bytes[9..]);
            return new Guid(bytes, bigEndian: true);
        }
    }

    private static void FillEntropy()
    {
        RandomNumberGenerator.Fill(Entropy);
    }
}
