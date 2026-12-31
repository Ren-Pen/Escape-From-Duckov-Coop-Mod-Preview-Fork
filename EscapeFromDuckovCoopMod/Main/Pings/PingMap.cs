using Duckov.MiniMaps.UI;
using Duckov.Scenes;
using Duckov.UI;
using Duckov.Utilities;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

internal static class PingMap
{
    private static readonly List<MiniMapDisplayEntry> Entries = new();
    private static readonly List<RaycastResult> Hits = new();
    private static EventSystem _events;
    private static PointerEventData _pointer;

    internal static bool CanPoint(Vector2 screen) => TrySurface(screen, out _, out _);

    internal static bool TryPick(Vector2 screen, out Vector3 position)
    {
        position = default;
        if (!TrySurface(screen, out var map, out var camera)) return false;
        // The inverse API takes a point in the UI canvas's world space, not
        // display-local coordinates. Use the live transform after pan/zoom.
        if (!RectTransformUtility.ScreenPointToWorldPointInRectangle((RectTransform)map.transform,
                screen, camera, out var canvasPoint) ||
            !map.TryConvertToWorldPosition(canvasPoint, out var world) ||
            !(world.sqrMagnitude < 1e12f)) return false;

        // The map encodes only X/Z. Prefer ground on the player's floor,
        // keeping the map coordinates even if distant terrain isn't loaded.
        var main = CharacterMainControl.Main;
        if (!main) return false;
        var floor = main.transform.position.y;
        world.y = floor;
        var nearest = float.PositiveInfinity;
        foreach (var hit in Physics.RaycastAll(world + Vector3.up * 12, Vector3.down, 24,
                     GameplayDataSettings.Layers.groundLayerMask.value, QueryTriggerInteraction.Ignore))
        {
            var distance = Mathf.Abs(hit.point.y - floor);
            if (distance >= nearest) continue;
            nearest = distance;
            world.y = hit.point.y;
        }
        position = world;
        return true;
    }

    private static bool TrySurface(Vector2 screen, out MiniMapDisplay map, out Camera camera)
    {
        map = null;
        camera = null;
        if (View.ActiveView is not MiniMapView view || !view || !view.isActiveAndEnabled ||
            screen.x < 0 || screen.x >= Screen.width || screen.y < 0 || screen.y >= Screen.height) return false;
        var scene = MultiSceneCore.ActiveSubSceneID;
        if (string.IsNullOrEmpty(scene)) return false;
        map = view.GetComponentInChildren<MiniMapDisplay>();
        if (!map || !map.isActiveAndEnabled || map.NoSignal() || map.transform is not RectTransform rect) return false;
        var canvas = map.GetComponentInParent<Canvas>()?.rootCanvas;
        if (!canvas || !canvas.isActiveAndEnabled) return false;
        if (canvas.renderMode != RenderMode.ScreenSpaceOverlay) camera = canvas.worldCamera;
        if (rect.parent is RectTransform viewport &&
            !RectTransformUtility.RectangleContainsScreenPoint(viewport, screen, camera)) return false;
        if (!RectTransformUtility.RectangleContainsScreenPoint(rect, screen, camera)) return false;
        // The native icon palette contains gaps with no raycastable Graphic.
        var palette = view.GetComponentInChildren<MapMarkerSettingsPanel>();
        if (palette && palette.transform is RectTransform panel &&
            RectTransformUtility.RectangleContainsScreenPoint(panel, screen, camera)) return false;

        // FitContent includes padding. Only accept the visible scene sprite
        // (or the shared composite sprite), never an inactive subscene.
        map.GetComponentsInChildren(false, Entries);
        bool inside = false;
        foreach (var entry in Entries)
        {
            if (entry.Master != map || !entry.ShouldShow() ||
                !string.IsNullOrEmpty(entry.SceneID) && entry.SceneID != scene ||
                entry.transform is not RectTransform image ||
                !RectTransformUtility.RectangleContainsScreenPoint(image, screen, camera)) continue;
            inside = true;
            break;
        }
        Entries.Clear();
        return inside && Unobstructed(rect, screen);
    }

    private static bool Unobstructed(RectTransform map, Vector2 screen)
    {
        var events = EventSystem.current;
        if (!events) return false;
        if (_events != events)
        {
            _events = events;
            _pointer = new PointerEventData(events);
        }
        _pointer.Reset();
        _pointer.position = screen;
        try
        {
            events.RaycastAll(_pointer, Hits);
            foreach (var hit in Hits)
            {
                if (hit.module is not GraphicRaycaster || !hit.gameObject) continue;
                var target = hit.gameObject.transform;
                // Native map icons are valid targets, floating panels are not.
                if (map.IsChildOf(target)) return true;
                if (!target.IsChildOf(map)) return false;
                var control = target.GetComponentInParent<Selectable>();
                return !control || control.transform == map || !control.transform.IsChildOf(map);
            }
            return true;
        }
        finally { Hits.Clear(); }
    }
}

// Native POIs dispatch clicks for every mouse button. In particular, clicking
// a permanent marker would delete it even when sending a co-op ping.
[HarmonyPatch(typeof(PointOfInterestEntry), nameof(PointOfInterestEntry.OnPointerClick))]
internal static class PingMapMiddleClick
{
    private static bool Prefix(PointOfInterestEntry __instance, PointerEventData __0)
    {
        if (__0?.button != PointerEventData.InputButton.Middle || View.ActiveView is not MiniMapView view ||
            !view || !__instance.transform.IsChildOf(view.transform)) return true;
        var net = NetService.Instance;
        return net?.networkStarted != true ||
               !net.IsServer && net.connectedPeer?.ConnectionState != ConnectionState.Connected ||
               !PingSettings.Enabled || PingSettings.Key != KeyCode.Mouse2 && PingSettings.ReplyKey != KeyCode.Mouse2;
    }
}
