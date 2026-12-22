using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using BetterChat.Core;

namespace BetterChat.Windows;

/// <summary>La barre d'onglets et la barre de recherche.</summary>
public sealed partial class ChatWindow
{
    private const float BadgeDotSize = 6f;
    private const float BadgeDotGap = 3f;

    private int menuTab = -1;

    /// <summary>
    /// En-tête du chat, comme celui des HUD : à gauche, les onglets en cases séparées par des filets verticaux,
    /// l'onglet affiché inversé ; à droite, les cases des boutons ; un filet sous toute la largeur.
    /// </summary>
    private void DrawTabBar(Vector2 size, float height)
    {
        var cell = CellHeight;

        // Un onglet détaché a sa propre fenêtre : il n'a plus sa place dans la barre.
        var count = plugin.Feeds.Count;
        var names = 0f;
        var shown = 0;
        for (var i = 0; i < count; i++)
        {
            if (plugin.Feeds[i].Settings.Detached) continue;
            names += MathF.Ceiling(ImGui.CalcTextSize(plugin.Feeds[i].Settings.Name).X);
            shown++;
        }

        var fit = FitHeader(size.X, cell, names, shown);

        // Cases de droite, de droite à gauche : réglages, masquer, verrou, recherche.
        var available = HeaderCells(size.X, Frame, fit.CellWidth, new (string, FontAwesomeIcon, bool, Action)[]
        {
            ("##settings", FontAwesomeIcon.Cog, false, plugin.ToggleConfigUi),
            ("##hide", FontAwesomeIcon.EyeSlash, false, () => plugin.ChatCollapsed = true),
            ("##pin", FontAwesomeIcon.Thumbtack, Cfg.Locked, () => { Cfg.Locked = !Cfg.Locked; Cfg.Save(); }),
            ("##search", FontAwesomeIcon.Search, search.IsOpen, search.Toggle),
        });

        var x = Frame;
        var activeIndex = Math.Clamp(Cfg.ActiveTab, 0, count - 1);
        var origin = ImGui.GetWindowPos();
        var drawList = ImGui.GetWindowDrawList();

        using (fit.FontPx < ImGui.GetFontSize() ? Tip.Fonts.Push(true, fit.FontPx) : null)
        {
            var total = 0f;
            for (var i = 0; i < count; i++)
                if (!plugin.Feeds[i].Settings.Detached)
                    total += TabWidth(plugin.Feeds[i], fit.Padding) + 1f;

            // Dernier recours, fenêtre minuscule : les onglets se partagent la place et les noms finissent par « … ».
            var room = MathF.Max(available - x, 10f);
            var shrink = total > room ? room / total : 1f;

            for (var i = 0; i < count; i++)
            {
                if (plugin.Feeds[i].Settings.Detached)
                    continue;

                var width = MathF.Max(4f, MathF.Floor((TabWidth(plugin.Feeds[i], fit.Padding) + 1f) * shrink) - 1f);
                DrawTab(i, new Vector2(x, Frame), new Vector2(width, cell), i == activeIndex, fit.Padding * shrink);
                // Filet vertical à droite de chaque onglet.
                drawList.AddRectFilled(origin + new Vector2(x + width, Frame), origin + new Vector2(x + width + 1f, Frame + cell), Col(Tip.Rule));
                x += width + 1f;
            }
        }

        // Filet sous tout l'en-tête.
        Rule(size.X, Frame + cell);

        DrawTabMenu();
    }

    /// <summary>
    /// Adapte l'en-tête à la largeur de la fenêtre pour que les noms d'onglets restent entiers. Quand la place manque :
    /// les marges des onglets se resserrent, puis les cases des boutons, puis encore les marges, et enfin le texte.
    /// Rien de tout ça ne dépend des messages non lus : une notification ne déplace jamais les onglets.
    /// </summary>
    private static (float Padding, float CellWidth, float FontPx) FitHeader(float width, float cell, float names, int tabs)
    {
        const int buttons = 4;
        var font = ImGui.GetFontSize();
        if (tabs == 0)
            return (0f, cell, font);

        var full = BadgeRoom("9+");
        var comfort = MathF.Min(full, BadgeRoom("9"));
        var tight = Tip.U(5f);

        float Room(float cellWidth) => width - Frame * 2f - buttons * (cellWidth + 1f);
        float PaddingFor(float cellWidth) => MathF.Floor((Room(cellWidth) - names - tabs) / (2f * tabs));

        var padding = PaddingFor(cell);
        if (padding >= comfort)
            return (MathF.Min(padding, full), cell, font);

        // Deux pixels à la fois : l'icône reste au centre exact de sa case.
        var cellWidth = cell;
        while (cellWidth - 2f >= cell * 0.7f && PaddingFor(cellWidth) < comfort)
            cellWidth -= 2f;

        padding = PaddingFor(cellWidth);
        if (padding >= tight)
            return (MathF.Min(padding, comfort), cellWidth, font);

        var scale = (Room(cellWidth) - tabs * (tight * 2f + 1f)) / MathF.Max(names, 1f);
        return (tight, cellWidth, MathF.Floor(font * Math.Clamp(scale, 0.75f, 1f)));
    }

    /// <summary>Largeur d'un onglet : son nom, avec la même marge à gauche et à droite.</summary>
    private static float TabWidth(ChatFeed feed, float padding) =>
        MathF.Ceiling(ImGui.CalcTextSize(feed.Settings.Name).X) + padding * 2f;

    /// <summary>Espace entre le nom de l'onglet et le nombre de non-lus.</summary>
    private static float BadgeSpace => MathF.Round(Tip.U(3f));

    /// <summary>Marge du nombre dans son étiquette ambre.</summary>
    private static float BadgePad => Tip.U(2f);

    /// <summary>Taille du petit chiffre des messages non lus, en exposant dans le coin de l'onglet.</summary>
    private static float BadgeFontPx => MathF.Round(ImGui.GetFontSize() * 0.72f);

    /// <summary>La place que prend l'étiquette d'un nombre à droite du nom, écart compris.</summary>
    private static float BadgeRoom(string text)
    {
        using (Tip.Fonts.Push(true, BadgeFontPx))
            return MathF.Round(ImGui.CalcTextSize(text).X + BadgeSpace + BadgePad * 2f + 1f);
    }

    /// <summary>Le nombre de messages non lus. Une mention ou un message privé passe devant : il s'affiche en rouge.</summary>
    private static string? BadgeText(ChatFeed feed)
    {
        var count = feed.UnreadMentions > 0 ? feed.UnreadMentions : feed.Unread;
        return count switch
        {
            0 => null,
            > 9 => "9+",
            _ => count.ToString(),
        };
    }

    /// <summary>Mesure et place les chiffres avec la police active : voir <see cref="BadgeLayout"/>.</summary>
    private static unsafe BadgeLayout MeasureBadge(string text)
    {
        var font = ImGui.GetFont();
        var scale = font.FontSize > 0f ? ImGui.GetFontSize() / font.FontSize : 1f;

        GlyphBox Box(char c)
        {
            var glyph = font.FindGlyph(c);
            return glyph != null ? new GlyphBox(glyph->X0 * scale, glyph->X1 * scale) : new GlyphBox(0f, ImGui.CalcTextSize(c.ToString()).X);
        }

        var cell = 0f;
        foreach (var digit in "0123456789")
        {
            var box = Box(digit);
            cell = MathF.Max(cell, box.Right - box.Left);
        }

        var boxes = new GlyphBox[text.Length];
        for (var i = 0; i < text.Length; i++)
            boxes[i] = Box(text[i]);

        return BadgeLayout.Compute(boxes, MathF.Ceiling(cell), MathF.Round(1f * S), 0f, 0f);
    }

    /// <summary>Haut et bas réels des chiffres, depuis la position d'écriture. La hauteur de la pastille en découle.</summary>
    internal static unsafe (float Top, float Bottom) DigitInk()
    {
        var font = ImGui.GetFont();
        var glyph = font.FindGlyph('0');
        if (glyph == null || font.FontSize <= 0f)
            return (0f, ImGui.GetTextLineHeight());

        var scale = ImGui.GetFontSize() / font.FontSize;
        return (glyph->Y0 * scale, glyph->Y1 * scale);
    }

    private static float BadgeWidth(string text) => (BadgeDotSize + BadgeDotGap) * S + MeasureBadge(text).Width;

    /// <summary>Le nombre de messages non lus d'une conversation : en sombre sur une étiquette ambre pleine.</summary>
    /// <param name="textY">Position d'écriture du nom : les chiffres partagent sa ligne de base.</param>
    private static void DrawBadge(string text, float left, float textY)
    {
        var drawList = ImGui.GetWindowDrawList();
        var layout = MeasureBadge(text);
        var (top, bottom) = DigitInk();
        var width = MathF.Round(BadgeWidth(text));
        var originY = MathF.Floor(textY);
        var pad = Tip.U(2f);
        var min = new Vector2(MathF.Round(left), MathF.Round(originY + top) - pad);
        drawList.AddRectFilled(min, new Vector2(min.X + width, MathF.Round(originY + bottom) + pad), Col(Tip.Amber));

        var originX = MathF.Round(min.X + width / 2f - layout.InkMiddle);
        for (var i = 0; i < text.Length; i++)
            drawList.AddText(new Vector2(originX + layout.PenX[i], originY), Col(Tip.Carbon), text[i].ToString());
    }

    private void DrawTab(int index, Vector2 pos, Vector2 size, bool active, float padding)
    {
        var feed = plugin.Feeds[index];
        var drawList = ImGui.GetWindowDrawList();

        ImGui.SetCursorPos(pos);
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        if (ImGui.InvisibleButton($"##tab{index}", size))
            plugin.SelectTab(index);

        // Onglet affiché : la case s'inverse. Survolé : un léger voile.
        var hovered = ImGui.IsItemHovered();
        if (active)
            drawList.AddRectFilled(min, max, Col(Tip.Mist));
        else if (hovered)
            drawList.AddRectFilled(min, max, Col(HoverOverlay));

        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            menuTab = index;
            ImGui.OpenPopup("##tabMenu");
        }

        var badge = BadgeText(feed);
        var textY = MathF.Floor(min.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f);
        // Le nom au centre de la case, avec la même marge à gauche et à droite ; le chiffre se loge dans celle de droite.
        var name = MessageList.Fit(feed.Settings.Name, MathF.Max(size.X - padding * 2f + 1f, 4f));
        var textX = MathF.Round(min.X + (size.X - ImGui.CalcTextSize(name).X) / 2f);

        drawList.PushClipRect(min, max, true);
        if (active)
            drawList.AddText(new Vector2(textX, textY), Col(Tip.Carbon), name);
        else
            DrawOutlinedText(drawList, new Vector2(textX, textY), hovered ? TextMain : TextDim, name);
        drawList.PopClipRect();

        if (badge != null)
        {
            // Collé au nom, en exposant : « Général² ». Juste après la dernière lettre, en haut des majuscules.
            var nameRight = textX + MessageList.TextInkBounds(name).Right;
            var capTop = textY + Tip.GlyphInk('E', ImGui.GetFontSize()).Min.Y;
            DrawSuperscriptBadge(badge, nameRight, capTop, max.X);
        }
    }

    /// <summary>
    /// Le nombre de messages non lus, en petit et en exposant juste après le nom de l'onglet, dans sa marge droite :
    /// en sombre sur une étiquette ambre pleine, comme le bouton « nouveau message ».
    /// </summary>
    private void DrawSuperscriptBadge(string text, float nameRight, float capTop, float tabRight)
    {
        var drawList = ImGui.GetWindowDrawList();
        using (Tip.Fonts.Push(true, BadgeFontPx))
        {
            // Le haut des chiffres un peu au-dessus du haut des majuscules du nom, comme un exposant.
            var digits = Tip.GlyphInk('0', ImGui.GetFontSize());
            var ink = MessageList.TextInkBounds(text);
            var padX = BadgePad;
            var space = BadgeSpace;
            var inkWidth = MathF.Ceiling(ink.Right - ink.Left);
            // Onglet resserré : l'étiquette se tasse pour tenir entre la fin du nom et le bord de la case.
            if (nameRight + space + inkWidth + padX * 2f > tabRight)
            {
                padX = 1f;
                space = 1f;
            }
            var width = inkWidth + padX * 2f;
            var left = MathF.Min(MathF.Round(nameRight + space), MathF.Round(tabRight) - width);
            var min = new Vector2(left, MathF.Round(capTop - Tip.U(4f)) - BadgePad);
            var max = new Vector2(min.X + width,
                                  min.Y + MathF.Round(digits.Max.Y - digits.Min.Y) + BadgePad * 2f);
            drawList.AddRectFilled(min, max, Col(Tip.Amber));
            drawList.AddText(new Vector2(MathF.Round(min.X + padX - ink.Left), MathF.Round(min.Y + BadgePad - digits.Min.Y)), Col(Tip.Carbon), text);
        }
    }

    private void DrawTabMenu()
    {
        if (!Tip.BeginMenu("##tabMenu"))
            return;

        if (menuTab >= 0 && menuTab < plugin.Feeds.Count)
        {
            var feed = plugin.Feeds[menuTab];
            Tip.MenuTitle(feed.Settings.Name);
            Tip.MenuSeparator();

            if (Tip.MenuItem("Marquer comme lu", FontAwesomeIcon.CheckDouble))
                feed.MarkRead();

            if (plugin.CanDetachTab && Tip.MenuItem("Détacher dans une fenêtre", FontAwesomeIcon.ExternalLinkAlt))
                plugin.SetDetached(feed.Settings, true);

            if (Tip.MenuItem("Exporter dans un fichier...", FontAwesomeIcon.FileExport))
                plugin.ExportFeed(feed);

            if (Tip.MenuItem("Options de l'onglet", FontAwesomeIcon.SlidersH))
                plugin.OpenConfigAtTabs();
        }

        Tip.EndMenu();
    }

    // ------------------------------------------------------------ Recherche
}
