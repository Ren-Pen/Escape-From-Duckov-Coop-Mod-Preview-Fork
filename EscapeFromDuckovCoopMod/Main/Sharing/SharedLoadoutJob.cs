using System.Threading;
using System.Threading.Tasks;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace EscapeFromDuckovCoopMod;

// Pure byte operations only. No references to Steam peers, Unity or saved
// objects are captured by a worker. Revision zero means encode, otherwise decode.
internal static class SharedLoadoutJob
{
    // Also counts workers detached by an urgent flush or a closed session.
    private const int MaxOutstanding = 16;
    private static int _outstanding;

    internal readonly struct Result
    {
        internal readonly byte[] Bytes;
        internal readonly long Revision, Ticks;

        internal Result(byte[] bytes, long revision, long ticks)
        {
            Bytes = bytes;
            Revision = revision;
            Ticks = ticks;
        }
    }

    internal static Result Run(byte[] input, long revision)
    {
        var started = Stopwatch.GetTimestamp();
        byte[] output;
        if (revision == 0)
        {
            // Eligibility (including the negotiated size limit) is checked
            // before enqueue. Failure or expansion always retains the input.
            if (!SharedLoadoutPacking.TryPack(input, true, out output, out revision))
                output = input;
        }
        else if (!SharedLoadoutPacking.TryUnpack(input, revision, out output))
            output = null;
        return new Result(output, revision, Stopwatch.GetTimestamp() - started);
    }

    internal static Task<Result> TryStart(byte[] input, long revision)
    {
        if (Interlocked.Increment(ref _outstanding) > MaxOutstanding)
        {
            Interlocked.Decrement(ref _outstanding);
            return null;
        }
        try
        {
            return Task.Run(() =>
            {
                try { return Run(input, revision); }
                finally { Interlocked.Decrement(ref _outstanding); }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Interlocked.Decrement(ref _outstanding);
            return null;
        }
    }
}
