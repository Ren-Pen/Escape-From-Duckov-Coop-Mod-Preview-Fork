using System;
using Duckov.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

public sealed partial class AISyncSettingsUI
{
    private void BuildHudPage(Transform nav, Transform pages)
    {
        const string key = "hud";
        var page = CreatePage(key, pages);
        CreateNavButton(nav, key, CoopLocalization.Get("ui.settings.nav.hud"));
        static string Text(string id) => CoopLocalization.Get("ui.settings.hud." + id);

        // Write the live preference and the editable copy together. Applying
        // all gameplay settings on a slider drag would reset AI sync timers.
        var squad = CreateSection(page, Text("squadTitle"), Text("squadHint"), pageKey: key);
        CreateBoolField(squad, Text("showSquad"), () => _workingGeneral.ShowSquadHud,
            v => _workingGeneral.ShowSquadHud = CoopAISettings.ActiveGeneral.ShowSquadHud = v,
            defaultValue: _defaultGeneral.ShowSquadHud, localOnly: true);
        CreateBoolField(squad, Text("distance"), () => _workingGeneral.ShowSquadDistance,
            v => _workingGeneral.ShowSquadDistance = CoopAISettings.ActiveGeneral.ShowSquadDistance = v,
            defaultValue: _defaultGeneral.ShowSquadDistance, localOnly: true);
        CreateBoolField(squad, Text("healthNumbers"), () => _workingGeneral.ShowSquadHealthNumbers,
            v => _workingGeneral.ShowSquadHealthNumbers = CoopAISettings.ActiveGeneral.ShowSquadHealthNumbers = v,
            defaultValue: _defaultGeneral.ShowSquadHealthNumbers, localOnly: true);
        CreateHudSlider(squad, Text("scale"), _workingGeneral.SquadHudScale, _defaultGeneral.SquadHudScale,
            CoopGeneralSettings.MinSquadHudScale, CoopGeneralSettings.MaxSquadHudScale, true,
            v => _workingGeneral.SquadHudScale = CoopAISettings.ActiveGeneral.SquadHudScale = v);
        CreateBoolField(squad, Text("greenBars"), () => _workingGeneral.GreenPlayerHealthBars,
            SetGreenPlayerBars, defaultValue: _defaultGeneral.GreenPlayerHealthBars, localOnly: true);

        var pings = CreateSection(page, Text("pingTitle"), Text("pingHint"), pageKey: key);
        CreateBoolField(pings, Text("enablePings"), () => _workingGeneral.EnablePings,
            v => _workingGeneral.EnablePings = CoopAISettings.ActiveGeneral.EnablePings = v,
            defaultValue: _defaultGeneral.EnablePings, localOnly: true);
        CreatePingKeyFields(pings, Text("pingKey"), Text("pingReplyKey"));
        CreateBoolField(pings, Text("pingSound"), () => _workingGeneral.PingSound,
            v => _workingGeneral.PingSound = CoopAISettings.ActiveGeneral.PingSound = v,
            defaultValue: _defaultGeneral.PingSound, localOnly: true);
        CreateHudSlider(pings, Text("pingSeconds"), _workingGeneral.PingSeconds, _defaultGeneral.PingSeconds,
            CoopGeneralSettings.MinPingSeconds, CoopGeneralSettings.MaxPingSeconds, false,
            v => _workingGeneral.PingSeconds = CoopAISettings.ActiveGeneral.PingSeconds = v);
        CreateHudSlider(pings, Text("dangerPingSeconds"), _workingGeneral.DangerPingSeconds, _defaultGeneral.DangerPingSeconds,
            CoopGeneralSettings.MinPingSeconds, CoopGeneralSettings.MaxPingSeconds, false,
            v => _workingGeneral.DangerPingSeconds = CoopAISettings.ActiveGeneral.DangerPingSeconds = v);

        var chat = CreateSection(page, Text("chatTitle"), Text("chatHint"), pageKey: key);
        CreateBoolField(chat, Text("chatTimestamps"), () => _workingGeneral.ShowChatTimestamps, v =>
        {
            _workingGeneral.ShowChatTimestamps = CoopAISettings.ActiveGeneral.ShowChatTimestamps = v;
            MModUI.Instance?.RefreshChatHistory();
        }, defaultValue: _defaultGeneral.ShowChatTimestamps, localOnly: true);
        CreateBoolField(chat, Text("pingsInChat"), () => _workingGeneral.ShowPingsInChat, v =>
        {
            _workingGeneral.ShowPingsInChat = CoopAISettings.ActiveGeneral.ShowPingsInChat = v;
            MModUI.Instance?.RefreshChatHistory();
        }, defaultValue: _defaultGeneral.ShowPingsInChat, localOnly: true);
        CreateBoolField(chat, Text("preview"), () => _workingGeneral.ShowChatPreview,
            v => _workingGeneral.ShowChatPreview = CoopAISettings.ActiveGeneral.ShowChatPreview = v,
            defaultValue: _defaultGeneral.ShowChatPreview, localOnly: true);
        CreateHudSlider(chat, Text("seconds"), _workingGeneral.ChatPreviewSeconds, _defaultGeneral.ChatPreviewSeconds,
            CoopGeneralSettings.MinChatPreviewSeconds, CoopGeneralSettings.MaxChatPreviewSeconds, false,
            v => _workingGeneral.ChatPreviewSeconds = CoopAISettings.ActiveGeneral.ChatPreviewSeconds = v);
        CreateHudSlider(chat, Text("opacity"), _workingGeneral.ChatBackgroundOpacity, _defaultGeneral.ChatBackgroundOpacity,
            CoopGeneralSettings.MinChatBackgroundOpacity, CoopGeneralSettings.MaxChatBackgroundOpacity, true, v =>
            {
                _workingGeneral.ChatBackgroundOpacity = CoopAISettings.ActiveGeneral.ChatBackgroundOpacity = v;
                MModUI.Instance?.RefreshChatBackdrop();
            });

        var appearance = CreateSection(page, Text("appearanceTitle"), Text("appearanceHint"), pageKey: key);
        var themeLabel = MModUITheme.IsSpringFestival ? "ui.settings.themeAfterFestival" : "ui.settings.themeMode";
        CreateThemeModeField(appearance, CoopLocalization.Get(themeLabel), () => _workingGeneral.UiThemeMode,
            v => _workingGeneral.UiThemeMode = v, _defaultGeneral.UiThemeMode, CoopLocalization.Get("ui.settings.themeMode.desc"));
        BuildNetworkFields(appearance, Text("appearanceTitle"));
    }

    private void CreatePingKeyFields(Transform section, string pingLabel, string replyLabel)
    {
        TMP_Text pingValue = null, replyValue = null;
        void SetKeys(KeyCode ping, KeyCode reply)
        {
            _workingGeneral.PingKey = CoopAISettings.ActiveGeneral.PingKey = ping;
            _workingGeneral.PingReplyKey = CoopAISettings.ActiveGeneral.PingReplyKey = reply;
            pingValue.text = PingSettings.Caption(ping);
            replyValue.text = PingSettings.Caption(reply);
        }

        TMP_Text AddKey(string label, bool reply)
        {
            var row = CreateFieldRow(section, label, false, null);
            KeyCode Current() => reply ? _workingGeneral.PingReplyKey : _workingGeneral.PingKey;
            KeyCode Other() => reply ? _workingGeneral.PingKey : _workingGeneral.PingReplyKey;
            void Change(KeyCode next)
            {
                // Cycling skips occupied keys. Resetting onto an occupied key
                // swaps the bindings, keeping the primary binding enabled.
                var other = next == Other() ? Current() : Other();
                if (reply) SetKeys(PingSettings.NormalizeKey(other), next);
                else SetKeys(next, other);
            }
            var button = CreateFieldButton(row, reply ? "PingReplyKey" : "PingKey", PingSettings.Caption(Current()),
                () => Change(PingSettings.NextKey(Current(), Other(), reply)));
            button.GetComponent<LayoutElement>().preferredWidth = 210f;
            CreateResetButton(row, () => Change(reply ? _defaultGeneral.PingReplyKey : _defaultGeneral.PingKey));
            return button.GetComponentInChildren<TMP_Text>(true);
        }

        pingValue = AddKey(pingLabel, false);
        replyValue = AddKey(replyLabel, true);
    }

    private void CreateHudSlider(Transform section, string label, float current, float defaultValue,
        float min, float max, bool percent, Action<float> setValue)
    {
        var row = CreateFieldRow(section, label, false, null);
        var units = percent ? 100f : 1f;
        var slider = CreateSettingsSlider(row, label, Mathf.Round(min * units), Mathf.Round(max * units));
        slider.GetComponent<LayoutElement>().preferredWidth = 280f;
        slider.wholeNumbers = true;
        var value = CreateText("Value", row, "", 15, MModUI.ModernColors.TextPrimary, FontStyles.Bold);
        value.alignment = TextAlignmentOptions.MidlineRight;
        value.gameObject.AddComponent<LayoutElement>().preferredWidth = 62f;
        string Format(float n) => n.ToString("0") + (percent ? "%" : "");
        slider.SetValueWithoutNotify(current * units);
        value.text = Format(slider.value);
        slider.onValueChanged.AddListener(n =>
        {
            setValue(n / units);
            value.text = Format(n);
        });
        CreateResetButton(row, () => slider.value = defaultValue * units);
    }

    private void ApplyHudTheme()
    {
        CoopAISettings.ActiveGeneral.UiThemeMode = _workingGeneral.UiThemeMode;
        if (!MModUITheme.SetThemeMode(_workingGeneral.UiThemeMode)) return;
        MModUI.Instance?.RefreshTheme();
        RebuildForCurrentTheme();
    }

    private void SetGreenPlayerBars(bool enabled)
    {
        _workingGeneral.GreenPlayerHealthBars = CoopAISettings.ActiveGeneral.GreenPlayerHealthBars = enabled;
        // Native bars refresh only on setup or HP changes. Repaint existing
        // player bars once without triggering health events or spawning bars.
        if (NetService.Instance?.networkStarted != true) return;
        var refresh = AccessTools.Method(typeof(HealthBar), "Refresh");
        foreach (var bar in UnityEngine.Object.FindObjectsByType<HealthBar>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (bar && SquadHealthColors.IsPlayerBar(bar)) refresh?.Invoke(bar, null);
    }
}
