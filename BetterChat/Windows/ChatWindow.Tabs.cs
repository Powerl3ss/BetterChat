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
    private const float TabPadding = EdgeMargin;
    private const float BadgeGap = 6f;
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

        // Cases de droite, de droite à gauche : réglages, masquer, verrou, recherche.
        var available = HeaderCells(size.X, Frame,
            ("##settings", FontAwesomeIcon.Cog, false, plugin.ToggleConfigUi),
            ("##hide", FontAwesomeIcon.EyeSlash, false, () => plugin.ChatCollapsed = true),
            ("##pin", FontAwesomeIcon.Thumbtack, Cfg.Locked, () => { Cfg.Locked = !Cfg.Locked; Cfg.Save(); }),
            ("##search", FontAwesomeIcon.Search, search.IsOpen, search.Toggle));

        // Si les onglets ne tiennent pas, ils partagent la place et leur nom est coupé.
        var count = plugin.Feeds.Count;
        var widths = new float[count];
        var total = 0f;
        for (var i = 0; i < count; i++)
        {
            // Un onglet détaché a sa propre fenêtre : il n'a plus sa place dans la barre.
            widths[i] = plugin.Feeds[i].Settings.Detached ? 0f : TabWidth(plugin.Feeds[i]) + 1f;
            total += widths[i];
        }

        var x = Frame;
        var room = MathF.Max(available - x, 10f);
        var shrink = total > room ? room / total : 1f;
        var activeIndex = Math.Clamp(Cfg.ActiveTab, 0, count - 1);
        var origin = ImGui.GetWindowPos();
        var drawList = ImGui.GetWindowDrawList();

        for (var i = 0; i < count; i++)
        {
            if (plugin.Feeds[i].Settings.Detached)
                continue;

            var width = MathF.Floor(widths[i] * shrink) - 1f;
            DrawTab(i, new Vector2(x, Frame), new Vector2(width, cell), i == activeIndex);
            // Filet vertical à droite de chaque onglet.
            drawList.AddRectFilled(origin + new Vector2(x + width, Frame), origin + new Vector2(x + width + 1f, Frame + cell), Col(Tip.Rule));
            x += width + 1f;
        }

        // Filet sous tout l'en-tête.
        Rule(size.X, Frame + cell);

        DrawTabMenu();
    }

    /// <summary>
    /// Largeur d'un onglet : son nom, plus la place de la plus grande pastille (« 9+ »), réservée d'avance. Un message
    /// non lu n'élargit donc jamais l'onglet : ni lui ni ses voisins ne bougent quand une pastille apparaît.
    /// </summary>
    private float TabWidth(ChatFeed feed) =>
        ImGui.CalcTextSize(feed.Settings.Name).X + TabRightPadding * 2f;

    /// <summary>Espace entre le nom de l'onglet et le nombre de non-lus.</summary>
    private static float BadgeSpace => MathF.Round(Tip.U(4f));

    /// <summary>Taille du petit chiffre des messages non lus, en exposant dans le coin de l'onglet.</summary>
    private static float BadgeFontPx => MathF.Round(ImGui.GetFontSize() * 0.72f);

    /// <summary>
    /// Marge de chaque côté des onglets (la même à gauche et à droite, pour un nom centré) : la marge normale, juste assez élargie pour loger « 9+ » en petit dans le coin
    /// haut droit. Ainsi un message non lu ne change ni la largeur d'un onglet ni la place de ses voisins.
    /// </summary>
    private static float TabRightPadding
    {
        get
        {
            float width;
            using (Tip.Fonts.Push(false, BadgeFontPx))
                width = ImGui.CalcTextSize("9+").X;
            return MathF.Round(MathF.Max(TabPadding * 0.75f * S, width + BadgeSpace + 2f * S));
        }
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

    /// <summary>
    /// Un petit point suivi du nombre, sans fond : discret, et il se lit sur n'importe quel décor.
    /// Bleu d'ordinaire, rouge quand on te parle directement.
    /// </summary>
    /// <param name="textY">Position d'écriture du nom de l'onglet : les chiffres partagent sa ligne de base.</param>
    private void DrawBadge(string text, float left, float textY, bool urgent, bool inverted = false)
    {
        var drawList = ImGui.GetWindowDrawList();
        var layout = MeasureBadge(text);
        var (top, bottom) = DigitInk();

        // Messages non lus : un carré clair ; ambre quand ils demandent une réponse (mention, message privé).
        // Sur l'onglet affiché (inversé), en sombre.
        var dotColor = urgent ? Tip.Amber : inverted ? Tip.Carbon : Tip.Mist;
        var digitColor = dotColor;

        // Mêmes position et police que le nom de l'onglet : les chiffres sont sur sa ligne, au pixel près.
        // Le point se centre sur le dessin réel des chiffres.
        var inkLeft = left + (BadgeDotSize + BadgeDotGap) * S;
        var originX = MathF.Round(inkLeft + layout.Width / 2f - layout.InkMiddle);
        var originY = MathF.Floor(textY);

        var radius = BadgeDotSize / 2f * S;
        var dotCenter = new Vector2(left + radius, MathF.Round(originY + (top + bottom) / 2f));
        var dotMin = new Vector2(MathF.Round(dotCenter.X - radius), MathF.Round(dotCenter.Y - radius));
        var dotMax = dotMin + new Vector2(MathF.Round(radius * 2f));
        if (Cfg.TextOutline && Cfg.OutlineStrength > 0f && !inverted)
            drawList.AddRectFilled(dotMin - new Vector2(MathF.Max(1f, S)), dotMax + new Vector2(MathF.Max(1f, S)),
                                   Col(new Vector4(0f, 0f, 0f, 0.6f * Math.Clamp(Cfg.OutlineStrength, 0f, 1f))));
        drawList.AddRectFilled(dotMin, dotMax, Col(dotColor));

        for (var i = 0; i < text.Length; i++)
        {
            var pos = new Vector2(originX + layout.PenX[i], originY);
            if (inverted)
                drawList.AddText(pos, Col(digitColor), text[i].ToString());
            else
                DrawOutlinedText(drawList, pos, digitColor, text[i].ToString());
        }
    }

    private void DrawTab(int index, Vector2 pos, Vector2 size, bool active)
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
        // Le nom au centre de la case, avec la même marge à gauche et à droite ; le chiffre se loge dans le coin.
        var textX = MathF.Round(min.X + (size.X - ImGui.CalcTextSize(feed.Settings.Name).X) / 2f);
        var textEnd = max.X - TabRightPadding;

        // Un peu plus large que le texte, pour ne pas couper son contour.
        var outlineRoom = 2f * S;
        drawList.PushClipRect(new Vector2(textX - outlineRoom, min.Y), new Vector2(textEnd + outlineRoom, max.Y), true);
        if (active)
            drawList.AddText(new Vector2(textX, textY), Col(Tip.Carbon), feed.Settings.Name);
        else
            DrawOutlinedText(drawList, new Vector2(textX, textY), hovered ? TextMain : TextDim, feed.Settings.Name);
        drawList.PopClipRect();

        if (badge != null)
        {
            // Collé au nom, en exposant : « Général² ». Juste après la dernière lettre, en haut des majuscules.
            var nameRight = textX + MessageList.TextInkBounds(feed.Settings.Name).Right;
            var capTop = textY + Tip.GlyphInk('E', ImGui.GetFontSize()).Min.Y;
            DrawSuperscriptBadge(badge, nameRight, capTop);
        }
    }

    /// <summary>
    /// Le nombre de messages non lus, en petit et en exposant juste après le nom de l'onglet, dans sa marge droite :
    /// en ambre, comme le bouton « nouveau message », avec un contour sombre qui le garde lisible sur l'onglet affiché.
    /// </summary>
    private void DrawSuperscriptBadge(string text, float nameRight, float capTop)
    {
        var drawList = ImGui.GetWindowDrawList();
        using (Tip.Fonts.Push(false, BadgeFontPx))
        {
            // Le haut des chiffres un peu au-dessus du haut des majuscules du nom, comme un exposant.
            var digitTop = Tip.GlyphInk('0', ImGui.GetFontSize()).Min.Y;
            var left = nameRight + BadgeSpace - MessageList.TextInkBounds(text).Left;
            var pos = new Vector2(MathF.Round(left), MathF.Round(capTop - digitTop - Tip.U(4f)));
            DrawOutlinedText(drawList, pos, Tip.Amber, text);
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
