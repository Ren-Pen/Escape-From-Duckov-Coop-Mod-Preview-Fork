using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace EscapeFromDuckovCoopMod;

// Beyond the Bunker (DuckovCustomMap 3.2.1) has its own spawn paths outside
// CharacterSpawnerRoot. Only patch those paths, never the game's shared factory.
internal static partial class CustomMapCompatibility
{
    private const string Owner = "DETF_COOP.DuckovCustomMap";
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public |
        BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static Assembly _map;
    private static Harmony _patcher;
    private static int _blocked;

    private static Type MapType(string name) => _map.GetType("DuckovCustomMap." + name, true);
    private static MethodInfo Method(string type, string name) =>
        MapType(type).GetMethod(name, Declared) ?? throw new MissingMethodException(type, name);

    private static void Prefix(MethodInfo method, string hook) =>
        _patcher.Patch(method, prefix: new HarmonyMethod(typeof(CustomMapCompatibility), hook));

    internal static void TryInstall(Assembly map)
    {
        if (_map == map || map?.GetType("DuckovCustomMap.ModBehaviour") == null) return;
        if (_map != null) Uninstall();
        _map = map;
        _patcher = new Harmony(Owner);
        var installed = 0;
        var attempted = 0;
        void Install(string feature, Action apply)
        {
            attempted++;
            try { apply(); installed++; }
            catch (Exception ex)
            {
                CoopSessionLog.Write("Compatibility", $"DuckovCustomMap {feature} skipped: {ex.GetBaseException().Message}");
            }
        }

        // Stop before scheduling camp creation, reinforcement patrols and boss adds.
        // Leave Attach, preset registration, map props and event timers intact.
        foreach (var (type, method) in new[]
        {
            ("HollowRobbers", "SetOut"), ("AshReinforcements", "Spawn"),
            ("BellKeeper", "Spawn"), ("CaptainMallard", "Spawn"), ("Heimduck", "Spawn"),
            ("Otto", "Spawn"), ("Quackarantine", "Spawn"), ("Sylvaquack", "Spawn"),
            ("HollowPortal", "SendWave"),
            // The bell also drops a random gift. ItemDropPatch already distributes
            // the host's drop, so replay only the bell effects on clients.
            ("HollowBell", "LeaveGift")
        })
        {
            Install(type, () =>
            {
                var target = Method(type, method);
                if (target.ReturnType != typeof(UniTaskVoid) && target.ReturnType != typeof(void))
                    throw new InvalidOperationException("Unexpected spawn signature");
                Prefix(target, nameof(AllowSpawn));
            });
        }
        Install("altar summon", () =>
        {
            var summon = Method("HollowAltarBell", "Summon");
            if (summon.ReturnType != typeof(UniTask<string>)) throw new InvalidOperationException("Unexpected summon signature");
            Prefix(summon, nameof(BeforeSummon));
        });
        Install("lab", () =>
        {
            _spawnSubjects = Method("UndergroundArea", "SpawnTestSubjects");
            if (_spawnSubjects.ReturnType != typeof(int)) throw new InvalidOperationException("Unexpected lab signature");
            Prefix(_spawnSubjects, nameof(BeforeLab));
        });
        Install("WinterBosses", () => PatchPreparedSpawn("WinterBosses", "Make"));
        Install("UniMateTrial", () => PatchPreparedSpawn("UniMateTrial", "SpawnOne"));
        Install("interactions", BindInteractions);
        CoopSessionLog.Write("Compatibility", $"DuckovCustomMap installed {installed}/{attempted} features");
    }

    internal static void Uninstall()
    {
        try { _patcher?.UnpatchAll(Owner); }
        catch (Exception ex) { CoopSessionLog.Write("Compatibility", $"DuckovCustomMap cleanup: {ex.Message}"); }
        _map = null;
        _patcher = null;
        _eventsReady = false;
        _releasedLab = null;
        ResetRaid();
    }

    private static bool IsGuest => NetService.Instance is { networkStarted: true, IsServer: false };

    private static bool AllowSpawn(MethodBase __originalMethod)
    {
        if (!IsGuest) return true;
        if (++_blocked <= 5)
            CoopSessionLog.Write("AI", $"DuckovCustomMap host-only: {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}");
        return false;
    }

    private static bool BeforeSummon(ref UniTask<string> __result)
    {
        if (!IsGuest) return true;
        __result = UniTask.FromResult("summon handled by host");
        return false;
    }

    // These two factories prepare the models and boss presets inside the async
    // body. Both check for a null result. Keep the preparation on every machine.
    private static void PatchPreparedSpawn(string type, string name)
    {
        var state = Method(type, name).GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
        var move = state?.GetMethod("MoveNext", Declared) ?? throw new MissingMethodException(type, "MoveNext");
        _patcher.Patch(move, transpiler: new HarmonyMethod(typeof(CustomMapCompatibility), nameof(ReplaceCreation)));
    }

    private static IEnumerable<CodeInstruction> ReplaceCreation(IEnumerable<CodeInstruction> instructions)
    {
        var game = AccessTools.Method(typeof(CharacterRandomPreset), nameof(CharacterRandomPreset.CreateCharacterAsync),
            new[] { typeof(Vector3), typeof(Vector3), typeof(int), typeof(CharacterSpawnerGroup), typeof(bool) });
        var code = instructions.ToList();
        var call = game == null ? null : code.SingleOrDefault(i => i.Calls(game));
        if (call == null || game.ReturnType != typeof(UniTask<CharacterMainControl>))
            throw new InvalidOperationException("Expected a single preset creation");
        call.opcode = OpCodes.Call;
        call.operand = AccessTools.Method(typeof(CustomMapCompatibility), nameof(CreatePrepared));
        return code;
    }

    private static UniTask<CharacterMainControl> CreatePrepared(CharacterRandomPreset preset, Vector3 position,
        Vector3 direction, int scene, CharacterSpawnerGroup group, bool leader) =>
        IsGuest ? UniTask.FromResult<CharacterMainControl>(null)
                : preset.CreateCharacterAsync(position, direction, scene, group, leader);
}
