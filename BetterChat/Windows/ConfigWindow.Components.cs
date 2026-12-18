using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace BetterChat.Windows;

/// <summary>Composants visuels des réglages : sections, interrupteurs, sélecteurs, boutons...</summary>
public sealed partial class ConfigWindow
{
    // ------------------------------------------------------------------ Palette

    private static readonly Vector4 WindowBg = new(0.071f, 0.078f, 0.106f, 0.97f);
    private static readonly Vector4 CardBg = new(0.110f, 0.118f, 0.153f, 1f);
    private static readonly Vector4 CardBgHover = new(0.205f, 0.213f, 0.265f, 1f);
    private static readonly Vector4 InputBg = new(0.157f, 0.165f, 0.212f, 1f);
    private static readonly Vector4 InputBgHover = new(0.205f, 0.213f, 0.265f, 1f);
    private static readonly Vector4 Line = new(1f, 1f, 1f, 0.075f);
    private static readonly Vector4 HoverOverlay = new(1f, 1f, 1f, 0.05f);
    private static readonly Vector4 TextMain = new(0.93f, 0.94f, 0.97f, 1f);
    private static readonly Vector4 TextDim = new(0.60f, 0.63f, 0.71f, 1f);
    private static readonly Vector4 TextFaint = new(0.52f, 0.55f, 0.63f, 1f);
    private static readonly Vector4 White = new(1f, 1f, 1f, 1f);
    private static readonly Vector4 Success = new(0.38f, 0.85f, 0.56f, 1f);
    private static readonly Vector4 Danger = new(1f, 0.47f, 0.47f, 1f);

    private Vector4 Accent => Cfg.AccentColor with { W = 1f };
    private Vector4 AccentSoft => Cfg.AccentColor with { W = 0.20f };
    private Vector4 AccentBorder => Cfg.AccentColor with { W = 0.60f };

    private static readonly Vector4 DarkInk = new(0.07f, 0.06f, 0.10f, 1f);

    /// <summary>Couleur du texte posé sur la couleur d'accent : sombre si l'accent est clair (blanc...), blanc sinon.</summary>
    private Vector4 OnAccent
    {
        get
        {
            var a = Accent;
            var luminance = 0.2126f * a.X + 0.7152f * a.Y + 0.0722f * a.Z;
            return luminance > 0.6f ? DarkInk : White;
        }
    }

    private static float PanelRounding => 7f * S;
    private static float PanelGap => 14f * S;

    private static float S => ImGuiHelpers.GlobalScale;
    private static uint Col(Vector4 color) => ImGui.GetColorU32(color);
    private static float FrameH => ImGui.GetFrameHeight();
    private static float ItemSpacing => ImGui.GetStyle().ItemSpacing.X;

    private float pageWidth;

    // ------------------------------------------------------------------ Mesures

    private static float TextWidth(string text) => ImGui.CalcTextSize(text).X;

    internal static Vector2 IconSize(FontAwesomeIcon icon, float scale = 1f)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
            return ImGui.CalcTextSize(icon.ToIconString()) * scale;
    }

    // Interrupteur compact : piste de 60 % de la hauteur d'une ligne, 1,75 fois plus large que haute.
    private static float SwitchTrackH => MathF.Round(FrameH * .62f);
    private static Vector2 SwitchSize => new(MathF.Round(SwitchTrackH * 1.8f), FrameH);

    private static Vector2 ButtonSize(string label, FontAwesomeIcon? icon = null)
    {
        var width = TextWidth(label) + 24 * S;
        if (icon is { } i)
            width += IconSize(i).X + 8 * S;
        return new Vector2(width, FrameH);
    }

    // ------------------------------------------------------------------ Dessin de base

    /// <summary>
    /// Centre le dessin réel de l'icône : la boîte d'un caractère de police n'est pas centrée sur son dessin,
    /// ce qui décalait les icônes de un ou deux pixels dans leur bouton.
    /// </summary>
    internal static void DrawIconCentered(FontAwesomeIcon icon, Vector2 min, Vector2 max, Vector4 color, float scale = 1f)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var (position, _) = PlaceIcon(icon, min, max, scale);
            if (scale == 1f)
                ImGui.GetWindowDrawList().AddText(position, Col(color), icon.ToIconString());
            else
                ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize() * scale, position, Col(color), icon.ToIconString());
        }
    }

    /// <summary>Le centre réel du dessin de l'icône une fois placée : c'est sur lui qu'un fond doit se centrer.</summary>
    internal static Vector2 IconVisualCenter(FontAwesomeIcon icon, Vector2 min, Vector2 max, float scale = 1f)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var (position, middle) = PlaceIcon(icon, min, max, scale);
            return position + middle;
        }
    }

    /// <summary>Taille réelle du dessin de l'icône, sans les marges de sa police.</summary>
    internal static Vector2 IconGlyphSize(FontAwesomeIcon icon, float scale) => IconGlyphSize(icon) * scale;

    internal static unsafe Vector2 IconGlyphSize(FontAwesomeIcon icon)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var font = ImGui.GetFont();
            var glyph = font.FindGlyph((char)icon);
            if (glyph == null || font.FontSize <= 0f)
                return ImGui.CalcTextSize(icon.ToIconString());

            return new Vector2(glyph->X1 - glyph->X0, glyph->Y1 - glyph->Y0) * (ImGui.GetFontSize() / font.FontSize);
        }
    }

    /// <summary>
    /// Position d'écriture de l'icône (sur un pixel entier, pour rester nette) et milieu de son dessin par rapport à
    /// cette position. La police des icônes doit être active.
    /// </summary>
    private static unsafe (Vector2 Position, Vector2 Middle) PlaceIcon(FontAwesomeIcon icon, Vector2 min, Vector2 max, float drawScale = 1f)
    {
        var font = ImGui.GetFont();
        var glyph = font.FindGlyph((char)icon);

        Vector2 middle;
        if (glyph != null && font.FontSize > 0f)
        {
            var scale = ImGui.GetFontSize() * drawScale / font.FontSize;
            middle = new Vector2(glyph->X0 + glyph->X1, glyph->Y0 + glyph->Y1) * scale / 2f;
        }
        else
        {
            middle = ImGui.CalcTextSize(icon.ToIconString()) * drawScale / 2f;
        }

        var position = (min + max) / 2f - middle;
        return (new Vector2(MathF.Round(position.X), MathF.Round(position.Y)), middle);
    }

    /// <summary>
    /// Milieu du dessin des majuscules de la police active, depuis le haut de la ligne : le centre visuel du texte,
    /// plus bas que le milieu de sa case (qui garde de la place pour les accents).
    /// </summary>
    private static unsafe float CapMiddle()
    {
        var font = ImGui.GetFont();
        var glyph = font.FindGlyph('E');
        if (glyph == null || font.FontSize <= 0f)
            return ImGui.GetTextLineHeight() / 2f;

        var scale = ImGui.GetFontSize() / font.FontSize;
        return (glyph->Y0 + glyph->Y1) * scale / 2f;
    }

    /// <summary>Icône + texte centrés dans un rectangle.</summary>
    private static void DrawIconLabel(FontAwesomeIcon? icon, string label, Vector2 min, Vector2 max, Vector4 color)
    {
        var drawList = ImGui.GetWindowDrawList();
        var textSize = ImGui.CalcTextSize(label);
        var iconSize = icon is { } i ? IconSize(i) : Vector2.Zero;
        var gap = icon.HasValue && label.Length > 0 ? 8f * S : 0f;
        var total = iconSize.X + gap + textSize.X;
        var x = min.X + (max.X - min.X - total) / 2f;
        var centerY = (min.Y + max.Y) / 2f;

        if (icon is { } ic)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
                drawList.AddText(new Vector2(x, centerY - iconSize.Y / 2f), Col(color), ic.ToIconString());
        }

        drawList.AddText(new Vector2(x + iconSize.X + gap, centerY - textSize.Y / 2f), Col(color), label);
    }

    private static void TextDimmed(string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, TextDim))
            ImGui.TextWrapped(text);
    }

    private static void IconText(FontAwesomeIcon icon, Vector4 color)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, color))
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextUnformatted(icon.ToIconString());
    }

    // ------------------------------------------------------------------ Mise en page

    // Une seule colonne, sans cadre imbriqué. Respecter les marges de la page pour les textes longs.
    private void Block(Action content)
    {
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + pageWidth);
        try { content(); }
        finally
        {
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
        }
    }

    private void SectionTitle(string title, string? right = null, Vector4? tint = null)
    {
        ImGui.Spacing();
        var label = title.ToUpperInvariant();
        var start = ImGui.GetCursorPosX();
        ImGui.TextColored(White, label);
        if (!string.IsNullOrEmpty(right))
        {
            float room = pageWidth - TextWidth(label) - 16f * S;
            if (TextWidth(right) <= room)
                ImGui.SameLine(start + pageWidth - TextWidth(right));
            ImGui.PushTextWrapPos(start + pageWidth);
            using (ImRaii.PushColor(ImGuiCol.Text, tint ?? TextDim))
                ImGui.TextUnformatted(right);
            ImGui.PopTextWrapPos();
        }
        var p = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(p, p + new Vector2(pageWidth, 0), Col(Line));
        ImGui.Dummy(new Vector2(pageWidth, 1));
    }

    private static Vector2 ChipSize(string text) => new(TextWidth(text) + 24f * S, MathF.Round(ImGui.GetTextLineHeight() + 10f * S));

    /// <summary>Étiquette en forme de pilule, sur un fond légèrement plus clair que le panneau.</summary>
    private static void Chip(string text, Vector4? color = null)
    {
        var size = ChipSize(text);
        var min = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, min + size, Col(InputBg), size.Y / 2f);
        drawList.AddText(min + new Vector2(12f * S, MathF.Round((size.Y - ImGui.GetTextLineHeight()) / 2f)), Col(color ?? TextMain), text);
        ImGui.Dummy(size);
    }

    /// <summary>Ligne de réglage : texte à gauche, contrôle aligné à droite et centré verticalement.</summary>
    private void Row(Action left, float controlWidth, Action? control, float? controlHeight = null)
    {
        var start = ImGui.GetCursorPos();
        var gap = control != null ? 16f * S : 0f;
        var leftWidth = pageWidth - controlWidth - gap;

        ImGui.PushTextWrapPos(start.X + leftWidth);
        ImGui.BeginGroup();
        ImGui.AlignTextToFramePadding();
        left();
        ImGui.EndGroup();
        ImGui.PopTextWrapPos();

        var height = controlHeight ?? FrameH;
        var rowHeight = Math.Max(ImGui.GetItemRectSize().Y, height);

        if (control != null)
        {
            ImGui.SetCursorPos(new Vector2(start.X + pageWidth - controlWidth, start.Y + (rowHeight - height) / 2f));
            ImGui.BeginGroup();
            control();
            ImGui.EndGroup();
        }

        ImGui.SetCursorPos(new Vector2(start.X, start.Y + rowHeight));
        ImGui.Dummy(new Vector2(pageWidth, 0));
    }

    private void SettingRow(string title, string? description, float controlWidth, Action? control, float? controlHeight = null) =>
        Row(() =>
        {
            ImGui.TextUnformatted(title);
            if (!string.IsNullOrEmpty(description))
                TextDimmed(description);
        }, controlWidth, control, controlHeight);

    private bool ToggleRow(string title, string? description, bool value, Action<bool> setter)
    {
        bool changed = Switch($"##sw_{title}", ref value);
        if (changed) setter(value);
        ImGui.SameLine(0, 10f * S);
        ImGui.BeginGroup();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
        if (!string.IsNullOrEmpty(description)) TextDimmed(description);
        ImGui.EndGroup();
        return changed;
    }

    private void SliderLabel(string title, string? description)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
        if (!string.IsNullOrEmpty(description))
        {
            if (TextWidth(title) + TextWidth(description) + ItemSpacing <= pageWidth)
                ImGui.SameLine();
            TextDimmed(description);
        }
        ImGui.SetNextItemWidth(pageWidth);
    }

    private bool SliderRow(string title, string? description, float value, float min, float max, string format, Action<float> setter)
    {
        SliderLabel(title, description);
        if (!ImGui.SliderFloat($"##sl_{title}", ref value, min, max, format)) return false;
        setter(value);
        return true;
    }

    private bool SliderIntRow(string title, string? description, int value, int min, int max, Action<int> setter)
    {
        SliderLabel(title, description);
        if (!ImGui.SliderInt($"##sli_{title}", ref value, min, max)) return false;
        setter(value);
        return true;
    }

    private bool ColorRow(string title, string? description, Vector4 value, Action<Vector4> setter)
    {
        bool changed = ImGui.ColorEdit4($"##col_{title}", ref value,
            ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel);
        if (changed) setter(value);
        ImGui.SameLine(0, 10f * S);
        ImGui.BeginGroup();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
        if (!string.IsNullOrEmpty(description)) TextDimmed(description);
        ImGui.EndGroup();
        return changed;
    }

    /// <summary>
    /// Ligne repliable dans un panneau : un clic sur son titre l'ouvre ou la ferme. Le chevron tourne, le texte de
    /// droite (un compteur, par exemple) reste visible fermé. Un trait la sépare de la précédente. Renvoie le nouvel état.
    /// </summary>
    private bool FoldingRow(string id, string title, string? right, bool open, bool separator, Action content)
    {
        var drawList = ImGui.GetWindowDrawList();
        if (separator)
        {
            var p = ImGui.GetCursorScreenPos();
            drawList.AddLine(p, p + new Vector2(pageWidth, 0f), Col(Line));
            ImGui.Dummy(new Vector2(pageWidth, 4f * S));
        }

        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(pageWidth, FrameH + 4f * S);
        if (ImGui.InvisibleButton(id, size))
            open = !open;

        var hovered = ImGui.IsItemHovered();
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var textY = MathF.Round(min.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f);
        drawList.AddText(new Vector2(min.X, textY), Col(hovered ? White : TextMain), title);

        // Le chevron pointe vers la droite fermé, vers le bas ouvert.
        var turn = Animate(ImGui.GetID(id + "turn"), open ? 1f : 0f, 20f);
        var chevronMax = min + size;
        var chevronMin = new Vector2(chevronMax.X - size.Y, min.Y);
        DrawChevron(drawList, (chevronMin + chevronMax) / 2f, 4f * S, turn, hovered ? TextMain : TextDim);

        if (right != null)
        {
            var chip = ChipSize(right);
            ImGui.SetCursorScreenPos(new Vector2(chevronMin.X - 4f * S - chip.X, min.Y + (size.Y - chip.Y) / 2f));
            Chip(right, TextDim);
            ImGui.SetCursorScreenPos(new Vector2(min.X, min.Y + size.Y));
        }

        if (open)
        {
            ImGui.Dummy(new Vector2(0, 2f * S));
            content();
            ImGui.Dummy(new Vector2(0, 4f * S));
        }

        return open;
    }

    /// <summary>Un chevron dessiné au trait, tourné de 0 (vers la droite) à 1 (vers le bas).</summary>
    private static void DrawChevron(ImDrawListPtr drawList, Vector2 center, float half, float turn, Vector4 color)
    {
        var angle = turn * MathF.PI / 2f;
        var cos = MathF.Cos(angle);
        var sin = MathF.Sin(angle);
        Vector2 Turn(Vector2 p) => center + new Vector2(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);

        var a = Turn(new Vector2(-half / 2f, -half));
        var b = Turn(new Vector2(half / 2f, 0f));
        var c = Turn(new Vector2(-half / 2f, half));
        var thickness = MathF.Max(1.5f * S, 1f);
        drawList.AddLine(a, b, Col(color), thickness);
        drawList.AddLine(b, c, Col(color), thickness);
    }


    // ------------------------------------------------------------------ Contrôles

    /// <summary>Interrupteur arrondi (remplace la case à cocher).</summary>
    private bool Switch(string id, ref bool value)
    {
        var size = SwitchSize;
        var min = ImGui.GetCursorScreenPos();
        var key = ImGui.GetID(id);
        var clicked = ImGui.InvisibleButton(id, size);
        if (clicked)
            value = !value;

        var hovered = ImGui.IsItemHovered();
        var trackH = SwitchTrackH;
        var trackMin = new Vector2(min.X, min.Y + (size.Y - trackH) / 2f);
        var trackMax = trackMin + new Vector2(size.X, trackH);
        var off = hovered ? new Vector4(0.29f, 0.30f, 0.36f, 1f) : new Vector4(0.23f, 0.24f, 0.29f, 1f);

        // Le bouton rond glisse et la couleur se fond d'un état à l'autre.
        var t = Animate(key, value ? 1f : 0f, 20f);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(trackMin, trackMax, Col(Vector4.Lerp(off, White, t)), trackH / 2f);
        var radius = trackH / 2f - 2.5f * S;
        var knobX = trackMin.X + trackH / 2f + (size.X - trackH) * t;
        drawList.AddCircleFilled(new Vector2(knobX, (trackMin.Y + trackMax.Y) / 2f), radius, Col(Vector4.Lerp(White, DarkInk, t)));
        return clicked;
    }

    /// <summary>Bouton principal ou secondaire, avec icône.</summary>
    private bool FancyButton(string id, string label, FontAwesomeIcon? icon, Vector2 size, bool primary, bool danger = false)
    {
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        var drawList = ImGui.GetWindowDrawList();

        if (primary)
        {
            var bg = held ? TextDim : hovered ? TextMain : White;
            drawList.AddRectFilled(min, max, Col(bg), size.Y / 2f);
            DrawIconLabel(icon, label, min, max, DarkInk);
        }
        else
        {
            // Pilule discrète, comme les étiquettes.
            var rounding = (max.Y - min.Y) / 2f;
            drawList.AddRectFilled(min, max, Col(held ? AccentSoft : hovered ? InputBgHover : InputBg), rounding);
            DrawIconLabel(icon, label, min, max, hovered && danger ? Danger : TextMain);
        }

        return clicked;
    }

    /// <summary>Bouton icône sans fond (fond léger au survol).</summary>
    private bool IconButton(string id, FontAwesomeIcon icon, bool disabled = false, bool active = false, Vector4? hoverColor = null)
    {
        var size = new Vector2(FrameH, FrameH);
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size) && !disabled;
        var hovered = ImGui.IsItemHovered() && !disabled;
        var drawList = ImGui.GetWindowDrawList();

        if (active)
            drawList.AddCircleFilled(min + size / 2f, size.X / 2f, Col(AccentSoft), 32);
        else if (hovered)
            drawList.AddCircleFilled(min + size / 2f, size.X / 2f, Col(InputBg), 32);

        var color = disabled ? TextDim with { W = 0.30f }
            : active ? Accent
            : hovered ? hoverColor ?? TextMain
            : TextDim;
        DrawIconCentered(icon, min, min + size, color);
        return clicked;
    }

    /// <summary>Sélecteur segmenté (onglets en forme de pilule).</summary>
    private int Segmented(string id, IReadOnlyList<string> items, int selected, float? width = null)
    {
        var w = width ?? pageWidth;
        var h = FrameH + 6f * S;
        var inset = 3f * S;
        var startLocal = ImGui.GetCursorPos();
        var start = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        // Le fond clair glisse vers le choix actif.
        var outer = 8f * S;
        var inner = 6f * S;
        drawList.AddRectFilled(start, start + new Vector2(w, h), Col(CardBg), outer);
        drawList.AddRect(start, start + new Vector2(w, h), Col(Line), outer);

        var segmentW = (w - inset * 2) / items.Count;
        var slide = Animate(ImGui.GetID(id), selected, 18f);
        var pillMin = start + new Vector2(inset + slide * segmentW, inset);
        var pillMax = pillMin + new Vector2(segmentW, h - inset * 2);
        drawList.AddRectFilled(pillMin, pillMax, Col(White), inner);

        for (var i = 0; i < items.Count; i++)
        {
            var min = start + new Vector2(inset + i * segmentW, inset);
            var max = min + new Vector2(segmentW, h - inset * 2);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"{id}_{i}", max - min))
                selected = i;

            var hovered = ImGui.IsItemHovered();
            var active = i == selected;
            if (!active && hovered)
                drawList.AddRectFilled(min, max, Col(HoverOverlay), inner);

            // Le texte du choix suit la pilule : sombre dessus, gris à côté.
            var over = Math.Clamp(1f - MathF.Abs(slide - i), 0f, 1f);
            var color = Vector4.Lerp(hovered ? TextMain : TextDim, DarkInk, over);
            DrawIconLabel(null, items[i], min, max, color);
        }

        ImGui.SetCursorPos(new Vector2(startLocal.X, startLocal.Y + h));
        ImGui.Dummy(new Vector2(w, 0));
        return selected;
    }

    /// <summary>Pastille arrondie (statut, étiquette).</summary>
    private void Pill(string text, Vector4 color, bool dot = false, bool centerInFrame = false)
    {
        var p = ImGui.GetCursorScreenPos();
        var textSize = ImGui.CalcTextSize(text);
        var padX = 8f * S;
        var h = textSize.Y + 5f * S;
        var dotW = dot ? 12f * S : 0f;
        var w = textSize.X + padX * 2 + dotW;
        var top = centerInFrame ? p.Y + (FrameH - h) / 2f : p.Y;
        var min = new Vector2(p.X, top);
        var max = min + new Vector2(w, h);
        var drawList = ImGui.GetWindowDrawList();

        drawList.AddRectFilled(min, max, Col(color with { W = 0.14f }), h / 2f);
        drawList.AddRect(min, max, Col(color with { W = 0.45f }), h / 2f);
        if (dot)
            drawList.AddCircleFilled(new Vector2(min.X + padX + 3f * S, min.Y + h / 2f), 3f * S, Col(color));
        drawList.AddText(new Vector2(min.X + padX + dotW, min.Y + 2.5f * S), Col(color), text);

        ImGui.Dummy(new Vector2(w, centerInFrame ? FrameH : h));
    }
}
