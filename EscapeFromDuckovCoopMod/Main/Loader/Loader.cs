// Escape-From-Duckov-Coop-Mod-Preview
// Copyright (C) 2025  Mr.sans and InitLoader's team
//
// This program is not a free software.
// It's distributed under a license based on AGPL-3.0,
// with strict additional restrictions:
//  YOU MUST NOT use this software for commercial purposes.
//  YOU MUST NOT use this software to run a headless game server.
//  YOU MUST include a conspicuous notice of attribution to
//  Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview as the original author.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.

using Duckov.Modding;

namespace EscapeFromDuckovCoopMod;

public class ModBehaviour : Duckov.Modding.ModBehaviour
{
    public Harmony Harmony;
    private float _nextCompatibilityCheck;

    protected override void OnAfterSetup()
    {
        base.OnAfterSetup();
        ModUpdater.Initialize(info);
    }

    private void Update()
    {
        ModUpdater.Tick();
        // Workshop assemblies can finish loading after the co-op mod.
        if (Time.unscaledTime >= _nextCompatibilityCheck)
        {
            _nextCompatibilityCheck = Time.unscaledTime + 5f;
            if (ModManager.IsModActive(new ModInfo { name = "CSLikeKillFeed" }, out var feed) &&
                feed && feed.isActiveAndEnabled)
                KillFeedCompatibility.TryInstall();
            if (ModManager.IsModActive(new ModInfo { name = "BossLiveMapMod" }, out var map) &&
                map && map.isActiveAndEnabled)
                PlayerMapCompatibility.TryInstall(map.GetType().Assembly);
            if (ModManager.IsModActive(new ModInfo { name = "DuckovCustomMap" }, out var customMap) &&
                customMap && customMap.isActiveAndEnabled)
                CustomMapCompatibility.TryInstall(customMap.GetType().Assembly);
            if (ModManager.IsModActive(new ModInfo { name = "BetterFire" }, out var betterFire) &&
                betterFire && betterFire.isActiveAndEnabled)
                BetterFireCompatibility.TryInstall(betterFire.GetType().Assembly);
            else BetterFireCompatibility.Uninstall();
        }
        EnemyMapSync.Tick();
        CustomMapCompatibility.Tick();
    }

    private void LateUpdate()
    {
        SleepSync.LateUpdate();
        SquadPings.Tick();
    }

    private void OnDisable()
    {
        ModUpdater.Stop();
        SleepSync.Reset();
        SquadPings.Reset();
        KillFeedCompatibility.Uninstall();
        PlayerMapCompatibility.Uninstall();
        CustomMapCompatibility.Uninstall();
        BetterFireCompatibility.Uninstall();
        EnemyMapSync.Reset();
    }

    public void OnEnable()
    {
        Harmony = new Harmony("DETF_COOP");
        Harmony.PatchAll();

        var go = new GameObject("COOP_MOD_1");
        DontDestroyOnLoad(go);

        go.AddComponent<NetService>();
        COOPManager.InitManager();
        go.AddComponent<ModBehaviourF>();
        Loader();
        CoopLogSystem.WriteNetworkDiagnostic($"[COOP] Loaded from {typeof(ModBehaviour).Assembly.Location} | UI build: single-overlay-white-theme");
    }

    public void Loader()
    {
        CoopLocalization.Initialize();

        var go = new GameObject("COOP_MOD_");
        DontDestroyOnLoad(go);

        go.AddComponent<SteamP2PLoader>();
        go.AddComponent<Send_ClientStatus>();
        go.AddComponent<HealthM>();
        go.AddComponent<LocalPlayerManager>();
        go.AddComponent<SendLocalPlayerStatus>();
        go.AddComponent<SendLocalVehicleStatus>();
        go.AddComponent<Spectator>();
        go.AddComponent<DeadLootBox>();
        go.AddComponent<LootManager>();
        go.AddComponent<SceneNet>();
        go.AddComponent<MModUI>();
        go.AddComponent<VehicleControlHud>();
        go.AddComponent<CoopAISettings>();
        go.AddComponent<AISyncSettingsUI>();
        go.AddComponent<FocusClickGuardRunner>();
        go.AddComponent<CoopLootSettings>();
        go.AddComponent<WaitingSynchronizationUI>();
        go.AddComponent<VersionOverlayTMP>();
        CoopTool.Init();

        DeferredInit();
    }

    private void DeferredInit()
    {
        SafeInit<SteamP2PLoader>(s => s.Init());
        SafeInit<SceneNet>(sn => sn.Init());
        SafeInit<LootManager>(lm => lm.Init());
        SafeInit<LocalPlayerManager>(lpm => lpm.Init());
        SafeInit<HealthM>(hm => hm.Init());
        SafeInit<SendLocalPlayerStatus>(s => s.Init());
        SafeInit<SendLocalVehicleStatus>(s => s.Init());
        SafeInit<Spectator>(s => s.Init());
        SafeInit<MModUI>(ui => ui.Init());
        SafeInit<CoopLootSettings>(s => s.Init());
        SafeInit<CoopAISettings>(s => s.Init());
        SafeInit<AISyncSettingsUI>(ui => ui.Init());
        SafeInit<Send_ClientStatus>(s => s.Init());
        SafeInit<DeadLootBox>(s => s.Init());
        
    }

    private void SafeInit<T>(Action<T> init) where T : Component
    {
        var c = FindObjectOfType<T>();
        if (c == null) return;
        try
        {
            init(c);
        }
        catch
        {
        }
    }






}
