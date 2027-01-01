using System;
using System.Globalization;

namespace EscapeFromDuckovCoopMod;

// Owned by a single peer. PollEvents and F10 both run on the game thread.
internal sealed class SteamMetricsWindow
{
    private const int WindowSeconds = 30;
    private const int Capacity = WindowSeconds * 10; // One scheduled sample per 100 ms.
    private readonly SteamNetworkMetrics[] _samples = new SteamNetworkMetrics[Capacity];
    private readonly double[] _ping = new double[Capacity];
    private readonly double[] _queue = new double[Capacity];
    private int _next;
    private int _count;

    internal void Add(in SteamNetworkMetrics sample)
    {
        if (!sample.IsValid) return;
        _samples[_next] = sample;
        _next = (_next + 1) % Capacity;
        if (_count < Capacity) _count++;
    }

    internal string Summary(double now)
    {
        var samples = 0;
        var pingCount = 0;
        var lanesActive = false;
        var peakReliable = 0;
        var peakAppAge = 0d;
        double pingSum = 0, deltaSum = 0;
        int previousPing = -1, deltaCount = 0;

        // Retain actual time semantics even when long frames interrupt polling.
        for (var i = 0; i < _count; i++)
        {
            ref readonly var s = ref _samples[(_next + Capacity - _count + i) % Capacity];
            if (s.SampleTime < now - WindowSeconds || s.SampleTime > now) continue;
            samples++;
            if (s.PingMs >= 0)
            {
                _ping[pingCount++] = s.PingMs;
                pingSum += s.PingMs;
                // Sampled Steam ping variation, not per-packet network jitter.
                if (previousPing >= 0)
                {
                    deltaSum += Math.Abs(s.PingMs - previousPing);
                    deltaCount++;
                }
            }
            previousPing = s.PingMs;

            lanesActive = s.LanesActive;
            peakReliable = Math.Max(peakReliable, s.PendingReliableBytes);
            peakAppAge = Math.Max(peakAppAge, s.AppQueueAgeMs);
        }

        if (samples == 0) return $"windowSec={WindowSeconds} samples=0";
        Array.Sort(_ping, 0, pingCount);
        // Use the latest mode. Do not mix pre-negotiation queue times into
        // lane statistics or discard the ping history when lanes activate.
        var queues = lanesActive
            ? "lanes=4 " + QueueStats(now, "combatQueue", SteamLanes.Combat) + " " +
              QueueStats(now, "motionQueue", SteamLanes.Motion) + " " +
              QueueStats(now, "eventsQueue", SteamLanes.Events) + " " +
              QueueStats(now, "stateQueue", SteamLanes.State)
            : QueueStats(now, "queue");
        return $"windowSec={WindowSeconds} samples={samples} pingSamples={pingCount} " +
               $"pingAvgMs={Mean(pingSum, pingCount)} pingP95Ms={P95(_ping, pingCount)} " +
               $"pingMaxMs={Max(_ping, pingCount)} pingMeanAbsDeltaMs={Mean(deltaSum, deltaCount)} " +
               $"{queues} peakPendingReliableB={peakReliable} peakAppAgeMs={Ms(peakAppAge)}";
    }

    // Reuse the same percentile buffer for every lane. Queue statistics
    // do not depend on sample order, so the ring can be read linearly.
    private string QueueStats(double now, string key, ushort? lane = null)
    {
        var count = 0;
        var ge20 = 0;
        var sum = 0d;
        for (var i = 0; i < _count; i++)
        {
            ref readonly var s = ref _samples[i];
            if (s.SampleTime < now - WindowSeconds || s.SampleTime > now || s.LanesActive != lane.HasValue)
                continue;
            var ms = lane.HasValue ? s.LaneQueueMs(lane.Value) : s.NativeQueueMs;
            if (ms < 0) continue;
            _queue[count++] = ms;
            sum += ms;
            if (ms >= 20) ge20++;
        }
        Array.Sort(_queue, 0, count);
        return $"{key}Samples={count} {key}AvgMs={Mean(sum, count)} " +
               $"{key}P95Ms={P95(_queue, count)} {key}MaxMs={Max(_queue, count)} {key}Ge20ms={ge20}";
    }

    private static string Ms(double value) => value.ToString("F2", CultureInfo.InvariantCulture);
    private static string Mean(double sum, int count) => count == 0 ? "NA" : Ms(sum / count);
    private static string P95(double[] sorted, int count) =>
        count == 0 ? "NA" : Ms(sorted[(count * 95 - 1) / 100]);
    private static string Max(double[] sorted, int count) =>
        count == 0 ? "NA" : Ms(sorted[count - 1]);
}
