using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

public partial class MModUI
{
    private TMP_Text _panelTitle, _panelUpdate;
    private Button _panelDownload, _panelRestart;

    internal void CreateMainHeading(Transform bar)
    {
        // The room page has fixed card positions. Keep the notice inside the
        // title's 38 px slot so the browser and room controls never move down.
        var heading = new GameObject("Heading", typeof(RectTransform), typeof(LayoutElement));
        heading.transform.SetParent(bar, false);
        var size = heading.GetComponent<LayoutElement>();
        size.flexibleWidth = 1;
        size.preferredHeight = 38;

        _panelTitle = Line("Title", CoopLocalization.Get("ui.window.title"), 24);
        _panelUpdate = Line("Update", "", 15);
        _panelUpdate.rectTransform.anchorMax = new Vector2(1f, .5f);
        _panelUpdate.gameObject.SetActive(false);
        _panelDownload = CreateModernButton("DownloadUpdate", bar, CoopLocalization.Get("update.download"), () =>
        {
            ModUpdater.DownloadNow();
            RefreshPanelUpdate();
        }, 212, ModernColors.Primary, 36);
        _panelDownload.gameObject.SetActive(false);
        _panelRestart = CreateModernButton("InstallUpdate", bar, CoopLocalization.Get("update.restart"), () =>
        {
            if (ModUpdater.Busy || !ModUpdater.Ready || !ModUpdater.CanRestart) return;
            ModUpdater.RestartNow();
            RefreshPanelUpdate();
        }, 212, ModernColors.Primary, 36);
        _panelRestart.gameObject.SetActive(false);
        RefreshPanelUpdate();

        TMP_Text Line(string name, string value, int maxSize)
        {
            var text = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            text.transform.SetParent(heading.transform, false);
            text.rectTransform.anchorMin = Vector2.zero;
            text.rectTransform.anchorMax = Vector2.one;
            text.rectTransform.offsetMin = text.rectTransform.offsetMax = Vector2.zero;
            text.text = value;
            text.richText = false;
            text.fontStyle = FontStyles.Bold;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.color = ModernColors.TextPrimary;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            text.enableAutoSizing = true;
            text.fontSizeMin = 12;
            text.fontSizeMax = maxSize;
            text.raycastTarget = false;
            return text;
        }
    }

    private void RefreshPanelUpdate()
    {
        var show = ModUpdater.ShowInPanel;
        if (_panelUpdate.gameObject.activeSelf != show)
        {
            _panelTitle.rectTransform.anchorMin = new Vector2(0, show ? .5f : 0f);
            _panelUpdate.gameObject.SetActive(show);
        }
        if (_panelDownload.gameObject.activeSelf != ModUpdater.Available)
            _panelDownload.gameObject.SetActive(ModUpdater.Available);
        var canInstall = ModUpdater.CanRestart;
        if (_panelRestart.gameObject.activeSelf != canInstall) _panelRestart.gameObject.SetActive(canInstall);
        if (!show) return;
        var status = ModUpdater.StatusText;
        if (_panelUpdate.text != status) _panelUpdate.text = status;
        _panelUpdate.color = ModUpdater.Busy || ModUpdater.Available ? ModernColors.Info :
            ModUpdater.Ready ? ModernColors.Success : ModernColors.Warning;
    }
}
