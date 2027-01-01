using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

public sealed partial class AISyncSettingsUI
{
    private GameObject _updatesPage;
    private TMP_Text _updateStatus;
    private Button _giteeButton, _githubButton, _checkUpdateButton, _downloadUpdateButton, _installUpdateButton;
    private float _nextUpdateRefresh;

    private void BuildUpdatesPage(Transform nav, Transform pages)
    {
        const string key = "updates";
        static string Text(string id) => CoopLocalization.Get("ui.settings.updates." + id);
        var page = CreatePage(key, pages);
        _updatesPage = page.gameObject;
        CreateNavButton(nav, key, CoopLocalization.Get("ui.settings.nav.updates"));
        var section = CreateSection(page, Text("title"), Text("hint"), pageKey: key);

        var versionRow = CreateFieldRow(section, Text("version"), false, null, Text("check"));
        CreateText("Version", versionRow, "Unofficial-v" + BuildInfo.UnofficialVersion, 15,
            MModUI.ModernColors.TextPrimary, FontStyles.Bold);
        _checkUpdateButton = CreateFieldButton(versionRow, "CheckNow", Text("check"), () =>
        {
            if (ModUpdater.Busy) return;
            ModUpdater.CheckNow();
            RefreshUpdateControls();
        });

        var restart = CoopLocalization.Get("update.restart");
        var download = CoopLocalization.Get("update.download");
        var statusRow = CreateFieldRow(section, Text("status"), false, null, download + " " + restart + " " + Text("check"));
        _updateStatus = CreateText("Status", statusRow, "", 15, MModUI.ModernColors.TextPrimary);
        _updateStatus.richText = false;
        _updateStatus.enableWordWrapping = true;
        _updateStatus.alignment = TextAlignmentOptions.MidlineRight;
        _downloadUpdateButton = CreateFieldButton(statusRow, "DownloadNow", download, () =>
        {
            ModUpdater.DownloadNow();
            RefreshUpdateControls();
        });
        _installUpdateButton = CreateFieldButton(statusRow, "RestartNow", restart, () =>
        {
            if (ModUpdater.Busy || !ModUpdater.Ready || !ModUpdater.CanRestart) return;
            ModUpdater.RestartNow();
            RefreshUpdateControls();
        });
        SizeActionButton(_checkUpdateButton);
        SizeActionButton(_downloadUpdateButton);
        SizeActionButton(_installUpdateButton);

        // These are local preferences, even on the host. Don't apply room settings.
        var auto = CreateBoolField(section, Text("auto"), () => ModUpdater.AutoCheck, v => ModUpdater.AutoCheck = v,
            defaultValue: true, localOnly: true);
        auto.transform.parent.Find("Label").GetComponent<LayoutElement>().preferredWidth = 480f;
        var autoDownload = CreateBoolField(section, Text("autoDownload"), () => ModUpdater.AutoDownload,
            v => ModUpdater.AutoDownload = v, defaultValue: false, localOnly: true);
        autoDownload.transform.parent.Find("Label").GetComponent<LayoutElement>().preferredWidth = 480f;
        var source = CreateFieldRow(section, Text("source"), false, null, "Gitee GitHub");
        _giteeButton = CreateFieldButton(source, "Gitee", "Gitee", () => SelectSource(false));
        _githubButton = CreateFieldButton(source, "GitHub", "GitHub", () => SelectSource(true));
        RefreshSourceButtons();
        RefreshUpdateControls();

        void SelectSource(bool github)
        {
            if (ModUpdater.Restarting || ModUpdater.UseGitHub == github) return;
            ModUpdater.UseGitHub = github;
            RefreshSourceButtons();
            RefreshUpdateControls();
        }

        void RefreshSourceButtons()
        {
            SetSelected(_giteeButton, !ModUpdater.UseGitHub);
            SetSelected(_githubButton, ModUpdater.UseGitHub);
        }

        static void SetSelected(Button button, bool selected)
        {
            var color = selected ? MModUI.ModernColors.Primary : MModUI.GlassTheme.InputBg;
            MModUI.StyleControlImage(button.image, color);
            ApplySettingsSelectableFeedback(button, color);
            button.GetComponentInChildren<TMP_Text>(true).color =
                selected ? MModUI.ModernColors.PrimaryText : MModUI.ModernColors.TextPrimary;
        }

        static void SizeActionButton(Button button)
        {
            button.GetComponent<LayoutElement>().minWidth = 220f;
            var label = button.GetComponentInChildren<TMP_Text>(true);
            label.enableAutoSizing = true;
            label.fontSizeMin = 12f;
            label.fontSizeMax = 14f;
        }
    }

    private void RefreshUpdateControls()
    {
        _nextUpdateRefresh = Time.unscaledTime + .25f;
        var status = ModUpdater.StatusText;
        if (_updateStatus.text != status) _updateStatus.text = status;
        _checkUpdateButton.interactable = !ModUpdater.Busy;
        _giteeButton.interactable = _githubButton.interactable = !ModUpdater.Restarting;
        if (_downloadUpdateButton.gameObject.activeSelf != ModUpdater.Available)
            _downloadUpdateButton.gameObject.SetActive(ModUpdater.Available);
        var ready = ModUpdater.Ready;
        if (_installUpdateButton.gameObject.activeSelf != ready) _installUpdateButton.gameObject.SetActive(ready);
        _installUpdateButton.interactable = ready && !ModUpdater.Busy && ModUpdater.CanRestart;
    }
}
