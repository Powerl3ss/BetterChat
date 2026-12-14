using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Powerl3ss.Settings;

/// <summary>Cadran autonome, partagé en source pour que chaque plugin reste installable seul.</summary>
internal sealed class SettingsDial
{
    private readonly (FontAwesomeIcon Icon, string Label)[] entries;
    private readonly float[] hover;
    private float rotation;
    private int current = -1;
    private double changed;
    private float wheel;
    private float hubHeat;
    private bool dragging;
    private Vector2? position;
    private Vector2 grip;
    private bool opened;
    private int target;
    private double appeared;
    private float width;
    private float height;

    // Un espace libre au sommet, entre la dernière icône et la première.
    private float Step => (Tau - .91f) / entries.Length;
    private float RestAngle => -MathF.PI / 2f + (.91f + Step) * .5f;

    internal static float Diameter(float s)
    {
        var area = ImGui.GetMainViewport().WorkSize / s;
        return Math.Clamp(Math.Min(area.X - 698f, area.Y - 24f), 196f, 326f);
    }
    internal const ImGuiWindowFlags Flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground |
        ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings;

    internal void Reset()
    {
        opened = dragging = false;
        current = -1;
        wheel = hubHeat = 0;
        Array.Clear(hover);
    }

    internal void Open(int index)
    {
        target = index;
        opened = true;
        current = -1;
    }
    private const float Tau = MathF.PI * 2f;

    internal SettingsDial(params (FontAwesomeIcon Icon, string Label)[] entries)
    {
        this.entries = entries;
        hover = new float[entries.Length];
    }

    private static Vector2 Unit(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
    private static uint Ink(Vector4 color) => ImGui.GetColorU32(color);
    private static uint White(float a) => Ink(new Vector4(1, 1, 1, a));
    private static uint Shadow(float a) => Ink(new Vector4(0, 0, 0, a));

    private static void Glyph(FontAwesomeIcon icon, Vector2 center, float size, Vector4 color)
    {
        using var font = ImRaii.PushFont(UiBuilder.IconFont);
        var text = icon.ToIconString();
        var extent = ImGui.CalcTextSize(text) * (size / ImGui.GetFontSize());
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), size, center - extent / 2f, Ink(color), text);
    }

    private static float Ease(double since)
    {
        float t = Math.Clamp((float)(ImGui.GetTime() - since) / .22f, 0, 1);
        return 1f - (1 - t) * (1 - t) * (1 - t);
    }

    // La fenêtre racine est limitée au disque. Les coins transparents ne captent pas la souris.
    internal ImGuiWindowFlags Prepare(float s)
    {
        var view = ImGui.GetMainViewport();
        var side = Diameter(s) * s;
        var origin = view.WorkPos;
        var space = Vector2.Max(Vector2.Zero, view.WorkSize - new Vector2(side));
        var home = origin + new Vector2(MathF.Max(0, (space.X - 720 * s) * .5f), space.Y * .5f);
        var mouse = ImGui.GetMousePos();
        if (dragging && ImGui.IsMouseDown(ImGuiMouseButton.Left)) position = mouse - grip;
        position = Vector2.Clamp(position ?? home, origin, origin + space);
        ImGui.SetNextWindowPos(position.Value, ImGuiCond.Always);
        var dist = Vector2.Distance(position.Value + new Vector2(side * .5f), mouse);
        return !dragging && !ImGui.IsMouseDown(ImGuiMouseButton.Left) && dist > side * .49f
            ? Flags | ImGuiWindowFlags.NoMouseInputs : Flags;
    }

    // L'angle utilisé pour le clic est celui de l'image visible, même en cours de rotation.
    internal bool Draw(string name, int page, float s, Vector4 accent, Action<int> select,
                       Action drawPage, Action<Vector2, Vector2>? background = null)
    {
        var view = ImGui.GetMainViewport();
        var size = ImGui.GetWindowSize();
        var pos = ImGui.GetWindowPos();
        var c = pos + size * .5f;
        float radius = MathF.Min(size.X, size.Y) * .48f;
        float step = Step;
        var clock = ImGui.GetTime();
        if (ImGui.IsWindowAppearing())
        {
            appeared = clock;
            rotation = opened ? -step * target : RestAngle;
        }
        if (opened && current >= 0 && current != page) target = page;
        if (!opened && current < 0) target = page;
        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, .1f);
        float blend = 1 - MathF.Exp(-18f * dt);
        var mouse = ImGui.GetMousePos() - c;
        float distance = mouse.Length() / radius;
        ImGui.SetCursorScreenPos(pos);
        bool clicked = ImGui.InvisibleButton("##rotor", size);
        bool inside = ImGui.IsItemHovered() && distance <= 1;
        bool hub = inside && distance <= .48f;
        int over = -1;
        if (inside && distance >= .60f)
        {
            float angle = MathF.Atan2(mouse.Y, mouse.X) - rotation;
            for (int i = 0; i < entries.Length; i++)
                if (MathF.Abs(MathF.IEEERemainder(angle - i * step, Tau)) <= step * .5f - .024f)
                {
                    over = i;
                    break;
                }
        }
        if (inside && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) return false;
        if (ImGui.IsItemActivated()) grip = ImGui.GetMousePos() - pos;
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left) &&
            (grip - size * .5f).Length() <= radius * .48f)
            dragging = true;
        if (clicked && !dragging)
        {
            if (hub)
            {
                if (!opened) return false;
                opened = false;
                current = -1;
            }
            else if (over >= 0)
            {
                if (opened && over == current) { opened = false; current = -1; }
                else { opened = true; target = over; }
            }
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) dragging = false;
        if (dragging) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        else if (hub || over >= 0) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (inside && !dragging)
        {
            wheel += ImGui.GetIO().MouseWheel;
            if (MathF.Abs(wheel) >= 1)
            {
                target = (target - Math.Sign(wheel) + entries.Length) % entries.Length;
                wheel = 0;
                opened = true;
            }
        }
        else wheel = 0;

        if (opened && current != target)
        {
            current = target;
            select(target);
            changed = clock;
        }

        // L'éditeur est une seconde fenêtre, créée uniquement pour la rubrique choisie.
        var margin = 12f * s;
        var avail = Vector2.Max(new Vector2(1), view.WorkSize - new Vector2(2 * margin));
        float gap = 48f * s;
        var minW = MathF.Min(avail.X, 620f * s);
        var maxW = MathF.Min(avail.X, 1160f * s);
        var minH = MathF.Min(avail.Y, 350f * s);
        float pw = Math.Clamp((width > 0 ? width : 700f) * s, minW, maxW);
        float ph = Math.Clamp((height > 0 ? height : 654f) * s, minH, avail.Y);
        var start = view.WorkPos + new Vector2(margin);
        var limit = start + avail;
        float right = limit.X - c.X - radius - gap;
        float left = c.X - radius - gap - start.X;
        bool flip = right < minW && left > right;
        float room = flip ? left : right;
        if (opened && room < minW && !dragging && avail.X >= minW + size.X + gap)
        {
            // Si la roue a été déposée au milieu de l'écran, dégager la place nécessaire.
            var x = flip ? start.X + minW + gap : limit.X - minW - gap - size.X;
            position = new Vector2(x, pos.Y);
        }
        if (room >= minW) maxW = Math.Min(maxW, room);
        pw = Math.Min(pw, maxW);
        float direction = flip ? -1 : 1;
        float endAngle = opened ? (flip ? MathF.PI : 0f) - target * step : RestAngle;
        rotation = MathF.IEEERemainder(rotation + MathF.IEEERemainder(endAngle - rotation, Tau) * blend, Tau);
        for (int i = 0; i < entries.Length; i++)
            hover[i] += ((i == over && !dragging ? 1f : 0f) - hover[i]) * blend;
        hubHeat += ((hub ? 1f : 0f) - hubHeat) * blend;
        var tint = Vector4.Lerp(new Vector4(.81f,.84f,.90f,1), accent, .32f);
        DrawWheel(c, radius * (.94f + .06f * Ease(appeared)), rotation, opened ? current : -1,
                  tint, s, dragging ? -1 : over, hub);
        if (!opened) return true;

        var reveal = Ease(changed);
        var panelSize = new Vector2(pw, ph);
        var panel = new Vector2(c.X + direction * (radius + gap - (1 - reveal) * 18f * s) - (flip ? pw : 0), c.Y - ph * .5f);
        panel = Vector2.Clamp(panel, start, Vector2.Max(start, limit - panelSize));
        var edge = panel + new Vector2(flip ? pw : 0, Math.Clamp(c.Y - panel.Y, 30f * s, Math.Max(30f * s, ph - 30f * s)));
        if ((edge.X - c.X) * direction > radius)
        {
            var dl = ImGui.GetWindowDrawList();
            var a = c + new Vector2(direction * radius, 0);
            var mid = (a.X + edge.X) * .5f;
            dl.PushClipRect(view.WorkPos, view.WorkPos + view.WorkSize, false);
            dl.AddBezierCubic(a, new Vector2(mid,a.Y), new Vector2(mid,edge.Y), edge,
                              Ink(tint with { W = .82f * reveal }), 1.45f * s, 24);
            dl.AddCircleFilled(a, 2.4f * s, Ink(tint), 16);
            dl.PopClipRect();
        }
        ImGui.SetNextWindowPos(panel, ImGuiCond.Always);
        ImGui.SetNextWindowSize(panelSize, ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new Vector2(minW, minH), new Vector2(maxW, avail.Y));
        using var fade = ImRaii.PushStyle(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * (.16f + .84f * reveal));
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        using var outline = ImRaii.PushStyle(ImGuiStyleVar.WindowBorderSize, 1f);
        bool visible = ImGui.Begin("###Powerl3ssEditor" + name, ImGuiWindowFlags.NoTitleBar |
            ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if (!visible) return true;
            var actual = ImGui.GetWindowSize();
            width = actual.X / s;
            height = actual.Y / s;
            var origin = ImGui.GetWindowPos();
            background?.Invoke(origin, actual);
            var list = ImGui.GetWindowDrawList();
            float header = 52f * s;
            var line = origin + new Vector2(16f * s, header);
            list.AddLine(line, line + new Vector2(actual.X - 32f * s, 0), White(.13f), s);
            Glyph(entries[current].Icon, origin + new Vector2(27, 26) * s, 18f * s, tint);
            var text = name + "   /   " + entries[current].Label;
            list.AddText(origin + new Vector2(48f * s, (header - ImGui.GetTextLineHeight()) * .5f), White(.96f), text);
            ImGui.SetCursorPos(new Vector2(actual.X - 44f * s, 10f * s));
            if (ImGui.InvisibleButton("##back", new Vector2(32f * s)))
            {
                opened = false;
                current = -1;
                return true;
            }
            bool back = ImGui.IsItemHovered();
            if (back) ImGui.SetTooltip("Revenir à la roue");
            Glyph(FontAwesomeIcon.Times, origin + new Vector2(actual.X - 28f * s, 26f * s), 16f * s,
                  back ? Vector4.One : tint);
            ImGui.SetCursorPos(new Vector2(0, header + 6f * s));
            using var child = ImRaii.Child("##page", new Vector2(actual.X, Math.Max(1f, actual.Y - header - 12f * s)), false);
            if (child.Success)
            {
                using var inset = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(10 * s));
                drawPage();
            }
        }
        finally { ImGui.End(); }
        return true;
    }

    private void DrawWheel(Vector2 c, float r, float angle, int selected, Vector4 tint, float s, int over, bool hub)
    {
        var dl = ImGui.GetWindowDrawList();
        float step = Step;
        for (int i = 0; i < entries.Length; i++)
        {
            var mid = angle + step * i;
            var start = mid - step * .5f + .029f;
            var end = mid + step * .5f - .029f;
            var fill = i == selected ? Vector4.Lerp(new Vector4(.21f,.22f,.25f,1), tint, .24f)
                : new Vector4(.21f,.215f,.24f,1);
            dl.PathArcTo(c, r * .8f, start, end, 28);
            dl.PathStroke(Ink(Vector4.Lerp(fill, Vector4.One, hover[i] * .12f)), ImDrawFlags.None, r * .36f);
            dl.PathArcTo(c, r * .98f, start, end, 28);
            dl.PathStroke(White(.105f), ImDrawFlags.None, s);
            if (i == selected)
            {
                dl.PathArcTo(c, r * .98f, start, end, 28);
                dl.PathStroke(Ink(tint), ImDrawFlags.None, 1.7f * s);
                for (int j = 0; j < 28; j++)
                {
                    float tick = start + (end - start - .14f) * (j + .5f) / 28;
                    dl.AddLine(c + Unit(tick) * r * .63f, c + Unit(tick + .14f) * r * .97f, White(.09f), s);
                }
            }
            Glyph(entries[i].Icon, c + Unit(mid) * r * .79f, r * .15f,
                i == selected ? Vector4.One : Vector4.Lerp(new Vector4(.67f,.68f,.73f,1), Vector4.One, hover[i]));
        }

        var cap = r * (.44f + .025f * hubHeat);
        for (int i = 5; i > 0; i--)
            dl.AddCircleFilled(c + new Vector2(0, s * 3), cap + i * s * 1.6f, Shadow(.085f), 64);
        dl.AddCircleFilled(c, cap, Ink(new Vector4(.78f,.77f,.76f,1)), 64);
        dl.AddCircle(c, cap, White(.87f), 64, 1.4f * s);
        dl.PathArcTo(c, cap, -2.72f, -.57f, 40);
        dl.PathStroke(Ink(new Vector4(1f, .89f, .82f, .84f)), ImDrawFlags.None, 2f * s);
        for (int i = 0; i < 80; i++)
        {
            var axis = Unit(i * Tau / 80 + angle);
            dl.AddLine(c + axis * cap * .81f, c + axis * cap * .85f, Shadow(.35f), s);
        }
        dl.AddCircle(c, cap * .81f, Shadow(.64f), 64, 1.5f * s);
        dl.AddCircleFilled(c - new Vector2(0, s), cap * .77f, Ink(new Vector4(.94f,.935f,.93f,1)), 64);
        dl.AddCircle(c, cap * .72f, Shadow(.14f), 64);
        if (over >= 0 || hub)
        {
            var label = over >= 0 ? entries[over].Label : opened ? "Retour" : "Fermer";
            float px = MathF.Min(15f * s, ImGui.GetFontSize() * cap * 1.32f / Math.Max(1, ImGui.CalcTextSize(label).X));
            var extent = ImGui.CalcTextSize(label) * (px / ImGui.GetFontSize());
            dl.AddText(ImGui.GetFont(), px, c - extent / 2f, Shadow(.88f), label);
            return;
        }
        for (int i = -1; i <= 1; i++)
        {
            var pos = c + new Vector2(0, i * cap * .14f);
            var half = new Vector2(cap * .2f, 0);
            dl.AddLine(pos - half, pos + half, Shadow(.75f), 1.7f * s);
        }
    }
}