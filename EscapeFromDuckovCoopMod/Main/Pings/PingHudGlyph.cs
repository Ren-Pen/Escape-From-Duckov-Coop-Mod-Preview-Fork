using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

// Small vector symbols stay readable without depending on Unicode icon fonts.
internal sealed class PingHudGlyph : Graphic
{
    private static readonly Color Ink = new Color32(10, 20, 31, 247);
    internal static readonly Color Ack = new Color32(111, 246, 184, 255);
    internal static readonly Color Decline = new Color32(255, 144, 130, 255);
    private PingKind _kind;
    private byte _itemLevel;
    private bool _ready;
    private bool _item, _ack, _decline, _mine, _focused;
    private int _hold;
    private Vector2 _target, _arrow;

    internal void Set(PingView v, bool item, Vector2 target, Vector2 arrow, bool focused, float progress)
    {
        var ack = v.Acknowledged || v.Acks > 0;
        var decline = v.Declined || v.Declines > 0;
        var hold = Mathf.RoundToInt(32 * Mathf.Clamp01(progress));
        var recolor = !_ready || _kind != v.Kind || _itemLevel != v.ItemLevel;
        if (!recolor && _ack == ack && _decline == decline && _item == item && _mine == v.Mine &&
            _focused == focused && _hold == hold &&
            (_target - target).sqrMagnitude < .04f && (_arrow - arrow).sqrMagnitude < .0001f) return;
        _ready = true;
        _itemLevel = v.ItemLevel;
        _kind = v.Kind;
        _item = item;
        _ack = ack;
        _decline = decline;
        _focused = focused;
        _hold = hold;
        _mine = v.Mine;
        _target = target;
        _arrow = arrow;
        if (recolor) color = _kind switch
        {
            PingKind.Danger => new Color32(255, 78, 87, 255),
            PingKind.Enemy => new Color32(255, 130, 99, 255),
            PingKind.Item => PingItemStyle.Tint(_itemLevel),
            PingKind.Barrel => new Color32(255, 122, 58, 255),
            PingKind.Container => new Color32(207, 166, 255, 255),
            PingKind.Exit => new Color32(98, 228, 214, 255),
            PingKind.Facility => new Color32(253, 176, 217, 255),
            PingKind.Entrance => new Color32(138, 223, 255, 255),
            PingKind.Passage => new Color32(255, 193, 115, 255),
            PingKind.Rescue => new Color32(118, 243, 151, 255),
            _ => new Color32(255, 223, 88, 255)
        };
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (_arrow != Vector2.zero)
        {
            var side = Vector2.Perpendicular(_arrow) * 8;
            var tip = _arrow * 31;
            Stroke(mesh, _arrow * 22 + side, tip, 6, Ink);
            Stroke(mesh, _arrow * 22 - side, tip, 6, Ink);
            Stroke(mesh, _arrow * 22 + side, tip, 3.5f, color);
            Stroke(mesh, _arrow * 22 - side, tip, 3.5f, color);
        }
        else if (_target.sqrMagnitude > 20 * 20)
        {
            Stroke(mesh, Vector2.zero, _target, 3, Ink);
            Stroke(mesh, Vector2.zero, _target, 1.5f, color);
            Disc(mesh, _target, 5, Ink);
            Disc(mesh, _target, 3, color);
        }
        if (_focused || _hold > 0)
        {
            Disc(mesh, Vector2.zero, 22, Ink);
            Disc(mesh, Vector2.zero, 20, Color.white);
            // Fill the highlighted ring clockwise for the alternate reply.
            var last = Vector2.up * 19;
            for (int i = 1; i <= _hold; i++)
            {
                var a = i * (Mathf.PI / 16);
                var next = new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * 19;
                Stroke(mesh, last, next, 4, Decline);
                last = next;
            }
        }
        Disc(mesh, Vector2.zero, 18, Ink);
        Disc(mesh, Vector2.zero, 16.5f, color);
        Disc(mesh, Vector2.zero, _mine ? 13 : 14.5f, Ink);
        if (!_item) DrawIcon(mesh);
        if (_ack)
        {
            Disc(mesh, new Vector2(12, 12), 8, Ink);
            Stroke(mesh, new Vector2(8, 12), new Vector2(11, 9), 2.4f, Ack);
            Stroke(mesh, new Vector2(10, 9), new Vector2(16, 15), 2.4f, Ack);
        }
        if (_decline)
        {
            var center = new Vector2(_ack ? -12 : 12, 12);
            Disc(mesh, center, 8, Ink);
            Stroke(mesh, center + new Vector2(-3, -3), center + new Vector2(3, 3), 2.4f, Decline);
            Stroke(mesh, center + new Vector2(3, -3), center + new Vector2(-3, 3), 2.4f, Decline);
        }
    }

    private void DrawIcon(VertexHelper mesh)
    {
        void Line(float x, float y, float u, float v, float width = 2.2f) =>
            Stroke(mesh, new Vector2(x, y), new Vector2(u, v), width, color);
        switch (_kind)
        {
            case PingKind.Enemy:
                Disc(mesh, Vector2.zero, 7.5f, color);
                Disc(mesh, Vector2.zero, 5.5f, Ink);
                Line(-10, 0, -4, 0); Line(4, 0, 10, 0);
                Line(0, -10, 0, -4); Line(0, 4, 0, 10);
                break;
            case PingKind.Danger:
                Line(0, 9, 0, -2, 4);
                Disc(mesh, new Vector2(0, -7), 2.3f, color);
                break;
            case PingKind.Rescue:
                Line(-9, 0, 9, 0, 5); Line(0, -9, 0, 9, 5);
                break;
            case PingKind.Exit:
                Line(-7, -9, -7, 9); Line(-7, -8, 0, -8); Line(-7, 8, 0, 8);
                Line(-3, 0, 9, 0); Line(4, 5, 9, 0); Line(4, -5, 9, 0);
                break;
            case PingKind.Facility:
                Line(-10, 1, 0, 9); Line(0, 9, 10, 1);
                Line(-7, 3, -7, -7); Line(-7, -7, 7, -7); Line(7, -7, 7, 3);
                Line(0, -7, 0, -1, 4);
                break;
            case PingKind.Barrel:
                Line(-6, 8, 6, 8); Line(-6, -8, 6, -8);
                Line(-6, 8, -6, -8); Line(6, 8, 6, -8);
                Line(-8, 3, 8, 3); Line(-8, -3, 8, -3);
                break;
            case PingKind.Entrance:
                Line(7, -9, 7, 9); Line(7, -8, 0, -8); Line(7, 8, 0, 8);
                Line(-10, 0, 3, 0); Line(-2, 5, 3, 0); Line(3, 0, -2, -5);
                break;
            case PingKind.Passage:
                Line(-9, 4, 8, 4); Line(3, 9, 8, 4); Line(8, 4, 3, -1);
                Line(9, -4, -8, -4); Line(-3, -9, -8, -4); Line(-8, -4, -3, 1);
                break;
            case PingKind.Container:
            case PingKind.Item:
                Line(-8, 6, 8, 6); Line(-8, -7, 8, -7);
                Line(-7, -7, -7, 6); Line(7, -7, 7, 6);
                Line(-7, 1, 7, 1); Line(0, 1, 0, -3, 3);
                break;
            default:
                Line(-8, 0, 0, -8, 3); Line(8, 0, 0, -8, 3);
                Line(-8, 7, 0, -1, 3); Line(8, 7, 0, -1, 3);
                break;
        }
    }

    private static void Stroke(VertexHelper mesh, Vector2 start, Vector2 end, float width, Color tint)
    {
        var offset = Vector2.Perpendicular(end - start).normalized * (width * .5f);
        var i = mesh.currentVertCount;
        mesh.AddVert(start + offset, tint, Vector2.zero);
        mesh.AddVert(end + offset, tint, Vector2.zero);
        mesh.AddVert(end - offset, tint, Vector2.zero);
        mesh.AddVert(start - offset, tint, Vector2.zero);
        mesh.AddTriangle(i, i + 1, i + 2);
        mesh.AddTriangle(i, i + 2, i + 3);
    }

    private static void Disc(VertexHelper mesh, Vector2 center, float radius, Color tint)
    {
        const int count = 24;
        var start = mesh.currentVertCount;
        mesh.AddVert(center, tint, Vector2.zero);
        for (int i = 0; i < count; i++)
        {
            var angle = Mathf.PI * 2 * i / count;
            mesh.AddVert(center + new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * radius, tint, Vector2.zero);
            if (i > 0) mesh.AddTriangle(start, start + i, start + i + 1);
        }
        mesh.AddTriangle(start, start + count, start + 1);
    }
}
