using Duckov.UI;
using TMPro;
using UnityEngine.UI;
using static EscapeFromDuckovCoopMod.CoopModeCard;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch(typeof(HUDManager), "Awake")]
internal static class SquadHudSetup
{
    private static void Postfix(HUDManager __instance, CanvasGroup ___canvasGroup)
    {
        if (!___canvasGroup) return;
        var hud = __instance.gameObject.AddComponent<SquadHud>();
        hud.Manager = __instance;
        hud.Visibility = ___canvasGroup;
    }
}

// The roster is the existing status list. Never enumerate scene characters:
// replicas can disappear across areas, and AI also carry RemoteReplicaTag.
internal sealed class SquadHud : MonoBehaviour
{
    // Coordinates relative to 1080p height. Clear the clock and storm countdown
    // above, and reserve space for four rescue notices and the bottom HUD.
    private const int Top = 148, Left = 22;
    private const int CompactAt = 9, GroupGap = 7;
    // Allow 15 teammates at 120%. Larger direct sessions still leave
    // 168 units for four rescue notices and 190 for the bottom HUD.
    private const float MaxRosterHeight = 1080 - Top - 8 - 168 - 190;
    // Steam caps the whole room at 16. Direct sessions can have more peers.
    private const int MaxRows = 16;
    private static readonly Color Panel = new Color32(14, 23, 30, 208);
    private static readonly Color CompactPanel = new Color32(14, 23, 30, 164);
    internal HUDManager Manager;
    internal CanvasGroup Visibility;
    private static readonly Func<HUDManager, bool> ShouldDisplay =
        AccessTools.MethodDelegate<Func<HUDManager, bool>>(AccessTools.PropertyGetter(typeof(HUDManager), "ShouldDisplay"));
    private static SquadHud _visible;
    internal static float NoticeTop => _visible && _visible._canvas && _visible._canvas.enabled ? _visible._noticeTop : 0;
    private readonly List<(string id, PlayerStatus status, GameObject actor)> _members = new();
    private readonly List<Row> _rows = new();
    private Canvas _canvas;
    private RectTransform _roster;
    private RectTransform _more;
    private TMP_Text _moreCount;
    private int _overflow;
    private float _nextRefresh, _noticeTop;

    private void LateUpdate()
    {
        var net = NetService.Instance;
        if (net?.networkStarted != true || !Manager || !Visibility || !Visibility.isActiveAndEnabled ||
            Visibility.alpha <= 0 || View.ActiveView || !LevelManager.LevelInited || SceneLoader.IsSceneLoading ||
            (!net.IsServer && net.connectedPeer?.ConnectionState != ConnectionState.Connected))
        {
            Hide();
            return;
        }
        var settings = CoopAISettings.ActiveGeneral;
        if (!settings.ShowSquadHud) { Hide(); return; }
        if (Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + .15f;
        var main = CharacterMainControl.Main;
        if (!main || !ShouldDisplay(Manager)) { Hide(); return; }
        _members.Clear();
        if (net.IsServer)
        {
            foreach (var pair in net.playerStatuses)
            {
                if (pair.Key.ConnectionState != ConnectionState.Connected) continue;
                net.remoteCharacters.TryGetValue(pair.Key, out var actor);
                Add(net, net.GetPlayerId(pair.Key), pair.Value, actor);
            }
        }
        else
        {
            foreach (var pair in net.clientPlayerStatuses)
            {
                net.clientRemoteCharacters.TryGetValue(pair.Key, out var actor);
                Add(net, pair.Key, pair.Value, actor);
            }
        }
        if (_members.Count == 0) { Hide(); return; }

        if (!_canvas) Build();
        _canvas.enabled = true;
        _members.Sort((a, b) => string.CompareOrdinal(a.id, b.id));
        // Keep the row pitch fixed within each mode. Four-row groups are
        // purely visual; neither health changes nor distance reorder players.
        var shown = Math.Min(MaxRows, _members.Count);
        var compact = shown >= CompactAt;
        var step = compact ? 30 : 40;
        var gap = compact ? GroupGap : 0;
        var bottom = shown * step + ((shown - 1) / 4) * gap;
        ShowOverflow(_members.Count - shown, bottom);
        var height = bottom + (_overflow > 0 ? 26 : 0);
        var scale = Mathf.Min(settings.SquadHudScale, MaxRosterHeight / height);
        if (_roster.localScale.x != scale) _roster.localScale = Vector3.one * scale;
        _noticeTop = Top + height * scale + 8;
        _visible = this;
        var origin = main.transform.position;
        for (var i = 0; i < shown; i++)
        {
            if (_rows.Count == i) _rows.Add(new Row(_roster));
            var member = _members[i];
            var row = _rows[i];
            if (!row.Root.gameObject.activeSelf) row.Root.gameObject.SetActive(true);
            row.Root.sizeDelta = new Vector2(282, step - 3);
            row.Root.anchoredPosition = new Vector2(0, -step * i - (i / 4) * gap);
            row.Show(member.id, member.status, member.actor, net.localPlayerStatus?.SceneId, origin, compact, settings);
        }
        for (var i = shown; i < _rows.Count; i++)
            if (_rows[i].Root.gameObject.activeSelf) _rows[i].Root.gameObject.SetActive(false);
    }

    private void Add(NetService net, string id, PlayerStatus status, GameObject actor)
    {
        if (status == null || string.IsNullOrEmpty(id) || net.IsSelfId(id)) return;
        _members.Add((id, status, actor));
    }

    private void Build()
    {
        _rows.Clear();
        _more = null;
        _overflow = 0;
        var go = new GameObject("Coop Squad", typeof(Canvas));
        go.SetActive(false);
        _canvas = go.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = 1100;
        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 1f;
        _roster = Rect("Roster", go.transform, Vector2.zero, Vector2.zero);
        _roster.anchorMin = _roster.anchorMax = _roster.pivot = new Vector2(0, 1);
        _roster.anchoredPosition = new Vector2(Left, -Top);
        go.SetActive(true);
    }

    private void ShowOverflow(int count, int top)
    {
        if (_overflow == count) return;
        _overflow = count;
        if (count == 0)
        {
            if (_more) _more.gameObject.SetActive(false);
            return;
        }
        if (!_more)
        {
            var size = new Vector2(68, 23);
            _more = Rect("More", _roster, size, Vector2.zero);
            _more.anchorMin = _more.anchorMax = _more.pivot = new Vector2(0, 1);
            var panel = _more.gameObject.AddComponent<Image>();
            MModUI.StyleToggleBoxImage(panel, Panel);
            panel.raycastTarget = false;
            _moreCount = Text("Count", _more, "", 16, Color.white, size, Vector2.zero, TextAlignmentOptions.Midline);
        }
        _more.anchoredPosition = new Vector2(0, -top);
        _moreCount.text = "+" + count;
        _more.gameObject.SetActive(true);
    }

    private void Hide()
    {
        if (_visible == this) _visible = null;
        if (_canvas && _canvas.enabled) _canvas.enabled = false;
        _members.Clear();
    }

    private void OnDisable() => Hide();
    private void OnDestroy()
    {
        Hide();
        if (_canvas) Destroy(_canvas.gameObject);
    }

    private sealed class Row
    {
        private const int NameWidth = 116, NameCenter = -52;
        private const int StatusWidth = 72, StatusCenter = 47, DistanceWidth = 46;
        internal readonly RectTransform Root;
        private readonly TMP_Text _name, _value, _distance;
        private readonly Image _panel, _fill, _crossX, _crossY;
        private static readonly Color Muted = new Color32(191, 205, 215, 255);
        private (string state, string language, int amount, int max) _last;
        private bool _compact, _showDistance, _showHealthNumbers;
        private string _sourceName;
        private int _meters = -1;

        internal Row(Transform parent)
        {
            Root = Rect("Member", parent, Vector2.zero, Vector2.zero);
            Root.anchorMin = Root.anchorMax = Root.pivot = new Vector2(0, 1);
            _panel = Root.gameObject.AddComponent<Image>();
            MModUI.StyleToggleBoxImage(_panel, Panel);
            _panel.raycastTarget = false;
            _crossX = Bar(Root, "Cross", 14, 4, -126);
            _crossY = Bar(Root, "Cross", 4, 14, -126);
            _name = Label("Name", 18, NameWidth, NameCenter, TextAlignmentOptions.MidlineLeft);
            _name.fontStyle = FontStyles.Bold;
            _value = Label("Status", 16, StatusWidth, StatusCenter, TextAlignmentOptions.MidlineRight);
            _distance = Label("Distance", 15, DistanceWidth, 110, TextAlignmentOptions.MidlineRight);
            _distance.color = Muted;
            var track = Bar(Root, "Track", 242, 3, 11, -10);
            track.color = new Color32(220, 232, 244, 53);
            _fill = Bar(track.transform, "Health", 242, 3, 0);
            var rt = _fill.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0, .5f);
            rt.anchoredPosition = Vector2.zero;
        }

        private static Image Bar(Transform parent, string name, int w, int h, int x, int y = 0)
        {
            var image = Rect(name, parent, new Vector2(w, h), new Vector2(x, y)).gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            return image;
        }

        private TMP_Text Label(string id, int size, int width, int x, TextAlignmentOptions align)
        {
            // TMP's ellipsis mode drops the whole first line if the font's
            // ascender and descender don't fit, even with plenty of width.
            var text = Text(id, Root, "", size, Color.white, new Vector2(width, 24), new Vector2(x, 1.5f), align);
            text.lineSpacing = 0;
            text.enableWordWrapping = false;
            text.richText = false;
            text.enableAutoSizing = true;
            text.fontSizeMax = size;
            text.fontSizeMin = size - 3;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }

        internal void Show(string id, PlayerStatus status, GameObject actor, string scene, Vector3 origin,
            bool compact, CoopGeneralSettings settings)
        {
            if (_compact != compact || _showDistance != settings.ShowSquadDistance ||
                _showHealthNumbers != settings.ShowSquadHealthNumbers)
            {
                _compact = compact;
                _showDistance = settings.ShowSquadDistance;
                _showHealthNumbers = settings.ShowSquadHealthNumbers;
                _panel.color = compact ? CompactPanel : Panel;
                _last = default;
            }
            var name = HasName(status.SteamName) ? status.SteamName : status.PlayerName;
            if (!HasName(name)) name = CoopLocalization.Get("ui.squad.ally");
            if (_sourceName != name)
            {
                _sourceName = name;
                _name.text = name.Trim().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            }
            var sameArea = status.IsInGame && !string.IsNullOrEmpty(scene) && scene == status.SceneId;
            var meters = _showDistance && sameArea && actor && actor.activeInHierarchy
                ? Mathf.RoundToInt(Vector3.Distance(actor.transform.position, origin)) : -1;
            if (_meters != meters)
            {
                _meters = meters;
                _distance.text = meters >= 0 ? $"{meters} m" : "";
            }

            // A downed actor is kept at 1 HP for revival. Show the rescue
            // deadline instead of pretending that the player can still fight.
            var (phase, remaining) = RescueSession.ReadStatus(id);
            if (phase == RescuePhase.Down)
                Set("down", RescueDial.Amber, Mathf.CeilToInt(remaining), (int)RescueSession.Seconds);
            else if (phase == RescuePhase.Body) Set("revivable", RescueDial.Critical);
            else if (phase == RescuePhase.Dead) Set("dead", Muted);
            else if (!status.IsInGame || string.IsNullOrEmpty(status.SceneId)) Set("loading", Muted);
            else if (!sameArea) Set("away", Muted);
            else if (HealthM.Instance && HealthM.Instance.TryReadHealth(id, out var hp))
            {
                if (hp.cur <= 0f) Set("dead", Muted);
                else Set("hp", SquadHealthColors.Green, Mathf.CeilToInt(hp.cur), Mathf.CeilToInt(hp.max));
            }
            else Set("sync", Muted);
        }

        private static bool HasName(string value) =>
            !string.IsNullOrWhiteSpace(value) && !string.Equals(value, "[unknown]", StringComparison.OrdinalIgnoreCase);

        private void Set(string state, Color color, int amount = 0, int max = 0)
        {
            var next = (state, CoopLocalization.GetCurrentLanguage(), amount, max);
            if (_last == next) return;
            if (_last.state != state)
            {
                var cross = !_compact || state is "down" or "revivable";
                _crossX.enabled = cross;
                _crossY.rectTransform.sizeDelta = cross ? new Vector2(4, 14) : new Vector2(3, 12);

                // Reclaim hidden columns for long names. A rescue countdown
                // always gets its own column, even when HP numbers are off.
                var shift = _showDistance ? 0 : DistanceWidth + 4;
                var extra = shift + (state == "hp" && !_showHealthNumbers ? StatusWidth + 5 : 0);
                _name.rectTransform.sizeDelta = new Vector2(NameWidth + extra, 24);
                _name.rectTransform.anchoredPosition = new Vector2(NameCenter + extra * .5f, 1.5f);
                _value.rectTransform.anchoredPosition = new Vector2(StatusCenter + shift, 1.5f);
            }
            _last = next;
            _crossX.color = _crossY.color = _fill.color = _value.color = color;
            _fill.rectTransform.localScale = new Vector3(max > 0 ? Mathf.Clamp01((float)amount / max) : 0, 1, 1);
            _value.text = state switch
            {
                "hp" => _showHealthNumbers ? $"{amount}/{max}" : "",
                "down" => CoopLocalization.Get("ui.squad.down", amount),
                _ => CoopLocalization.Get("ui.squad." + state)
            };
        }
    }
}
