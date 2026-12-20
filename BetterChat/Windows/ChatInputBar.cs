using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using BetterChat.Chat;
using BetterChat.Core;
using static BetterChat.Windows.ChatWindow;

namespace BetterChat.Windows;

/// <summary>
/// La zone de saisie : canal, texte, historique, commandes proposées. Le chat en a une, et chaque onglet détaché a
/// la sienne. Le canal reste celui du jeu : il est le même pour toutes.
/// </summary>
public sealed class ChatInputBar
{
    private const int MaxSuggestions = 8;
    private const int InputBufferBytes = 2048;
    private const float ErrorSeconds = 4f;

    private readonly ImGui.ImGuiInputTextCallbackPtrDelegate inputCallback;
    private readonly ImGui.ImGuiInputTextCallbackPtrDelegate autoTranslateCallback;
    private bool autoTranslateTabPressed;
    private readonly InputHistory history;
    private readonly Plugin plugin;
    private readonly MessageList messages;
    private readonly ChatWindow chat;

    private bool focusedByCode;

    private string inputText = string.Empty;
    private bool inputActive;
    private bool focusRequested;
    private bool cursorToEnd;

    // Texte à placer dans la zone au prochain passage (historique, commande complétée, lien...).
    private string? pendingText;

    // Canaux parcourus avec Tab quand aucune commande n'est proposée.
    private bool cycleChannelRequested;

    // Autotraduction : la fenêtre de recherche, le mot qu'elle remplacera, les résultats.
    private const int AutoTranslateResultLimit = 50;
    private const int AutoTranslateRows = 5;
    private const float AutoTranslateRevealSpeed = 14f; // comme la barre de recherche
    private float autoTranslateShown;
    private bool autoTranslateScroll;
    private bool autoTranslateTabRequested;
    private bool autoTranslateFocus;
    private bool autoTranslateOpen;
    private string autoTranslateQuery = string.Empty;
    private string autoTranslateResultsFor = "\0";
    private int autoTranslateStart;
    private int autoTranslateSelected;
    private List<AutoTranslateEntry> autoTranslateResults = new();

    private List<CommandSuggestion> suggestions = new();
    private int selectedSuggestion = -1;
    private string suggestionsFor = string.Empty;
    private List<ChannelChoice>? channelMenu;
    private Vector2 channelPillMin;
    private float channelPillHeight;

    private string? inputError;
    private double inputErrorUntil;

    public ChatInputBar(Plugin plugin, MessageList messages, ChatWindow chat)
    {
        this.plugin = plugin;
        this.messages = messages;
        this.chat = chat;
        history = plugin.SentMessages;
        inputCallback = OnInputCallback;
        autoTranslateCallback = OnAutoTranslateCallback;
    }

    private Configuration Cfg => plugin.Configuration;
    private static Vector4 Accent => Tip.Mist;

    /// <summary>Appelé quand on clique dans la zone pour écrire.</summary>
    public Action? ClickedIn { get; set; }

    /// <summary>La fenêtre doit passer au premier plan pour que la zone prenne le clavier.</summary>
    public bool FocusRequested => focusRequested;

    /// <summary>La fenêtre disparaît. Le texte en cours reste, mais la zone ne reprendra pas le focus seule.</summary>
    public void ReleaseFocus()
    {
        inputActive = false;
        focusRequested = false;
    }

    private float Measure(string text) => messages.Measure(text);

    private void DrawOutlinedText(ImDrawListPtr drawList, Vector2 pos, Vector4 color, string text) =>
        messages.DrawOutlinedText(drawList, pos, color, text);

    // ------------------------------------------------------------ Depuis le jeu

    /// <summary>Le joueur a appuyé sur la touche qui ouvre le chat. Appelé depuis la boucle du jeu.</summary>
    public void OnGameActivated(string? text)
    {
        focusRequested = true;
        if (text != null && !inputText.Contains(text, StringComparison.Ordinal))
            AppendText(text);

        directChatPending = text == null && GameChat.DirectChatEnabled();
    }

    // Avec « discussion directe », la lettre qui ouvre le chat est encore dans la file d'ImGui à cette image.
    private bool directChatPending;

    public void FocusInput() => focusRequested = true;

    /// <summary>Ajoute un texte à la fin de la saisie et y donne le focus (lien d'objet...).</summary>
    public void AppendToInput(string text)
    {
        AppendText(text);
        focusRequested = true;
    }

    private void AppendText(string text)
    {
        var current = pendingText ?? inputText;
        var joined = current.Length == 0 || current.EndsWith(' ') || text == "/" ? current + text : current + " " + text;
        SetInput(joined);
    }

    private void SetInput(string text)
    {
        if (inputActive)
        {
            pendingText = text;
        }
        else
        {
            inputText = text;
            cursorToEnd = true;
        }
    }

    // ------------------------------------------------------------ Dessin

    public void Draw(Vector2 size, float height)
    {
        // Comme l'en-tête : un filet sur toute la largeur, puis une rangée de cases. À gauche, le canal ; au milieu,
        // la saisie à plat ; à droite, l'autotraduction. Des filets verticaux séparent les cases.
        var top = size.Y - height;
        Rule(size.X, top);
        var cell = CellHeight;
        var rowTop = top + 1f;

        var typedChannel = ChatChannels.FromTypedPrefix(inputText);
        var channel = typedChannel ?? plugin.Game.CurrentChannel;
        var label = ChannelText(channel, typedChannel != null);

        ImGui.SetCursorPos(new Vector2(Frame, rowTop));
        var pillW = Frame + DrawChannelPill(channel, label, cell);
        DrawChannelMenu();

        var origin = ImGui.GetWindowPos();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(origin + new Vector2(pillW, rowTop), origin + new Vector2(pillW + 1f, rowTop + cell), Col(Tip.Rule));

        var translateX = size.X - Frame - cell;
        var pad = EdgeMargin * S;
        var inputX = pillW + 1f + pad;
        ImGui.SetCursorPos(new Vector2(inputX, MathF.Round(rowTop + (cell - ImGui.GetFrameHeight()) / 2f)));
        DrawTextInput(MathF.Max(20f, translateX - 1f - pad - inputX), channel);

        DrawInputFeedback();
        DrawSuggestions();
        DrawMacroPreview();

        ImGui.SetCursorPos(new Vector2(translateX, rowTop));
        if (chat.IconButton("##autoTranslateButton", FontAwesomeIcon.Language, cell, autoTranslateOpen))
            OpenAutoTranslate(toggle: true);
        drawList.AddRectFilled(origin + new Vector2(translateX - 1f, rowTop), origin + new Vector2(translateX, rowTop + cell), Col(Tip.Rule));
    }

    // ------------------------------------------------------------ Autotraduction

    /// <summary>Ouvre la barre sur le dernier mot tapé : le mot choisi le remplacera. Un second clic la ferme.</summary>
    private void OpenAutoTranslate(bool toggle = false)
    {
        if (toggle && autoTranslateOpen)
        {
            CloseAutoTranslate();
            return;
        }

        var (start, word) = AutoTranslateText.LastWord(inputText);
        autoTranslateStart = start;
        autoTranslateQuery = word;
        autoTranslateSelected = 0;
        autoTranslateOpen = true;
        autoTranslateFocus = true;
    }

    private void CloseAutoTranslate()
    {
        autoTranslateOpen = false;
        focusRequested = true;
    }

    private float AutoTranslateRowHeight => MathF.Round(ImGui.GetTextLineHeight() + 6f * S);

    private int AutoTranslateVisibleRows =>
        autoTranslateQuery.Trim().Length == 0 || plugin.Game.AutoTranslate.Entries == null
            ? 0
            : Math.Clamp(autoTranslateResults.Count, 1, AutoTranslateRows); // une ligne pour « Aucun mot trouvé »

    /// <summary>
    /// Fait avancer l'animation et renvoie la hauteur occupée au-dessus de la saisie, comme la barre de recherche
    /// sous les onglets. Elle grandit avec les résultats.
    /// </summary>
    public float AutoTranslateHeight(float barHeight)
    {
        UpdateAutoTranslateResults();
        var target = autoTranslateOpen ? barHeight + AutoTranslateVisibleRows * AutoTranslateRowHeight : 0f;
        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
        autoTranslateShown += (target - autoTranslateShown) * (1f - MathF.Exp(-AutoTranslateRevealSpeed * dt));
        if (MathF.Abs(target - autoTranslateShown) < 0.5f)
            autoTranslateShown = target;

        return MathF.Round(autoTranslateShown);
    }

    /// <summary>
    /// La barre sort de derrière la saisie en glissant vers le haut, puis les mots trouvés apparaissent au-dessus
    /// d'elle. Les messages remontent pour leur faire place.
    /// </summary>
    public void DrawAutoTranslateBar(Vector2 size, float bottom, float shown, float barHeight)
    {
        if (shown <= 0f)
            return;

        var origin = ImGui.GetWindowPos();
        var top = bottom - shown;
        var reveal = Math.Clamp(shown / barHeight, 0f, 1f);

        ImGui.PushClipRect(origin + new Vector2(0f, top), origin + new Vector2(size.X, bottom), true);
        using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, MathF.Max(reveal, 0.001f) * ImGui.GetStyle().Alpha))
        {
            var barTop = bottom - MathF.Min(shown, barHeight);
            DrawAutoTranslateField(size, barTop, barHeight, reveal);
            DrawAutoTranslateResults(size, barTop, barTop - top);
        }
        ImGui.PopClipRect();
    }

    private void DrawAutoTranslateField(Vector2 size, float top, float height, float reveal)
    {
        // Comme la saisie : un filet dessus, le champ à plat, la croix dans une case collée au bord droit, dans la
        // colonne du bouton d'autotraduction.
        var margin = EdgeMargin * S;
        var close = CellHeight;
        var closeX = size.X - Frame - close;
        Rule(size.X, top);
        var origin = ImGui.GetWindowPos();
        ImGui.GetWindowDrawList().AddRectFilled(origin + new Vector2(closeX - 1f, top + 1f), origin + new Vector2(closeX, top + 1f + close), Col(Tip.Rule));

        ImGui.SetCursorPos(new Vector2(margin, MathF.Round(top + 1f + (close - ImGui.GetFrameHeight()) / 2f)));
        ImGui.SetNextItemWidth(closeX - 1f - margin * 2f);

        // Attend que la barre soit assez sortie : une zone encore hors du cadre ne peut pas prendre le focus.
        if (autoTranslateFocus && reveal >= 0.5f)
        {
            ImGui.SetKeyboardFocusHere();
            autoTranslateFocus = false;
        }

        using (ImRaii.PushColor(ImGuiCol.FrameBg, Vector4.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f))
            ImGui.InputTextWithHint("##autoTranslateQuery", "Chercher un mot de l'autotraduction...", ref autoTranslateQuery, 64,
                                    ImGuiInputTextFlags.CallbackCompletion, autoTranslateCallback);

        var active = ImGui.IsItemActive();
        var deactivated = ImGui.IsItemDeactivated();

        // Les flèches choisissent, Entrée valide, Échap ferme : le clavier suffit.
        if (active && autoTranslateResults.Count > 0)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow))
            {
                autoTranslateSelected = Math.Min(autoTranslateSelected + 1, autoTranslateResults.Count - 1);
                autoTranslateScroll = true;
            }

            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow))
            {
                autoTranslateSelected = Math.Max(autoTranslateSelected - 1, 0);
                autoTranslateScroll = true;
            }
        }

        // Tab complète avec le mot choisi, comme Entrée : c'est le geste de l'autotraduction du jeu.
        var tab = autoTranslateTabPressed;
        autoTranslateTabPressed = false;
        var enter = tab || (deactivated && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)));
        var escape = deactivated && ImGui.IsKeyPressed(ImGuiKey.Escape, false);

        ImGui.SetCursorPos(new Vector2(closeX, top + 1f));
        if (chat.IconButton("##closeAutoTranslate", FontAwesomeIcon.Times, close) || escape)
            CloseAutoTranslate();
        else if (enter && autoTranslateResults.Count > 0)
            PickAutoTranslate(autoTranslateResults[autoTranslateSelected]);
    }

    private int OnAutoTranslateCallback(ImGuiInputTextCallbackDataPtr data)
    {
        if (data.EventFlag.HasFlag(ImGuiInputTextFlags.CallbackCompletion))
            autoTranslateTabPressed = true;
        return 0;
    }

    private void UpdateAutoTranslateResults()
    {
        if (autoTranslateResultsFor == autoTranslateQuery || plugin.Game.AutoTranslate.Entries is not { } entries)
            return;

        autoTranslateResultsFor = autoTranslateQuery;
        autoTranslateResults = AutoTranslateSearch.Find(entries, autoTranslateQuery, AutoTranslateResultLimit);
        autoTranslateSelected = 0;
    }

    /// <param name="bottom">Le haut de la barre : la liste se pose dessus.</param>
    /// <param name="room">Hauteur déjà sortie au-dessus de la barre : la liste ne déborde pas pendant l'animation.</param>
    private void DrawAutoTranslateResults(Vector2 size, float bottom, float room)
    {
        var rows = AutoTranslateVisibleRows;
        if (rows == 0)
            return;

        var margin = EdgeMargin * S;
        var width = size.X - margin * 2f;
        var rowH = AutoTranslateRowHeight;
        var lineH = ImGui.GetTextLineHeight();

        if (autoTranslateResults.Count == 0)
        {
            ImGui.SetCursorPos(new Vector2(margin + 6f * S, MathF.Round(bottom - rowH + (rowH - lineH) / 2f)));
            ImGui.TextColored(TextDim, "Aucun mot trouvé.");
            return;
        }

        var listH = MathF.Min(rows * rowH, MathF.Floor(room));
        if (listH < 1f)
            return;

        ImGui.SetCursorPos(new Vector2(margin, bottom - listH));

        using var list = ImRaii.Child("##autoTranslateList", new Vector2(width, listH), false);
        if (!list.Success)
            return;

        var drawList = ImGui.GetWindowDrawList();
        AutoTranslateEntry? picked = null;
        for (var i = 0; i < autoTranslateResults.Count; i++)
        {
            var entry = autoTranslateResults[i];
            var min = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##autoTranslate{i}", new Vector2(width, rowH)))
                picked = entry;

            if (ImGui.IsItemHovered() && ImGui.GetIO().MouseDelta != Vector2.Zero)
                autoTranslateSelected = i;

            var selected = i == autoTranslateSelected;
            if (selected && autoTranslateScroll)
            {
                ImGui.SetScrollHereY();
                autoTranslateScroll = false;
            }

            if (selected)
                drawList.AddRectFilled(min, min + new Vector2(width, rowH), Col(Tip.Mist));

            var textY = min.Y + MathF.Round((rowH - lineH) / 2f);
            var textW = Measure(entry.Text);
            if (selected)
                drawList.AddText(new Vector2(min.X + 6f * S, textY), Col(Tip.Carbon), entry.Text);
            else
                DrawOutlinedText(drawList, new Vector2(min.X + 6f * S, textY), TextMain, entry.Text);

            // La catégorie, à droite, si elle tient.
            var titleW = Measure(entry.Title);
            if (entry.Title.Length > 0 && 6f * S + textW + 16f * S + titleW < width - 6f * S)
                DrawOutlinedText(drawList, new Vector2(min.X + width - 6f * S - titleW, textY), Cfg.SecondaryColor, entry.Title);
        }

        if (picked != null)
            PickAutoTranslate(picked);
    }

    private void PickAutoTranslate(AutoTranslateEntry entry)
    {
        plugin.Game.AutoTranslate.Remember(entry);
        var start = Math.Min(autoTranslateStart, inputText.Length);
        inputText = inputText[..start] + AutoTranslateText.Wrap(entry.Text) + " ";
        autoTranslateOpen = false;
        focusRequested = true;
        cursorToEnd = true;
    }

    /// <summary>Ce que deviendront &lt;t&gt;, &lt;flag&gt; et les autres raccourcis, juste au-dessus de la saisie.</summary>
    private void DrawMacroPreview()
    {
        if (!Cfg.ShowMacroPreview || !inputActive || suggestions.Count > 0 || inputError != null || !inputText.Contains('<'))
            return;

        var preview = MacroPreview.Expand(inputText, MacroResolver.Resolve, out var changed);
        if (!changed)
            return;

        var min = ImGui.GetItemRectMin();
        var width = ImGui.GetItemRectSize().X;
        ImGui.SetNextWindowPos(min - new Vector2(0f, 6f * S), ImGuiCond.Always, new Vector2(0f, 1f));

        using var tooltip = Tip.Begin();
        Tip.Note("Aperçu de ton message");
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + MathF.Max(width - Tip.Padding.X * 2f, 160f * S));
        ImGui.TextUnformatted(preview);
        ImGui.PopTextWrapPos();
    }

    private string ChannelText(ChatKind channel, bool typed)
    {
        if (channel == ChatKind.TellOutgoing && !typed)
            return plugin.Game.TellTarget.Length > 0 ? $"MP {plugin.Game.TellTarget}" : "Message privé";

        return GameChat.ChannelLabel(channel);
    }

    /// <summary>
    /// La case du canal actif, collée au bord gauche : un petit carré et le nom dans la couleur du canal. Un clic ouvre
    /// la liste ; au survol, un léger voile.
    /// </summary>
    private float DrawChannelPill(ChatKind channel, string label, float height)
    {
        var color = plugin.Colors.Of(channel);
        var maxLabel = 170f * S;
        // Centrage sur le dessin réel des lettres, pas sur leur case : la police laisse un vide après la dernière
        // lettre, qui faisait paraître la marge droite plus grande que la gauche.
        var (inkLeft, inkRight) = MessageList.TextInkBounds(label);
        var labelW = MathF.Min(inkRight - inkLeft, maxLabel);
        var pad = EdgeMargin * S;
        var sq = MathF.Max(2f, MathF.Round(Tip.U(3f)));
        var gap = Tip.U(7f);
        var size = new Vector2(MathF.Round(pad + sq * 2f + gap + labelW + pad), height);

        var min = ImGui.GetCursorScreenPos();
        channelPillMin = min;
        channelPillHeight = height;
        if (ImGui.InvisibleButton("##channel", size))
        {
            channelMenu = GameChat.AvailableChannels();
            ImGui.OpenPopup("##channelMenu");
        }

        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();
        // Un fond très léger de la couleur du canal, un peu plus soutenu au survol ou menu ouvert : on voit où part le message.
        var tint = hovered || ImGui.IsPopupOpen("##channelMenu") ? 0.22f : 0.12f;
        drawList.AddRectFilled(min, min + size, Col(color with { W = tint }));

        var textY = MathF.Floor(min.Y + (height - ImGui.GetTextLineHeight()) / 2f);
        var sc = new Vector2(MathF.Round(min.X + pad + sq), MathF.Round(textY + Tip.CapMiddle()));
        drawList.AddRectFilled(sc - new Vector2(sq), sc + new Vector2(sq), Col(color with { W = 1f }));

        var textPos = new Vector2(MathF.Round(min.X + pad + sq * 2f + gap - inkLeft), textY);
        drawList.PushClipRect(min, min + new Vector2(size.X - pad / 2f, height), true);
        DrawOutlinedText(drawList, textPos, color, label);
        drawList.PopClipRect();

        return size.X;
    }

    // Menu des canaux, même anatomie que les menus du clic droit : lignes séparées par des filets légers, ligne
    // survolée inversée, un carré (ou une icône), le trait « | », le nom dans la couleur du canal, la commande à
    // droite et une coche pour le canal actif. Puis les derniers messages privés.
    private static float ChannelRowHeight => MathF.Round(ImGui.GetTextLineHeight() + Tip.U(12f));
    private static float ChannelEdge => Tip.U(12f);
    private static float ChannelMarkX => ChannelEdge + MathF.Round(ImGui.GetTextLineHeight() * 0.4f);
    private static float ChannelBarX => MathF.Round(ChannelMarkX + ImGui.GetTextLineHeight() * 0.4f + Tip.U(7f));
    private static float ChannelTextX => ChannelBarX + 1f + Tip.U(7f);

    /// <summary>Le menu s'ouvre juste au-dessus de la case du canal. S'il n'a pas la place (chat en haut de l'écran), dessous.</summary>
    private void PlaceChannelMenu()
    {
        var channels = channelMenu?.Count ?? 0;
        var tells = plugin.RecentTells.People.Count;
        var rowStep = ChannelRowHeight + 1f;
        var headers = tells > 0 ? ChannelRowHeight : 0f;
        var estimatedHeight = (channels + tells) * rowStep + headers + 2f;
        var fitsAbove = channelPillMin.Y - estimatedHeight >= ImGuiHelpers.MainViewport.Pos.Y;

        if (fitsAbove)
            ImGui.SetNextWindowPos(channelPillMin, ImGuiCond.Always, new Vector2(0f, 1f));
        else
            ImGui.SetNextWindowPos(channelPillMin + new Vector2(0f, channelPillHeight), ImGuiCond.Always);
    }

    private void DrawChannelMenu()
    {
        PlaceChannelMenu();
        using var popupStyle = Tip.PushPopupStyle();
        if (!ImGui.BeginPopup("##channelMenu"))
            return;

        var channels = channelMenu ?? new List<ChannelChoice>();
        var tells = plugin.RecentTells.People;
        var current = plugin.Game.CurrentChannel;

        // Largeur commune à toutes les lignes : nom le plus long + commande la plus longue.
        var nameW = 0f;
        var detailW = 0f;
        foreach (var choice in channels)
        {
            nameW = MathF.Max(nameW, ImGui.CalcTextSize(choice.Label).X);
            detailW = MathF.Max(detailW, ImGui.CalcTextSize(ChatChannels.Command(choice.Kind)).X);
        }
        foreach (var person in tells)
        {
            nameW = MathF.Max(nameW, ImGui.CalcTextSize(person.Text).X);
            detailW = MathF.Max(detailW, ImGui.CalcTextSize(person.World).X);
        }
        var lineH = ImGui.GetTextLineHeight();
        var rowW = MathF.Max(Tip.U(180f), ChannelTextX + nameW + Tip.U(24f) + detailW + Tip.U(10f) + lineH + ChannelEdge);

        var first = true;
        for (var i = 0; i < channels.Count; i++)
        {
            var choice = channels[i];
            if (ChannelRow($"##ch{i}", rowW, plugin.Colors.Of(choice.Kind), null, choice.Label,
                           ChatChannels.Command(choice.Kind), current == choice.Kind, !first))
            {
                plugin.Game.SwitchChannel(choice.Kind);
                FocusInput();
                ImGui.CloseCurrentPopup();
            }
            first = false;
        }

        if (tells.Count > 0)
        {
            MenuHeader("messages privés récents", rowW);
            var tellColor = plugin.Colors.Of(ChatKind.TellOutgoing);
            for (var i = 0; i < tells.Count; i++)
            {
                var person = tells[i];
                var active = current == ChatKind.TellOutgoing && plugin.Game.TellTarget == person.TellTarget;
                if (ChannelRow($"##tell{i}", rowW, tellColor, FontAwesomeIcon.User, person.Text, person.World, active, i > 0))
                {
                    plugin.Game.SwitchToTell(person);
                    FocusInput();
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        ImGui.EndPopup();
    }

    /// <summary>Titre d'une partie du menu : filet plein, puis petites lettres grises, puis un filet plein.</summary>
    private static void MenuHeader(string text, float width)
    {
        var min = ImGui.GetCursorScreenPos();
        var rowH = ChannelRowHeight;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, min + new Vector2(width, 1f), Col(Tip.Rule));
        ImGui.Dummy(new Vector2(width, rowH));
        dl.AddText(new Vector2(min.X + ChannelEdge, MathF.Floor(min.Y + (rowH - ImGui.GetTextLineHeight()) / 2f)), Col(Tip.Graphite), text);
        dl.AddRectFilled(new Vector2(min.X, min.Y + rowH), new Vector2(min.X + width, min.Y + rowH + 1f), Col(Tip.Rule));
        ImGui.Dummy(new Vector2(width, 1f));
    }

    /// <summary>Une ligne du menu ; survolée, elle s'inverse. Renvoie vrai quand on clique dessus.</summary>
    private bool ChannelRow(string id, float width, Vector4 color, FontAwesomeIcon? icon, string name, string detail, bool active, bool ruleAbove)
    {
        var rowH = ChannelRowHeight;
        var min = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        if (ruleAbove)
        {
            dl.AddRectFilled(min, min + new Vector2(width, 1f), Col(Tip.RuleSoft));
            ImGui.Dummy(new Vector2(width, 1f));
            min = ImGui.GetCursorScreenPos();
        }
        var max = min + new Vector2(width, rowH);
        var clicked = ImGui.InvisibleButton(id, new Vector2(width, rowH));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
            dl.AddRectFilled(min, max, Col(Tip.Mist));

        var lineH = ImGui.GetTextLineHeight();
        var textY = MathF.Floor(min.Y + (rowH - lineH) / 2f);
        var middle = MathF.Round(textY + Tip.CapMiddle());
        var ink = color with { W = 1f };

        // Petit carré de la couleur du canal, ou icône (messages privés).
        if (icon is { } fa)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = fa.ToIconString();
                var scale = 0.75f;
                var size = ImGui.CalcTextSize(glyph) * scale;
                dl.AddText(ImGui.GetFont(), ImGui.GetFontSize() * scale,
                           new Vector2(MathF.Round(min.X + ChannelMarkX - size.X / 2f), MathF.Round(middle - size.Y / 2f)),
                           Col(hovered ? Tip.Carbon : ink), glyph);
            }
        }
        else
        {
            var sq = MathF.Max(2f, MathF.Round(Tip.U(3.5f)));
            var sc = new Vector2(MathF.Round(min.X + ChannelMarkX), middle);
            dl.AddRectFilled(sc - new Vector2(sq), sc + new Vector2(sq), Col(ink));
        }

        // Trait « | », puis le nom dans la couleur du canal (sombre sur la ligne inversée).
        var half = MathF.Round(lineH * 0.42f);
        var bx = MathF.Round(min.X + ChannelBarX) + 0.5f;
        dl.AddLine(new Vector2(bx, middle - half), new Vector2(bx, middle + half), Col(hovered ? Tip.Carbon with { W = 0.30f } : Tip.Mist with { W = 0.22f }), 1f);
        dl.AddText(new Vector2(min.X + ChannelTextX, textY), Col(hovered ? Tip.Carbon : ink), name);

        // Coche du canal actif, tout à droite ; la commande juste avant.
        var right = max.X - ChannelEdge;
        if (active)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = FontAwesomeIcon.Check.ToIconString();
                var scale = 0.75f;
                var size = ImGui.CalcTextSize(glyph) * scale;
                dl.AddText(ImGui.GetFont(), ImGui.GetFontSize() * scale,
                           new Vector2(MathF.Round(right - size.X), MathF.Round(middle - size.Y / 2f)), Col(hovered ? Tip.Carbon : Tip.Mist), glyph);
            }
        }
        right -= lineH + Tip.U(10f);

        if (detail.Length > 0)
        {
            var detailSize = ImGui.CalcTextSize(detail);
            dl.AddText(new Vector2(right - detailSize.X, textY), Col(hovered ? Tip.Carbon with { W = 0.6f } : Tip.Graphite), detail);
        }

        return clicked;
    }

    private void DrawTextInput(float width, ChatKind channel)
    {
        // Saisie à plat, sans cadre : elle occupe sa case entre les filets. La case du canal dit où part le message.
        using var border = ImRaii.PushColor(ImGuiCol.Border, Vector4.Zero);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f);
        using var background = ImRaii.PushColor(ImGuiCol.FrameBg, Vector4.Zero);

        if (focusRequested)
        {
            ImGui.SetKeyboardFocusHere();
            focusRequested = false;
            focusedByCode = true;
            cursorToEnd = true;
            plugin.RefreshCommandsIfNeeded();
            AbsorbDirectChatLetter();
        }

        ImGui.SetNextItemWidth(width);
        const ImGuiInputTextFlags Flags =
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CallbackAlways |
            ImGuiInputTextFlags.CallbackHistory | ImGuiInputTextFlags.CallbackCompletion;

        var submitted = ImGui.InputTextWithHint("##chatInput", "Écris ton message...", ref inputText, InputBufferBytes, Flags, inputCallback);

        var wasActive = inputActive;
        inputActive = ImGui.IsItemActive();
        if (inputActive && !wasActive)
        {
            if (!focusedByCode)
                ClickedIn?.Invoke();
            focusedByCode = false;
        }

        if (inputActive && inputText.Length > 0 && inputText[0] == '/')
            plugin.RefreshCommandsIfNeeded();

        if (cycleChannelRequested)
        {
            cycleChannelRequested = false;
            CycleChannel();
        }

        if (autoTranslateTabRequested)
        {
            autoTranslateTabRequested = false;
            OpenAutoTranslate();
        }

        UpdateSuggestions();

        if (submitted)
            Submit();
    }

    /// <summary>Récupère la lettre qui vient d'ouvrir le chat, encore en file d'attente à cette image.</summary>
    private void AbsorbDirectChatLetter()
    {
        if (!directChatPending)
            return;

        directChatPending = false;
        var queue = ImGui.GetIO().InputQueueCharacters;
        if (queue.Size == 0)
            return;

        var c = (char)queue[0];
        if (!char.IsControl(c))
            SetInput(inputText + c);
    }

    private void Submit()
    {
        // Une commande choisie à la flèche : Entrée la complète au lieu d'envoyer ce qui est tapé.
        if (selectedSuggestion >= 0 && selectedSuggestion < suggestions.Count)
        {
            inputText = suggestions[selectedSuggestion].Command + " ";
            selectedSuggestion = -1;
            cursorToEnd = true;
            focusRequested = true;
            return;
        }

        var text = inputText;
        switch (plugin.Game.Send(text))
        {
            case SendResult.Sent:
                history.Add(ChatText.Normalize(text));
                inputText = string.Empty;
                inputError = null;
                if (Cfg.KeepFocusAfterSend)
                    focusRequested = true;
                break;

            case SendResult.Empty:
                inputText = string.Empty;
                break;

            case SendResult.TooLong:
                ShowInputError($"Commande trop longue : {ChatText.ByteLength(text)} / {ChatText.MaxBytes}. Elle n'a pas été envoyée.");
                focusRequested = true;
                break;

            case SendResult.InvalidCharacters:
                ShowInputError("Ce message contient des caractères refusés par le jeu. Il n'a pas été envoyé.");
                focusRequested = true;
                break;
        }
    }

    private void ShowInputError(string message)
    {
        inputError = message;
        inputErrorUntil = ImGui.GetTime() + ErrorSeconds;
    }

    /// <summary>Compteur à l'approche de la limite, ou message d'erreur, juste au-dessus de la zone de saisie.</summary>
    private void DrawInputFeedback()
    {
        string? text = null;
        var color = TextDim;

        if (inputError != null && ImGui.GetTime() < inputErrorUntil)
        {
            text = inputError;
            color = Danger;
        }
        else
        {
            inputError = null;
            // Une lettre accentuée compte double pour le jeu. Au-delà de la limite, le message part en plusieurs fois.
            var bytes = ChatText.ByteLength(inputText);
            if (bytes >= ChatText.MaxBytes - 100)
            {
                var parts = bytes > ChatText.MaxBytes ? GameChat.PartCount(inputText) : 1;
                text = parts > 1 ? $"{bytes} / {ChatText.MaxBytes}  |  envoyé en {parts} messages" : $"{bytes} / {ChatText.MaxBytes}";
                color = parts == 0 ? Danger : parts > 1 ? Accent : TextDim;
            }
        }

        if (text == null)
            return;

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var size = ImGui.CalcTextSize(text);
        var pos = new Vector2(max.X - size.X - 4f * S, min.Y - size.Y - 6f * S); // le fond s'aligne sur le bord de la saisie
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos - new Vector2(4f, 2f) * S, pos + size + new Vector2(4f, 2f) * S, Col(PopupBg));
        drawList.AddRect(pos - new Vector2(4f, 2f) * S, pos + size + new Vector2(4f, 2f) * S, Col(Tip.Rule), 0f, ImDrawFlags.None, 1f);
        drawList.AddText(pos, Col(color), text);
    }

    // ------------------------------------------------------------ Canal suivant

    private void CycleChannel()
    {
        var channels = GameChat.AvailableChannels();
        var index = channels.FindIndex(c => c.Kind == plugin.Game.CurrentChannel);
        plugin.Game.SwitchChannel(channels[(index + 1) % channels.Count].Kind);
    }

    // ------------------------------------------------------------ Commandes proposées

    private void UpdateSuggestions()
    {
        if (!inputActive || !Cfg.CommandSuggestions)
        {
            suggestions.Clear();
            selectedSuggestion = -1;
            suggestionsFor = string.Empty;
            return;
        }

        if (inputText == suggestionsFor)
            return;

        suggestionsFor = inputText;
        selectedSuggestion = -1;
        suggestions = plugin.Commands.Suggest(inputText, MaxSuggestions);
    }

    private void DrawSuggestions()
    {
        if (suggestions.Count == 0)
            return;

        var min = ImGui.GetItemRectMin();
        var lineH = ImGui.GetTextLineHeight() + Tip.Spacing.Y; // espacement de l'infobulle stylée
        var height = lineH * (suggestions.Count + 1) + Tip.Padding.Y * 2f;
        ImGui.SetNextWindowPos(new Vector2(min.X, min.Y - height - 6f * S));

        using var tooltip = Tip.Begin();

        // Les descriptions commencent toutes au même endroit, après la commande la plus longue.
        var commandW = 0f;
        foreach (var suggestion in suggestions)
            commandW = MathF.Max(commandW, ImGui.CalcTextSize(suggestion.Command).X);

        var left = ImGui.GetCursorPosX();
        for (var i = 0; i < suggestions.Count; i++)
        {
            var suggestion = suggestions[i];
            ImGui.TextColored(i == selectedSuggestion ? Accent : TextMain, suggestion.Command);
            if (suggestion.Description.Length > 0)
            {
                ImGui.SameLine(left + commandW + 12f * S);
                ImGui.TextColored(TextDim, Shorten(suggestion.Description, 60));
            }
        }

        Tip.Hint("Tab : compléter  |  Flèches : choisir");
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + "...";

    // ------------------------------------------------------------ Rappel de la zone de texte

    private unsafe int OnInputCallback(ImGuiInputTextCallbackDataPtr data)
    {
        if (data.EventFlag.HasFlag(ImGuiInputTextFlags.CallbackAlways))
        {
            if (pendingText != null)
            {
                Replace(data, pendingText);
                pendingText = null;
                cursorToEnd = false;
            }
            else if (cursorToEnd)
            {
                data.ClearSelection();
                data.CursorPos = data.BufTextLen;
                cursorToEnd = false;
            }

            return 0;
        }

        if (data.EventFlag.HasFlag(ImGuiInputTextFlags.CallbackHistory))
        {
            var up = data.EventKey == ImGuiKey.UpArrow;

            // Les flèches parcourent d'abord les commandes proposées, sinon les messages déjà envoyés.
            if (suggestions.Count > 0)
            {
                var step = up ? -1 : 1;
                selectedSuggestion = selectedSuggestion < 0
                    ? (up ? suggestions.Count - 1 : 0)
                    : (selectedSuggestion + step + suggestions.Count) % suggestions.Count;
                return 0;
            }

            var current = System.Text.Encoding.UTF8.GetString(data.BufTextSpan);
            var text = up ? history.Older(current) : history.Newer();
            if (text != null)
                Replace(data, text);

            return 0;
        }

        if (data.EventFlag.HasFlag(ImGuiInputTextFlags.CallbackCompletion))
        {
            if (suggestions.Count > 0)
            {
                var choice = suggestions[Math.Max(selectedSuggestion, 0)];
                Replace(data, choice.Command + " ");
                selectedSuggestion = -1;
            }
            else if (data.BufTextLen == 0)
            {
                cycleChannelRequested = true;
            }
            else
            {
                // Comme dans le jeu : Tab après un mot ouvre l'autotraduction.
                autoTranslateTabRequested = true;
            }
        }

        return 0;
    }

    private static void Replace(ImGuiInputTextCallbackDataPtr data, string text)
    {
        data.DeleteChars(0, data.BufTextLen);
        data.InsertChars(0, text);
        data.ClearSelection();
        data.CursorPos = data.BufTextLen;
    }
}
