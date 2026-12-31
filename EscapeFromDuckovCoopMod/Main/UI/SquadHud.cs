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
    internal HUDManager Manager;
    internal CanvasGroup Visibility;
    private static readonly Func<HUDManager, bool> ShouldDisplay =
        AccessTools.MethodDelegate<Func<HUDManager, bool>>(AccessTools.PropertyGetter(typeof(HUDManager), "ShouldDisplay"));
    private static SquadHud _visible;
    internal static float NoticeTop => _visible && _visible._canvas && _visible._canvas.enabled ? _visible._noticeTop : 0;
    private readonly List<(string id, PlayerStatus status, GameObject actor)> _members = new();
    private readonly List<Row> _rows = new();
    private Canvas _canvas;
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
        // Use RescueFeedback's reference units and leave room below for four notices.
        var height = Screen.height / Mathf.Max(.01f, _canvas.scaleFactor);
        var scale = Mathf.Clamp((height - 285f) / (48f * _members.Count), .6f, 1f);
        _noticeTop = 40f + _members.Count * 48f * scale;
        _visible = this;
        var origin = main.transform.position;
        for (var i = 0; i < _members.Count; i++)
        {
            if (_rows.Count == i) _rows.Add(new Row(_canvas.transform));
            var member = _members[i];
            var row = _rows[i];
            if (!row.Root.gameObject.activeSelf) row.Root.gameObject.SetActive(true);
            row.Root.localScale = Vector3.one * scale;
            row.Root.anchoredPosition = new Vector2(22, -30 - 48f * i * scale);
            row.Show(member.id, member.status, member.actor, net.localPlayerStatus?.SceneId, origin);
        }
        for (var i = _members.Count; i < _rows.Count; i++)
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
        var go = new GameObject("Coop Squad", typeof(Canvas), typeof(CanvasScaler));
        _canvas = go.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = 1100;
        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = .5f;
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
        internal readonly RectTransform Root;
        private readonly TMP_Text _name, _value, _distance;
        private readonly Image _fill, _crossX, _crossY;
        private static readonly Color Muted = new Color32(191, 205, 215, 255);
        private (string state, string language, int amount, int max) _last;
        private string _sourceName;
        private int _meters = -1;

        internal Row(Transform parent)
        {
            Root = Rect("Member", parent, new Vector2(322, 43), Vector2.zero);
            Root.anchorMin = Root.anchorMax = Root.pivot = new Vector2(0, 1);
            var panel = Root.gameObject.AddComponent<Image>();
            MModUI.StyleToggleBoxImage(panel, new Color32(14, 23, 30, 208));
            panel.raycastTarget = false;
            _crossX = Bar(Root, "Cross", 17, 5, -141);
            _crossY = Bar(Root, "Cross", 5, 17, -141);
            _name = Label("Name", 18, 126, -56, TextAlignmentOptions.MidlineLeft);
            _name.fontStyle = FontStyles.Bold;
            _value = Label("Status", 16, 82, 53, TextAlignmentOptions.MidlineRight);
            _distance = Label("Distance", 15, 48, 124, TextAlignmentOptions.MidlineRight);
            _distance.color = Muted;
            var track = Bar(Root, "Track", 266, 5, 14, -11);
            track.color = new Color32(220, 232, 244, 53);
            _fill = Bar(track.transform, "Health", 266, 5, 0);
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
            var text = Text(id, Root, "", size, Color.white, new Vector2(width, 24), new Vector2(x, 5), align);
            text.enableWordWrapping = false;
            text.richText = false;
            text.enableAutoSizing = true;
            text.fontSizeMax = size;
            text.fontSizeMin = size - 4;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }

        internal void Show(string id, PlayerStatus status, GameObject actor, string scene, Vector3 origin)
        {
            var name = string.IsNullOrWhiteSpace(status.SteamName) ? status.PlayerName : status.SteamName;
            if (string.IsNullOrWhiteSpace(name)) name = CoopLocalization.Get("ui.squad.ally");
            if (_sourceName != name)
            {
                _sourceName = name;
                _name.text = name.Replace('\r', ' ').Replace('\n', ' ');
            }
            var sameArea = status.IsInGame && !string.IsNullOrEmpty(scene) && scene == status.SceneId;
            var meters = sameArea && actor && actor.activeInHierarchy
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

        private void Set(string state, Color color, int amount = 0, int max = 0)
        {
            var next = (state, CoopLocalization.GetCurrentLanguage(), amount, max);
            if (_last == next) return;
            _last = next;
            _crossX.color = _crossY.color = _fill.color = _value.color = color;
            _fill.rectTransform.localScale = new Vector3(max > 0 ? Mathf.Clamp01((float)amount / max) : 0, 1, 1);
            _value.text = state switch
            {
                "hp" => $"{amount}/{max}",
                "down" => CoopLocalization.Get("ui.squad.down", amount),
                _ => CoopLocalization.Get("ui.squad." + state)
            };
        }
    }
}
