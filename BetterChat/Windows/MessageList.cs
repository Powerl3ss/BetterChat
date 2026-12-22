using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;
using BetterChat.Chat;
using BetterChat.Core;
using static BetterChat.Windows.ChatWindow;

namespace BetterChat.Windows;

/// <summary>
/// La liste des messages. Elle peut en contenir des milliers : chaque message est mis en page une fois,
/// et seuls ceux à l'écran sont dessinés. Le chat en a une, et chaque onglet détaché a la sienne.
/// </summary>
public sealed class MessageList
{
    private const float ScrollStickMargin = 4f;
    private const int ScrollSettleFrameCount = 3;
    private const float JumpRevealSpeed = 16f;

    // Air entre la liste et la barre d'onglets, puis la zone de saisie.
    private const float ListPaddingTop = 8f;
    private const float ListPaddingBottom = 6f;
    private const int WidthCacheLimit = 20000;
    private const float SelectionScrollSpeed = 320f;

    // Le dessin réel de chaque icône (sans ses marges), par numéro d'icône.
    private static readonly Dictionary<uint, IconInk> NameIconInks = new();
    // L'icône de chaque statut en ligne, lue une fois dans la feuille du jeu.
    private static readonly Dictionary<uint, uint> StatusIcons = new();

    /// <summary>Mise en page d'un message pour une largeur et une police données.</summary>
    private sealed class LineLayout
    {
        public int Key;
        public List<ChatSpan> Spans = new();
        public LaidOutText Text = LaidOutText.Empty;
        public int IconSpan = -1;
        public bool ShowsTime = true;
    }

    // Largeur de chaque mot, gardée entre deux mises en page : un redimensionnement reste fluide.
    private readonly Dictionary<string, float> widths = new();
    private float widthsFontPx;

    // Chaque vue garde sa mise en page, car les fenêtres n'ont pas la même largeur. Elle s'en va avec le message.
    private readonly ConditionalWeakTable<ChatLine, LineLayout> layouts = new();

    private readonly LineStack stack = new();
    private readonly List<bool> headers = new();
    // L'heure ne s'écrit que sur le premier message de chaque minute ; ceux-ci la taisent.
    private readonly List<bool> times = new();
    private readonly HashSet<ChatLine> silentTimes = new(ReferenceEqualityComparer.Instance);
    private readonly List<LineSeparators> separators = new();
    private readonly List<float> topGaps = new();
    private ChatFeed? stackFeed;
    private int stackRebuild = -1;
    private int layoutKey;
    private float lineHeight;
    private float textWidth;
    private float textLeft;
    private float timeColumn;

    private bool stickToBottom = true;
    private int unseenBelow;
    private int lastCountForUnseen;
    private bool scrollToBottom;
    private float previousScrollMax;
    private float jumpReveal;
    private Vector2 jumpButtonMin;
    private Vector2 jumpButtonMax;
    private float previousListHeight;
    private int scrollSettleFrames;

    private ChatLink? hoveredLink;
    private ChatLink? hoveredLinkLastFrame;
    private ChatLine? contextLine;
    private ChatLink? contextLink;
    private ChatLink? pendingUrl;
    private string colorPlayer = string.Empty;
    private int pinnedIndex;
    private PinnedMessage? pinnedMenuTarget;

    // Sélection à la souris : du point où le bouton a été enfoncé jusqu'au curseur.
    private readonly record struct TextPos(long LineId, int Offset);
    private TextPos selectionAnchor;
    private TextPos selectionEnd;
    private bool selecting;
    private bool openPlayerColor;

    private readonly Plugin plugin;

    public MessageList(Plugin plugin)
    {
        this.plugin = plugin;
    }

    /// <summary>Faux : la liste ne fait que s'afficher (l'aperçu des réglages). Ni survol, ni clic, ni sélection.</summary>
    public bool Interactive { get; init; } = true;

    /// <summary>Hauteur de tous les messages à la dernière image, marges comprises.</summary>
    internal float LastContentHeight { get; private set; }

    /// <summary>La saisie de la même fenêtre : un lien ou un message privé s'y prépare.</summary>
    public ChatInputBar? Input { get; set; }

    private Configuration Cfg => plugin.Configuration;
    private static Vector4 Accent => Tip.Mist;

    public void Draw(ChatFeed feed, Vector2 size)
    {
        // Les messages épinglés passent au-dessus de la liste.
        if (feed.Settings.Pinned.Count > 0)
        {
            var barH = MathF.Round(ImGui.GetTextLineHeight() + Tip.R(12f));
            DrawPinnedBar(feed, size.X, barH);
            size.Y = MathF.Max(size.Y - barH, 10f);
        }

        using var child = ImRaii.Child("##messages", size, false, ImGuiWindowFlags.NoMove);
        if (!child.Success)
            return;

        lineHeight = ImGui.GetTextLineHeight();

        var scrollbar = ImGui.GetStyle().ScrollbarSize;
        textLeft = Tip.R(EdgeMargin);
        textWidth = MathF.Max(size.X - textLeft * 2f - scrollbar, 40f);

        PrepareStack(feed);

        if (stack.Count == 0)
        {
            DrawEmptyState(size, feed);
            return;
        }

        LastContentHeight = ContentHeight;

        // Toute la hauteur est réservée : la barre de défilement est juste, même sans tout dessiner.
        ImGui.Dummy(new Vector2(size.X - scrollbar, ContentHeight));

        // Collé en bas, la position vient directement du calcul : ImGui applique le défilement et la nouvelle hauteur
        // de la liste avec une image de retard, ce qui faisait sautiller les messages quand elle change de taille.
        var paddingTop = Tip.R(ListPaddingTop);
        var scrollY = stickToBottom || scrollToBottom ? MathF.Max(ContentHeight - size.Y, 0f) : ImGui.GetScrollY();
        var windowPos = ImGui.GetWindowPos();
        var origin = new Vector2(windowPos.X, windowPos.Y - scrollY + paddingTop);

        // Le bouton « Revenir en bas » flotte au-dessus des messages : il reçoit seul les clics à cet endroit.
        var overJumpButton = !stickToBottom && jumpReveal > 0f && ImGui.IsMouseHoveringRect(jumpButtonMin, jumpButtonMax, false);
        var hoverable = Interactive && ImGui.IsWindowHovered() && !overJumpButton;
        hoveredLinkLastFrame = hoveredLink;
        hoveredLink = null;

        var visibleTop = scrollY - paddingTop;
        var visibleBottom = visibleTop + size.Y;
        for (var i = stack.FirstVisible(visibleTop); i < stack.Count && stack.Top(i) < visibleBottom; i++)
            DrawLine(feed, feed.Visible[i], i, origin, size.X, hoverable);

        UpdateSelection(feed, origin, size, hoverable);

        // Le curseur main quand on survole un lien, le curseur de texte sur ce qui se sélectionne.
        if (hoveredLink != null)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        else if (selecting || (hoverable && IsOverText(feed, origin, ImGui.GetMousePos())))
            ImGui.SetMouseCursor(ImGuiMouseCursor.TextInput);

        DrawLinePopups(feed);
        UpdateScrolling(feed, size);
        ScrollWhileSelecting(size);
    }

    private float ContentHeight => stack.Total + Tip.R(ListPaddingTop + ListPaddingBottom);

    private void DrawEmptyState(Vector2 size, ChatFeed feed)
    {
        var text = feed.Search.Length > 0 ? "Aucun message trouvé" : "Aucun message pour l'instant";
        var textSize = ImGui.CalcTextSize(text);
        DrawOutlinedText(ImGui.GetWindowDrawList(), ImGui.GetWindowPos() + (size - textSize) / 2f, TextDim, text);
    }

    // ------------------------------------------------------------ Mise en page

    private float SeparatorHeight => MathF.Round(lineHeight + Tip.R(8f));

    private void PrepareStack(ChatFeed feed)
    {
        // Présentation moderne : l'heure a sa colonne à gauche, et tous les textes commencent au même endroit.
        timeColumn = Cfg.Style == ChatStyle.Modern && Cfg.ShowTimestamps ? MathF.Ceiling(Measure("00:00") + Tip.R(6f)) : 0f;

        var key = HashCode.Combine(MathF.Round(textWidth), lineHeight, Cfg.Style, Cfg.ShowTimestamps, Cfg.ShowChannelTags, Cfg.SecondaryColor,
                                   HashCode.Combine(Cfg.NameIcon, Cfg.JobIconHeight, Cfg.MessageSpacing), Cfg.ShowSeparators);
        var rebuild = !ReferenceEquals(stackFeed, feed) || stackRebuild != feed.RebuildCount || layoutKey != key;

        if (rebuild)
        {
            // Changer d'onglet ramène en bas. Une nouvelle mise en page garde le bas s'il y était.
            if (!ReferenceEquals(stackFeed, feed) || stickToBottom)
                scrollToBottom = true;

            stackFeed = feed;
            stackRebuild = feed.RebuildCount;
            layoutKey = key;
            stack.Clear();
            headers.Clear();
            times.Clear();
            silentTimes.Clear();
            separators.Clear();
            topGaps.Clear();
            ClearSelection();
            lastCountForUnseen = feed.Visible.Count;
            unseenBelow = 0;
        }

        // Nouveaux messages depuis la dernière image : on ne met en page que ceux-là.
        var lines = feed.Visible;
        var today = DateTime.Today;
        for (var i = stack.Count; i < lines.Count; i++)
        {
            var previous = i > 0 ? lines[i - 1] : null;
            var marks = Cfg.ShowSeparators ? LineSeparators.Between(previous, lines[i], today) : default;

            // Après un séparateur, le nom de l'auteur est toujours rappelé.
            var header = Cfg.Style == ChatStyle.Modern && ChatGrouping.HasAuthorHeader(lines[i]) && (marks.Any || ChatGrouping.StartsGroup(previous, lines[i]));
            // L'écart choisi dans les réglages. Les messages d'un même joueur, à la suite, restent collés.
            var followsSameAuthor = ChatGrouping.HasAuthorHeader(lines[i]) && !marks.Any && !ChatGrouping.StartsGroup(previous, lines[i]);
            var gap = i > 0 && !followsSameAuthor ? MathF.Round(Cfg.MessageSpacing * S) : 0f;

            // L'heure une seule fois par minute : sur le premier message de la minute, ou après un changement de jour.
            var showsTime = previous == null || marks.Day != null || MinuteOf(previous) != MinuteOf(lines[i]);
            if (!showsTime)
                silentTimes.Add(lines[i]);

            headers.Add(header);
            times.Add(showsTime);
            separators.Add(marks);
            topGaps.Add(gap);
            stack.Add(LineHeightOf(lines[i], header) + gap + SeparatorsHeight(marks));
        }
    }

    private static long MinuteOf(ChatLine line) => line.TimeUtc.Ticks / TimeSpan.TicksPerMinute;

    private float SeparatorsHeight(LineSeparators marks) => marks.Day != null ? SeparatorHeight : 0f;

    private float LineHeightOf(ChatLine line, bool header)
    {
        var height = LayoutOf(line).Text.LineCount * lineHeight;
        return header ? height + lineHeight : height;
    }

    private LineLayout LayoutOf(ChatLine line)
    {
        var showsTime = !silentTimes.Contains(line);
        if (layouts.TryGetValue(line, out var cached) && cached.Key == layoutKey && cached.ShowsTime == showsTime)
            return cached;

        var layout = new LineLayout { Key = layoutKey, ShowsTime = showsTime };
        layout.Spans = DisplaySpans(line, layout);
        layout.Text = TextLayout.Wrap(layout.Spans, textWidth - timeColumn, Measure, 0f, Cfg.Style == ChatStyle.Compact ? Tip.R(12f) : 0f);
        layouts.AddOrUpdate(line, layout);
        return layout;
    }

    /// <summary>En mode moderne, le texte seul (le nom est dans l'en-tête). En mode compact : heure, canal, nom, texte.</summary>
    private List<ChatSpan> DisplaySpans(ChatLine line, LineLayout layout)
    {
        var hasHeader = Cfg.Style == ChatStyle.Modern && ChatGrouping.HasAuthorHeader(line);
        if (hasHeader)
            return line.Body;

        var spans = new List<ChatSpan>(line.Body.Count + line.Sender.Count + 3);
        if (Cfg.ShowTimestamps && Cfg.Style == ChatStyle.Compact)
        {
            var time = line.TimeUtc.ToLocalTime().ToString("HH:mm") + " ";
            // Même minute que le message d'avant : des espaces à la place de l'heure, pour que les textes restent alignés.
            if (!layout.ShowsTime)
                time = new string(' ', (int)MathF.Ceiling(Measure(time) / MathF.Max(Measure(" "), 1f)));
            spans.Add(new ChatSpan(time, DimRgba));
        }

        if (Cfg.ShowChannelTags && Cfg.Style == ChatStyle.Compact)
            spans.Add(new ChatSpan($"[{ChatKinds.Info(line.Kind).Tag}] "));

        if (line.ShowsSender)
        {
            // L'icône de job n'est pas du texte : des espaces lui réservent sa place juste avant le nom.
            if (NameIconOf(line) != 0)
            {
                layout.IconSpan = spans.Count;
                var spaces = (int)MathF.Ceiling(JobIconAdvance / MathF.Max(Measure(" "), 1f));
                spans.Add(new ChatSpan(new string(' ', spaces)));
            }

            spans.AddRange(line.Sender);
            spans.Add(new ChatSpan(ChatGrouping.Separator(line.Kind)));
        }

        spans.AddRange(line.Body);
        return spans;
    }

    private uint DimRgba
    {
        get
        {
            var c = Cfg.SecondaryColor;
            return ((uint)(c.X * 255f) << 24) | ((uint)(c.Y * 255f) << 16) | ((uint)(c.Z * 255f) << 8) | 0xFFu;
        }
    }

    internal float Measure(string text)
    {
        if (text.Length == 0)
            return 0f;

        var fontPx = ImGui.GetTextLineHeight();
        if (MathF.Abs(widthsFontPx - fontPx) > 0.01f || widths.Count > WidthCacheLimit)
        {
            widths.Clear();
            widthsFontPx = fontPx;
        }

        if (widths.TryGetValue(text, out var width))
            return width;

        width = GameIcons.Contains(text) ? MeasureWithIcons(text, fontPx) : ImGui.CalcTextSize(text).X;
        widths[text] = width;
        return width;
    }

    private float MeasureWithIcons(string text, float fontPx)
    {
        var width = 0f;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (!GameIcons.IsIcon(text[i]))
                continue;

            if (i > start)
                width += ImGui.CalcTextSize(text[start..i]).X;
            width += plugin.Icons.WidthOf(GameIcons.IdOf(text[i]), fontPx);
            start = i + 1;
        }

        if (start < text.Length)
            width += ImGui.CalcTextSize(text[start..]).X;
        return width;
    }

    // ------------------------------------------------------------ Dessin d'un message

    private void DrawLine(ChatFeed feed, ChatLine line, int index, Vector2 origin, float width, bool hoverable)
    {
        var top = origin.Y + stack.Top(index);
        var bottom = origin.Y + stack.Bottom(index);
        var drawList = ImGui.GetWindowDrawList();

        // L'écart passe avant tout le reste, séparateurs compris.
        top += topGaps[index];

        var marks = separators[index];
        if (marks.Day is { } day)
        {
            DrawSeparator(drawList, origin.X, top, ChatDates.Label(day, DateTime.Today), Cfg.SecondaryColor);
            top += SeparatorHeight;
        }

        // Le fond du survol et des mentions serre le texte : il n'englobe pas l'écart entre les messages.
        var rowMin = new Vector2(origin.X, top);
        var rowMax = new Vector2(origin.X + width, bottom);

        var hovered = hoverable && ImGui.IsMouseHoveringRect(rowMin, rowMax, false);
        if (hovered)
            drawList.AddRectFilled(rowMin, rowMax, Col(ChatWindow.MessageHover));

        // Message qui te cite ou message privé reçu : fond teinté et trait à gauche.
        if (line.Mentioned || line.Kind == ChatKind.TellIncoming)
        {
            // Une mention demande une réponse : ambre, la seule couleur du style.
            var mark = line.Mentioned ? Tip.Amber : plugin.Colors.Of(line.Kind);
            drawList.AddRectFilled(rowMin, rowMax, Col(mark with { W = 0.10f }));
            drawList.AddRectFilled(rowMin, new Vector2(rowMin.X + Tip.R(3f), rowMax.Y), Col(mark with { W = 0.85f }));
        }

        var header = headers[index];
        var channel = plugin.Colors.Of(line.Kind);
        var y = top;
        var left = origin.X + textLeft;
        var textX = left + timeColumn;

        // L'heure en face de la première ligne, une seule fois par minute. Les messages suivants de la même minute
        // la taisent, mais la montrent au survol.
        if (timeColumn > 0f && (times[index] || hovered))
        {
            using (Tip.Fonts.Push(false, ImGui.GetFontSize()))
                DrawOutlinedText(drawList, new Vector2(left, y), Cfg.SecondaryColor, line.TimeUtc.ToLocalTime().ToString("HH:mm"));
        }

        if (header)
        {
            DrawHeader(line, new Vector2(textX, y), channel, hoverable);
            y += lineHeight;
        }

        var layout = LayoutOf(line);
        DrawRuns(line, layout, new Vector2(textX, y), channel, hoverable);
        DrawRepeatCount(drawList, feed.RepeatCount(line), layout, new Vector2(textX, y));

        if (hovered && hoveredLink == null && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            contextLine = line;
            contextLink = null;
            ImGui.OpenPopup("##lineMenu");
        }
    }

    /// <summary>Une ligne horizontale coupée par un texte centré : le changement de date.</summary>
    private void DrawSeparator(ImDrawListPtr drawList, float originX, float top, string text, Vector4 color)
    {
        var left = originX + textLeft;
        var right = left + textWidth;
        var width = Measure(text);
        var textX = MathF.Round(left + (textWidth - width) / 2f);
        var textY = MathF.Round(top + (SeparatorHeight - lineHeight) / 2f);
        var lineY = MathF.Round(top + SeparatorHeight / 2f);
        var gap = Tip.R(8f);
        var thickness = MathF.Max(1f, MathF.Round(S));
        var lineColor = Col(color with { W = 0.45f });

        // Dans une fenêtre très étroite, le texte seul prend toute la place.
        if (textX - gap > left)
        {
            drawList.AddRectFilled(new Vector2(left, lineY), new Vector2(textX - gap, lineY + thickness), lineColor);
            drawList.AddRectFilled(new Vector2(textX + width + gap, lineY), new Vector2(right, lineY + thickness), lineColor);
        }

        DrawOutlinedText(drawList, new Vector2(textX, textY), color, text);
    }

    /// <summary>« x3 » juste après le texte d'un message répété.</summary>
    private void DrawRepeatCount(ImDrawListPtr drawList, int count, LineLayout layout, Vector2 pos)
    {
        if (count <= 1 || layout.Text.Runs.Count == 0)
            return;

        var last = layout.Text.Runs[^1];
        var text = $"x{count}";
        var x = MathF.Min(last.X + last.Width + Tip.R(6f), textWidth - timeColumn - Measure(text));
        DrawOutlinedText(drawList, pos + new Vector2(x, last.Line * lineHeight), Cfg.SecondaryColor, text);
    }

    /// <summary>L'icône à côté du nom, selon le réglage : job, rôle ou statut. 0 : aucune.</summary>
    private uint NameIconOf(ChatLine line) => Cfg.NameIcon switch
    {
        NameIconKind.Job => NameIcons.JobIcon(line.AuthorJob),
        NameIconKind.Role => line.AuthorJob != 0 ? NameIcons.RoleIcon(line.AuthorJob) : 0,
        NameIconKind.Status => StatusIcon(line.AuthorStatus),
        _ => 0,
    };

    private static uint StatusIcon(uint status)
    {
        if (status is 0 or NameIcons.PlainOnlineStatus)
            return 0;

        if (!StatusIcons.TryGetValue(status, out var icon))
        {
            icon = Plugin.DataManager.GetExcelSheet<OnlineStatus>().GetRowOrDefault(status)?.Icon ?? 0;
            StatusIcons[status] = icon;
        }

        return icon;
    }

    // La case réservée à l'icône : les noms commencent au même endroit, quelle que soit la forme du dessin.
    private float JobIconSize => MathF.Max(MathF.Round(lineHeight * Cfg.JobIconHeight / 100f), 1f);

    private float JobIconAdvance => JobIconSize + MathF.Round(Tip.R(4f));

    /// <summary>
    /// L'icône de job, à la hauteur du texte écrit en <paramref name="textPos"/>. C'est son dessin qui est placé, sans
    /// les marges de son image : il se centre sur le texte et remplit sa case quel que soit le job.
    /// </summary>
    private void DrawNameIcon(ImDrawListPtr drawList, uint iconId, Vector2 textPos)
    {
        var lookup = new GameIconLookup(iconId);
        var icon = Plugin.TextureProvider.GetFromGameIcon(lookup);
        if (!icon.TryGetWrap(out var wrap, out _) || wrap == null)
            return;

        var ink = NameIconInk(iconId, lookup);
        var inkW = ink.Right - ink.Left;
        var inkH = ink.Bottom - ink.Top;
        var slot = JobIconSize;

        // Le dessin le plus long tient dans la case, l'autre côté suit pour ne pas le déformer.
        var ratio = inkW / MathF.Max(inkH, 0.001f) * wrap.Width / MathF.Max(wrap.Height, 1f);
        var size = ratio >= 1f
            ? new Vector2(slot, MathF.Max(MathF.Round(slot / ratio), 1f))
            : new Vector2(MathF.Max(MathF.Round(slot * ratio), 1f), slot);

        // Même centre que les chiffres et les lettres : voir la flèche de « Revenir en bas ».
        var (cellTop, cellBottom) = DigitInk();
        var min = new Vector2(
            MathF.Round(textPos.X + (slot - size.X) / 2f),
            MathF.Ceiling(textPos.Y + (cellTop + cellBottom) / 2f - size.Y / 2f));

        drawList.AddImage(wrap.Handle, min, min + size, new Vector2(ink.Left, ink.Top), new Vector2(ink.Right, ink.Bottom));
    }

    private static IconInk NameIconInk(uint iconId, GameIconLookup lookup)
    {
        if (NameIconInks.TryGetValue(iconId, out var known))
            return known;

        var ink = IconInk.Full;
        try
        {
            var file = Plugin.DataManager.GetFile<TexFile>(Plugin.TextureProvider.GetIconPath(lookup));
            if (file != null)
                ink = IconInk.Find(file.ImageData, file.Header.Width, file.Header.Height);
        }
        catch (Exception ex)
        {
            // Sans cette mesure, l'icône s'affiche simplement avec ses marges.
            Plugin.Log.Debug(ex, "Lecture de l'icône {Icon} impossible", iconId);
        }

        NameIconInks[iconId] = ink;
        return ink;
    }

    private void DrawHeader(ChatLine line, Vector2 pos, Vector4 channel, bool hoverable)
    {
        var drawList = ImGui.GetWindowDrawList();

        // Le nom, cliquable. Pour un message privé envoyé, c'est le destinataire : une flèche l'indique.
        var x = pos.X;
        if (line.Kind == ChatKind.TellOutgoing)
        {
            DrawOutlinedText(drawList, new Vector2(x, pos.Y), channel, "À ");
            x += Measure("À ");
        }

        if (NameIconOf(line) is not 0 and var nameIcon)
        {
            DrawNameIcon(drawList, nameIcon, new Vector2(x, pos.Y));
            x += JobIconAdvance;
        }

        foreach (var span in line.Sender)
        {
            if (span.Text.Length == 0)
                continue;

            var link = span.Link ?? line.Author;
            var color = plugin.PlayerColor(link) ?? (span.Color != 0 ? ChannelColors.FromRgba(span.Color) : channel);
            var w = Measure(span.Text);
            DrawRun(drawList, new Vector2(x, pos.Y), span.Text, w, color, link, hoverable);
            x += w;
        }

        // Le canal, plus discret.
        x += Tip.R(8f);
        if (Cfg.ShowChannelTags)
        {
            var tag = ChatKinds.Info(line.Kind).Tag;
            var tagW = Measure(tag);
            var pillMin = new Vector2(x, pos.Y + Tip.R(1f));
            var pillMax = new Vector2(x + tagW + Tip.R(10f), pos.Y + lineHeight - Tip.R(1f));
            // Comme avant : un fond très léger de la couleur du canal, avec un filet de la même couleur.
            drawList.AddRectFilled(pillMin, pillMax, Col(channel with { W = 0.14f }));
            drawList.AddRect(pillMin, pillMax, Col(channel with { W = 0.45f }), 0f, ImDrawFlags.None, 1f);
            DrawOutlinedText(drawList, new Vector2(x + Tip.R(5f), pos.Y), channel, tag);
        }
    }

    private void DrawRuns(ChatLine line, LineLayout layout, Vector2 pos, Vector4 channel, bool hoverable)
    {
        var drawList = ImGui.GetWindowDrawList();
        var (selectionStart, selectionStop) = SelectionIn(line);
        var offset = 0;
        foreach (var run in layout.Text.Runs)
        {
            // Le fond de la sélection passe sous le texte.
            if (selectionStart < selectionStop &&
                TextSelection.Highlight(run, offset, selectionStart, selectionStop, Measure) is { } highlight)
            {
                var rowTop = pos.Y + run.Line * lineHeight;
                drawList.AddRectFilled(new Vector2(pos.X + highlight.Left, rowTop), new Vector2(pos.X + highlight.Right, rowTop + lineHeight), Col(Tip.Mist with { W = 0.28f }));
            }

            offset += run.Text.Length;

            if (run.SpanIndex == layout.IconSpan)
            {
                DrawNameIcon(drawList, NameIconOf(line), pos + new Vector2(run.X, run.Line * lineHeight));
                continue;
            }

            var span = layout.Spans[run.SpanIndex];
            var color = plugin.PlayerColor(span.Link) ?? (span.Color != 0 ? ChannelColors.FromRgba(span.Color) : channel);
            if (span.Italic)
                color = color with { W = color.W * 0.85f };

            DrawRun(drawList, pos + new Vector2(run.X, run.Line * lineHeight), run.Text, run.Width, color, span.Link, hoverable);
        }
    }

    private void DrawRun(ImDrawListPtr drawList, Vector2 pos, string text, float width, Vector4 color, ChatLink? link, bool hoverable)
    {
        DrawTextWithIcons(drawList, pos, color, text);

        if (link == null)
            return;

        var max = pos + new Vector2(width, lineHeight);
        if (hoverable && ImGui.IsMouseHoveringRect(pos, max, false))
        {
            hoveredLink = link;
            HandleLinkInteraction(link);
        }

        // Les liens web sont toujours soulignés. Les autres, seulement au survol (sur tous leurs morceaux).
        if (link.Kind == LinkKind.Url || ReferenceEquals(link, hoveredLinkLastFrame) || ReferenceEquals(link, hoveredLink))
            drawList.AddLine(new Vector2(pos.X, max.Y - 1f), new Vector2(max.X, max.Y - 1f), Col(color));
    }

    /// <summary>Le texte coupé autour de ses icônes, chacune dessinée à sa place.</summary>
    private void DrawTextWithIcons(ImDrawListPtr drawList, Vector2 pos, Vector4 color, string text)
    {
        if (!GameIcons.Contains(text))
        {
            DrawOutlinedText(drawList, pos, color, text);
            return;
        }

        var x = pos.X;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (!GameIcons.IsIcon(text[i]))
                continue;

            if (i > start)
            {
                var part = text[start..i];
                DrawOutlinedText(drawList, new Vector2(x, pos.Y), color, part);
                x += Measure(part);
            }

            var icon = GameIcons.IdOf(text[i]);
            plugin.Icons.Draw(drawList, icon, new Vector2(x, pos.Y), lineHeight, color.W);
            x += plugin.Icons.WidthOf(icon, lineHeight);
            start = i + 1;
        }

        if (start < text.Length)
            DrawOutlinedText(drawList, new Vector2(x, pos.Y), color, text[start..]);
    }

    /// <summary>Texte avec un contour : 8 copies sombres décalées, dessinées dessous. Il reste lisible sans fond.</summary>
    internal void DrawOutlinedText(ImDrawListPtr drawList, Vector2 pos, Vector4 color, string text)
    {
        Ui.Outlined(drawList, pos, color, text, Cfg.TextOutline ? Cfg.OutlineStrength : 0f);
    }

    // ------------------------------------------------------------ Messages épinglés

    /// <summary>Le message épinglé affiché en haut de l'onglet. Un clic passe au suivant, s'il y en a plusieurs.</summary>
    private void DrawPinnedBar(ChatFeed feed, float width, float height)
    {
        var pins = feed.Settings.Pinned;
        if (pinnedIndex >= pins.Count)
            pinnedIndex = 0;
        var pin = pins[pinnedIndex];

        var start = ImGui.GetCursorPos();
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(width, height);
        var clicked = ImGui.InvisibleButton("##pinnedBar", new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var rightClicked = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right);

        var drawList = ImGui.GetWindowDrawList();
        var thickness = MathF.Max(1f, MathF.Round(S));
        drawList.AddRectFilled(min, max, Col(Accent with { W = hovered ? 0.16f : 0.10f }));
        drawList.AddRectFilled(min, new Vector2(min.X + Tip.R(3f), max.Y), Col(Accent with { W = 0.85f }));
        drawList.AddRectFilled(new Vector2(min.X, max.Y - thickness), max, Col(Line));

        var lineH = ImGui.GetTextLineHeight();
        var left = min.X + Tip.R(EdgeMargin);
        var right = max.X - Tip.R(EdgeMargin);
        var textY = MathF.Round(min.Y + (height - lineH) / 2f);

        Ui.DrawIcon(drawList, FontAwesomeIcon.Thumbtack, new Vector2(left + lineH / 2f, (min.Y + max.Y) / 2f), Accent, MathF.Round(Ui.NativeIconPx() * ImGui.GetFontSize() / (16f * S)));
        left += lineH + Tip.R(6f);

        if (pins.Count > 1)
        {
            var counter = $"{pinnedIndex + 1}/{pins.Count}";
            right -= Measure(counter);
            DrawOutlinedText(drawList, new Vector2(right, textY), Cfg.SecondaryColor, counter);
            right -= Tip.R(8f);
        }

        DrawOutlinedText(drawList, new Vector2(left, textY), plugin.Colors.Of(pin.Kind), Fit(pin.CopyText, right - left));

        if (clicked && pins.Count > 1)
            pinnedIndex = (pinnedIndex + 1) % pins.Count;

        if (rightClicked)
        {
            pinnedMenuTarget = pin;
            ImGui.OpenPopup("##pinnedMenu");
        }

        DrawPinnedMenu(feed);
        ImGui.SetCursorPos(start + new Vector2(0f, height));
    }

    private void DrawPinnedMenu(ChatFeed feed)
    {
        if (!Tip.BeginMenu("##pinnedMenu"))
            return;

        if (pinnedMenuTarget is { } pin)
        {
            if (Tip.MenuItem("Copier le message", FontAwesomeIcon.Copy))
                ImGui.SetClipboardText(pin.CopyText);

            if (Tip.MenuItem("Désépingler", FontAwesomeIcon.Thumbtack, danger: true))
            {
                feed.Settings.Pinned.Remove(pin);
                pinnedMenuTarget = null;
                Cfg.Save();
            }
        }

        Tip.EndMenu();
    }

    /// <summary>Le texte coupé avec « ... » pour tenir dans la largeur.</summary>
    internal static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
            return text;

        // Recherche par dichotomie de la plus longue partie qui tient avec les points.
        int low = 0, high = text.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (ImGui.CalcTextSize(text[..middle] + "…").X <= width)
                low = middle;
            else
                high = middle - 1;
        }

        return text[..low].TrimEnd() + "…";
    }

    // ------------------------------------------------------------ Sélection à la souris

    private bool HasSelection => selectionAnchor != selectionEnd;

    private void ClearSelection()
    {
        selecting = false;
        selectionAnchor = default;
        selectionEnd = default;
    }

    private (TextPos First, TextPos Last) OrderedSelection()
    {
        var anchorFirst = selectionAnchor.LineId < selectionEnd.LineId ||
                          (selectionAnchor.LineId == selectionEnd.LineId && selectionAnchor.Offset <= selectionEnd.Offset);
        return anchorFirst ? (selectionAnchor, selectionEnd) : (selectionEnd, selectionAnchor);
    }

    /// <summary>La partie sélectionnée d'un message, en caractères. Vide (0, 0) s'il n'en a pas.</summary>
    private (int Start, int End) SelectionIn(ChatLine line)
    {
        if (!HasSelection)
            return (0, 0);

        var (first, last) = OrderedSelection();
        if (line.Id < first.LineId || line.Id > last.LineId)
            return (0, 0);

        return (line.Id == first.LineId ? first.Offset : 0, line.Id == last.LineId ? last.Offset : int.MaxValue);
    }

    /// <summary>Haut du texte d'un message dans la liste, sous ses séparateurs et son en-tête.</summary>
    private float BodyTop(int index) =>
        stack.Top(index) + SeparatorsHeight(separators[index]) + topGaps[index] + (headers[index] ? lineHeight : 0f);

    private TextPos PositionAt(ChatFeed feed, Vector2 origin, Vector2 mouse)
    {
        var index = Math.Clamp(stack.FirstVisible(mouse.Y - origin.Y), 0, stack.Count - 1);
        var line = feed.Visible[index];
        var textTop = origin.Y + BodyTop(index);
        if (mouse.Y < textTop)
            return new TextPos(line.Id, 0);

        var row = (int)MathF.Floor((mouse.Y - textTop) / lineHeight);
        return new TextPos(line.Id, TextSelection.OffsetAt(LayoutOf(line).Text, row, mouse.X - origin.X - textLeft - timeColumn, Measure));
    }

    private bool IsOverText(ChatFeed feed, Vector2 origin, Vector2 mouse)
    {
        var index = Math.Clamp(stack.FirstVisible(mouse.Y - origin.Y), 0, stack.Count - 1);
        var line = feed.Visible[index];
        var textTop = origin.Y + BodyTop(index);
        if (mouse.Y < textTop)
            return false;

        var row = (int)MathF.Floor((mouse.Y - textTop) / lineHeight);
        var x = mouse.X - origin.X - textLeft - timeColumn;
        foreach (var run in LayoutOf(line).Text.Runs)
        {
            if (run.Line == row && x >= run.X && x <= run.X + run.Width)
                return true;
        }

        return false;
    }

    private void UpdateSelection(ChatFeed feed, Vector2 origin, Vector2 size, bool hoverable)
    {
        var mouse = ImGui.GetMousePos();
        var listTop = ImGui.GetWindowPos().Y;
        var overList = hoverable && hoveredLink == null && mouse.X < ImGui.GetWindowPos().X + size.X - ImGui.GetStyle().ScrollbarSize;

        if (overList && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            selectionAnchor = PositionAt(feed, origin, mouse);
            selectionEnd = selectionAnchor;
            selecting = true;
        }
        else if (selecting)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                selectionEnd = PositionAt(feed, origin, mouse with { Y = Math.Clamp(mouse.Y, listTop, listTop + size.Y) });
            else
                selecting = false;
        }

    }

    /// <summary>Le curseur dépasse de la liste pendant la sélection : elle défile pour aller plus loin.</summary>
    private void ScrollWhileSelecting(Vector2 size)
    {
        if (!selecting)
            return;

        var mouseY = ImGui.GetMousePos().Y;
        var listTop = ImGui.GetWindowPos().Y;
        var direction = mouseY < listTop ? -1f : mouseY > listTop + size.Y ? 1f : 0f;
        if (direction != 0f)
            ImGui.SetScrollY(ImGui.GetScrollY() + direction * SelectionScrollSpeed * S * Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f));
    }

    /// <summary>Le texte sélectionné, avec un retour à la ligne entre deux messages.</summary>
    private string SelectedText(ChatFeed feed)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var line in feed.Visible)
        {
            var (start, end) = SelectionIn(line);
            if (start >= end)
                continue;

            var layout = LayoutOf(line);
            var piece = TextSelection.Extract(layout.Text, start, end, layout.IconSpan);
            if (piece.Length == 0)
                continue;

            if (builder.Length > 0)
                builder.Append('\n');
            builder.Append(piece);
        }

        return builder.ToString();
    }

    // ------------------------------------------------------------ Liens

    private void HandleLinkInteraction(ChatLink link)
    {
        DrawLinkTooltip(link);

        var left = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        var right = ImGui.IsMouseClicked(ImGuiMouseButton.Right);
        if (!left && !right)
            return;

        contextLink = link;
        contextLine = null;

        // Un clic sur une carte l'ouvre tout de suite. Le reste propose ses actions.
        if (left && link.Kind == LinkKind.Map)
        {
            OpenMap(link);
            return;
        }

        if (left && link.Kind == LinkKind.Achievement)
        {
            GameChat.OpenAchievement(link.Id);
            return;
        }

        if (left && link.Kind == LinkKind.PartyFinder)
        {
            GameChat.OpenPartyFinder(link.Id);
            return;
        }

        // Un lien de plugin n'a qu'une action : celle que le plugin a prévue.
        if (link.Kind == LinkKind.Plugin)
        {
            if (left)
                GameChat.ClickPluginLink(link);
            return;
        }

        if (left && link.Kind == LinkKind.Url)
        {
            pendingUrl = link;
            ImGui.OpenPopup("##urlConfirm");
            return;
        }

        ImGui.OpenPopup("##linkMenu");
    }

    private void DrawLinkTooltip(ChatLink link)
    {
        switch (link.Kind)
        {
            case LinkKind.Item:
                DrawItemTooltip(link.Id);
                break;
            case LinkKind.Quest:
                DrawQuestTooltip(link.Id);
                break;
            case LinkKind.Status:
                DrawStatusTooltip(link.Id);
                break;
            case LinkKind.Achievement:
                DrawAchievementTooltip(link.Id);
                break;
        }
    }

    /// <summary>Le nom du haut fait et ce qu'il demande.</summary>
    private static void DrawAchievementTooltip(uint achievementId)
    {
        var achievement = Plugin.DataManager.GetExcelSheet<Achievement>().GetRowOrDefault(achievementId);
        if (achievement == null)
            return;

        using var tooltip = Tip.Begin();
        Tip.Title(achievement.Value.Name.ExtractText());
        var description = achievement.Value.Description.ExtractText();
        if (description.Length > 0)
            Tip.Note(description);
    }

    private static string AchievementName(uint achievementId) =>
        Plugin.DataManager.GetExcelSheet<Achievement>().GetRowOrDefault(achievementId)?.Name.ExtractText() ?? string.Empty;

    private void DrawItemTooltip(uint itemId)
    {
        var item = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId);
        if (item == null)
            return;

        using var tooltip = Tip.Begin();

        var hasLevel = item.Value.LevelItem.RowId > 1;
        var iconBottom = 0f;
        var start = ImGui.GetCursorPos();
        var icon = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(item.Value.Icon));
        if (icon.TryGetWrap(out var wrap, out _) && wrap != null)
        {
            var iconSize = Tip.R(40f);
            iconBottom = start.Y + iconSize;
            ImGui.Image(wrap.Handle, new Vector2(iconSize, iconSize));

            // Le dessin des lettres se centre sur l'image, pas la ligne entière : une ligne garde de la place
            // sous les lettres (pour p, q, g...). Le texte est placé sans « même ligne » : sinon ImGui compte la
            // hauteur de l'image à partir du texte décalé, et l'infobulle gardait un vide en bas.
            var (inkTop, inkBottom) = DigitInk();
            var extraLines = hasLevel ? ImGui.GetTextLineHeight() + Tip.Spacing.Y : 0f;
            var inkCenter = (inkTop + inkBottom + extraLines) / 2f;
            ImGui.SetCursorPos(new Vector2(start.X + iconSize + Tip.Spacing.X, start.Y + MathF.Round(iconSize / 2f - inkCenter)));
        }

        ImGui.BeginGroup();
        Tip.Title(item.Value.Name.ExtractText());
        if (hasLevel)
            Tip.Note($"Niveau d'objet {item.Value.LevelItem.RowId}");
        ImGui.EndGroup();

        if (Cfg.MarketPrices)
            DrawMarketPrices(itemId, start.X, iconBottom);
    }

    /// <summary>Sous l'objet : son prix le plus bas sur ce monde, puis sur tout le centre de données.</summary>
    private void DrawMarketPrices(uint itemId, float left, float iconBottom)
    {
        var state = plugin.Market.Get(itemId, out var quote);
        if (state == MarketState.None)
            return;

        // Sous l'image de l'objet, qui descend parfois plus bas que son nom.
        var y = MathF.Max(ImGui.GetCursorPosY(), iconBottom + Tip.Spacing.Y);
        ImGui.SetCursorPos(new Vector2(left, y));
        Tip.Gap();

        if (quote == null)
        {
            Tip.Note(state == MarketState.Failed ? "Prix du marché indisponibles" : "Prix du marché : chargement…");
            return;
        }

        var worldPrice = quote.WorldNq > 0 ? MarketPrices.Gils(quote.WorldNq) : quote.WorldHq > 0 ? MarketPrices.Gils(quote.WorldHq) + " (HQ)" : "aucune offre";
        var worldDetail = quote.WorldNq > 0 && quote.WorldHq > 0 ? $"HQ {MarketPrices.Gils(quote.WorldHq)}" : null;
        Tip.Line(FontAwesomeIcon.Coins, Tip.Dim, $"{quote.World} : {worldPrice}", worldDetail);

        if (quote.DataCenter.Length > 0)
        {
            var dcPrice = quote.DataCenterPrice > 0
                ? MarketPrices.Gils(quote.DataCenterPrice) + (quote.DataCenterHq ? " (HQ)" : string.Empty)
                : "aucune offre";
            var dcDetail = quote.DataCenterPrice > 0 && quote.DataCenterWorld.Length > 0 ? $"sur {quote.DataCenterWorld}" : null;
            Tip.Line(FontAwesomeIcon.Globe, Tip.Dim, $"{quote.DataCenter} : {dcPrice}", dcDetail);
        }
    }

    private static void DrawQuestTooltip(uint questId)
    {
        var quest = Plugin.DataManager.GetExcelSheet<Quest>().GetRowOrDefault(questId);
        if (quest == null)
            return;

        using var tooltip = Tip.Begin();
        Tip.Title(quest.Value.Name.ExtractText());

        var genre = quest.Value.JournalGenre.ValueNullable?.Name.ExtractText();
        if (!string.IsNullOrEmpty(genre))
            Tip.Note(genre);

        var level = quest.Value.ClassJobLevel[0];
        if (level > 0)
            Tip.Note($"Niveau {level}");

    }

    private static void DrawStatusTooltip(uint statusId)
    {
        var status = Plugin.DataManager.GetExcelSheet<Status>().GetRowOrDefault(statusId);
        if (status == null)
            return;

        using var tooltip = Tip.Begin();

        var icon = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(status.Value.Icon));
        if (icon.TryGetWrap(out var wrap, out _) && wrap != null)
        {
            // Les icônes d'effet sont plus hautes que larges.
            ImGui.Image(wrap.Handle, new Vector2(Tip.R(24f), Tip.R(32f)));
            ImGui.SameLine();
        }

        ImGui.BeginGroup();
        Tip.Title(status.Value.Name.ExtractText());
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Tip.R(280f));
        ImGui.TextUnformatted(status.Value.Description.ExtractText());
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
    }

    private static string QuestName(uint questId) =>
        Plugin.DataManager.GetExcelSheet<Quest>().GetRowOrDefault(questId)?.Name.ExtractText() ?? string.Empty;

    private static string StatusName(uint statusId) =>
        Plugin.DataManager.GetExcelSheet<Status>().GetRowOrDefault(statusId)?.Name.ExtractText() ?? string.Empty;

    private static string ItemName(uint itemId) =>
        Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText() ?? string.Empty;

    private static void OpenMap(ChatLink link)
    {
        var payload = new Dalamud.Game.Text.SeStringHandling.Payloads.MapLinkPayload(link.Id, link.MapId, link.RawX, link.RawY);
        Plugin.GameGui.OpenMapWithMapLink(payload);
    }

    private void DrawLinePopups(ChatFeed feed)
    {
        if (Tip.BeginMenu("##lineMenu"))
        {
            if (contextLine is { } line)
            {
                var fromOther = line.Author != null && line.Author.Text != plugin.LocalName;
                if (fromOther)
                {
                    Tip.MenuTitle(line.Author!.TellTarget);
                    Tip.MenuSeparator();
                }

                if (plugin.Game.CanReply(line) && Tip.MenuItem("Répondre", FontAwesomeIcon.Reply))
                {
                    plugin.Game.Reply(line);
                    Input?.FocusInput();
                }

                if (HasSelection && Tip.MenuItem("Copier la sélection", FontAwesomeIcon.Clipboard))
                    ImGui.SetClipboardText(SelectedText(feed));

                if (fromOther)
                    DrawPlayerActions(line.Author!);

                var pinned = feed.Settings.PinOf(line) != null;
                if (Tip.MenuItem(pinned ? "Désépingler" : "Épingler dans cet onglet", FontAwesomeIcon.Thumbtack))
                {
                    feed.Settings.TogglePin(line);
                    pinnedIndex = 0;
                    Cfg.Save();
                }

                if (Tip.MenuItem("Copier le message", FontAwesomeIcon.Copy))
                    ImGui.SetClipboardText(line.CopyText);
            }

            Tip.EndMenu();
        }

        if (Tip.BeginMenu("##linkMenu"))
        {
            switch (contextLink?.Kind)
            {
                case LinkKind.Player:
                    Tip.MenuTitle(contextLink.TellTarget);
                    Tip.MenuSeparator();
                    DrawPlayerActions(contextLink);
                    break;

                case LinkKind.Item:
                    var name = ItemName(contextLink.Id);
                    if (GameChat.HasRecipe(contextLink.Id) && Tip.MenuItem("Voir le craft", FontAwesomeIcon.Hammer))
                        GameChat.OpenRecipe(contextLink.Id);
                    if (Tip.MenuItem("Lier dans le chat", FontAwesomeIcon.Link))
                    {
                        GameChat.LinkItem(contextLink.Id);
                        Input?.AppendToInput("<item>");
                    }
                    if (Tip.MenuItem("Copier le nom", FontAwesomeIcon.Copy))
                        ImGui.SetClipboardText(name);
                    break;

                case LinkKind.Map:
                    Tip.MenuTitle(contextLink.Text);
                    Tip.MenuSeparator();
                    if (Tip.MenuItem("Ouvrir la carte", FontAwesomeIcon.MapMarkedAlt))
                        OpenMap(contextLink);
                    if (Tip.MenuItem("Copier le lieu", FontAwesomeIcon.Copy))
                        ImGui.SetClipboardText(contextLink.Text);
                    break;

                case LinkKind.Url:
                    if (Tip.MenuItem("Copier le lien", FontAwesomeIcon.Copy))
                        ImGui.SetClipboardText(contextLink.Text);
                    break;

                case LinkKind.Quest:
                    DrawCopyNameMenu(QuestName(contextLink.Id));
                    break;

                case LinkKind.Status:
                    DrawCopyNameMenu(StatusName(contextLink.Id));
                    break;

                case LinkKind.PartyFinder:
                    if (Tip.MenuItem("Ouvrir l'annonce", FontAwesomeIcon.Users))
                        GameChat.OpenPartyFinder(contextLink.Id);
                    break;

                case LinkKind.Achievement:
                    if (Tip.MenuItem("Ouvrir le haut fait", FontAwesomeIcon.Trophy))
                        GameChat.OpenAchievement(contextLink.Id);
                    DrawCopyNameMenu(AchievementName(contextLink.Id));
                    break;
            }

            Tip.EndMenu();
        }

        // Le choix de la couleur s'ouvre une fois le menu refermé.
        if (openPlayerColor)
        {
            openPlayerColor = false;
            ImGui.OpenPopup("##playerColor");
        }

        DrawPlayerColorPopup();
        DrawUrlConfirm();
    }

    private static void DrawCopyNameMenu(string name)
    {
        Tip.MenuTitle(name);
        Tip.MenuSeparator();
        if (Tip.MenuItem("Copier le nom", FontAwesomeIcon.Copy))
            ImGui.SetClipboardText(name);
    }

    private void DrawPlayerColorPopup()
    {
        if (Tip.BeginMenu("##playerColor"))
        {
            Tip.MenuTitle(colorPlayer);
            Tip.MenuSeparator();

            var current = Cfg.PlayerColors.TryGetValue(colorPlayer, out var chosen) ? chosen : Accent;
            var color = new Vector3(current.X, current.Y, current.Z);
            const ImGuiColorEditFlags Flags = ImGuiColorEditFlags.NoSidePreview | ImGuiColorEditFlags.NoSmallPreview | ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel;
            var edge = Tip.U(12f);
            ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2(edge, edge));
            ImGui.SetNextItemWidth(Tip.R(180f));
            if (ImGui.ColorPicker3("##pick", ref color, Flags))
                plugin.SetPlayerColor(colorPlayer, new Vector4(color, 1f), save: false);
            if (ImGui.IsItemDeactivatedAfterEdit())
                Cfg.Save();
            ImGui.Dummy(new Vector2(1f, edge));

            if (Cfg.PlayerColors.ContainsKey(colorPlayer))
            {
                Tip.MenuSeparator();
                if (Tip.MenuItem("Retirer la couleur", FontAwesomeIcon.Times, danger: true))
                    confirmColorRemoval = true;
            }

            Tip.EndMenu();
        }

        // Retirer passe par une confirmation, comme toutes les suppressions.
        if (confirmColorRemoval)
        {
            confirmColorRemoval = false;
            ImGui.OpenPopup("##removeColor");
        }

        if (!Tip.BeginMenu("##removeColor"))
            return;
        if (Tip.MenuItem($"Retirer la couleur de {colorPlayer}", FontAwesomeIcon.TrashAlt, danger: true))
            plugin.RemovePlayerColor(colorPlayer);
        Tip.MenuItem("Annuler", FontAwesomeIcon.Times);
        Tip.EndMenu();
    }

    private bool confirmColorRemoval;

    private void DrawPlayerActions(ChatLink player)
    {
        if (player.Text != plugin.LocalName && Tip.MenuItem("Envoyer un message privé", FontAwesomeIcon.Envelope))
        {
            plugin.Game.SwitchToTell(player);
            Input?.FocusInput();
        }

        // Comme le menu du jeu : chaque action n'apparaît que si le jeu peut la faire pour ce joueur.
        if (player.Text != plugin.LocalName)
        {
            if (PlayerActions.CanInvite(player) && Tip.MenuItem("Inviter dans le groupe", FontAwesomeIcon.UserPlus))
                PlayerActions.Invite(player);
            if (PlayerActions.CanExamine(player) && Tip.MenuItem("Examiner", FontAwesomeIcon.Search))
                PlayerActions.Examine(player);
            if (PlayerActions.CanOpenPlate(player) && Tip.MenuItem("Voir la plaque d'aventurier", FontAwesomeIcon.IdCard))
                PlayerActions.OpenPlate(player);
            if (plugin.Players.CanAddFriend(player) && Tip.MenuItem("Ajouter en ami", FontAwesomeIcon.UserFriends))
                plugin.Players.AddFriend(player);
        }

        if (Tip.MenuItem("Copier le nom", FontAwesomeIcon.Copy))
            ImGui.SetClipboardText(player.TellTarget);

        if (Tip.MenuItem("Changer la couleur", FontAwesomeIcon.Palette))
        {
            colorPlayer = player.Text;
            openPlayerColor = true;
        }

        if (player.Text != plugin.LocalName && Tip.MenuItem("Masquer les messages", FontAwesomeIcon.CommentSlash, danger: true))
            plugin.MutePlayer(player.Text);
    }

    /// <summary>Un lien dans le chat peut mener n'importe où : l'adresse s'affiche en entier avant de l'ouvrir.</summary>
    private void DrawUrlConfirm()
    {
        if (!Tip.BeginMenu("##urlConfirm"))
            return;

        var url = pendingUrl?.Text ?? string.Empty;
        Tip.MenuTitle("Ouvrir ce lien dans le navigateur ?");
        Tip.MenuSeparator();
        Tip.MenuNote(url);
        if (Tip.MenuItem("Ouvrir le lien", FontAwesomeIcon.ExternalLinkAlt))
            Util.OpenLink(url);
        if (Tip.MenuItem("Copier le lien", FontAwesomeIcon.Copy))
            ImGui.SetClipboardText(url);
        Tip.MenuItem("Annuler", FontAwesomeIcon.Times);
        Tip.EndMenu();
    }

    // ------------------------------------------------------------ Défilement

    private void UpdateScrolling(ChatFeed feed, Vector2 size)
    {
        var scrollY = ImGui.GetScrollY();
        var scrollMax = MathF.Max(ContentHeight - size.Y, 0f);

        // Comparé au bas de l'image précédente : un nouveau message allonge la liste sans décoller du bas,
        // alors que la molette ou la barre de défilement, elles, font remonter.
        //
        // Pendant que la liste change de hauteur (barre de recherche, fenêtre redimensionnée), le défilement réel est en
        // retard sur le calcul : ce n'est pas l'utilisateur qui a quitté le bas, on garde donc l'état précédent.
        if (MathF.Abs(size.Y - previousListHeight) > 0.5f)
            scrollSettleFrames = ScrollSettleFrameCount;
        previousListHeight = size.Y;

        if (scrollSettleFrames > 0)
            scrollSettleFrames--;
        else if (!scrollToBottom)
            stickToBottom = scrollY >= previousScrollMax - ScrollStickMargin * S;
        previousScrollMax = scrollMax;

        var count = feed.Visible.Count;
        if (count > lastCountForUnseen)
        {
            if (!stickToBottom)
                unseenBelow += count - lastCountForUnseen;
        }
        lastCountForUnseen = count;

        if (stickToBottom)
            unseenBelow = 0;

        if (scrollToBottom || stickToBottom)
        {
            ImGui.SetScrollY(scrollMax);
            scrollToBottom = false;
            stickToBottom = true;
        }

        if (stickToBottom)
            jumpReveal = 0f;
        else
            DrawJumpToBottom(size);
    }

    /// <summary>Bords réels du dessin d'un texte par rapport à sa position d'écriture, sans les vides aux extrémités.</summary>
    internal static unsafe (float Left, float Right) TextInkBounds(string text)
    {
        var width = ImGui.CalcTextSize(text).X;
        var font = ImGui.GetFont();
        if (text.Length == 0 || font.FontSize <= 0f)
            return (0f, width);

        var scale = ImGui.GetFontSize() / font.FontSize;
        var first = font.FindGlyph(text[0]);
        var last = font.FindGlyph(text[^1]);
        var left = first != null ? first->X0 * scale : 0f;
        var rightGap = last != null ? (last->AdvanceX - last->X1) * scale : 0f;
        return (left, width - rightGap);
    }

    /// <summary>Flèche tracée à la main, à la hauteur des chiffres du texte à côté d'elle.</summary>
    private static void DrawDownArrow(ImDrawListPtr drawList, float left, float top, float width, float height, Vector4 color)
    {
        var thickness = MathF.Max(2f, Tip.R(2f));
        var centerX = left + width / 2f;

        // La pointe s'arrête un pixel plus haut : l'épaisseur du trait la prolonge jusqu'au bas de la flèche.
        var tip = top + height - 1f;
        var headDrop = width / 2f;

        drawList.PathLineTo(new Vector2(centerX, top));
        drawList.PathLineTo(new Vector2(centerX, tip));
        drawList.PathStroke(Col(color), ImDrawFlags.None, thickness);

        drawList.PathLineTo(new Vector2(left, tip - headDrop));
        drawList.PathLineTo(new Vector2(centerX, tip));
        drawList.PathLineTo(new Vector2(left + width, tip - headDrop));
        drawList.PathStroke(Col(color), ImDrawFlags.None, thickness);
    }

    /// <summary>
    /// Bouton flottant pour revenir au bas de la liste, avec le nombre de messages arrivés entre-temps.
    /// Il a la forme des infobulles (fond, coins, bordure, marges). Il remonte en apparaissant, et sa flèche passe au
    /// bleu quand il y a du nouveau (flèche, texte et bordure), comme les non-lus des onglets.
    /// </summary>
    private void DrawJumpToBottom(Vector2 size)
    {
        var hasNews = unseenBelow > 0;
        var count = unseenBelow > 99 ? "99+" : unseenBelow.ToString();
        var label = hasNews
            ? $"{count} nouveau{(unseenBelow > 1 ? "x" : string.Empty)} message{(unseenBelow > 1 ? "s" : string.Empty)}"
            : "Revenir en bas";

        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
        jumpReveal += (1f - jumpReveal) * (1f - MathF.Exp(-JumpRevealSpeed * dt));

        // La police du jeu range ses lettres dans une case plus haute qu'elles, centrée sur leur dessin : le bouton
        // se calcule autour de cette case, avec les marges des infobulles, pour que le texte tombe au milieu.
        var (cellTop, cellBottom) = DigitInk();
        var cellHeight = cellBottom - cellTop;
        var (textInkLeft, textInkRight) = TextInkBounds(label);

        var paddingX = Tip.Padding.X;
        var paddingY = Tip.Padding.Y;
        var gap = MathF.Round(Tip.R(6f));

        // La hauteur des chiffres dans cette police, mesurée en jeu : 9 pixels pour 16. Largeur paire : la tige, sur
        // deux pixels d'épaisseur, tombe alors pile sur la grille et reste nette.
        var arrowHeight = MathF.Round(ImGui.GetFontSize() * 0.56f);
        var arrowWidth = MathF.Round(arrowHeight * 0.45f) * 2f;

        var pillSize = new Vector2(
            paddingX * 2f + arrowWidth + gap + (textInkRight - textInkLeft),
            MathF.Round(cellHeight) + paddingY * 2f);

        var windowPos = ImGui.GetWindowPos();
        var rest = windowPos + new Vector2((size.X - pillSize.X) / 2f, size.Y - pillSize.Y - Tip.R(10f));
        var min = new Vector2(MathF.Round(rest.X), MathF.Round(rest.Y + (1f - jumpReveal) * Tip.R(8f)));
        var max = min + pillSize;

        jumpButtonMin = min;
        jumpButtonMax = max;

        ImGui.SetCursorScreenPos(min);
        var clicked = ImGui.InvisibleButton("##jumpBottom", pillSize);
        var hovered = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var news = Tip.Amber;
        var rounding = Tip.Rounding;
        var drawList = ImGui.GetWindowDrawList();

        using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, MathF.Max(jumpReveal, 0.001f) * ImGui.GetStyle().Alpha))
        {
            // Le fond des infobulles, éclairci au survol et à l'appui pour sentir le bouton.
            var lift = held ? 0.08f : hovered ? 0.04f : 0f;
            var fill = Tip.Background with { X = Tip.Background.X + lift, Y = Tip.Background.Y + lift, Z = Tip.Background.Z + lift };
            // Du nouveau : fond ambre plein, flèche et texte sombres.
            if (hasNews)
                fill = Vector4.Lerp(news, Tip.Mist, lift * 4f);
            drawList.AddRectFilled(min, max, Col(fill), rounding);
            if (!hasNews)
                drawList.AddRect(min, max, Col(hovered ? Tip.Border with { W = 0.8f } : Tip.Border), rounding, ImDrawFlags.None, 1f);

            var arrowLeft = min.X + paddingX;
            var textPos = new Vector2(arrowLeft + arrowWidth + gap - textInkLeft, MathF.Round(min.Y + paddingY - cellTop));

            // Même centre que les chiffres. Arrondi vers le bas de l'écran : leur dessin tombe un demi-pixel sous le
            // milieu de la case, c'est ce qui fait coïncider exactement le haut et le bas de la flèche avec eux.
            var cellCenter = textPos.Y + (cellTop + cellBottom) / 2f;
            var arrowTop = MathF.Ceiling(cellCenter - arrowHeight / 2f);
            DrawDownArrow(drawList, arrowLeft, arrowTop, arrowWidth, arrowHeight, hasNews ? Tip.Carbon : hovered ? TextMain : TextDim);

            drawList.AddText(textPos, Col(hasNews ? Tip.Carbon : hovered ? TextMain : TextDim), label);
        }

        if (clicked)
            scrollToBottom = true;
    }
}
