using System;
using System.IO;
using Dalamud.Interface.ManagedFontAtlas;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Powerl3ss.Settings;

/// <summary>Cadran autonome, partagé en source pour que chaque plugin reste installable seul.</summary>
internal sealed class SettingsDial : IDisposable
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

    internal SettingsDial(IFontAtlas atlas, params (FontAwesomeIcon Icon, string Label)[] entries)
    {
        this.entries = entries;
        hover = new float[entries.Length];
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguisb.ttf");
        fonts = new[]
        {
            BuildFont(atlas, path, 24f),
            BuildFont(atlas, path, 20f),
            BuildFont(atlas, path, 17f),
            BuildFont(atlas, path, 14f),
        };
    }

    private readonly IFontHandle[] fonts;

    // Chaque taille est rastérisée par l'atlas de Dalamud, jamais redimensionnée au dessin.
    private static IFontHandle BuildFont(IFontAtlas atlas, string path, float px) =>
        atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
        {
            if (!File.Exists(path))
            {
                tk.AddDalamudDefaultFont(px);
                return;
            }

            var config = new SafeFontConfig
            {
                SizePx = px,
                GlyphRanges = new ushort[] { 0x20, 0xFF, 0 },
                PixelSnapH = true,
                OversampleH = 1,
                OversampleV = 1,
            };
            tk.Font = tk.AddFontFromFile(path, config);
        }));

    public void Dispose()
    {
        foreach (var font in fonts) font.Dispose();
    }

    // Mesurer l'encre plutôt que la hauteur de ligne, qui inclut des marges asymétriques.
    private static unsafe Vector4 Bounds(string text)
    {
        var font = ImGui.GetFont();
        float scale = ImGui.GetFontSize() / font.FontSize;
        float x = 0, left = float.MaxValue, top = float.MaxValue;
        float right = float.MinValue, bottom = float.MinValue;
        foreach (var ch in text)
        {
            var glyph = font.FindGlyph(ch);
            if (glyph == null) continue;
            if (ch != ' ')
            {
                left = MathF.Min(left, x + glyph->X0);
                top = MathF.Min(top, glyph->Y0);
                right = MathF.Max(right, x + glyph->X1);
                bottom = MathF.Max(bottom, glyph->Y1);
            }
            x += glyph->AdvanceX;
        }
        return new Vector4(left, top, right, bottom) * scale;
    }

    private static void DrawLine(string text, Vector4 box, Vector2 center)
    {
        float x = MathF.Round(center.X - (box.X + box.Z) * .5f);
        float y = MathF.Round(center.Y - (box.Y + box.W) * .5f);
        ImGui.GetWindowDrawList().AddText(new Vector2(x, y), Ink(new Vector4(.12f, .13f, .16f, 1)), text);
    }

    private static bool Fits(float width, float height, float diameter) =>
        width * width + height * height <= diameter * diameter;

    private static bool TryLabel(string label, Vector2 center, float diameter)
    {
        var box = Bounds(label);
        if (Fits(box.Z - box.X, box.W - box.Y, diameter))
        {
            DrawLine(label, box, center);
            return true;
        }

        // Laisser les mots et les accents entiers sur les cadrans compacts.
        if (label != "Prix affichés") return false;
        var a = Bounds("Prix");
        var b = Bounds("affichés");
        float gap = MathF.Ceiling(ImGui.GetFontSize() * .18f);
        float height = (a.W - a.Y) + gap + (b.W - b.Y);
        if (!Fits(MathF.Max(a.Z - a.X, b.Z - b.X), height, diameter)) return false;
        DrawLine("Prix", a, center - new Vector2(0, (gap + b.W - b.Y) * .5f));
        DrawLine("affichés", b, center + new Vector2(0, (gap + a.W - a.Y) * .5f));
        return true;
    }

    private void DrawLabel(string label, Vector2 center, float radius)
    {
        float diameter = radius * 1.31f;
        foreach (var font in fonts)
        {
            if (!font.Available) continue;
            using var scope = font.Push();
            if (TryLabel(label, center, diameter)) return;
        }

        // Secours pendant une reconstruction de l'atlas ou si une police est indisponible.
        if (TryLabel(label, center, diameter)) return;
        var extent = ImGui.CalcTextSize(label);
        float ratio = Math.Min(1f, diameter / Math.Max(1f, extent.Length()));
        var pos = center - extent * (.5f * ratio);
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize() * ratio,
            new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y)), Shadow(.92f), label);
    }

    private static Vector2 Unit(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
    private static uint Ink(Vector4 color) => ImGui.GetColorU32(color);

    private static uint White(float a) => Ink(new Vector4(1, 1, 1, a));
    private static uint Shadow(float a) => Ink(new Vector4(0, 0, 0, a));

    // Palette commune (voir Tip) : carbone, clair, gris, filets.
    private static readonly Vector4 Carbon = new(0.059f, 0.055f, 0.071f, 1f);
    private static readonly Vector4 Mist = new(0.965f, 0.973f, 0.969f, 1f);
    private static readonly Vector4 Graphite = new(0.698f, 0.698f, 0.698f, 1f);
    private static readonly Vector4 Rule = Mist with { W = 0.18f };

    // Dessin à la résolution de l'écran, sans rééchantillonnage de la police d'icônes.
    // Les coordonnées suivent une grille de 24 unités. Le centre reste calé sur les pixels.
    private static void Glyph(FontAwesomeIcon icon, Vector2 center, float size, Vector4 color)
    {
        var dl = ImGui.GetWindowDrawList();
        var ink = Ink(color);
        float k = MathF.Round(size) / 24f;
        float pen = MathF.Max(1.35f, 1.8f * k);
        var origin = new Vector2(MathF.Round(center.X), MathF.Round(center.Y)) - new Vector2(12f * k);
        Vector2 P(float x, float y) => origin + new Vector2(x, y) * k;
        void Line(float x, float y, float u, float v) => dl.AddLine(P(x,y), P(u,v), ink, pen);
        void Dot(float x, float y, float r) => dl.AddCircleFilled(P(x,y), r * k, ink, 12);
        void Ring(float x, float y, float r) => dl.AddCircle(P(x,y), r * k, ink, 28, pen);
        void At(float x, float y) => dl.PathLineTo(P(x,y));
        void Curve(float a, float b, float d, float e, float x, float y) =>
            dl.PathBezierCubicCurveTo(P(a,b), P(d,e), P(x,y), 10);
        void Stroke(bool closed = false) => dl.PathStroke(ink, closed ? ImDrawFlags.Closed : ImDrawFlags.None, pen);

        switch (icon)
        {
            case FontAwesomeIcon.Home:
                At(3,10); At(11,3.5f); Curve(11.6f,3,12.4f,3,13,3.5f); At(21,10);
                At(21,19); Curve(21,20,20,21,19,21); At(15,21); At(15,14);
                At(9,14); At(9,21); At(5,21); Curve(4,21,3,20,3,19); Stroke(true);
                break;
            case FontAwesomeIcon.Columns:
                dl.AddRect(P(2,4), P(22,20), ink, 3*k, ImDrawFlags.None, pen);
                Line(2,9,22,9); Line(10,9,10,20);
                break;
            case FontAwesomeIcon.MapMarkedAlt:
                At(3,7); At(3,21); At(9,18); At(15,21); At(21,18); At(21,7); Stroke();
                At(12,16); Curve(10,14,6.5f,10.5f,6.5f,7.5f); Curve(6.5f,.2f,17.5f,.2f,17.5f,7.5f);
                Curve(17.5f,10.5f,14,14,12,16); Stroke(); Dot(12,7.5f,1.8f);
                break;
            case FontAwesomeIcon.Palette:
                At(12,2); Curve(6,2,2,6.5f,2,12); Curve(2,18,6.6f,22,12,22);
                Curve(17,22,10,15,16,15); At(18,15); Curve(25,15,22,2,12,2); Stroke();
                Dot(6.5f,12,1.25f); Dot(9,7.5f,1.25f); Dot(14,6.5f,1.25f); Dot(18,10,1.25f);
                break;
            case FontAwesomeIcon.Bell:
                At(4,17); Curve(3,16,6,15,6,10); Curve(6,1,18,1,18,10);
                Curve(18,15,21,16,20,17); Stroke(true);
                Line(12,2,12,4); At(9.5f,20); Curve(10.3f,22,13.7f,22,14.5f,20); Stroke();
                break;
            case FontAwesomeIcon.Users:
                Ring(9,8,4); At(2,21); At(2,19); Curve(2,13,16,13,16,19); At(16,21); Stroke();
                At(16,4); Curve(21,5,21,11,16,12); Stroke();
                At(18,15); Curve(21,15.5f,22,17,22,20.5f); Stroke();
                break;
            case FontAwesomeIcon.ShieldAlt:
                At(12,2); At(20.5f,5.5f); At(20.5f,10); Curve(20.5f,16,16,20,12,22);
                Curve(8,20,3.5f,16,3.5f,10); At(3.5f,5.5f); Stroke(true);
                At(8,11); At(11,14); At(16,9); Stroke();
                break;
            case FontAwesomeIcon.InfoCircle:
                Ring(12,12,9.5f); Dot(12,7.5f,1.25f);
                At(10,11); At(12,11); At(12,17); Stroke(); Line(9.5f,17,14.5f,17);
                break;
            case FontAwesomeIcon.Coins:
                At(3,6); Curve(3,1.4f,21,1.4f,21,6); Curve(21,10.6f,3,10.6f,3,6); Stroke();
                for (int i = 0; i < 2; i++)
                {
                    float y = 6 + 5.5f * i;
                    At(3,y); At(3,y+5.5f); Curve(3,y+10,21,y+10,21,y+5.5f); At(21,y); Stroke();
                }
                break;
            case FontAwesomeIcon.BoxOpen:
                At(12,2); At(21,7); At(21,17); At(12,22); At(3,17); At(3,7); Stroke(true);
                At(3,7); At(12,12); At(21,7); Stroke(); Line(12,12,12,22); Line(7.5f,4.5f,16.5f,9.5f);
                break;
            case FontAwesomeIcon.Tasks:
                for (int y = 5; y <= 19; y += 7)
                {
                    At(2,y); At(4,y+2); At(8,y-2); Stroke(); Line(11,y,22,y);
                }
                break;
            case FontAwesomeIcon.Desktop:
                dl.AddRect(P(2,3), P(22,17), ink, 2.5f*k, ImDrawFlags.None, pen);
                Line(12,17,12,21); Line(7,21,17,21);
                break;
            case FontAwesomeIcon.Eye:
                At(1.5f,12); Curve(7,2,17,2,22.5f,12); Curve(17,22,7,22,1.5f,12); Stroke();
                Ring(12,12,3.5f);
                break;
            case FontAwesomeIcon.Times:
                Line(4,4,20,20); Line(4,20,20,4);
                break;
            default:
                Ring(12,12,9); Dot(12,12,2);
                break;
        }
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
        radius *= .94f + .06f * Ease(appeared);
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
                if (Contains(distance, MathF.Abs(MathF.IEEERemainder(angle - i * step, Tau)), step * .5f))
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
        // Plus de couleur d'accent : le clair marque ce qui est choisi, le gris le reste.
        var tint = Mist;
        DrawWheel(c, radius, rotation, opened ? current : -1,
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
            // Liaison en traits droits, comme sur un schéma technique : horizontale, verticale, horizontale.
            dl.PushClipRect(view.WorkPos, view.WorkPos + view.WorkSize, false);
            var link = Ink(Rule with { W = .5f * reveal });
            var ax = MathF.Round(a.X) + .5f;
            var ay = MathF.Round(a.Y) + .5f;
            var mx = MathF.Round(mid) + .5f;
            var ey = MathF.Round(edge.Y) + .5f;
            dl.AddLine(new Vector2(ax, ay), new Vector2(mx, ay), link, 1f);
            dl.AddLine(new Vector2(mx, ay), new Vector2(mx, ey), link, 1f);
            dl.AddLine(new Vector2(mx, ey), new Vector2(MathF.Round(edge.X), ey), link, 1f);
            var dot = MathF.Round(2f * s);
            dl.AddRectFilled(new Vector2(MathF.Round(a.X) - dot, MathF.Round(a.Y) - dot),
                             new Vector2(MathF.Round(a.X) + dot + 1f, MathF.Round(a.Y) + dot + 1f), Ink(Mist with { W = reveal }));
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
            // Filet sur toute la largeur sous l'en-tête.
            list.AddRectFilled(new Vector2(origin.X, line.Y), new Vector2(origin.X + actual.X, line.Y + 1f), Ink(Rule));
            // L'icône, le titre et la croix partagent un axe : le centre visuel des majuscules du titre.
            float textTop = MathF.Round((header - ImGui.GetTextLineHeight()) * .5f);
            var caps = Bounds("E");
            float axis = MathF.Round(textTop + (caps.Y + caps.W) * .5f);
            Glyph(entries[current].Icon, origin + new Vector2(27f * s, axis), HeaderGlyph * s, Graphite);
            list.AddText(origin + new Vector2(MathF.Round(48f * s), textTop), Ink(Graphite), name.ToLowerInvariant() + "  /");
            var crumb = ImGui.CalcTextSize(name.ToLowerInvariant() + "  /  ").X;
            list.AddText(origin + new Vector2(MathF.Round(48f * s + crumb), textTop), Ink(Mist), entries[current].Label);
            ImGui.SetCursorPos(new Vector2(actual.X - 44f * s, axis - 16f * s));
            if (ImGui.InvisibleButton("##back", new Vector2(32f * s)))
            {
                opened = false;
                current = -1;
                return true;
            }
            bool back = ImGui.IsItemHovered();
            if (back) BetterChat.Windows.Tip.Show("Revenir à la roue");
            Glyph(FontAwesomeIcon.Times, origin + new Vector2(actual.X - 28f * s, axis), HeaderGlyph * s,
                  back ? Mist : Graphite);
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

    // Icônes de l'en-tête du panneau, rubrique et croix : 90 % de 18 px, toutes à la même taille.
    private const float HeaderGlyph = 18f * .9f;

    private const float Inner = .60f;
    private const float Outer = .98f;
    private const float Gutter = .011f;
    private const float Corner = 0f; // angles vifs

    // Même profil pour le dessin et la souris : l'espace entre deux touches n'est pas cliquable.
    private static bool Contains(float distance, float offset, float half)
    {
        if (distance < Inner || distance > Outer || offset > half) return false;
        float edge = distance * MathF.Sin(half - offset) - Gutter;
        if (edge < 0) return false;
        float inset = MathF.Min(distance - Inner, Outer - distance);
        if (edge >= Corner || inset >= Corner) return true;
        return (Corner - edge) * (Corner - edge) + (Corner - inset) * (Corner - inset) <= Corner * Corner;
    }

    // Le contour est concave. Un ruban de quadrilatères suit les deux arcs sans combler le centre.
    private static void Segment(ImDrawListPtr dl, Vector2 center, float radius, float mid, float step,
                                float heat, bool active, Vector4 tint, float s)
    {
        // Secteur d'anneau à angles vifs : un arc extérieur, un arc intérieur, et deux bords parallèles au rayon,
        // décalés du même écart des deux côtés. Aucun point en double : le contour lissé n'a ni pointe ni cran.
        int arc = Math.Max(12, (int)MathF.Ceiling(step * radius / (4f * s)));
        Span<Vector2> outer = stackalloc Vector2[arc + 1];
        Span<Vector2> inner = stackalloc Vector2[arc + 1];
        float start = mid - step * .5f;
        float outside = Outer * radius;
        float inside = Inner * radius;
        float gap = Gutter * radius;
        float da = MathF.Asin(gap / outside);
        float db = MathF.Asin(gap / inside);
        for (int j = 0; j <= arc; j++)
        {
            float t = (float)j / arc;
            outer[j] = center + Unit(start + da + t * (step - 2 * da)) * outside;
            inner[j] = center + Unit(start + db + t * (step - 2 * db)) * inside;
        }

        // À plat et opaque : carbone au repos, un peu plus clair au survol, plein clair quand la rubrique est ouverte.
        var fill = active ? Mist : Vector4.Lerp(Carbon, new Vector4(.16f, .16f, .17f, 1f), heat);
        var color = Ink(fill);
        var saved = dl.Flags;
        try
        {
            // Remplissage sans lissage (les jointures internes du ruban resteraient visibles)…
            dl.Flags &= ~ImDrawListFlags.AntiAliasedFill;
            for (int j = 0; j < arc; j++)
                dl.AddQuadFilled(outer[j], outer[j + 1], inner[j + 1], inner[j], color);
        }
        finally { dl.Flags = saved; }

        // …puis le contour lissé, de la couleur du remplissage : les bords sont nets, sans marches d'escalier.
        for (int j = 0; j <= arc; j++) dl.PathLineTo(outer[j]);
        for (int j = arc; j >= 0; j--) dl.PathLineTo(inner[j]);
        dl.PathStroke(color, ImDrawFlags.Closed, 1f);
    }

    private void DrawWheel(Vector2 c, float r, float angle, int selected, Vector4 tint, float s, int over, bool hub)
    {
        var dl = ImGui.GetWindowDrawList();
        float step = Step;
        for (int i = 0; i < entries.Length; i++)
        {
            var mid = angle + step * i;
            Segment(dl, c, r, mid, step, hover[i], i == selected, tint, s);
            Glyph(entries[i].Icon, c + Unit(mid) * r * .79f, r * .167f,
                i == selected ? Carbon : Vector4.Lerp(Graphite, Mist, hover[i]));
        }

        var cap = r * (.465f + .013f * hubHeat);
        for (int i = 5; i > 0; i--)
            dl.AddCircleFilled(c + new Vector2(0, s * 3), cap + i * s * 1.6f, Shadow(.085f), 64);
        dl.AddCircleFilled(c, cap, Ink(new Vector4(.72f,.715f,.71f,1)), 96);
        for (int i = 1; i <= 12; i++)
        {
            float t = i / 12f;
            var center = c - new Vector2(0, .087f * cap * t);
            dl.AddCircleFilled(center, cap * (1 - .095f * t), White(.062f), 96);
        }
        dl.AddCircle(c, cap, White(.87f), 64, 1.4f * s);
        dl.PathArcTo(c, cap, -2.72f, -.57f, 40);
        dl.PathStroke(Ink(new Vector4(1f, .89f, .82f, .84f)), ImDrawFlags.None, 2f * s);
        for (int i = 0; i < 80; i++)
        {
            var axis = Unit(i * Tau / 80 + angle);
            dl.AddLine(c + axis * cap * .81f, c + axis * cap * .85f, Shadow(.35f), s);
        }
        dl.AddCircle(c, cap * .81f, Shadow(.48f), 96, 1.35f * s);
        dl.AddCircleFilled(c - new Vector2(0, s), cap * .77f, Ink(new Vector4(.94f,.935f,.93f,1)), 64);
        dl.AddCircle(c, cap * .72f, Shadow(.14f), 64);
        if (over >= 0 || hub)
        {
            var label = over >= 0 ? entries[over].Label : opened ? "Retour" : "Fermer";
            DrawLabel(label, c, cap);
            return;
        }
        for (int i = -1; i <= 1; i++)
        {
            var pos = c + new Vector2(0, i * cap * .14f);
            var half = new Vector2(cap * .17f, 0);
            dl.AddLine(pos - half, pos + half, Shadow(.74f), 1.9f * s);
        }
    }
}