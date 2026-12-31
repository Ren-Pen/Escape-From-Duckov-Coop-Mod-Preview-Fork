using System.Collections;
using System.Reflection;
using Duckov.MiniMaps;
using Duckov.MiniMaps.UI;
using Duckov.Modding;
using Duckov.Scenes;
using Duckov.UI;
using Object = UnityEngine.Object;

namespace EscapeFromDuckovCoopMod;

// Guest only. BossLiveMap discovers AI through game events which replicas can miss.
// Fill holes in its rendered markers, without creating AI or changing the plugin's state.
internal static class CoopMapOverlay
{
    private sealed class Pin
    {
        internal SimplePointOfInterest Poi;
        internal string Label;
        internal bool Boss;
        internal float Opacity;
        internal int Seen;
    }

    private static readonly Dictionary<int, Pin> Pins = new();
    private static readonly List<int> Removed = new();
    private static readonly HashSet<CharacterMainControl> Drawn = new();
    private static readonly List<PointOfInterestEntry> Entries = new();
    private static readonly HashSet<SimplePointOfInterest> Rendered = new();
    private static readonly Dictionary<(Type, string), MemberInfo> Members = new();
    private static MiniMapView _view;
    private static object _modern, _classic;
    private static IDictionary _rules;
    private static bool _mobs, _bosses, _nearby, _names, _live, _warned;
    private static float _opacity, _nextLog;
    private static int _scene, _generation;

    internal static bool WantsUpdates()
    {
        try
        {
            if (View.ActiveView is MiniMapView view && view && CharacterMainControl.Main &&
                MultiSceneCore.ActiveSubScene is { } scene && scene.isLoaded &&
                ModManager.IsModActive(new ModInfo { name = "BossLiveMapMod" }, out var mod) &&
                mod && mod.isActiveAndEnabled)
            {
                if (_view != view || _scene != scene.buildIndex) Reset();
                if (ReadOptions(mod) && (_mobs || _bosses) && _opacity > 0)
                {
                    _scene = scene.buildIndex;
                    _view = view;
                    return true;
                }
            }
        }
        catch (Exception ex) { Warn(ex); }
        Reset();
        return false;
    }

    // Keep the workshop DLL optional. Both versions exist in the same assembly.
    private static T Read<T>(object source, string name)
    {
        if (source == null) return default;
        var type = source as Type ?? source.GetType();
        if (!Members.TryGetValue((type, name), out var member))
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.Instance | BindingFlags.Static;
            member = (MemberInfo)type.GetField(name, flags) ?? type.GetProperty(name, flags);
            Members.Add((type, name), member);
        }
        var target = source is Type ? null : source;
        var value = member is FieldInfo field ? field.GetValue(target) : (member as PropertyInfo)?.GetValue(target);
        return value is T result ? result : default;
    }

    private static bool ReadOptions(Duckov.Modding.ModBehaviour mod)
    {
        _modern = Read<object>(mod, "modern");
        _classic = Read<object>(mod, "_layerManager");
        if (_modern != null)
        {
            var options = Read<object>(mod, "Options");
            if (!Read<bool>(options, "DrawCharacters")) return false;
            _mobs = Read<bool>(options, "Mobs");
            _bosses = Read<bool>(options, "Bosses");
            _nearby = Read<bool>(options, "Nearby");
            _names = Read<bool>(options, "Names");
            _live = Read<bool>(options, "Live");
            _opacity = Read<int>(options, "Opacity") * .01f;
            _rules = Read<IDictionary>(options, "Rules");
        }
        else
        {
            var config = mod.GetType().Assembly.GetType("BossLiveMapMod.ModConfig");
            if (_classic == null || !Read<bool>(config, "ShowMarkers")) return false;
            _mobs = Read<bool>(config, "ShowAllEnemies");
            _bosses = true;
            _nearby = Read<bool>(config, "ShowNearbyOnly");
            _names = Read<bool>(config, "ShowMarkerNames");
            _live = Read<bool>(config, "ShowLivePositions");
            _opacity = Read<float>(config, "Transparency");
            _rules = null;
        }
        return true;
    }

    // A registered POI can belong to the wrong subscene. Check the actual map UI.
    private static void CollectDrawn()
    {
        Drawn.Clear();
        Rendered.Clear();
        _view.GetComponentsInChildren(false, Entries);
        foreach (var entry in Entries)
        {
            if (entry.Target is not SimplePointOfInterest poi || !poi || poi.HideIcon || poi.IsArea) continue;
            Rendered.Add(poi);
            if (poi.TryGetComponent<CharacterMainControl>(out var character)) Drawn.Add(character);
        }
        Entries.Clear();

        if (_modern != null)
        {
            if (Read<IEnumerable>(_modern, "visible") is not { } actors) return;
            foreach (var actor in actors)
            {
                var rect = Read<RectTransform>(Read<object>(actor, "Marker"), "Rect");
                if (rect && rect.gameObject.activeInHierarchy)
                    Drawn.Add(Read<CharacterMainControl>(actor, "Character"));
            }
        }
        else if (Read<IEnumerable>(_classic, "_layers") is { } layers)
        {
            foreach (var layer in layers)
            {
                if (Read<IDictionary>(layer, "_markers") is not { } markers) continue;
                foreach (var marker in markers.Values)
                {
                    if (Rendered.Contains(Read<SimplePointOfInterest>(marker, "Poi")))
                        Drawn.Add(Read<CharacterMainControl>(marker, "Character"));
                }
            }
        }
    }

    internal static void Tick(IReadOnlyList<EnemyMapEntry> entries)
    {
        var player = CharacterMainControl.Main;
        if (!_view || !player) { Reset(); return; }
        try
        {
            CollectDrawn();
            var mainScene = MultiSceneCore.MainScene?.buildIndex ?? _scene;
            var origin = player.transform.position;
            var team = player.Team;
            int matched = 0;
            ++_generation;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e.SceneBuildIndex >= 0 && e.SceneBuildIndex != _scene && e.SceneBuildIndex != mainScene) continue;
                if (e.Team == team || e.Team is Teams.player or Teams.middle or Teams.all ||
                    team is Teams.middle or Teams.all) continue;
                if (e.Local && Drawn.Contains(e.Local)) { ++matched; continue; }

                var boss = e.IsBoss;
                if (_rules != null && !string.IsNullOrEmpty(e.Preset) && _rules[e.Preset] is { } rule)
                {
                    if (!Read<bool>(rule, "Visible")) continue;
                    var role = Read<string>(rule, "Role");
                    boss = role == "boss" || (boss && role != "mob");
                }
                if (boss ? !_bosses : !_mobs || (_nearby && (e.Position - origin).sqrMagnitude > 10000f)) continue;
                Upsert(e, boss);
            }

            foreach (var pair in Pins)
                if (pair.Value.Seen != _generation) Removed.Add(pair.Key);
            foreach (var id in Removed)
            {
                Release(Pins[id]);
                Pins.Remove(id);
            }
            Removed.Clear();
            // Sample after the host has had time to send the first page. Rendered
            // is the pre-update UI snapshot, not an assumption based on created POIs.
            if (_generation == 1) _nextLog = Time.unscaledTime + 1f;
            if (Time.unscaledTime >= _nextLog)
            {
                _nextLog = Time.unscaledTime + 5f;
                int shown = 0;
                foreach (var pin in Pins.Values)
                    if (Rendered.Contains(pin.Poi)) ++shown;
                CoopSessionLog.Write("EnemyMap", $"overlay scene={_scene} modern={_modern != null} mobs={_mobs} nearby={_nearby} entries={entries.Count} existing={matched} added={Pins.Count} previouslyVisible={shown}");
            }
        }
        catch (Exception ex) { Warn(ex); Reset(); }
    }

    private static void Upsert(EnemyMapEntry entry, bool boss)
    {
        var label = _names ? entry.Preset ?? "" : "";
        if (!Pins.TryGetValue(entry.Id, out var pin) || !pin.Poi)
        {
            var go = new GameObject("CoopMap_" + entry.Id);
            go.transform.position = entry.Position;
            pin = new Pin { Poi = go.AddComponent<SimplePointOfInterest>() };
            Pins[entry.Id] = pin;
        }
        var poi = pin.Poi;
        pin.Seen = _generation;
        if (_live) poi.transform.position = entry.Position;
        if (pin.Label == label && pin.Boss == boss && pin.Opacity == _opacity) return;

        // Native POIs handle projection, zoom, localization and unregistration on disable.
        // Setup re-registers the POI, so avoid calling it on position-only updates.
        var icons = MapMarkerManager.Icons;
        int index = boss ? 3 : 2;
        var tint = boss ? .3f : .545f;
        poi.Color = new Color(1f, tint, tint, _opacity);
        poi.ShadowColor = Color.clear;
        poi.ShadowDistance = 0;
        poi.Setup(icons != null && icons.Count > index ? icons[index] : null, label, true, null);
        pin.Label = label;
        pin.Boss = boss;
        pin.Opacity = _opacity;
    }

    private static void Release(Pin pin)
    {
        if (!pin.Poi) return;
        var go = pin.Poi.gameObject;
        go.SetActive(false);
        Object.Destroy(go);
    }

    internal static void Reset()
    {
        foreach (var pin in Pins.Values) Release(pin);
        Pins.Clear();
        Removed.Clear();
        Drawn.Clear();
        Rendered.Clear();
        Entries.Clear();
        _generation = 0;
        _view = null;
        _modern = _classic = null;
        _rules = null;
    }

    private static void Warn(Exception ex)
    {
        if (_warned) return;
        _warned = true;
        CoopSessionLog.Write("EnemyMap", "overlay skipped: " + ex.Message);
    }
}
