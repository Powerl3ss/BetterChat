using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace BetterChat.Windows;

/// <summary>
/// Palette et petits dessins communs au HUD et aux réglages, dans le style commun à tous les plugins (voir Tip) :
/// carbone, filets d'un pixel, angles droits, l'inversion claire pour ce qui est actif, l'ambre pour ce qui alerte.
/// </summary>
internal static class Ui
{
    internal static Vector4 WindowBg => Tip.Carbon;
    internal static Vector4 InputBg => Tip.Mist with { W = 0.06f };
    internal static Vector4 PopupBg => Tip.Background;
    internal static Vector4 Line => Tip.Rule;
    internal static Vector4 Hover => Tip.RowHover;
    internal static Vector4 TextMain => Tip.Mist;
    internal static Vector4 TextDim => Tip.Graphite;
    internal static Vector4 Danger => Tip.Amber;

    internal static float S => ImGuiHelpers.GlobalScale;
    internal static uint Col(Vector4 color) => ImGui.GetColorU32(color);

    private static readonly Dictionary<uint, float> Animated = new();

    /// <summary>Rapproche en douceur une valeur de sa cible. La première fois, elle part de la cible.</summary>
    internal static float Animate(uint key, float target, float speed = 16f)
    {
        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
        if (!Animated.TryGetValue(key, out var value))
            value = target;
        value += (target - value) * (1f - MathF.Exp(-speed * dt));
        if (MathF.Abs(target - value) < 0.0005f)
            value = target;
        Animated[key] = value;
        return value;
    }

    // ------------------------------------------------------------ Mesures du dessin réel
    // Les cases des caractères gardent de la place pour les accents en haut et les jambages en bas : centrer une case
    // ne centre pas le dessin. Tout ce qui accompagne un texte s'aligne donc sur le dessin, mesuré dans la police.

    /// <summary>Milieu du dessin des majuscules depuis le haut de la ligne : le centre visuel du texte.</summary>
    internal static unsafe float CapMiddle()
    {
        var font = ImGui.GetFont();
        var glyph = font.FindGlyph('E');
        if (glyph == null || font.FontSize <= 0f)
            return ImGui.GetTextLineHeight() / 2f;
        return (glyph->Y0 + glyph->Y1) * (ImGui.GetFontSize() / font.FontSize) / 2f;
    }

    /// <summary>Hauteur du dessin des majuscules.</summary>
    internal static unsafe float CapHeight()
    {
        var font = ImGui.GetFont();
        var glyph = font.FindGlyph('E');
        if (glyph == null || font.FontSize <= 0f)
            return ImGui.GetTextLineHeight() * 0.5f;
        return (glyph->Y1 - glyph->Y0) * (ImGui.GetFontSize() / font.FontSize);
    }

    /// <summary>
    /// Hauteur d'un trait barrant depuis le haut de la ligne : le milieu des minuscules. Les minuscules occupent
    /// environ 70 % de la hauteur des majuscules sur la même ligne de base, leur milieu est donc 15 % de la hauteur
    /// des majuscules sous le centre visuel du texte (celui sur lequel les anneaux sont déjà alignés).
    /// </summary>
    internal static float LowerMiddle() => CapMiddle() + CapHeight() * 0.15f;

    /// <summary>
    /// Écart entre le centre visuel d'un texte et le milieu de sa case. Un texte posé dans un cadre par ImGui
    /// a son centre visuel au milieu du cadre plus cet écart : les icônes voisines s'y placent aussi.
    /// </summary>
    internal static float Bias => CapMiddle() - ImGui.GetTextLineHeight() / 2f;

    /// <summary>Marge du premier caractère avant son dessin : la retirer aligne le dessin du texte sur une colonne.</summary>
    internal static unsafe float InkLeft(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        var font = ImGui.GetFont();
        var glyph = font.FindGlyph(text[0]);
        if (glyph == null || font.FontSize <= 0f) return 0f;
        return glyph->X0 * (ImGui.GetFontSize() / font.FontSize);
    }

    /// <summary>
    /// Dessin réel d'une icône écrite à la taille <paramref name="px"/> (0 : taille native de la police des icônes),
    /// depuis la position d'écriture.
    /// </summary>
    internal static unsafe (Vector2 Min, Vector2 Max) IconInk(FontAwesomeIcon icon, float px = 0f)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var size = px > 0f ? px : ImGui.GetFontSize();
            var font = ImGui.GetFont();
            var glyph = font.FindGlyph((char)icon);
            if (glyph == null || font.FontSize <= 0f)
                return (Vector2.Zero, ImGui.CalcTextSize(icon.ToIconString()) * (size / MathF.Max(ImGui.GetFontSize(), 1f)));
            var scale = size / font.FontSize;
            return (new Vector2(glyph->X0, glyph->Y0) * scale, new Vector2(glyph->X1, glyph->Y1) * scale);
        }
    }

    /// <summary>Taille native de la police des icônes.</summary>
    internal static float NativeIconPx()
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
            return ImGui.GetFontSize();
    }

    /// <summary>Largeur du dessin réel d'une icône.</summary>
    internal static float IconInkWidth(FontAwesomeIcon icon, float px = 0f)
    {
        var (min, max) = IconInk(icon, px);
        return max.X - min.X;
    }

    /// <summary>Icône dont le dessin réel est centré sur un point, calée sur un pixel entier pour rester nette.</summary>
    internal static void DrawIcon(ImDrawListPtr drawList, FontAwesomeIcon icon, Vector2 center, Vector4 color, float px = 0f)
    {
        var (inkMin, inkMax) = IconInk(icon, px);
        var pos = center - (inkMin + inkMax) / 2f;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var size = px > 0f ? px : ImGui.GetFontSize();
            drawList.AddText(ImGui.GetFont(), size, Tip.Snap(pos), Col(color), icon.ToIconString());
        }
    }

    /// <summary>
    /// Bouton icône à angles droits : icône grise au repos, léger fond au survol, et inversé (fond clair, icône sombre)
    /// quand il est actif. <paramref name="backdrop"/> pose un fond sombre derrière l'icône pour la détacher du décor.
    /// </summary>
    internal static bool IconButton(string id, FontAwesomeIcon icon, float size, Vector4 accent, bool active = false,
                                    string? tip = null, float backdrop = 0f, bool brightIdle = false, float shift = 0f,
                                    float px = 0f)
    {
        var itemMin = ImGui.GetCursorScreenPos();
        var min = itemMin + new Vector2(0f, MathF.Round(shift));
        var max = min + new Vector2(size, size);
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        if (backdrop > 0.001f)
            drawList.AddRectFilled(min, max, Col(Tip.Shadow with { W = backdrop }), Tip.ControlRadius);
        if (active)
            drawList.AddRectFilled(min, max, Col(Tip.Mist), Tip.ControlRadius);
        else if (hovered)
            drawList.AddRectFilled(min, max, Col(Hover), Tip.ControlRadius);
        var idle = brightIdle ? Vector4.Lerp(TextDim, TextMain, 0.6f) : TextDim;
        DrawIcon(drawList, icon, (min + max) / 2f, active ? Tip.Carbon : hovered ? TextMain : idle, px);
        if (hovered && tip != null)
            Tip.Show(tip);
        return clicked;
    }

    /// <summary>Texte avec un contour sombre : il reste lisible sur le décor quand le fond est transparent.</summary>
    internal static void Text(ImDrawListPtr drawList, Vector2 pos, Vector4 color, string text, float outline)
    {
        Outlined(drawList, new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y)), color, text, outline);
    }

    /// <summary>Le même texte, exactement à la position donnée.</summary>
    internal static void Outlined(ImDrawListPtr drawList, Vector2 pos, Vector4 color, string text, float outline)
    {
        if (outline > 0.01f)
        {
            var shadow = Col(Tip.Shadow with { W = Math.Clamp(outline, 0f, 1f) * color.W });
            var o = MathF.Max(1f, MathF.Round(S));
            drawList.AddText(pos + new Vector2(-o, 0f), shadow, text);
            drawList.AddText(pos + new Vector2(o, 0f), shadow, text);
            drawList.AddText(pos + new Vector2(0f, -o), shadow, text);
            drawList.AddText(pos + new Vector2(0f, o), shadow, text);
            drawList.AddText(pos + new Vector2(-o, -o), shadow, text);
            drawList.AddText(pos + new Vector2(o, o), shadow, text);
            drawList.AddText(pos + new Vector2(-o, o), shadow, text);
            drawList.AddText(pos + new Vector2(o, -o), shadow, text);
        }
        drawList.AddText(pos, Col(color), text);
    }

    /// <summary>Raccourcit un texte trop long avec « … » pour tenir dans la largeur donnée.</summary>
    internal static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return text;
        const string dots = "…";
        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid] + dots).X <= width) lo = mid; else hi = mid - 1;
        }
        return lo == 0 ? dots : text[..lo].TrimEnd() + dots;
    }

    /// <summary>
    /// Interrupteur à angles droits, à la hauteur du texte : éteint, un cadre et un carré gris à gauche ; allumé, plein
    /// clair avec un carré sombre à droite.
    /// </summary>
    internal static bool Switch(string id, ref bool value, Vector4 accent)
    {
        var h = ImGui.GetFrameHeight();
        var trackH = MathF.Round(ImGui.GetTextLineHeight() * 0.62f);
        var size = new Vector2(MathF.Round(trackH * 1.8f), h);
        var min = ImGui.GetCursorScreenPos();
        var key = ImGui.GetID(id);
        var clicked = ImGui.InvisibleButton(id, size);
        if (clicked) value = !value;
        var hovered = ImGui.IsItemHovered();
        var t = Animate(key, value ? 1f : 0f, 22f);
        // Centré sur le centre visuel du libellé posé à côté par ImGui, pas sur le milieu de la case.
        var trackMin = new Vector2(min.X, MathF.Round(min.Y + (h - trackH) / 2f + Bias));
        var trackMax = trackMin + new Vector2(size.X, trackH);
        var drawList = ImGui.GetWindowDrawList();
        if (Tip.Soft)
        {
            Tip.SoftSwitch(drawList, trackMin, trackMax, t, hovered);
            return clicked;
        }
        var inset = MathF.Max(2f, MathF.Round(2f * S));
        var knob = trackH - inset * 2f;
        if (t > 0.001f)
            drawList.AddRectFilled(trackMin, trackMax, Col(Tip.Mist with { W = t }));
        var frame = hovered ? Tip.Mist with { W = 0.75f } : Tip.Graphite with { W = 0.6f };
        drawList.AddRect(trackMin, trackMax, Col(Vector4.Lerp(frame, Tip.Mist, t)), 0f, ImDrawFlags.None, 1f);
        var knobX = MathF.Round(trackMin.X + inset + (size.X - inset * 2f - knob) * t);
        var knobColor = Vector4.Lerp(frame, Tip.Carbon, t);
        drawList.AddRectFilled(new Vector2(knobX, trackMin.Y + inset), new Vector2(knobX + knob, trackMin.Y + inset + knob), Col(knobColor));
        return clicked;
    }

    /// <summary>
    /// Bouton à angles droits : plein clair avec texte sombre (principal), ou cerclé d'un filet (discret). Une action
    /// risquée passe en ambre.
    /// </summary>
    internal static bool Button(string id, string label, Vector4 accent, bool primary = false, bool danger = false, float? width = null)
    {
        var textSize = ImGui.CalcTextSize(label);
        var size = new Vector2(width ?? MathF.Round(textSize.X + ImGui.GetFontSize() * 1.6f), ImGui.GetFrameHeight());
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        var drawList = ImGui.GetWindowDrawList();
        var tone = danger ? Tip.Amber : Tip.Mist;
        Vector4 fg;
        if (primary || held)
        {
            drawList.AddRectFilled(min, max, Col(tone with { W = held ? 0.80f : hovered ? 0.90f : 1f }), Tip.ControlRadius);
            fg = Tip.Carbon;
        }
        else
        {
            if (hovered) drawList.AddRectFilled(min, max, Col(tone with { W = 0.08f }), Tip.ControlRadius);
            drawList.AddRect(min, max, Col(hovered ? tone with { W = 0.7f } : Line), Tip.ControlRadius, ImDrawFlags.None, 1f);
            fg = danger ? Tip.Amber : TextMain;
        }
        drawList.AddText(Tip.CenterText(min, max, label), Col(fg), label);
        return clicked;
    }

    /// <summary>
    /// Étiquette d'alerte : fond ambre plein, texte sombre, calée à droite sur <paramref name="right"/> et centrée en
    /// hauteur sur <paramref name="axis"/>, avec la police active. Renvoie sa largeur.
    /// </summary>
    internal static float AlertTag(ImDrawListPtr drawList, float right, float axis, string text)
    {
        var padX = Tip.U(5f);
        var half = MathF.Round(CapHeight() / 2f + Tip.U(3f));
        var width = MathF.Round(ImGui.CalcTextSize(text).X + padX * 2f);
        var min = new Vector2(MathF.Round(right - width), MathF.Round(axis) - half);
        var max = new Vector2(min.X + width, MathF.Round(axis) + half);
        drawList.AddRectFilled(min, max, Col(Tip.Amber), Tip.PillRadius);
        drawList.AddText(Tip.CenterText(min, max, text), Col(Tip.Carbon), text);
        return width;
    }

    /// <summary>Coche dessinée à la main, centrée sur un point.</summary>
    internal static void Check(ImDrawListPtr drawList, Vector2 center, float size, Vector4 color, float thickness)
    {
        drawList.PathLineTo(center + new Vector2(-0.50f, 0.02f) * size);
        drawList.PathLineTo(center + new Vector2(-0.15f, 0.36f) * size);
        drawList.PathLineTo(center + new Vector2(0.52f, -0.34f) * size);
        drawList.PathStroke(Col(color), ImDrawFlags.None, thickness);
    }

    /// <summary>
    /// Case carrée d'un objectif, centrée sur un point : un cadre gris, rempli de bas en haut selon l'avancement, plein
    /// clair une fois fait, ambre quand l'objectif attend une action.
    /// </summary>
    internal static void Mark(ImDrawListPtr drawList, Vector2 center, float size, float progress, bool done, bool alert, bool hovered)
    {
        var min = new Vector2(MathF.Round(center.X - size / 2f), MathF.Round(center.Y - size / 2f));
        var max = min + new Vector2(MathF.Round(size));
        if (done)
        {
            drawList.AddRectFilled(min, max, Col(Tip.Done), Tip.CheckRadius);
            return;
        }
        if (alert)
        {
            drawList.AddRectFilled(min, max, Col(Tip.Amber), Tip.CheckRadius);
            return;
        }
        var fill = Math.Clamp(progress, 0f, 1f);
        if (fill > 0f)
        {
            // Au moins un pixel visible au-dessus du cadre, dès la première étape.
            var top = MathF.Min(MathF.Round(max.Y - (max.Y - min.Y) * fill), max.Y - 2f);
            // Toute la case, à l'intérieur du cadre, coupée à la bonne hauteur : le remplissage garde l'arrondi du cadre
            // et n'en sort jamais, même quand il ne fait que quelques pixels.
            var inset = Vector2.One;
            drawList.PushClipRect(new Vector2(min.X, top), max, true);
            drawList.AddRectFilled(min + inset, max - inset, Col(Tip.Done with { W = 0.55f }), MathF.Max(0f, Tip.CheckRadius - 1f));
            drawList.PopClipRect();
        }
        drawList.AddRect(min, max, Col(hovered ? Tip.Mist : Tip.Graphite), Tip.CheckRadius, ImDrawFlags.None, 1f);
    }
}
