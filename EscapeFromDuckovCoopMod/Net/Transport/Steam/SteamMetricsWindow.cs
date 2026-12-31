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
        var queueCount = 0;
        var queueGe20 = 0;
        var peakReliable = 0;
        var peakAppAge = 0d;
        double pingSum = 0, queueSum = 0, deltaSum = 0;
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

            var queueMs = s.NativeQueueMs;
            if (queueMs >= 0)
            {
                _queue[queueCount++] = queueMs;
                queueSum += queueMs;
                if (queueMs >= 20) queueGe20++;
            }
            peakReliable = Math.Max(peakReliable, s.PendingReliableBytes);
            peakAppAge = Math.Max(peakAppAge, s.AppQueueAgeMs);
        }

        if (samples == 0) return $"windowSec={WindowSeconds} samples=0";
        Array.Sort(_ping, 0, pingCount);
        Array.Sort(_queue, 0, queueCount);
        return $"windowSec={WindowSeconds} samples={samples} pingSamples={pingCount} " +
               $"pingAvgMs={Mean(pingSum, pingCount)} pingP95Ms={P95(_ping, pingCount)} " +
               $"pingMaxMs={Max(_ping, pingCount)} pingMeanAbsDeltaMs={Mean(deltaSum, deltaCount)} " +
               $"queueSamples={queueCount} queueAvgMs={Mean(queueSum, queueCount)} " +
               $"queueP95Ms={P95(_queue, queueCount)} queueMaxMs={Max(_queue, queueCount)} " +
               $"queueGe20ms={queueGe20} peakPendingReliableB={peakReliable} peakAppAgeMs={Ms(peakAppAge)}";
    }

    private static string Ms(double value) => value.ToString("F2", CultureInfo.InvariantCulture);
    private static string Mean(double sum, int count) => count == 0 ? "NA" : Ms(sum / count);
    private static string P95(double[] sorted, int count) =>
        count == 0 ? "NA" : Ms(sorted[(count * 95 - 1) / 100]);
    private static string Max(double[] sorted, int count) =>
        count == 0 ? "NA" : Ms(sorted[count - 1]);
}
