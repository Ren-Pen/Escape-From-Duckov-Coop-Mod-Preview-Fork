using System;
using System.Collections.Generic;
using System.Text;

namespace EscapeFromDuckovCoopMod
{
    public static class RPCScene
    {
        public static void HandleSceneVoteStart(RpcContext context, SceneVoteStartRpc message)
        {
            if (context.IsServer || context.Service == null || context.Sender == null ||
                context.Sender != context.Service.connectedPeer) return;

            var net = SceneNet.Instance;
            if (net == null) return;

            net.Client_OnSceneVoteStart(message);

            if (Spectator.Instance._spectatorActive)
                Spectator.Instance._spectatorEndOnVotePending = true;
        }

        public static void HandleSceneVoteRequest(RpcContext context, SceneVoteRequestRpc message)
        {
            // Map selection requires the dedicated teleporter request with an exact beacon index.
            if (!context.IsServer || message.LocationName == "OnPointerClick") return;

            if (Spectator.Instance._spectatorActive)
                Spectator.Instance._spectatorEndOnVotePending = true;

            var net = SceneNet.Instance;
            if (net == null) return;

            net.Host_BeginSceneVote_Simple(
                message.TargetSceneId,
                message.CurtainGuid,
                message.NotifyEvac,
                message.SaveToFile,
                message.UseLocation,
                message.LocationName);
        }

        public static void HandleSceneReadySet(RpcContext context, SceneReadySetRpc message)
        {
            var net = SceneNet.Instance;
            if (net == null || !net.sceneVoteActive || context.Service == null ||
                context.Sender?.ConnectionState != ConnectionState.Connected) return;

            if (context.IsServer)
            {
                // Legacy guests do not include a round number in ready updates.
                if (message.VoteId != 0 && message.VoteId != net.VoteId) return;
                net.Server_OnSceneReadySet(context.Sender, message.IsReady);
                return;
            }

            if (context.Sender != context.Service.connectedPeer || message.VoteId != net.VoteId) return;
            var pid = message.PlayerId ?? string.Empty;
            if (!net.sceneReady.ContainsKey(pid) && net.sceneParticipantIds.Contains(pid))
                net.sceneReady[pid] = false;

            if (net.sceneReady.ContainsKey(pid))
            {
                net.sceneReady[pid] = message.IsReady;
                Debug.Log($"[SCENE] READY_SET -> {pid} = {message.IsReady}");
            }
            else
            {
                Debug.LogWarning($"[SCENE] READY_SET for unknown pid '{pid}'. participants=[{string.Join(",", net.sceneParticipantIds)}]");
            }
        }

        public static void HandleSceneBeginLoad(RpcContext context, SceneBeginLoadRpc message)
        {
            if (context.IsServer) return;

            var net = SceneNet.Instance;
            if (net == null) return;

            net.Client_OnBeginSceneLoad(message);
        }

        public static void HandleSceneVoteCancel(RpcContext context, SceneVoteCancelRpc message)
        {
            var net = SceneNet.Instance;
            if (net == null || !net.sceneVoteActive || context.Service == null || !context.Service.networkStarted ||
                context.Sender?.ConnectionState != ConnectionState.Connected || message.VoteId != net.VoteId) return;

            // Map selection has its own token, cost rollback and commit barrier.
            if (net.sceneLocationName == "OnPointerClick" || TeleporterTravel.IsActive) return;

            if (context.IsServer)
            {
                if (message.VoteId == 0 || !net.sceneParticipantIds.Contains(context.Service.GetPlayerId(context.Sender))) return;
                net.CancelVote();
                return;
            }

            if (context.Sender == context.Service.connectedPeer) net.Client_OnVoteCancelled();
        }

        public static void HandleSpectatorForceEnd(RpcContext context, SpectatorForceEndRpc message)
        {
            if (context.IsServer) return;

            Spectator.Instance?.EndSpectatorAndShowClosure(true);
        }
    }
}
