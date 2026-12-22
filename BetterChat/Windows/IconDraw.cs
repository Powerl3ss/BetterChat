using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace BetterChat.Windows;

/// <summary>Icônes centrées sur leur dessin réel, pour le chat.</summary>
internal static class IconDraw
{
    internal static Vector2 IconSize(FontAwesomeIcon icon, float scale = 1f)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
            return ImGui.CalcTextSize(icon.ToIconString()) * scale;
    }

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
                ImGui.GetWindowDrawList().AddText(position, ImGui.GetColorU32(color), icon.ToIconString());
            else
                ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize() * scale, position, ImGui.GetColorU32(color), icon.ToIconString());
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
}
