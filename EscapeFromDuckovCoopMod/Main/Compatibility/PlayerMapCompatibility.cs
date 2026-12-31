using System.Reflection;

namespace EscapeFromDuckovCoopMod;

// BossLiveMap's friendly circles are independent objects. The game and co-op
// already attach player icons to the character transforms. Exclude actors with
// those roles and the follower, never a friend identified just by proximity.
internal static class PlayerMapCompatibility
{
    private const string Owner = "DETF_COOP.PlayerMap";
    private static Harmony _patcher;
    private static bool _attempted;
    private static int _reported;
    private enum Role { Other = 0, Self = 1, Teammate = 2, Pet = 4, PetReplica = 8 }

    internal static void TryInstall(Assembly plugin)
    {
        if (_attempted) return;
        _attempted = true;
        try
        {
            _patcher = new Harmony(Owner);
            var classic = Patch(plugin, "BossLiveMapMod.Layers.BaseMapLayer", "CreateMarker");
            var modern = Patch(plugin, "BossLiveMapMod.V2.Roster", "Consider");
            CoopSessionLog.Write("PlayerMap", $"Player marker filter classic={classic} modern={modern}");
        }
        catch (Exception error)
        {
            CoopSessionLog.Write("PlayerMap", $"Optional marker filter unavailable: {error.Message}");
        }
    }

    private static bool Patch(Assembly plugin, string type, string method)
    {
        var original = plugin.GetType(type)?.GetMethod(method,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, new[] { typeof(CharacterMainControl) }, null);
        if (original?.ReturnType != typeof(void)) return false;
        _patcher.Patch(original, prefix: new HarmonyMethod(typeof(PlayerMapCompatibility), nameof(BeforeTrack)));
        return true;
    }

    private static Role Identify(CharacterMainControl actor)
    {
        if (actor == CharacterMainControl.Main) return Role.Self;
        var level = LevelManager.Instance;
        var pet = level ? level.PetCharacter : null;
        if (actor == pet) return Role.Pet;
        if (actor.TryGetComponent<RemoteAIReplicaTag>(out _))
        {
            // A synced AI can carry both tags. Match only the actual pet preset.
            return pet && pet.characterPreset && actor.characterPreset == pet.characterPreset &&
                actor.Team == pet.Team ? Role.PetReplica : Role.Other;
        }
        return actor.TryGetComponent<RemoteReplicaTag>(out _) ? Role.Teammate : Role.Other;
    }

    private static bool BeforeTrack(CharacterMainControl __0)
    {
        if (!__0 || NetService.Instance?.networkStarted != true) return true;
        var role = Identify(__0);
        if (role == Role.Other) return true;
        if ((_reported & (int)role) == 0)
        {
            _reported |= (int)role;
            CoopSessionLog.Write("PlayerMap", $"Skipped extra map marker for {role}");
        }
        return false;
    }

    internal static void Uninstall()
    {
        try { _patcher?.UnpatchAll(Owner); }
        catch (Exception error) { CoopSessionLog.Write("PlayerMap", $"Marker cleanup failed: {error.Message}"); }
        _patcher = null;
        _attempted = false;
        _reported = 0;
    }
}
