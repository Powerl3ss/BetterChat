using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using BetterChat.Chat;
using BetterChat.Core;

namespace BetterChat.Windows;

/// <summary>La fenêtre de chat : onglets en haut, messages au milieu, zone de saisie en bas.</summary>
public sealed partial class ChatWindow : Window, IDisposable
{
    internal const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
        ImGuiWindowFlags.NoFocusOnAppearing;

    // Palette commune avec les réglages.
    // Style commun à tous les plugins (voir Tip) : carbone, clair, gris, filets ; l'ambre pour ce qui alerte.
    internal static readonly Vector4 WindowBg = Tip.Carbon;
    internal static readonly Vector4 InputBg = new(0.118f, 0.114f, 0.130f, 0.85f);
    internal static readonly Vector4 HoverOverlay = Tip.RowHover;
    internal static readonly Vector4 MessageHover = Tip.Mist with { W = 0.07f };
    internal static readonly Vector4 Line = Tip.Rule;
    internal static readonly Vector4 TextMain = Tip.Mist;
    internal static readonly Vector4 TextDim = Tip.Graphite;
    internal static readonly Vector4 Danger = Tip.Amber;
    internal static readonly Vector4 PopupBg = Tip.Background;

    // Marge commune à gauche et à droite : onglets, messages, saisie et icônes s'alignent dessus.
    internal const float EdgeMargin = 10f;

    private readonly Plugin plugin;
    private Configuration Cfg => plugin.Configuration;
    private static Vector4 Accent => Tip.Mist;

    internal static float S => ImGuiHelpers.GlobalScale;

    private readonly MessageList messages;
    private readonly ChatInputBar input;
    private readonly SearchBar search;

    // Police à sa vraie taille : agrandir le texte avec SetWindowFontScale le rend flou.

    private IDisposable? windowStyle;
    private IDisposable? windowColors;

    private DateTime lastDraw = DateTime.MinValue;

    public ChatWindow(Plugin plugin) : base("BetterChat###BetterChatWindow", BaseFlags)
    {
        this.plugin = plugin;
        RespectCloseHotkey = false; // Échap sert à quitter la saisie, pas à fermer le chat
        Size = new Vector2(560, 320);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(300, 140),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        messages = new MessageList(plugin);
        input = new ChatInputBar(plugin, messages, this);
        messages.Input = input;

        // La recherche du chat s'applique à ses onglets. Un onglet détaché a sa propre recherche.
        search = new SearchBar(this, text =>
        {
            foreach (var feed in plugin.Feeds)
            {
                if (!feed.Settings.Detached)
                    feed.SetSearch(text);
            }
        });
    }

    public void Dispose() { }

    private bool resetPosition;

    /// <summary>Ramène la fenêtre à sa place de départ à la prochaine image.</summary>
    internal void ResetPosition() => resetPosition = true;

    /// <summary>Le joueur a appuyé sur la touche qui ouvre le chat : la saisie de la fenêtre principale la reçoit.</summary>
    /// <summary>La touche du chat : elle réaffiche aussi le chat s'il était masqué par le bouton de l'en-tête.</summary>
    public void OnGameActivated(string? text)
    {
        plugin.WakeChat();
        input.OnGameActivated(text);
    }

    /// <summary>Vrai si la fenêtre a été dessinée à l'instant : sinon, seule la zone de saisie du jeu peut servir.</summary>
    public bool IsShownNow => IsOpen && (DateTime.UtcNow - lastDraw).TotalSeconds < 0.5;

    /// <summary>Écran de chargement ou cinématique : le chat s'efface, comme le reste de l'interface du jeu.</summary>
    public static bool HiddenByGame =>
        Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent] ||
        Plugin.Condition[ConditionFlag.WatchingCutscene] ||
        Plugin.Condition[ConditionFlag.WatchingCutscene78] ||
        Plugin.Condition[ConditionFlag.BetweenAreas] ||
        Plugin.Condition[ConditionFlag.BetweenAreas51];

    public override bool DrawConditions()
    {
        if (Plugin.CurrentCharacterId != 0 && !HiddenByGame && !plugin.ChatCollapsed && !plugin.HiddenByRule)
            return true;

        input.ReleaseFocus();
        return false;
    }

    public override void PreDraw()
    {
        var viewport = ImGuiHelpers.MainViewport;
        var defaultPos = viewport.Pos + new Vector2(24f * S, viewport.Size.Y - 340f * S);
        ImGui.SetNextWindowPos(defaultPos, resetPosition ? ImGuiCond.Always : ImGuiCond.FirstUseEver);
        resetPosition = false;

        Flags = BaseFlags;
        if (Cfg.Locked)
            Flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;

        if (input.FocusRequested)
            ImGui.SetNextWindowFocus();

        PushWindowStyle(Cfg, out windowStyle, out windowColors);
    }

    /// <summary>L'apparence commune à la fenêtre de chat et aux onglets détachés.</summary>
    internal static void PushWindowStyle(Configuration cfg, out IDisposable style, out IDisposable colors)
    {
        style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero)
                      .Push(ImGuiStyleVar.WindowRounding, 0f)
                      .Push(ImGuiStyleVar.WindowBorderSize, 1f)
                      .Push(ImGuiStyleVar.ScrollbarSize, 6f * S)
                      .Push(ImGuiStyleVar.ScrollbarRounding, 0f)
                      .Push(ImGuiStyleVar.PopupRounding, 0f)
                      .Push(ImGuiStyleVar.FrameRounding, 0f);
        colors = ImRaii.PushColor(ImGuiCol.WindowBg, WindowBg with { W = Math.Clamp(cfg.WindowOpacity, 0f, 1f) })
                       .Push(ImGuiCol.Border, Tip.Rule)
                       .Push(ImGuiCol.ChildBg, Vector4.Zero)
                       .Push(ImGuiCol.PopupBg, PopupBg)
                       .Push(ImGuiCol.ScrollbarBg, Vector4.Zero)
                       .Push(ImGuiCol.ScrollbarGrab, Tip.Thumb)
                       .Push(ImGuiCol.ScrollbarGrabHovered, Tip.ThumbHover)
                       .Push(ImGuiCol.ScrollbarGrabActive, Tip.ThumbActive)
                       .Push(ImGuiCol.ResizeGrip, Tip.Mist with { W = 0.06f })
                       .Push(ImGuiCol.ResizeGripHovered, Tip.ThumbHover)
                       .Push(ImGuiCol.ResizeGripActive, Tip.ThumbActive);
    }

    public override void PostDraw()
    {
        windowColors?.Dispose();
        windowColors = null;
        windowStyle?.Dispose();
        windowStyle = null;
    }

    public override void Draw()
    {
        lastDraw = DateTime.UtcNow;

        // Les onglets peuvent avoir été recréés entre-temps (réglages) : la recherche suit l'onglet affiché.
        if (search.IsOpen)
            plugin.ActiveFeed.SetSearch(search.Text);

        // La fenêtre n'a pas de marges, mais ses infobulles et ses menus en ont besoin.
        using var popupPadding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f) * S);

        var font = ChatFont();
        using (font != null ? font.Push() : null)
        {
            var size = ImGui.GetWindowSize();
            // La barre d'onglets est au moins assez haute pour ses boutons à icône.
            // En-tête et saisie : une rangée de cases de la même hauteur que l'en-tête des HUD, plus son filet.
            // Le contour de la fenêtre (1 px) est compté : les cases commencent juste à l'intérieur.
            var tabH = Frame + CellHeight + 1f;
            var inputH = CellHeight + 1f + Frame;
            var searchH = search.Update(inputH);

            var tellsH = ConversationBarHeight();

            DrawTabBar(size, tabH);
            search.Draw(size, tabH, searchH, inputH, FontAwesomeIcon.Cog);
            if (tellsH > 0f)
                DrawConversationBar(size, tabH + searchH, tellsH);

            var top = tabH + searchH + tellsH;
            var translateH = input.AutoTranslateHeight(inputH);
            DrawMessagesPanel(messages, plugin.ActiveFeed, size, top, MathF.Max(size.Y - top - translateH - inputH, 10f), Cfg.WindowOpacity);
            input.DrawAutoTranslateBar(size, size.Y - inputH, translateH, inputH);

            ImGui.SetCursorPos(new Vector2(0, size.Y - inputH));
            input.Draw(size, inputH);
        }
    }

    internal IFontHandle? ChatFont()
    {
        var px = MathF.Round(Math.Clamp(Cfg.FontSize, 10f, 36f));
        // Inter normale, comme tous les plugins ; les caractères japonais et les symboles du jeu viennent de la police du jeu.
        return Tip.Fonts.Get(true, px);
    }

    // ------------------------------------------------------------ Petits dessins

    internal static uint Col(Vector4 color) => ImGui.GetColorU32(color);

    private float Measure(string text) => messages.Measure(text);

    internal void DrawOutlinedText(ImDrawListPtr drawList, Vector2 pos, Vector4 color, string text) =>
        messages.DrawOutlinedText(drawList, pos, color, text);

    /// <summary>
    /// Position du bouton le plus à droite : c'est le dessin de l'icône qui s'aligne sur la marge,
    /// le bouton autour la dépasse légèrement (il n'est visible qu'au survol).
    /// </summary>
    internal static float RightButtonX(float windowWidth, FontAwesomeIcon icon, float buttonSize)
    {
        var inset = (buttonSize - IconDraw.IconSize(icon, IconScale).X) / 2f;
        return MathF.Round(windowWidth - EdgeMargin * S + inset - buttonSize); // sur un pixel entier, comme la croix et le fond
    }

    /// <summary>
    /// Panneau des messages, même design que la liste d'objectifs de DailyToDo : un cadre arrondi entre les marges
    /// de la fenêtre, dont le fond suit l'opacité réglée (il disparaît avec une fenêtre transparente) et dont le
    /// contour reste visible. La liste se dessine à l'intérieur, à un pixel du contour.
    /// </summary>
    internal static void DrawMessagesPanel(MessageList list, ChatFeed feed, Vector2 size, float top, float height, float opacity)
    {
        // Les messages occupent toute la largeur, entre le filet de l'en-tête et celui de la saisie.
        var origin = ImGui.GetWindowPos();
        DrawMessagesPanelAt(list, feed, origin + new Vector2(0f, top), origin + new Vector2(size.X, top + height), opacity);
    }

    /// <summary>
    /// Début du texte des messages depuis le bord de la fenêtre : marge de la fenêtre jusqu'au panneau, un pixel de
    /// contour, puis la marge du texte dans la liste. Les noms d'onglets et le titre d'un onglet détaché s'y alignent.
    /// </summary>
    internal static float MessagesTextLeft => MathF.Round(EdgeMargin * S);

    /// <summary>Le même panneau, placé en coordonnées d'écran (aperçu des réglages).</summary>
    internal static void DrawMessagesPanelAt(MessageList list, ChatFeed feed, Vector2 min, Vector2 max, float opacity)
    {
        var drawList = ImGui.GetWindowDrawList();
        // Plus de panneau encadré : comme dans les HUD, le contenu est posé directement sur le fond de la fenêtre.

        ImGui.SetCursorScreenPos(min + new Vector2(0f, 1f));
        list.Draw(feed, new Vector2(MathF.Max(max.X - min.X, 10f), MathF.Max(max.Y - min.Y - 2f, 10f)));
    }

    /// <summary>
    /// Taille des icônes du chat : 90 % de leur taille native, arrondie au pixel comme dans les HUD des autres
    /// plugins, pour que toutes les icônes d'en-tête aient exactement la même taille.
    /// </summary>
    internal static float IconScale
    {
        get
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var native = ImGui.GetFontSize();
                return native > 0f ? MathF.Round(native * 0.9f) / native : 0.9f;
            }
        }
    }

    /// <summary>
    /// La même taille pour tous les boutons à icône du chat, sur un nombre entier de pixels. Les icônes réduites
    /// gardent un bouton de la taille habituelle, plus facile à viser.
    /// </summary>
    internal static float IconButtonSize => MathF.Round(ImGui.GetTextLineHeight() * MathF.Max(1f, IconScale) + 8f * S);

    /// <summary>
    /// La croix de la police est nettement plus petite que les autres icônes : elle est tracée à la main,
    /// à une taille accordée à la leur et exactement au centre.
    /// </summary>
    private static void DrawCloseCross(ImDrawListPtr drawList, Vector2 center, Vector4 color)
    {
        var reach = IconDraw.IconGlyphSize(FontAwesomeIcon.Cog, IconScale).Y / 2f * 0.72f;
        var thickness = MathF.Max(1.5f, 2f * S * MathF.Max(1f, IconScale));

        // Tracé direct : AddLine décale tout d'un demi-pixel en bas à droite, ce qui décentrait la croix.
        drawList.PathLineTo(center - new Vector2(reach, reach));
        drawList.PathLineTo(center + new Vector2(reach, reach));
        drawList.PathStroke(Col(color), ImDrawFlags.None, thickness);
        drawList.PathLineTo(center + new Vector2(-reach, reach));
        drawList.PathLineTo(center + new Vector2(reach, -reach));
        drawList.PathStroke(Col(color), ImDrawFlags.None, thickness);
    }

    /// <summary>Hauteur d'une case d'en-tête ou de saisie : une ligne de texte plus 14 (à 13 px), comme dans les HUD.</summary>
    /// <remarks>
    /// Arrondie à la parité du dessin des icônes (la roue sert de référence) : la place libre autour d'une icône se
    /// partage alors en deux marges égales, au pixel près, au lieu d'un pixel de plus d'un côté.
    /// </remarks>
    internal static float CellHeight
    {
        get
        {
            var cell = MathF.Round(ImGui.GetTextLineHeight() + Tip.U(14f));
            var ink = IconDraw.IconGlyphSize(FontAwesomeIcon.Cog, IconScale);
            var inkW = MathF.Round(ink.X);
            if ((int)(cell - inkW) % 2 != 0)
                cell += 1f;
            return cell;
        }
    }

    /// <summary>
    /// Épaisseur du contour de la fenêtre. Il occupe la première et la dernière ligne et colonne de pixels : les cases
    /// se placent à l'intérieur, pour que chaque icône soit au centre exact de la case visible.
    /// </summary>
    internal const float Frame = 1f;

    /// <summary>
    /// Une rangée de cases carrées collées au bord droit, de droite à gauche, séparées par des filets verticaux :
    /// exactement l'en-tête des HUD des autres plugins. Renvoie le bord gauche de la rangée.
    /// </summary>
    internal float HeaderCells(float width, float top, params (string Id, FontAwesomeIcon Icon, bool Active, Action Click)[] cells) =>
        HeaderCells(width, top, CellHeight, cells);

    /// <summary>La même rangée avec des cases plus étroites que hautes, quand la fenêtre est petite.</summary>
    private float HeaderCells(float width, float top, float cellWidth, (string Id, FontAwesomeIcon Icon, bool Active, Action Click)[] cells)
    {
        var cell = CellHeight;
        var drawList = ImGui.GetWindowDrawList();
        var origin = ImGui.GetWindowPos();
        var x = width - Frame - cellWidth;
        foreach (var (id, icon, active, click) in cells)
        {
            ImGui.SetCursorPos(new Vector2(x, top));
            if (IconButton(id, icon, cell, active, cellWidth))
                click();
            drawList.AddRectFilled(origin + new Vector2(x - 1f, top), origin + new Vector2(x, top + cell), Col(Tip.Rule));
            x -= cellWidth + 1f;
        }
        return x + cellWidth;
    }

    /// <summary>Un filet horizontal sur toute la largeur de la fenêtre.</summary>
    internal static void Rule(float width, float y)
    {
        var origin = ImGui.GetWindowPos();
        ImGui.GetWindowDrawList().AddRectFilled(origin + new Vector2(0f, y), origin + new Vector2(width, y + 1f), Col(Tip.Rule));
    }

    internal bool IconButton(string id, FontAwesomeIcon icon, float size, bool active = false, float width = 0f)
    {
        var min = ImGui.GetCursorScreenPos();
        var box = new Vector2(width > 0f ? width : size, size);
        var clicked = ImGui.InvisibleButton(id, box);
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();

        var isCross = icon == FontAwesomeIcon.Times;
        var center = new Vector2(MathF.Round(min.X + box.X / 2f), MathF.Round(min.Y + box.Y / 2f));

        // Une case : le fond remplit exactement le bouton. Actif, il s'inverse (fond clair, icône sombre).
        if (active)
            drawList.AddRectFilled(min, min + box, Col(Tip.Mist));
        else if (hovered)
            drawList.AddRectFilled(min, min + box, Col(HoverOverlay));

        // Hors survol, un gris plus clair quand le contraste est activé : il se détache mieux du décor.
        var idle = Cfg.TextOutline ? Vector4.Lerp(TextDim, TextMain, 0.6f) : TextDim;
        var color = active ? Tip.Carbon : hovered ? TextMain : idle;
        if (isCross)
            DrawCloseCross(drawList, center, color);
        else
            IconDraw.DrawIconCentered(icon, min, min + box, color, IconScale);

        return clicked;
    }
}
