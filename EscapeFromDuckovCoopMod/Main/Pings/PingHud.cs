using Duckov.MiniMaps.UI;
using Duckov.Scenes;
using Duckov.UI;
using ItemStatsSystem;
using TMPro;
using UnityEngine.UI;
using static EscapeFromDuckovCoopMod.CoopModeCard;
using Object = UnityEngine.Object;

namespace EscapeFromDuckovCoopMod;

// One independent, non-interactive overlay for both views. A pin's list index
// is also its hit-test result. Keep holes when a map point is outside the crop.
internal static class PingHud
{
    private static readonly List<Pin> Pins = new();
    private static Canvas _canvas;
    private static Hint _hint;
    private static MiniMapDisplay _map;
    private static Camera _mapCamera;
    private static string _scene;
    private static RectTransform _viewport;
    private static Vector2 _half;
    private static float _scale;
    private static int _count;
    private static float _nextMapCheck;
    private static Vector2 _mapPointer;
    private static bool _mapAllowed;

    internal static void Draw(IReadOnlyList<PingView> visible)
    {
        _count = 0;
        var view = View.ActiveView;
        var map = view as MiniMapView;
        var main = CharacterMainControl.Main;
        if (!map || visible.Count == 0) _map = null;
        if (visible.Count == 0 || !main || (view && !map) || Screen.height <= 0 ||
            (map ? !PrepareMap(map) : !GameCamera.Instance || !GameCamera.Instance.renderCamera))
        {
            if (_canvas && _canvas.enabled) _canvas.enabled = false;
            _hint?.Hide();
            return;
        }

        if (!_canvas) Build();
        if (!_canvas.enabled) _canvas.enabled = true;
        _count = visible.Count;
        _scale = 1080f / Screen.height;
        _half = new Vector2(Screen.width * _scale * .5f, 540f);
        var origin = main.transform.position;
        var camera = map ? null : GameCamera.Instance.renderCamera;
        var roster = map ? 0f : SquadHud.NoticeTop;
        var bounds = new Rect(-_half.x + 48, -392, 2 * _half.x - 96, 853);
        for (int i = 0; i < _count; i++)
        {
            if (Pins.Count == i) Pins.Add(new Pin(_canvas.transform));
            var pin = Pins[i];
            pin.Caption = default;
            pin.Mark = visible[i].Mark;
            if (map)
                pin.Show(pin.ProjectMap(visible[i].Position));
            else
            {
                var point = camera.WorldToScreenPoint(visible[i].Position);
                var projected = Local(point);
                if (point.z < 0 && !camera.orthographic) projected = -projected;
                pin.Show(Project(pin, i, projected, point.z <= 0, bounds, roster));
            }
        }
        for (var i = _count; i < Pins.Count; i++) Pins[i].Show(false);

        // Lay out cards before testing the cursor. Hovering must not move
        // the target away from the player or cause a collapsed card to flicker.
        for (int i = 0; i < _count; i++)
        {
            if (!Pins[i].Visible) continue;
            var v = visible[i];
            Pins[i].Plan(v.Age < 2f || _count <= (map ? 3 : 5) || Recent(v));
        }
        var input = LevelManager.Instance ? LevelManager.Instance.InputManager : null;
        var cursor = map || !input ? (Vector2)Input.mousePosition : input.AimScreenPoint;
        var hover = Nearest(Local(cursor));
        // Only throttle the preview of a stationary cursor. Input still
        // validates the actual map surface again at the time of the press.
        if (map && hover >= 0)
        {
            if (Time.unscaledTime >= _nextMapCheck || (cursor - _mapPointer).sqrMagnitude > 16 * 16)
            {
                _mapPointer = cursor;
                _mapAllowed = PingMap.CanPoint(cursor);
                _nextMapCheck = Time.unscaledTime + .1f;
            }
            if (!_mapAllowed) hover = -1;
        }
        for (var i = 0; i < _count; i++)
            if (Pins[i].Visible) Pins[i].Draw(visible[i], origin, i == hover);
        // Own markers use the focus ring only. Never leave a teammate's
        // reply prompt floating over a marker that would be cancelled.
        if (hover < 0 || visible[hover].Mine) _hint?.Hide();
        else
        {
            _hint ??= new Hint(_canvas.transform);
            _hint.Show(Pins[hover], visible[hover]);
        }
    }

    private static bool Recent(PingView v) => v.LastReply != PingReply.None && v.ReplyAge < 2.5f;

    private static string Negative(PingKind kind) =>
        CoopLocalization.Get(kind is PingKind.Item or PingKind.Container ? "ui.ping.pass" : "ui.ping.wait");

    private static Vector2 Local(Vector2 screen) => screen * _scale - _half;

    // The native conversion returns *display-local* coordinates. Cache only
    // that projection, applying the display transform anew for every pan/zoom.
    private static bool PrepareMap(MiniMapView view)
    {
        var scene = MultiSceneCore.ActiveSubSceneID;
        if (!_map || !_map.isActiveAndEnabled || scene != _scene)
        {
            _map = view.GetComponentInChildren<MiniMapDisplay>();
            if (!_map || !_map.isActiveAndEnabled || string.IsNullOrEmpty(scene)) return false;
            var canvas = _map.GetComponentInParent<Canvas>()?.rootCanvas;
            _mapCamera = canvas && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            _viewport = _map.transform.parent as RectTransform;
            _scene = scene;
            _nextMapCheck = 0;
            foreach (var pin in Pins) pin.Projected = false;
        }
        return !_map.NoSignal();
    }

    private static bool Project(Pin pin, int index, Vector2 point, bool behind, Rect bounds, float roster)
    {
        var offscreen = behind || Mathf.Abs(point.x) > _half.x || Mathf.Abs(point.y) > _half.y;
        if (offscreen)
        {
            var d = point.sqrMagnitude < .01f ? Vector2.down : point.normalized;
            var t = Mathf.Min(bounds.xMax / Mathf.Max(.0001f, Mathf.Abs(d.x)),
                (d.y > 0 ? bounds.yMax : -bounds.yMin) / Mathf.Max(.0001f, Mathf.Abs(d.y)));
            point = d * t;
            pin.Arrow = d;
        }
        else pin.Arrow = default;
        pin.Target = point;
        pin.Edge = offscreen;
        var xMin = bounds.xMin;
        if (roster > 0 && point.y > _half.y - roster - 60) xMin += 352;
        var anchor = new Vector2(Mathf.Clamp(point.x, xMin, bounds.xMax),
            Mathf.Clamp(point.y + (offscreen ? 0 : 52), bounds.yMin, bounds.yMax));
        // Spread arrows along the same edge rather than nesting a dozen on
        // top of one another. Retain the actual bearing and on-screen target.
        var axis = offscreen && anchor.x > xMin + 1 && anchor.x < bounds.xMax - 1 ? Vector2.right : Vector2.up;
        for (var step = 0; step <= (offscreen ? 30 : 4); step++)
        {
            var shift = (step + 1) / 2 * (step % 2 == 1 ? 44 : -44);
            var candidate = anchor + axis * shift;
            if (candidate.y < bounds.yMin || candidate.y > bounds.yMax ||
                candidate.x < bounds.xMin || candidate.x > bounds.xMax) continue;
            var blocked = false;
            for (var j = 0; j < index; j++)
                if (Pins[j].Visible && (Pins[j].Center - candidate).sqrMagnitude < 40 * 40)
                { blocked = true; break; }
            if (blocked) continue;
            pin.Center = candidate;
            return true;
        }
        pin.Center = anchor;
        return !offscreen;
    }

    internal static int HitTest(Vector2 screen)
    {
        if (!_canvas || !_canvas.enabled || (_map ? View.ActiveView is not MiniMapView : View.ActiveView)) return -1;
        return Nearest(Local(screen));
    }

    private static int Nearest(Vector2 point)
    {
        int best = -1, card = -1, icon = -1;
        float iconScore = float.PositiveInfinity;
        float score = float.PositiveInfinity;
        for (var i = 0; i < _count; i++)
        {
            var pin = Pins[i];
            if (!pin.Visible || pin.Edge) continue;
            if (pin.Caption.Contains(point) || _hint?.Contains(pin, point) == true) card = i;
            var d = (pin.Center - point).sqrMagnitude;
            if (d <= 18 * 18 && d < iconScore)
            {
                icon = i;
                iconScore = d;
            }
            var target = (pin.Target - point).sqrMagnitude;
            if (target <= 20 * 20) d = Mathf.Min(d, target);
            if (d > 32 * 32 || d >= score) continue;
            best = i;
            score = d;
        }
        return icon >= 0 ? icon : best >= 0 ? best : card;
    }

    private static void Build()
    {
        Pins.Clear();
        _hint = null;
        var go = new GameObject("CoopPings", typeof(Canvas));
        go.SetActive(false);
        Object.DontDestroyOnLoad(go);
        _canvas = go.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = 1090;
        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 1;
        go.SetActive(true);
    }

    internal static void Reset()
    {
        _count = 0;
        if (_canvas)
        {
            _canvas.enabled = false;
            Object.Destroy(_canvas.gameObject);
        }
        _canvas = null;
        _hint = null;
        _map = null;
        _mapCamera = null;
        _scene = null;
        _viewport = null;
        Pins.Clear();
    }

    // One shared hover prompt. It never participates in Unity's UI raycasts:
    // the same gameplay key can act on the icon, caption or the prompt itself.
    private sealed class Hint
    {
        private readonly RectTransform _root;
        private readonly TMP_Text _action, _title;
        private PingMark _mark;
        private Rect _area;
        private Vector2 _anchor;
        private Vector2 _size;
        private (PingMark mark, string key, bool ack, bool declined, bool compact) _last;

        internal Hint(Transform parent)
        {
            _root = CoopModeCard.Rect("PingHint", parent, Vector2.zero, Vector2.zero);
            var panel = _root.gameObject.AddComponent<Image>();
            MModUI.StyleToggleBoxImage(panel, new Color32(9, 20, 29, 244));
            panel.raycastTarget = false;
            _title = Line("Target");
            _title.color = new Color32(217, 231, 241, 255);
            _title.rectTransform.anchoredPosition = new Vector2(0, 11);
            _action = Line("Action");
            _action.fontStyle = FontStyles.Bold;
        }

        private TMP_Text Line(string name)
        {
            var text = Text(name, _root, "", 16, Color.white, new Vector2(238, 22), Vector2.zero, TextAlignmentOptions.Midline);
            text.raycastTarget = text.richText = text.enableWordWrapping = false;
            text.enableAutoSizing = true;
            text.fontSizeMin = 12;
            text.fontSizeMax = 16;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }

        internal bool Contains(Pin pin, Vector2 point) => _mark != null && pin.Mark == _mark &&
            (_anchor - pin.Center).sqrMagnitude < 32 * 32 && _area.Contains(point);

        internal void Hide()
        {
            _mark = null;
            if (_root.gameObject.activeSelf) _root.gameObject.SetActive(false);
        }

        internal void Show(Pin pin, PingView v)
        {
            _mark = v.Mark;
            _anchor = pin.Center;
            var compact = pin.Caption.width < 100;
            var key = PingSettings.KeyCaption;
            if (_last != (v.Mark, key, v.Acknowledged, v.Declined, compact))
                Format(v, key, compact);
            _area = Place(_size);
            if (!_root.gameObject.activeSelf) _root.gameObject.SetActive(true);
            _root.anchoredPosition = _area.center;
        }

        private void Format(PingView v, string key, bool compact)
        {
            _last = (v.Mark, key, v.Acknowledged, v.Declined, compact);
            _title.enabled = compact;
            _title.text = PingItemStyle.Title(v) + "   " + v.Name;
            _action.color = v.Declined ? PingHudGlyph.Decline : PingHudGlyph.Ack;
            var tap = CoopLocalization.Get(v.Acknowledged ? "ui.ping.acknowledged" : "ui.ping.received");
            var primary = key + "  " + tap;
            var secondary = CoopLocalization.Get("ui.ping.hold") + "  " + Negative(v.Kind);
            // Long translated key names need their own row.
            var split = primary.Length + secondary.Length > 28;
            _action.text = primary + (split ? "\n" : "    ") + secondary;
            _action.rectTransform.sizeDelta = new Vector2(238, split ? 44 : 22);
            _action.rectTransform.anchoredPosition = compact ? new Vector2(0, -11) : Vector2.zero;
            _title.rectTransform.anchoredPosition = new Vector2(0, split ? 22 : 11);
            _root.sizeDelta = _size = new Vector2(254, 32 + (split ? 22 : 0) + (compact ? 22 : 0));
        }

        private Rect Place(Vector2 size)
        {
            var limit = _half - size * .5f - Vector2.one * 8;
            var x = Mathf.Clamp(_anchor.x, -limit.x, limit.x);
            // Prefer above the icon; try farther rows only in dense groups.
            for (var step = 0; step < 8; step++)
            {
                var y = _anchor.y + (step % 2 == 0 ? 1 : -1) * (26 + size.y * .5f + step / 2 * 36);
                if (Mathf.Abs(y) > limit.y) continue;
                var center = new Vector2(x, y);
                var rect = new Rect(center - size * .5f, size);
                int i = 0;
                for (; i < _count; i++)
                {
                    var other = Pins[i];
                    if (!other.Visible) continue;
                    if (other.Caption.width > 0 && rect.Overlaps(other.Caption) ||
                        Mathf.Abs(other.Center.x - x) < size.x * .5f + 20 &&
                        Mathf.Abs(other.Center.y - y) < size.y * .5f + 20) break;
                }
                if (i == _count) return rect;
            }
            return new Rect(new Vector2(x, _anchor.y + (_anchor.y > 0 ? -68 : 68)) - size * .5f, size);
        }
    }

    private sealed class Pin
    {
        internal bool Visible, Edge, Projected;
        internal PingMark Mark;
        internal Vector2 Target, Center, Arrow;
        internal Rect Caption;
        private Vector3 _source, _local;
        private readonly RectTransform _root, _card;
        private readonly CanvasGroup _fade;
        private readonly PingHudGlyph _symbol;
        private readonly Image _item;
        private Image _contrast;
        private readonly TMP_Text _title, _name, _distance, _acks;
        private int _itemId, _meters = -1;
        private (string label, byte level) _heading;
        private (string name, int count, int acks, int declines, PingReply reply, PingKind kind) _text;
        private bool _expanded;
        private static readonly Vector2 FullSize = new(204, 44), SmallSize = new(52, 24);

        internal Pin(Transform parent)
        {
            _root = CoopModeCard.Rect("Pin", parent, Vector2.one * 36, Vector2.zero);
            _fade = _root.gameObject.AddComponent<CanvasGroup>();
            _fade.blocksRaycasts = _fade.interactable = false;
            _symbol = _root.gameObject.AddComponent<PingHudGlyph>();
            _symbol.raycastTarget = false;
            _item = CoopModeCard.Rect("Item", _root, Vector2.one * 23, Vector2.zero).gameObject.AddComponent<Image>();
            _item.raycastTarget = _item.enabled = false;
            _item.preserveAspect = true;
            _card = CoopModeCard.Rect("Caption", _root, Vector2.zero, Vector2.zero);
            var panel = _card.gameObject.AddComponent<Image>();
            MModUI.StyleToggleBoxImage(panel, new Color32(12, 21, 31, 215));
            panel.raycastTarget = false;
            _title = Label("Title", 17, 140, -23, 10, false);
            _title.fontStyle = FontStyles.Bold;
            _name = Label("Owner", 15, 114, -36, -10, false);
            _name.color = new Color32(220, 230, 237, 255);
            _acks = Label("Replies", 14, 68, 59, -10, true);
            _distance = Label("Distance", 15, 46, 0, 0, true);
            SetDetails(false);
        }

        private TMP_Text Label(string id, int size, int width, int x, int y, bool right)
        {
            var text = Text(id, _card, "", size, Color.white, new Vector2(width, 24), new Vector2(x, y),
                right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft);
            text.lineSpacing = 0;
            text.enableWordWrapping = text.richText = false;
            text.enableAutoSizing = true;
            text.fontSizeMax = size;
            text.fontSizeMin = size - 3;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }

        internal void Show(bool active)
        {
            Visible = active;
            if (_root.gameObject.activeSelf != active) _root.gameObject.SetActive(active);
        }

        internal bool ProjectMap(Vector3 world)
        {
            if (!Projected || world != _source)
            {
                Projected = _map.TryConvertWorldToMinimap(world, _scene, out _local);
                if (!Projected) return false;
                _source = world;
            }
            var screen = RectTransformUtility.WorldToScreenPoint(_mapCamera, _map.transform.TransformPoint(_local));
            if (_viewport && !RectTransformUtility.RectangleContainsScreenPoint(_viewport, screen, _mapCamera)) return false;
            Edge = false;
            Arrow = default;
            Center = Target = Local(screen);
            return Mathf.Abs(Center.x) < _half.x && Mathf.Abs(Center.y) < _half.y;
        }

        internal void Plan(bool detail)
        {
            var detailed = detail && Place(true);
            var caption = detailed || Place(false);
            if (_card.gameObject.activeSelf != caption) _card.gameObject.SetActive(caption);
            if (!caption) return;
            if (_expanded != detailed) SetDetails(detailed);
            _card.anchoredPosition = Caption.center - Center;
        }

        internal void Draw(PingView v, Vector3 origin, bool focused)
        {
            _root.anchoredPosition = Center;
            _fade.alpha = Mathf.Clamp01(v.Remaining * 3);
            var item = v.Kind == PingKind.Item ? v.ItemTypeId : 0;
            if (item != _itemId)
            {
                _itemId = item;
                // A peer can have content this client doesn't own. Retain
                // the generic box symbol when its icon isn't available.
                try { _item.sprite = item > 0 ? ItemAssetsCollection.GetMetaData(item).icon : null; }
                catch (Exception) { _item.sprite = null; }
                _item.enabled = _item.sprite;
            }
            _symbol.Set(v, _item.enabled, Target - Center, Arrow, focused, SquadPings.HoldProgress(v));
            if (Caption.width == 0) return;
            var meters = Mathf.RoundToInt(Vector3.Distance(origin, v.Position));
            if (_meters != meters)
            {
                _meters = meters;
                _distance.text = meters + " m";
            }
            if (!_expanded) return;
            _title.color = _symbol.color;
            if (_heading != (v.Label, v.ItemLevel))
            {
                _heading = (v.Label, v.ItemLevel);
                _title.text = PingItemStyle.Title(v);
                // The top tier uses deep red. A light backing preserves the
                // original text colour without making it vanish at night.
                if (v.ItemLevel == 7 && !_contrast)
                {
                    var bg = CoopModeCard.Rect("TitleBacking", _card, new Vector2(146, 20), new Vector2(-23, 10));
                    bg.SetAsFirstSibling();
                    _contrast = bg.gameObject.AddComponent<Image>();
                    _contrast.raycastTarget = false;
                    MModUI.StyleToggleBoxImage(_contrast, new Color32(255, 232, 218, 255));
                }
            }
            if (_contrast) _contrast.enabled = v.ItemLevel == 7;
            var reply = Recent(v) ? v.LastReply : PingReply.None;
            var actor = reply != PingReply.None ? v.ReplyName : v.Name;
            if (_text == (actor, v.Count, v.Acks, v.Declines, reply, v.Kind)) return;
            _text = (actor, v.Count, v.Acks, v.Declines, reply, v.Kind);
            var name = (actor ?? "").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
            _name.text = reply == PingReply.None && v.Count > 1 ? name + " +" + (v.Count - 1) : name;
            var negative = reply == PingReply.Declined || reply == PingReply.None && v.Acks == 0 && v.Declines > 0;
            _acks.color = negative ? PingHudGlyph.Decline : PingHudGlyph.Ack;
            var word = negative ? Negative(v.Kind) : CoopLocalization.Get("ui.ping.received");
            var total = negative ? v.Declines : v.Acks;
            _acks.text = reply != PingReply.None ? word : total > 0 ? word + " " + total : "";
        }

        private void SetDetails(bool expanded)
        {
            _expanded = expanded;
            if (_contrast) _contrast.enabled = false;
            _title.enabled = _name.enabled = _acks.enabled = expanded;
            _distance.alignment = expanded ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.Midline;
            _distance.rectTransform.anchoredPosition = expanded ? new Vector2(70, 10) : Vector2.zero;
            _card.sizeDelta = expanded ? FullSize : SmallSize;
        }

        private bool Place(bool detailed)
        {
            var size = detailed ? FullSize : SmallSize;
            float inward = Center.x > 0 ? -1 : 1;
            for (var side = 0; side < 4; side++)
            {
                var direction = side switch
                {
                    0 => Vector2.right * inward,
                    1 => Vector2.left * inward,
                    2 => Vector2.up,
                    _ => Vector2.down
                };
                if (Edge && Vector2.Dot(direction, Arrow) > .45f) continue;
                if (!Edge && !_map && side == 3) continue;
                var center = Center + direction * (21 + (side < 2 ? size.x : size.y) * .5f);
                var box = new Rect(center - size * .5f, size);
                if (Mathf.Abs(center.x) + size.x * .5f > _half.x - 5 ||
                    Mathf.Abs(center.y) + size.y * .5f > _half.y - 5) continue;
                bool blocked = false;
                for (int i = 0; i < _count; ++i)
                {
                    var other = Pins[i];
                    if (other == this || !other.Visible) continue;
                    if ((other.Caption.width != 0 && other.Caption.Overlaps(box)) ||
                        (Mathf.Abs(other.Center.x - center.x) < size.x * .5f + 20 &&
                         Mathf.Abs(other.Center.y - center.y) < size.y * .5f + 20))
                    { blocked = true; break; }
                }
                if (blocked) continue;
                Caption = box;
                return true;
            }
            return false;
        }
    }
}
