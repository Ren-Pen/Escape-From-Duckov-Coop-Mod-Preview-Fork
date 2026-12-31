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

using System;
using UnityEngine;

namespace EscapeFromDuckovCoopMod;

/// <summary>
/// 联机 AI 参数调整的集中入口，提供默认值以及运行时修改入口。
/// </summary>
public sealed class CoopAISettings : MonoBehaviour
{
    public static CoopAISettings Instance;

    public AISyncTuningSettings Settings { get; private set; } = AISyncTuningSettings.Default();
    public CoopGeneralSettings GeneralSettings { get; private set; } = CoopGeneralSettings.Default();

    public void Init()
    {
        Instance = this;
        AISyncSettingsPersistence.LoadAndApply(this, CoopLootSettings.Instance);
    }

    public static AISyncTuningSettings Active => Instance?.Settings ?? AISyncTuningSettings.Default();
    public static CoopGeneralSettings ActiveGeneral => Instance?.GeneralSettings ?? CoopGeneralSettings.Default();

    public void Apply(AISyncTuningSettings next)
    {
        Settings = next.CloneWithBounds();
        COOPManager.AI?.OnSettingsChanged();
    }

    public void ApplyGeneral(CoopGeneralSettings next)
    {
        var previousTheme = GeneralSettings.UiThemeMode;
        GeneralSettings = next.CloneWithBounds();

        var net = NetService.Instance;
        if (net != null)
        {
            net.broadcastInterval = GeneralSettings.BroadcastInterval;
            net.syncInterval = GeneralSettings.SyncInterval;
        }

        COOPManager.FriendlyFire?.OnGeneralSettingsApplied(GeneralSettings);
        SharedHome.OnSettingsApplied();

        if (previousTheme != GeneralSettings.UiThemeMode && MModUITheme.SetThemeMode(GeneralSettings.UiThemeMode))
        {
            MModUI.Instance?.RefreshTheme();
        }
        else
        {
            MModUITheme.SetThemeMode(GeneralSettings.UiThemeMode);
        }
    }
}

[Serializable]
public sealed class CoopGeneralSettings
{
    public float BroadcastInterval = 5f;
    public float SyncInterval = 0.015f;
    public float ProjectileSyncMaxDistance = 120f;
    public bool TeleporterSpawnTogether = false;
    public bool FriendlyFirePlayers = false;
    public bool PrivateSharedHome = false;
    public bool FocusClickGuardEnabled = true;
    public bool HideGuestsInBunker = false;
    public bool AllowHomeVisits = false;
    public bool StackSafetyCheckEnabled = true;
    public UIThemeMode UiThemeMode = MModUITheme.DefaultMode;
    public NetworkFields NetworkOverlay = NetworkFields.Default;

    // Per-player display preferences. Keep field defaults for older JSON files.
    internal const float MinSquadHudScale = 0.8f, MaxSquadHudScale = 1.2f;
    internal const float MinChatBackgroundOpacity = 0f, MaxChatBackgroundOpacity = 1f;
    internal const float MinChatPreviewSeconds = 1f, MaxChatPreviewSeconds = 15f;
    internal const float MinPingSeconds = 3f, MaxPingSeconds = 30f;
    private const float DefaultPingSeconds = 15f, DefaultDangerPingSeconds = 8f;
    private const float DefaultSquadHudScale = 1f;
    private const float DefaultChatBackgroundOpacity = 0.70f;
    private const float DefaultChatPreviewSeconds = 3f;

    public bool ShowSquadHud = true;
    public bool ShowSquadDistance = true;
    public bool ShowSquadHealthNumbers = true;
    public bool GreenPlayerHealthBars = true;
    public float SquadHudScale = DefaultSquadHudScale;
    public bool ShowChatPreview = true;
    public bool ShowChatTimestamps = true;
    public bool ShowPingsInChat = true;
    public float ChatBackgroundOpacity = DefaultChatBackgroundOpacity;
    public float ChatPreviewSeconds = DefaultChatPreviewSeconds;
    public bool EnablePings = true;
    public bool PingSound = true;
    public float PingSeconds = DefaultPingSeconds;
    public float DangerPingSeconds = DefaultDangerPingSeconds;
    public KeyCode PingKey = KeyCode.Mouse2;
    public KeyCode PingReplyKey = KeyCode.Z;

    public CoopGeneralSettings Clone() => (CoopGeneralSettings)MemberwiseClone();

    public CoopGeneralSettings CloneWithBounds()
    {
        var clone = Clone();
        clone.BroadcastInterval = Mathf.Clamp(clone.BroadcastInterval, 1f, 30f);
        clone.SyncInterval = Mathf.Clamp(clone.SyncInterval, 0.01f, 0.1f);
        clone.ProjectileSyncMaxDistance = Mathf.Clamp(
            clone.ProjectileSyncMaxDistance <= 0f ? 120f : clone.ProjectileSyncMaxDistance,
            0f,
            500f);
        clone.TeleporterSpawnTogether = TeleporterSpawnTogether;
        clone.FriendlyFirePlayers = FriendlyFirePlayers;
        clone.FocusClickGuardEnabled = FocusClickGuardEnabled;
        clone.HideGuestsInBunker = HideGuestsInBunker;
        clone.AllowHomeVisits = AllowHomeVisits;
        clone.UiThemeMode = MModUITheme.NormalizeMode(clone.UiThemeMode);
        clone.SquadHudScale = ClampHudValue(SquadHudScale, MinSquadHudScale, MaxSquadHudScale, DefaultSquadHudScale);
        clone.ChatBackgroundOpacity = ClampHudValue(ChatBackgroundOpacity, MinChatBackgroundOpacity, MaxChatBackgroundOpacity, DefaultChatBackgroundOpacity);
        clone.ChatPreviewSeconds = ClampHudValue(ChatPreviewSeconds, MinChatPreviewSeconds, MaxChatPreviewSeconds, DefaultChatPreviewSeconds);
        clone.PingSeconds = ClampHudValue(PingSeconds, MinPingSeconds, MaxPingSeconds, DefaultPingSeconds);
        clone.DangerPingSeconds = ClampHudValue(DangerPingSeconds, MinPingSeconds, MaxPingSeconds, DefaultDangerPingSeconds);
        clone.PingKey = PingSettings.NormalizeKey(PingKey);
        // Older profiles can already use Z as the main ping binding.
        clone.PingReplyKey = PingSettings.NormalizeReply(PingReplyKey, clone.PingKey);
        return clone;
    }

    private static float ClampHudValue(float value, float min, float max, float fallback) =>
        float.IsNaN(value) || float.IsInfinity(value) ? fallback : Mathf.Clamp(value, min, max);

    public static CoopGeneralSettings Default() => new();
}

[Serializable]
public sealed class AISyncTuningSettings
{
    internal const int MinSnapshotChunkSize = 1;
    internal const int MaxSnapshotChunkSize = 4;
    internal const float MinSnapshotInterval = 30f;
    internal const float MaxSnapshotInterval = 60f;
    internal const int MinClientEntryChecks = 16;
    internal const int MaxClientEntryChecks = 64;

    public float ActivationRadius = 260f;
    public float DeactivationRadius = 280f;
    public float ActivationRetryInterval = 0.75f;
    public bool LowBandwidthMode = false;
    public float StateBroadcastInterval = 0.1f;
    public float IdleStateRecordInterval = 0.5f;
    public float HealthBroadcastInterval = 0.075f;
    public float MinPositionDelta = 0.25f;
    public float MinRotationDelta = 2f;
    public float VelocityLerp = 12f;
    public float SnapshotRefreshInterval = MinSnapshotInterval;
    public float SnapshotRequestTimeout = 3f;
    public float SnapshotRecoveryCooldown = 2.5f;
    public int SnapshotChunkSize = MaxSnapshotChunkSize;
    public int MaxStoredBuffs = 32;
    public int MaxSnapshotAppliesPerFrame = 12;
    public int MaxStateUpdatesPerFrame = 24;
    public int MaxClientEntryChecksPerFrame = MaxClientEntryChecks;
    public int MaxPendingSnapshotQueue = 2048;
    public int MaxPendingStateQueue = 1024;
    public int SnapshotDropResyncThreshold = 48;
    public int StateDropResyncThreshold = 96;
    public float ServerControllerRescanInterval = 10f;
    public float ServerSnapshotBroadcastInterval = MinSnapshotInterval;
    public float ServerSnapshotRetryInterval = 3f;

    public AISyncTuningSettings Clone() => (AISyncTuningSettings)MemberwiseClone();

    public AISyncTuningSettings CloneWithBounds()
    {
        var clone = Clone();
        clone.ActivationRadius = Mathf.Clamp(clone.ActivationRadius, 10f, 400f);
        clone.DeactivationRadius = Mathf.Clamp(clone.DeactivationRadius, clone.ActivationRadius + 1f, 450f);
        clone.ActivationRetryInterval = Mathf.Clamp(clone.ActivationRetryInterval, 0.1f, 5f);
        clone.StateBroadcastInterval = Mathf.Clamp(clone.StateBroadcastInterval, 0.02f, 1f);
        clone.IdleStateRecordInterval = Mathf.Clamp(clone.IdleStateRecordInterval, 0.05f, 2f);
        clone.HealthBroadcastInterval = Mathf.Clamp(clone.HealthBroadcastInterval, 0.02f, 1f);
        clone.MinPositionDelta = Mathf.Clamp(clone.MinPositionDelta, 0.05f, 5f);
        clone.MinRotationDelta = Mathf.Clamp(clone.MinRotationDelta, 0.5f, 30f);
        clone.VelocityLerp = Mathf.Clamp(clone.VelocityLerp, 1f, 30f);
        clone.SnapshotRefreshInterval = Mathf.Clamp(clone.SnapshotRefreshInterval, MinSnapshotInterval, MaxSnapshotInterval);
        clone.SnapshotRequestTimeout = Mathf.Clamp(clone.SnapshotRequestTimeout, 0.5f, 10f);
        clone.SnapshotRecoveryCooldown = Mathf.Clamp(clone.SnapshotRecoveryCooldown, 0.25f, 10f);
        clone.SnapshotChunkSize = Mathf.Clamp(clone.SnapshotChunkSize, MinSnapshotChunkSize, MaxSnapshotChunkSize);
        clone.MaxStoredBuffs = Mathf.Clamp(clone.MaxStoredBuffs, 8, 256);
        clone.MaxSnapshotAppliesPerFrame = Mathf.Clamp(clone.MaxSnapshotAppliesPerFrame, 1, 128);
        clone.MaxStateUpdatesPerFrame = Mathf.Clamp(clone.MaxStateUpdatesPerFrame, 1, 256);
        clone.MaxClientEntryChecksPerFrame = Mathf.Clamp(clone.MaxClientEntryChecksPerFrame, MinClientEntryChecks, MaxClientEntryChecks);
        clone.MaxPendingSnapshotQueue = Mathf.Clamp(clone.MaxPendingSnapshotQueue, 64, 2048);
        clone.MaxPendingStateQueue = Mathf.Clamp(clone.MaxPendingStateQueue, 128, 4096);
        clone.SnapshotDropResyncThreshold = Mathf.Clamp(clone.SnapshotDropResyncThreshold, 8, 256);
        clone.StateDropResyncThreshold = Mathf.Clamp(clone.StateDropResyncThreshold, 16, 512);
        clone.ServerControllerRescanInterval = Mathf.Clamp(clone.ServerControllerRescanInterval, 1f, 60f);
        clone.ServerSnapshotBroadcastInterval = Mathf.Clamp(clone.ServerSnapshotBroadcastInterval, MinSnapshotInterval, MaxSnapshotInterval);
        clone.ServerSnapshotRetryInterval = Mathf.Clamp(clone.ServerSnapshotRetryInterval, 0.5f, 30f);
        return clone;
    }

    public static AISyncTuningSettings Default() => new();
}
