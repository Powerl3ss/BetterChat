using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using BetterChat.Core;
using static BetterChat.Windows.ChatWindow;

namespace BetterChat.Windows;

/// <summary>Un onglet sorti du chat, à placer où l'on veut : le combat ou la compagnie libre dans un coin de l'écran.</summary>
public sealed class DetachedTabWindow : Window
{
    private readonly Plugin plugin;
    private readonly ChatWindow chat;
    private readonly MessageList messages;
    private readonly ChatInputBar input;
    private readonly SearchBar search;

    private IDisposable? windowStyle;
    private IDisposable? windowColors;

    public DetachedTabWindow(Plugin plugin, ChatWindow chat, ChatTabSettings tab)
        : base($"Onglet de BetterChat###BetterChatTab{tab.Id}", BaseFlags)
    {
        this.plugin = plugin;
        this.chat = chat;
        Tab = tab;
        messages = new MessageList(plugin);
        input = new ChatInputBar(plugin, messages, chat) { ClickedIn = OnClickedIn };
        messages.Input = input;
        search = new SearchBar(chat, text => plugin.FeedFor(Tab)?.SetSearch(text));

        RespectCloseHotkey = false;
        Size = new Vector2(360, 220);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(240, 140),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public ChatTabSettings Tab { get; }

    private Configuration Cfg => plugin.Configuration;

    public override bool DrawConditions()
    {
        if (Cfg.ChatVisible && Plugin.CurrentCharacterId != 0 && !HiddenByGame && !plugin.ChatCollapsed && !plugin.HiddenByRule)
            return true;

        input.ReleaseFocus();
        return false;
    }

    /// <summary>Écrire ici passe sur le canal choisi pour cet onglet, s'il y en a un : la fenêtre de la CL écrit à la CL.</summary>
    private void OnClickedIn()
    {
        if (Tab.InputChannel != ChatKind.Other)
            plugin.Game.SwitchChannel(Tab.InputChannel);
    }

    public override void PreDraw()
    {
        // Au premier affichage, vers la droite de l'écran : elle ne tombe pas sur le chat.
        var viewport = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(viewport.Pos + new Vector2(viewport.Size.X - 400f * S, viewport.Size.Y * 0.35f), ImGuiCond.FirstUseEver);

        // Chaque fenêtre détachée a son propre verrou, indépendant de celui du chat.
        Flags = BaseFlags;
        if (Tab.Locked)
            Flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;

        if (input.FocusRequested)
            ImGui.SetNextWindowFocus();

        PushWindowStyle(Cfg, out windowStyle, out windowColors);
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
        var feed = plugin.FeedFor(Tab);
        if (feed == null)
            return;

        var font = chat.ChatFont();
        using (font != null ? font.Push() : null)
        {
            using var popupPadding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(Tip.R(10f), Tip.R(8f)));
            var size = ImGui.GetWindowSize();
            // Même en-tête et même saisie que le chat : des cases de la hauteur de l'en-tête des HUD, plus leur filet.
            var headerH = Frame + CellHeight + 1f;
            var inputH = CellHeight + 1f + Frame;
            var searchH = search.Update(inputH);

            // La recherche a pu être effacée en sortant l'onglet du chat : elle suit ce que montre la barre.
            if (search.IsOpen)
                feed.SetSearch(search.Text);

            DrawHeader(feed, size, headerH);
            search.Draw(size, headerH, searchH, inputH, FontAwesomeIcon.SignInAlt);

            var translateH = input.AutoTranslateHeight(inputH);
            DrawMessagesPanel(messages, feed, size, headerH + searchH,
                              MathF.Max(size.Y - headerH - searchH - translateH - inputH, 10f), Cfg.WindowOpacity);
            input.DrawAutoTranslateBar(size, size.Y - inputH, translateH, inputH);

            ImGui.SetCursorPos(new Vector2(0f, size.Y - inputH));
            input.Draw(size, inputH);
        }
    }

    private void DrawHeader(ChatFeed feed, Vector2 size, float height)
    {
        var drawList = ImGui.GetWindowDrawList();
        var origin = ImGui.GetWindowPos();
        // Cases de droite, de droite à gauche : remettre dans le chat, verrou, recherche.
        var buttonX = chat.HeaderCells(size.X, Frame,
            ("##reattach", FontAwesomeIcon.SignInAlt, false, () => plugin.SetDetached(Tab, false)),
            ("##pin", FontAwesomeIcon.Thumbtack, Tab.Locked, () => { Tab.Locked = !Tab.Locked; Cfg.Save(); }),
            ("##search", FontAwesomeIcon.Search, search.IsOpen, search.Toggle));
        var cell = CellHeight;
        Rule(size.X, Frame + cell);

        // Le nom de l'onglet, aligné sur les messages, en Inter normale comme les titres.
        var textPos = origin + new Vector2(MessagesTextLeft, Frame + MathF.Floor((cell - ImGui.GetTextLineHeight()) / 2f));
        drawList.PushClipRect(origin, origin + new Vector2(buttonX - Tip.R(4f), Frame + cell), true);
        using (Tip.Fonts.Push(true, ImGui.GetFontSize()))
            messages.DrawOutlinedText(drawList, textPos, TextMain, Tab.Name);
        drawList.PopClipRect();

        // Le clic droit sur l'en-tête ouvre les options. L'en-tête reste libre pour déplacer la fenêtre.
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(origin, origin + new Vector2(buttonX, cell), false) && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup("##detachedMenu");

        if (Tip.BeginMenu("##detachedMenu"))
        {
            Tip.MenuTitle(Tab.Name);
            Tip.MenuSeparator();

            if (Tip.MenuItem("Remettre dans le chat", FontAwesomeIcon.SignInAlt))
                plugin.SetDetached(Tab, false);

            if (Tip.MenuItem("Exporter dans un fichier…", FontAwesomeIcon.FileExport))
                plugin.ExportFeed(feed);

            if (Tip.MenuItem("Options de l'onglet", FontAwesomeIcon.SlidersH))
                plugin.OpenConfigAtTabs();

            Tip.EndMenu();
        }
    }
}
