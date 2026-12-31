using System.Reflection;

namespace EscapeFromDuckovCoopMod;

// CS Like Kill Feed 1.1 treats every RemoteReplicaTag as a remote player.
// Our AI replicas carry that tag too, in addition to RemoteAIReplicaTag.
internal static class KillFeedCompatibility
{
    private const string Owner = "DETF_COOP.CSLikeKillFeed";
    private static Harmony _patcher;
    private static bool _attempted;
    private static bool _loggedReplica;

    internal static void TryInstall()
    {
        if (_attempted) return;
        try
        {
            var plugin = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "CSLikeKillFeed");
            if (plugin == null) return; // It can load after the co-op mod.
            _attempted = true;
            var names = plugin.GetType("CSLikeKillFeed.CoopPlayerNames");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var isPlayer = names?.GetMethod("IsRemotePlayer", flags, null, new[] { typeof(CharacterMainControl) }, null);
            var displayName = names?.GetMethod("GetDisplayName", flags, null, new[] { typeof(CharacterMainControl), typeof(Health) }, null);
            if (isPlayer?.ReturnType != typeof(bool) || displayName?.ReturnType != typeof(string))
            {
                CoopSessionLog.Write("Compatibility", "CSLikeKillFeed unsupported player-name API, skipped");
                return;
            }

            _patcher = new Harmony(Owner);
            _patcher.Patch(isPlayer, prefix: new HarmonyMethod(typeof(KillFeedCompatibility), nameof(BeforeIsRemotePlayer)));
            _patcher.Patch(displayName, prefix: new HarmonyMethod(typeof(KillFeedCompatibility), nameof(BeforeGetDisplayName)));
            CoopSessionLog.Write("Compatibility", "CSLikeKillFeed AI replica detection installed");
        }
        catch (Exception error)
        {
            Uninstall();
            _attempted = true;
            CoopSessionLog.Write("Compatibility", $"CSLikeKillFeed skipped: {error.Message}");
        }
    }

    internal static void Uninstall()
    {
        try { _patcher?.UnpatchAll(Owner); }
        catch (Exception error) { CoopSessionLog.Write("Compatibility", $"CSLikeKillFeed cleanup failed: {error.Message}"); }
        _patcher = null;
        _attempted = _loggedReplica = false;
    }

    private static bool IsAi(CharacterMainControl character) =>
        character && character.GetComponentInParent<RemoteAIReplicaTag>(true);

    private static bool BeforeIsRemotePlayer(CharacterMainControl __0, ref bool __result)
    {
        if (!IsAi(__0)) return true;
        __result = false;
        return false;
    }

    private static bool BeforeGetDisplayName(CharacterMainControl __0, ref string __result)
    {
        if (!IsAi(__0)) return true;
        // Null tells KillFeedController.GetCharacterName to use the NPC preset.
        // Keep the local notice even if the host has no kill-feed relay.
        __result = null;
        if (!_loggedReplica)
        {
            _loggedReplica = true;
            CoopSessionLog.Write("Compatibility", "CSLikeKillFeed using NPC name for AI replica");
        }
        return false;
    }
}
