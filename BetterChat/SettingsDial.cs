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
    private float cursor;
    private int previous = -1;
    private double changed;
    private float wheel;
    private float hubHeat;
    private double opened;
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

    internal float Reveal => 1f - MathF.Pow(Math.Clamp(1f - (float)(ImGui.GetTime() - changed) / .23f, 0f, 1f), 3f);

    // Les coordonnées d'entrée sont les limites en pixels écran du panneau de navigation.
    internal int Draw(Vector2 min, Vector2 max, int selected, float s, Vector4 accent, bool strip = false)
    {
        var dl = ImGui.GetWindowDrawList();
        var w = max.X - min.X;
        var h = max.Y - min.Y;
        var count = entries.Length;
        var step = Tau / count;
        var side = !strip && w >= 310f * s;
        var row = MathF.Min((side ? 48f : 39f) * s, h / count);
        var stacked = !strip && !side && h >= (count * 34f + 158f) * s;
        if (stacked) row = MathF.Min(row, (h - 158f * s) / count);
        var radius = side ? MathF.Min((w - 150f * s) / 2f, 104f * s) : 73f * s;
        var center = min + (side ? new Vector2(radius, h * .5f) :
            new Vector2(w * .5f, (h - count * row) * .5f));
        var listY = stacked ? max.Y - row * count : min.Y + (h - row * count) * .5f;
        var tint = Vector4.Lerp(new Vector4(.79f, .84f, .93f, 1), accent, .35f);
        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, .1f);
        if (ImGui.IsWindowAppearing() || previous < 0) opened = ImGui.GetTime();
        var blend = 1f - MathF.Exp(-19f * dt);
        if (previous < 0)
        {
            rotation = -selected * step;
            cursor = selected;
            changed = ImGui.GetTime();
        }
        var over = -1;
        var overHub = false;
        var requested = selected;
        if (side || stacked)
        {
            ImGui.SetCursorScreenPos(center - new Vector2(radius));
            bool click = ImGui.InvisibleButton("##dial", new Vector2(2 * radius));
            if (ImGui.IsItemHovered())
            {
                var mouse = ImGui.GetMousePos() - center;
                float r = mouse.Length() / radius;
                if (r <= .47f)
                {
                    overHub = true;
                    ImGui.SetTooltip("Rubrique suivante");
                    if (click) requested = (selected + 1) % count;
                }
                else if (r <= 1f && r >= .56f)
                {
                    var angle = MathF.Atan2(mouse.Y, mouse.X) - rotation;
                    over = ((int)MathF.Round(angle / step) % count + count) % count;
                    ImGui.SetTooltip(entries[over].Label);
                    if (click) requested = over;
                }
                if (overHub || over >= 0) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                wheel += ImGui.GetIO().MouseWheel;
                if (MathF.Abs(wheel) >= 1f)
                {
                    requested = (selected + count - Math.Sign(wheel)) % count;
                    wheel = 0;
                }
            }
            else wheel = 0;
        }

        // Les zones cliquables restent stables pendant le déplacement des cartes.
        Span<Vector2> starts = stackalloc Vector2[count];
        Span<Vector2> ends = stackalloc Vector2[count];
        for (int i = 0; i < count; ++i)
        {
            float offset = (i - (count - 1) * .5f) / (count * .5f);
            float left = side ? 2 * radius + (24f - 19f * offset * offset) * s : 0f;
            starts[i] = strip ? min + new Vector2(i * w / count, 0) :
                new Vector2(min.X + left, listY + row * i + 2f * s);
            ends[i] = strip ? min + new Vector2((i + 1) * w / count - 3 * s, h) :
                new Vector2(max.X - 4f * s, listY + row * (i + 1) - 2f * s);
            ImGui.SetCursorScreenPos(starts[i]);
            ImGui.PushID(i);
            if (ImGui.InvisibleButton("##section", ends[i] - starts[i]))
                requested = i;
            if (ImGui.IsItemHovered() || ImGui.IsItemFocused())
            {
                over = i;
                if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            ImGui.PopID();
        }
        if (requested != previous)
        {
            previous = requested;
            changed = ImGui.GetTime();
        }
        // Utiliser le chemin angulaire le plus court, y compris au passage de la dernière page à la première.
        rotation = MathF.IEEERemainder(rotation + MathF.IEEERemainder(-step * requested - rotation, Tau) * blend, Tau);
        cursor += (requested - cursor) * blend;
        for (int i = 0; i < count; ++i) hover[i] += ((over == i ? 1f : 0f) - hover[i]) * blend;

        hubHeat += ((overHub ? 1f : 0f) - hubHeat) * blend;
        if (side || stacked)
        {
            DrawWheel(center, radius, rotation, requested, tint, s);
            if (side)
            {
                var a = center + new Vector2(radius, 0);
                var b = new Vector2(starts[requested].X, listY + row * (cursor + .5f));
                var mid = (a.X + b.X) * .5f;
                dl.AddBezierCubic(a, new Vector2(mid, a.Y), new Vector2(mid, b.Y), b, Ink(tint with { W = .65f }), 1.3f * s, 24);
                dl.AddCircleFilled(a, 2.5f * s, Ink(tint), 12);
            }
        }

        for (int i = 0; i < count; i++)
        {
            var focus = MathF.Max(0, 1 - MathF.Abs(cursor - i));
            var hot = hover[i];
            var delay = .014f * i;
            var enter = Math.Clamp(((float)(ImGui.GetTime() - opened) - delay) / .20f, 0f, 1f);
            var shift = (1 - enter) * (1 - enter) * 9f;
            var a = starts[i] + new Vector2(strip ? 0 : ((1 - focus) * (4 - 4 * hot) + shift) * s, 0);
            var b = ends[i] + new Vector2(strip ? 0 : shift * s, 0);
            float rounding = 9f * s;
            dl.AddRectFilled(a, b, White(.035f + .065f * hot + .085f * focus), rounding);
            dl.AddRect(a, b, Ink(tint with { W = .055f + .38f * focus + .13f * hot }), rounding);
            var color = Vector4.Lerp(new Vector4(.72f,.73f,.77f,1), Vector4.One, MathF.Max(hot, focus));
            float y = (a.Y + b.Y) * .5f;
            var text = entries[i].Label;
            var size = ImGui.CalcTextSize(text);
            bool showIcon = b.X - a.X >= size.X + 43f * s;
            if (showIcon)
                Glyph(entries[i].Icon, new Vector2(a.X + 18f * s, y), 14f * s, i == requested ? tint : color);
            float x = showIcon ? a.X + 35f * s : (a.X + b.X - size.X) * .5f;
            if (size.X > b.X - a.X - 4f * s)
            {
                Glyph(entries[i].Icon, (a + b) / 2, 15f * s, color);
                if (over == i) ImGui.SetTooltip(text);
            }
            else dl.AddText(new Vector2(MathF.Round(x), MathF.Round(y - size.Y * .5f)), Ink(color), text);
        }
        if (side && h > MathF.Max(2 * radius, count * row) + 86 * s)
        {
            const string help = "Molette ou clic pour naviguer";
            var size = ImGui.CalcTextSize(help);
            if (size.X < w)
                dl.AddText(new Vector2(min.X + (w - size.X) * .5f, max.Y - size.Y - 6 * s), White(.63f), help);
        }
        return requested;
    }

    private void DrawWheel(Vector2 c, float r, float angle, int selected, Vector4 tint, float s)
    {
        var dl = ImGui.GetWindowDrawList();
        float step = Tau / entries.Length;
        dl.AddCircleFilled(c, r, Shadow(.18f), 96);
        dl.AddCircle(c, r, White(.12f), 96);
        for (int i = 0; i < entries.Length; i++)
        {
            var mid = angle + step * i;
            var start = mid - step * .5f + .029f;
            var end = mid + step * .5f - .029f;
            var fill = i == selected ? Vector4.Lerp(new Vector4(.21f,.22f,.25f,1), tint, .24f)
                : new Vector4(.21f,.215f,.24f,1);
            dl.PathArcTo(c, r * .8f, start, end, 28);
            dl.PathStroke(Ink(Vector4.Lerp(fill, Vector4.One, hover[i] * .12f)), ImDrawFlags.None, r * .36f);
            if (i == selected)
            {
                dl.PathArcTo(c, r * .98f, start, end, 28);
                dl.PathStroke(Ink(tint), ImDrawFlags.None, 1.7f * s);
                for (int j = 0; j < 20; j++)
                {
                    float tick = start + (end - start) * (j + .5f) / 20;
                    dl.AddLine(c + Unit(tick) * r * .90f, c + Unit(tick + .018f) * r * .96f, White(.22f), s);
                }
            }
            Glyph(entries[i].Icon, c + Unit(mid) * r * .79f, r * .18f,
                i == selected ? Vector4.One : Vector4.Lerp(new Vector4(.67f,.68f,.73f,1), Vector4.One, hover[i]));
        }

        var cap = r * (.44f + .025f * hubHeat);
        for (int i = 5; i > 0; i--)
            dl.AddCircleFilled(c + new Vector2(0, s * 3), cap + i * s * 1.6f, Shadow(.085f), 64);
        dl.AddCircleFilled(c, cap, Ink(new Vector4(.78f,.77f,.76f,1)), 64);
        dl.AddCircle(c, cap, White(.87f), 64, 1.4f * s);
        dl.AddCircle(c, cap * .81f, Shadow(.64f), 64, 1.5f * s);
        dl.AddCircleFilled(c - new Vector2(0, s), cap * .77f, Ink(new Vector4(.94f,.935f,.93f,1)), 64);
        dl.AddCircle(c, cap * .72f, Shadow(.14f), 64);
        for (int i = -1; i <= 1; i++)
        {
            var pos = c + new Vector2(0, i * cap * .14f);
            var half = new Vector2(cap * .2f, 0);
            dl.AddLine(pos - half, pos + half, Shadow(.75f), 1.7f * s);
        }
    }
}