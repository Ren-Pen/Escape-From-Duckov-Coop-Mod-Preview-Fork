using System.Threading.Tasks;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace EscapeFromDuckovCoopMod;

public static partial class SharedHome
{
    // A guest sends reports, a host receives them. Each connection has just
    // one ordered slot. Every later reliable state RPC drains it first.
    private sealed class ReportWork : ISteamOrderedWork
    {
        private readonly SharedHomeRpc _message;
        private readonly Task<SharedLoadoutJob.Result> _job;
        private readonly long _started = Stopwatch.GetTimestamp();

        internal ReportWork(SharedHomeRpc message, Task<SharedLoadoutJob.Result> job)
        {
            _message = message;
            _job = job;
        }

        // Don't wait indefinitely for a busy thread pool.
        public bool Ready => _job.IsCompleted || Stopwatch.GetTimestamp() - _started >= Stopwatch.Frequency / 10;

        public void Complete(SteamPeer peer)
        {
            // Called exactly once on the game thread, never as a continuation.
            if (_message.Session != _session || !Active) return;
            var sending = _message.Revision == 0;
            if (sending)
            {
                if (!Guest || peer.Closed || !ReferenceEquals(peer, NetService.Instance.connectedPeer)) return;
            }
            else if (!NetService.Instance.IsServer || !SharedHomeCompatibility.Allows(peer)) return;

            try
            {
                // A dependent message or shutdown can force this slot before
                // the task finishes. Never block Unity on a worker. Send the
                // original bytes or revalidate locally, ignoring any late result.
                var finished = _job.Status == TaskStatus.RanToCompletion;
                peer.Traffic.LoadoutJob(Stopwatch.GetTimestamp() - _started, !finished);
                if (sending)
                    SendEncoded(peer, _message, finished ? _job.Result : default);
                else
                    ApplyDecoded(peer, finished ? _job.Result : SharedLoadoutJob.Run(_message.Data, _message.Revision));
            }
            catch (Exception ex)
            {
                RejectReport(peer, ex.GetType().Name);
            }
        }
    }

    private static void FinishReports(bool force)
    {
        var peers = NetService.Instance?.netManager?.ConnectedPeerList;
        if (peers == null) return;
        for (var i = 0; i < peers.Count; i++)
            if (peers[i] is SteamPeer peer && peer.PendingState != null && (force || peer.PendingState.Ready))
                peer.FlushState();
    }

    private static void SendReport(SteamPeer peer, SharedHomeRpc message, bool periodic)
    {
        peer.FlushState();
        if (peer.Closed) return;
        if (!SharedHomeCompatibility.CanPackLoadout(peer) ||
            !SharedLoadoutPacking.CanPack(message.Data.Length, SharedHomeCompatibility.SupportsLargeLoadouts(peer)))
        {
            SendEncoded(peer, message, default);
            return;
        }

        // Explicit saves and inventory handoffs keep their synchronous contract.
        if (periodic && !NetService.QuittingSharedGuest &&
            SharedLoadoutJob.TryStart(message.Data, 0) is { } job)
        {
            peer.QueueState(new ReportWork(message, job));
            return;
        }
        SendEncoded(peer, message, SharedLoadoutJob.Run(message.Data, 0));
    }

    private static void SendEncoded(SteamPeer peer, SharedHomeRpc message, SharedLoadoutJob.Result result)
    {
        var rawLength = message.Data.Length;
        if (result.Bytes != null)
        {
            peer.Traffic.LoadoutPack(result.Ticks);
            message.Revision = result.Revision;
            message.Data = result.Bytes;
        }
        peer.Traffic.Loadout(rawLength, message.Data.Length);
        SharedHomeTransfer.Send(message);
    }

    private static void ReceiveReport(SteamPeer peer, SharedHomeRpc message)
    {
        try
        {
            if (message.Revision == 0)
            {
                if (!SharedHomeLoadouts.TryApplyReport(peer, message.Data)) RejectReport(peer, "invalid profile");
                return;
            }
            if ((message.Revision == SharedLoadoutPacking.LargeRevision && !SharedHomeCompatibility.SupportsLargeLoadouts(peer)) ||
                !SharedLoadoutPacking.CanUnpack(message.Data, message.Revision, out _, out _))
            {
                RejectReport(peer, "invalid header or unnegotiated codec");
                return;
            }
            // CorpsePayload.Read and SharedHomeTransfer.Receive both supply
            // owned arrays, independent of the receive buffer rented by Steam.
            if (SharedLoadoutJob.TryStart(message.Data, message.Revision) is { } job)
                peer.QueueState(new ReportWork(message, job));
            else
                ApplyDecoded(peer, SharedLoadoutJob.Run(message.Data, message.Revision));
        }
        catch (Exception ex)
        {
            RejectReport(peer, ex.GetType().Name);
        }
    }

    private static void ApplyDecoded(SteamPeer peer, SharedLoadoutJob.Result result)
    {
        peer.Traffic.LoadoutUnpack(result.Ticks);
        if (result.Bytes == null || !SharedHomeLoadouts.TryApplyReport(peer, result.Bytes))
            RejectReport(peer, "invalid compressed data or profile");
    }

    private static void RejectReport(SteamPeer peer, string reason)
    {
        // Never let a subsequent storageTaken destroy escrow after a failed
        // report. Disconnect cleanup returns unacknowledged items to storage.
        if (!peer.Closed) peer.Disconnect();
        peer.Traffic.RejectedLoadout();
        CoopSessionLog.Write("SharedSave", $"Loadout failed peer={peer.Id} reason={reason}");
    }
}
