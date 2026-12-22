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
                drawList.AddRectFilled(origin + new Vector2(x + width, Frame), origin + new Vector2(x + width + 1f, Frame + cell), Col(Tip.CellRule));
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

        // La marge de droite contient toujours l'étiquette entière, même sans message non lu.
        var comfort = BadgeSpace + BadgeSide + 1f;
        var full = comfort + Tip.U(4f);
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
    private static float BadgeSpace => Tip.U(2f);

    /// <summary>Taille du petit chiffre des messages non lus.</summary>
    private static float BadgeFontPx => MathF.Round(ImGui.GetFontSize() * 0.72f);

    /// <summary>
    /// Côté de l'étiquette des messages non lus : un carré, le même pour « 1 », « 8 » ou « 9+ ». Il ne dépend que de la
    /// taille du texte du chat, jamais du nombre affiché.
    /// </summary>
    private static float BadgeSide => BadgeFontPx + 1f;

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

    /// <summary>
    /// L'étiquette ambre des messages non lus, à partir de son coin en haut à gauche : toujours le même carré, avec le
    /// nombre centré dedans et la même taille de texte, « 9+ » compris.
    /// </summary>
    private static void DrawBadge(string text, Vector2 min)
    {
        min = new Vector2(MathF.Round(min.X), MathF.Round(min.Y));
        var side = BadgeSide;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, min + new Vector2(side), Col(Tip.Notice), Tip.CheckRadius);
        using (Tip.Fonts.Push(true, BadgeFontPx))
        {
            DrawExact(drawList, min, min + new Vector2(side), text, Col(Tip.Carbon));
        }
    }

    /// <summary>
    /// Écrit un texte au centre exact d'une case, en largeur. ImGui pose les textes au pixel entier : dans un carré aussi
    /// petit, un demi-pixel de décalage se voit. Les lettres sont donc glissées de la fraction manquante, ce que la police
    /// permet sans flou (elle est dessinée avec deux fois plus de finesse en largeur). La hauteur reste au pixel entier.
    /// </summary>
    private static unsafe void DrawExact(ImDrawListPtr drawList, Vector2 min, Vector2 max, string text, uint color)
    {
        var (left, right) = Tip.TextInk(text);
        var exact = (min.X + max.X - left - right) / 2f;
        // Le « 1 » se centre sur sa barre : son crochet, à gauche, ne pèse presque rien et le ferait paraître trop à droite.
        if (text == "1")
            exact -= ImGui.GetFontSize() * 0.06f;
        var whole = MathF.Floor(exact);
        var first = drawList.VtxBuffer.Size;
        drawList.AddText(new Vector2(whole, Tip.CenterText(min, max, text).Y), color, text);
        for (var i = first; i < drawList.VtxBuffer.Size; i++)
            drawList.VtxBuffer.Data[i].Pos.X += exact - whole;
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
            Tip.Cell(drawList, min, max, Tip.Mist);
        else if (hovered)
            Tip.Cell(drawList, min, max, HoverOverlay);

        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            menuTab = index;
            ImGui.OpenPopup("##tabMenu");
        }

        var badge = BadgeText(feed);
        // Le nom au centre de la case, avec la même marge à gauche et à droite ; le chiffre se loge dans celle de droite.
        var name = MessageList.Fit(feed.Settings.Name, MathF.Max(size.X - padding * 2f + 1f, 4f));
        var textPos = Tip.CenterText(min, max, name);

        drawList.PushClipRect(min, max, true);
        if (active)
            drawList.AddText(textPos, Col(Tip.Carbon), name);
        else
            DrawOutlinedText(drawList, textPos, hovered ? TextMain : TextDim, name);
        drawList.PopClipRect();

        if (badge != null)
        {
            // Juste après le nom, un peu au-dessus du haut des majuscules, comme un exposant. Elle ne sort pas de l'onglet.
            var nameRight = textPos.X + Tip.TextInk(name).Right;
            var capTop = textPos.Y + Tip.GlyphInk('E', ImGui.GetFontSize()).Min.Y;
            DrawBadge(badge, new Vector2(MathF.Min(MathF.Round(nameRight) + BadgeSpace, max.X - BadgeSide), capTop - Tip.U(5f)));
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

            if (Tip.MenuItem("Exporter dans un fichier…", FontAwesomeIcon.FileExport))
                plugin.ExportFeed(feed);

            if (Tip.MenuItem("Options de l'onglet", FontAwesomeIcon.SlidersH))
                plugin.OpenConfigAtTabs();
        }

        Tip.EndMenu();
    }

    // ------------------------------------------------------------ Recherche
}
