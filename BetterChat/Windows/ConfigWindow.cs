using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using BetterChat.Chat;
using BetterChat.Core;

namespace BetterChat.Windows;

/// <summary>Les réglages de BetterChat.</summary>
internal sealed class ConfigWindow(Plugin plugin) : SettingsPanel("BetterChat", Plugin.PluginInterface, plugin.Configuration.Save)
{
    private static readonly Configuration D = new();
    private static readonly ChatSection[] ChatSections = Enum.GetValues<ChatSection>();
    private readonly Plugin plugin = plugin;
    private Configuration Cfg => plugin.Configuration;

    protected override IReadOnlyList<string> Tabs { get; } = new[] { "Chat", "Onglets", "Contexte", "Alertes", "Joueurs", "Apparence" };

    /// <summary>Au survol d'un réglage d'apparence, le contour du chat passe en ambre, comme celui des HUD.</summary>
    protected override bool AffectsHud(int index) => index == Tabs.Count - 1;

    /// <summary>Ouvre directement les onglets, sur celui qui est affiché.</summary>
    public void ShowTabsPage()
    {
        editedTab = Cfg.ActiveTab;
        OpenAt(1);
    }

    protected override void DrawTab(int index)
    {
        switch (index)
        {
            case 0: ChatPage(); break;
            case 1: TabsPage(); break;
            case 2: ContextPage(); break;
            case 3: AlertsPage(); break;
            case 4: PlayersPage(); break;
            default: LookPage(); break;
        }
    }

    // ------------------------------------------------------------------ Chat

    private void ChatPage()
    {
        Group("Fenêtre");
        if (plugin.OtherChatPluginLoaded)
            Note("Chat 2 est actif et remplace aussi le chat du jeu : les deux se disputeraient la touche Entrée. BetterChat ne masque rien tant qu'il est chargé. Le désactiver dans /xlplugins.", true);
        Toggle("Afficher", "Aussi avec /bchat. Masqué, le chat du jeu revient.", Cfg.ChatVisible, D.ChatVisible, v =>
        {
            if (v != Cfg.ChatVisible) plugin.ToggleChat();
        });
        Toggle("Masquer le chat du jeu", "Désactivé, les deux chats sont affichés côte à côte.", Cfg.HideNativeChat, D.HideNativeChat, v => Cfg.HideNativeChat = v);
        Toggle("Verrouiller la position", "Le chat ne se déplace plus et ne change plus de taille. Aussi avec /bchat lock. Un onglet détaché garde son propre verrou.", Cfg.Locked, D.Locked, v => Cfg.Locked = v);
        Command("Position", "Ramène le chat à sa place de départ, s'il a disparu hors de l'écran.", "Replacer", () =>
        {
            plugin.ResetChatPosition();
            Say("Chat replacé.");
        });

        Group("Visibilité");
        Several("Masquer quand", "Plusieurs choix possibles. L'affichage revient tout seul ensuite. La touche du chat le réaffiche avant.",
                ("En combat", Cfg.HideInCombat, D.HideInCombat, v => Cfg.HideInCombat = v),
                ("En instance", Cfg.HideInDuty, D.HideInDuty, v => Cfg.HideInDuty = v));

        Group("Saisie");
        Toggle("Garder le focus après l'envoi", "Pour enchaîner les messages. Désactivé, le jeu reprend le clavier.", Cfg.KeepFocusAfterSend, D.KeepFocusAfterSend, v => Cfg.KeepFocusAfterSend = v);
        Toggle("Proposer les commandes", "En tapant « / » : commandes du jeu et des plugins, complétées avec Tab.", Cfg.CommandSuggestions, D.CommandSuggestions, v => Cfg.CommandSuggestions = v);
        Toggle("Aperçu avant l'envoi", "Montre ce que donneront <t>, <flag> et les autres raccourcis du jeu.", Cfg.ShowMacroPreview, D.ShowMacroPreview, v => Cfg.ShowMacroPreview = v);

        Group("Objets");
        Toggle("Prix du marché au survol", "Le prix le plus bas, demandé au site Universalis. Désactivé, le plugin ne contacte aucun site.", Cfg.MarketPrices, D.MarketPrices, v => Cfg.MarketPrices = v);

        Group("Historique");
        Toggle("Garder les messages entre deux sessions", "Sur ce PC uniquement, un fichier par personnage. Le combat n'est jamais enregistré.", Cfg.KeepHistory, D.KeepHistory, v => Cfg.KeepHistory = v);
        Command("Effacer tous les messages", "Ceux de la mémoire et le fichier du personnage.", "Effacer", () => Confirm("Tout effacer, fichier compris", FontAwesomeIcon.Trash, plugin.ClearMessages), danger: true);
    }

    // ------------------------------------------------------------------ Onglets

    private int editedTab;
    private readonly HashSet<ChatSection> openSections = new();

    private void TabsPage()
    {
        if (!Listing) return;
        editedTab = Math.Clamp(editedTab, 0, Cfg.Tabs.Count - 1);
        Group("Onglets", Cfg.Tabs.Count.ToString());
        var move = 0;
        for (var i = 0; i < Cfg.Tabs.Count; i++)
        {
            var tab = Cfg.Tabs[i];
            ImGui.PushID(tab.Id);
            if (Begin(tab.Name, "Un clic sur un onglet ouvre ses réglages plus bas. La poignée change l'ordre.", detail: tab.Detached ? "dans sa propre fenêtre" : null, selected: i == editedTab))
            {
                var way = Grip("##poignee", 0, i == 0, i == Cfg.Tabs.Count - 1);
                if (Cell("##supprimer", FontAwesomeIcon.Times, "Supprimer", Cfg.Tabs.Count > 1, danger: true))
                    Confirm($"Supprimer « {tab.Name} »", FontAwesomeIcon.Trash, () =>
                    {
                        if (Cfg.Tabs.Count <= 1 || !Cfg.Tabs.Remove(tab)) return;
                        Cfg.ActiveTab = Math.Clamp(Cfg.ActiveTab, 0, Cfg.Tabs.Count - 1);
                        TabsChanged();
                    });
                if (Body("##ouvrir")) editedTab = i;
                if (way != 0)
                {
                    editedTab = i;
                    move = way;
                }
                End();
            }
            ImGui.PopID();
        }
        // Après la boucle : l'ordre change dans la liste qu'elle parcourt.
        if (move != 0) Move(editedTab, editedTab + move);

        if (Entry("onglet", "Ajouter un onglet", "Nom de l'onglet, puis Entrée", 32) is { } name)
        {
            Cfg.Tabs.Add(new ChatTabSettings { Name = name, Kinds = ChatTabPresets.General().Kinds });
            editedTab = Cfg.Tabs.Count - 1;
            TabsChanged();
        }
        Command("Onglets de départ", "Remplace tous les onglets par ceux de la première utilisation.", "Remettre", () =>
            Confirm("Remplacer tous les onglets", FontAwesomeIcon.Undo, () =>
            {
                Cfg.Tabs = ChatTabPresets.Default();
                Cfg.ActiveTab = 0;
                editedTab = 0;
                TabsChanged();
            }), danger: true);

        TabEditor(Cfg.Tabs[editedTab]);
    }

    private void TabsChanged()
    {
        Touch();
        plugin.RebuildFeeds();
        editedTab = Math.Clamp(editedTab, 0, Cfg.Tabs.Count - 1);
    }

    private void Move(int from, int to)
    {
        if (to < 0 || to >= Cfg.Tabs.Count) return;
        var tab = Cfg.Tabs[from];
        Cfg.Tabs.RemoveAt(from);
        Cfg.Tabs.Insert(to, tab);
        editedTab = to;
        if (Cfg.ActiveTab == from) Cfg.ActiveTab = to;
        else if (Cfg.ActiveTab == to) Cfg.ActiveTab = from;
        TabsChanged();
    }

    private static readonly ChatKind[] InputKinds =
        ChatKinds.All.Where(i => ChatChannels.Command(i.Kind).Length > 0).Select(i => i.Kind).Prepend(ChatKind.Other).ToArray();

    private static readonly string[] InputLabels =
        InputKinds.Select(k => k == ChatKind.Other ? "Ne rien changer" : ChatKinds.Info(k).Label).ToArray();

    private void TabEditor(ChatTabSettings tab)
    {
        ImGui.PushID(tab.Id);
        Group($"Réglages de « {tab.Name} »");
        if (Begin("Nom", "Le nom affiché dans l'en-tête du chat."))
        {
            var name = tab.Name;
            if (Field("##nom", ref name, 32, 220f) && name.Trim().Length > 0)
            {
                tab.Name = name;
                Touch();
            }
            End();
        }
        Toggle("Compter les messages non lus", "Une pastille sur l'onglet. Mentions et messages privés restent signalés.", tab.ShowUnread, v => tab.ShowUnread = v);
        // Le chat garde au moins un onglet : le dernier ne peut pas en sortir.
        Toggle("Dans sa propre fenêtre", "L'onglet sort du chat et se place n'importe où : le combat dans un coin de l'écran, par exemple.",
               tab.Detached, v => plugin.SetDetached(tab, v), tab.Detached || plugin.CanDetachTab);
        var channel = Math.Max(0, Array.IndexOf(InputKinds, tab.InputChannel));
        Pick("Canal à l'ouverture", "En ouvrant cet onglet, la saisie passe sur ce canal.", InputLabels, channel, channel, v => tab.InputChannel = InputKinds[v]);

        Group("Messages affichés", tab.Kinds.Count == 1 ? "1 type" : $"{tab.Kinds.Count} types");
        foreach (var section in ChatSections)
        {
            var kinds = ChatKinds.All.Where(i => i.Section == section).Select(i => i.Kind).ToList();
            var enabled = kinds.Count(tab.Kinds.Contains);
            var open = openSections.Contains(section);
            if (Begin(ChatKinds.SectionLabel(section), "Un clic sur le nom ouvre la liste des types de messages.", detail: $"{enabled}/{kinds.Count}"))
            {
                Chevron(open);
                if (PushButton("##rien", "Aucun", enabled > 0))
                {
                    tab.Kinds.RemoveAll(kinds.Contains);
                    FiltersChanged();
                }
                if (PushButton("##tout", "Tous", enabled < kinds.Count))
                {
                    tab.Kinds.AddRange(kinds.Where(k => !tab.Kinds.Contains(k)));
                    FiltersChanged();
                }
                if (Body("##ouvrir") && !openSections.Remove(section)) openSections.Add(section);
                End();
            }
            if (!open) continue;

            foreach (var kind in kinds)
            {
                ImGui.PushID((int)kind);
                if (Begin(ChatKinds.Info(kind).Label, "Affiche ou masque ce type de message dans l'onglet."))
                {
                    var on = tab.Kinds.Contains(kind);
                    if (Check("##type", 1, on, on ? "Masquer" : "Afficher"))
                    {
                        if (on) tab.Kinds.Remove(kind); else tab.Kinds.Add(kind);
                        FiltersChanged();
                    }
                    End();
                }
                ImGui.PopID();
            }
            if (section == ChatSection.Combat)
                Choice("Afficher le combat de", "Pour ne suivre que son propre combat, ou celui du groupe.", new[] { "Tous", "Mon groupe", "Moi" },
                       (int)tab.Battle, (int)tab.Battle, v =>
                       {
                           tab.Battle = (BattleFilter)v;
                           plugin.FiltersChanged();
                       });
        }
        ImGui.PopID();
    }

    private void FiltersChanged()
    {
        plugin.FiltersChanged();
        Touch();
    }

    // ------------------------------------------------------------------ Selon le contexte

    /// <summary>Changer d'onglet ou masquer des canaux selon l'endroit : donjon, raid, ville.</summary>
    private void ContextPage()
    {
        var tabs = Cfg.Tabs.Where(t => !t.Detached).ToList();
        var names = tabs.Select(t => t.Name).Prepend("Ne rien changer").ToArray();
        foreach (var context in ChatContexts.Configurable)
        {
            var rule = Cfg.RuleFor(context)!;
            Group(ChatContexts.Label(context), rule.TabId.Length == 0 && rule.Hidden.Count == 0 ? "rien ne change" : "actif");
            Pick("Onglet à afficher", "En sortant, l'onglet d'avant revient.", names, tabs.FindIndex(t => t.Id == rule.TabId) + 1, 0,
                 v => rule.TabId = v == 0 ? string.Empty : tabs[v - 1].Id);
            foreach (var section in ChatSections)
                Toggle($"Masquer : {ChatKinds.SectionLabel(section)}", "Ces messages réapparaissent en sortant.", rule.Hidden.Contains(section), false, v =>
                {
                    rule.Hidden.Remove(section);
                    if (v) rule.Hidden.Add(section);
                    plugin.ContextRulesChanged();
                });
        }
    }

    // ------------------------------------------------------------------ Alertes

    private void AlertsPage()
    {
        Group("Mentions");
        Toggle("Signaler les messages qui citent le personnage", "Le message est surligné quand il contient son nom ou son prénom.", Cfg.MentionOwnName, D.MentionOwnName, v =>
        {
            Cfg.MentionOwnName = v;
            plugin.RefreshMentions();
        });
        Group("Mots à surveiller", Cfg.MentionWords.Count == 0 ? "aucun" : Cfg.MentionWords.Count.ToString());
        Words("mot", Cfg.MentionWords, "Ajouter un mot", "Le nom de la compagnie, d'un raid… puis Entrée. Seuls les mots entiers comptent.", 40, plugin.RefreshMentions);

        Group("Sons");
        Toggle("À la réception d'un message privé", "Joue le son choisi plus bas.", Cfg.SoundOnTell, D.SoundOnTell, v => Cfg.SoundOnTell = v);
        Toggle("Quand un message cite le personnage", "Joue le son choisi plus bas.", Cfg.SoundOnMention, D.SoundOnMention, v => Cfg.SoundOnMention = v);
        Slider("Son", "Les sons du jeu, de <se.1> à <se.16>. Le son se joue quand le curseur est relâché.", Cfg.AlertSound, D.AlertSound, 1f, 16f, 1f, "",
               v => Cfg.AlertSound = (int)MathF.Round(v), released: () => GameChat.PlayAlert(Cfg.AlertSound));

        Group("Windows");
        Toggle("Clignoter dans la barre des tâches", "À la réception d'un message privé, quand le jeu est en arrière-plan.", Cfg.FlashOnTell, D.FlashOnTell, v => Cfg.FlashOnTell = v);
    }

    /// <summary>Une liste de mots, avec une croix pour en retirer un et une ligne pour en ajouter.</summary>
    private void Words(string id, List<string> words, string add, string hint, int length, Action changed)
    {
        for (var i = 0; i < words.Count; i++)
        {
            ImGui.PushID(i);
            if (Begin(words[i], "La croix à droite le retire de la liste."))
            {
                if (Cell("##retirer", FontAwesomeIcon.Times, "Retirer", danger: true))
                {
                    var word = words[i];
                    Confirm($"Retirer « {word} »", FontAwesomeIcon.TrashAlt, () =>
                    {
                        words.Remove(word);
                        changed();
                    });
                }
                End();
            }
            ImGui.PopID();
        }
        if (Entry(id, add, hint, length) is not { } added) return;
        if (!words.Contains(added)) words.Add(added);
        changed();
        Touch();
    }

    // ------------------------------------------------------------------ Joueurs

    private void PlayersPage()
    {
        Group("Couleur par joueur", Cfg.PlayerColors.Count == 0 ? "aucune" : Cfg.PlayerColors.Count.ToString());
        foreach (var (name, color) in Cfg.PlayerColors.ToList())
        {
            ImGui.PushID(name);
            if (Begin(name, "La couleur du nom de ce joueur dans le chat.", color: color with { W = 1f }))
            {
                if (Cell("##retirer", FontAwesomeIcon.Times, "Retirer", danger: true))
                    Confirm($"Retirer la couleur de {name}", FontAwesomeIcon.TrashAlt, () => plugin.RemovePlayerColor(name));
                Space(8f);
                Swatch("##couleur", color, false, v => plugin.SetPlayerColor(name, v with { W = 1f }, save: false));
                End();
            }
            ImGui.PopID();
        }
        if (Entry("joueur", "Ajouter un joueur", "Nom du joueur, puis Entrée", 40) is { } added)
            plugin.SetPlayerColor(added, Tip.Mist);

        Group("Joueurs masqués", Cfg.MutedPlayers.Count == 0 ? "personne" : Cfg.MutedPlayers.Count.ToString());
        if (Cfg.MutedPlayers.Count == 0) Note("Un clic sur le nom d'un joueur dans le chat permet de masquer ses messages. Personne d'autre ne le voit.");
        string? unmuted = null;
        foreach (var name in Cfg.MutedPlayers)
            Command(name, "Ses messages réapparaissent dans le chat.", "Afficher", () => unmuted = name);
        if (unmuted != null) plugin.UnmutePlayer(unmuted);

        Group("Anti-spam", Cfg.SpamWords.Count == 0 ? "" : Cfg.SpamWords.Count == 1 ? "1 expression" : $"{Cfg.SpamWords.Count} expressions");
        Toggle("Regrouper les messages répétés", "Le même message du même joueur devient une seule ligne, avec « x3 ».", Cfg.CollapseRepeats, D.CollapseRepeats, v =>
        {
            Cfg.CollapseRepeats = v;
            plugin.FiltersChanged();
        });
        Words("spam", Cfg.SpamWords, "Masquer les messages qui contiennent…", "« gils pas chers », « wts »… puis Entrée. Majuscules et accents ne comptent pas.", 80, plugin.SpamRulesChanged);
    }

    // ------------------------------------------------------------------ Apparence

    private static readonly ChatKind[] ColorKinds =
    {
        ChatKind.Say, ChatKind.Party, ChatKind.Alliance, ChatKind.FreeCompany, ChatKind.TellIncoming,
        ChatKind.Linkshell1, ChatKind.CrossLinkshell1, ChatKind.Yell, ChatKind.Shout,
    };

    private void LookPage()
    {
        ThemeRows();
        var look = plugin.Look;
        Group("Tous les plugins");
        Toggle("Même apparence partout", "Un réglage changé ici change aussi dans DailyToDo, BigBrother, Pomme et BetterChat, s'ils sont installés.",
               Cfg.SharedLook, look.Share);

        Group("Fond");
        Percent("Opacité", "À 0, le fond disparaît complètement.", Cfg.WindowOpacity, D.WindowOpacity, 0f, 100f, v => look.Current = look.Current with { Opacity = v });
        Toggle("Contour du HUD", "Un fin liseré clair autour de la fenêtre.", Cfg.HudBorder, D.HudBorder, v => look.Current = look.Current with { Border = v });

        Group("Texte");
        Slider("Taille", "La hauteur des lignes suit la taille du texte.", Cfg.FontSize, D.FontSize, 10f, 36f, 1f, " px", v => look.Current = look.Current with { FontSize = v });
        Toggle("Contour sombre", "Garde le texte lisible sur le décor quand le fond est transparent.", Cfg.TextOutline, D.TextOutline, v => look.Current = look.Current with { Outline = v });
        Percent("Intensité du contour", "Plus la valeur est haute, plus le texte se détache du décor.", Cfg.OutlineStrength, D.OutlineStrength, 10f, 100f, v => look.Current = look.Current with { Strength = v }, Cfg.TextOutline);

        Group("Aperçu", "en direct");
        if (Drawing) Preview();

        Group("Messages");
        Choice("Présentation", "Moderne : le nom au-dessus des messages. Compacte : tout sur une ligne.", new[] { "Moderne", "Compacte" }, (int)Cfg.Style, (int)D.Style, v => Cfg.Style = (ChatStyle)v);
        Toggle("Afficher l'heure", "Une fois par minute, à gauche des messages.", Cfg.ShowTimestamps, D.ShowTimestamps, v => Cfg.ShowTimestamps = v);
        Toggle("Afficher le canal", "Une petite étiquette (Groupe, Compagnie libre, LS1…) à côté du nom.", Cfg.ShowChannelTags, D.ShowChannelTags, v => Cfg.ShowChannelTags = v);
        Toggle("Séparateurs", "Une ligne quand la date change.", Cfg.ShowSeparators, D.ShowSeparators, v => Cfg.ShowSeparators = v);
        Slider("Écart entre les messages", "Les messages d'un même joueur, à la suite, restent collés.", Cfg.MessageSpacing, D.MessageSpacing, 0f, 20f, 1f, " px", v => Cfg.MessageSpacing = (int)MathF.Round(v));
        Choice("Icône à côté du nom", NameIconHelp(Cfg.NameIcon), new[] { "Aucune", "Job", "Rôle", "Statut" }, (int)Cfg.NameIcon, (int)D.NameIcon, v => Cfg.NameIcon = (NameIconKind)v);

        Group("Couleurs");
        Toggle("Reprendre les couleurs du jeu", "Celles de Configuration des personnages > Chat. Une couleur choisie plus bas passe avant.", Cfg.UseGameColors, D.UseGameColors, v =>
        {
            Cfg.UseGameColors = v;
            plugin.Colors.Invalidate();
        });
        foreach (var kind in ColorKinds)
        {
            if (!Begin(ChatKinds.Info(kind).Label, "La couleur de ce canal.", modified: Cfg.ChannelColors.ContainsKey(kind), reset: () =>
                {
                    Cfg.ChannelColors.Remove(kind);
                    plugin.Colors.Invalidate();
                })) continue;
            Swatch("##couleur", plugin.Colors.Of(kind), true, v =>
            {
                Cfg.ChannelColors[kind] = v;
                plugin.Colors.Invalidate();
            });
            End();
        }
    }

    private static string NameIconHelp(NameIconKind kind) => kind switch
    {
        NameIconKind.Job => "Le job des membres du groupe et des joueurs à proximité, comme sur leur plaque.",
        NameIconKind.Role => "Tank, soigneur ou DPS (mêlée, distance, magie), pour le groupe et les joueurs à proximité.",
        NameIconKind.Status => "Mentor, nouvel aventurier, absent… Seulement pour soi et les joueurs à proximité.",
        _ => "Rien à côté des noms.",
    };

    private MessageList? previewList;
    private ChatFeed? previewFeed;

    /// <summary>Quelques faux messages, dessinés exactement comme dans le chat, sur un fond gris pour juger la transparence.</summary>
    private void Preview()
    {
        previewList ??= new MessageList(plugin) { Interactive = false };
        previewFeed ??= PreviewFeed();
        using var font = plugin.ChatFont()?.Push();
        using var style = ImRaii.PushStyle(ImGuiStyleVar.ScrollbarSize, 6f * S);
        var listH = previewList.LastContentHeight > 0f ? previewList.LastContentHeight : ImGui.GetTextLineHeight() * 7f;
        var edge = Tip.R(ChatWindow.EdgeMargin);
        var inset = P(17f);
        if (!Block(MathF.Round(listH + 2f + (edge + inset) * 2f), out var min, out var width)) return;
        var after = ImGui.GetCursorScreenPos();
        var max = new Vector2(min.X + width, after.Y);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, max, Col(Tip.Scene));
        var chatMin = min + new Vector2(inset);
        var chatMax = max - new Vector2(inset);
        drawList.AddRectFilled(chatMin, chatMax, Col(ChatWindow.WindowBg with { W = Math.Clamp(Cfg.WindowOpacity, 0f, 1f) }), Tip.WindowRadius);
        if (Cfg.HudBorder) drawList.AddRect(chatMin, chatMax, Col(Tip.Rule), Tip.WindowRadius, ImDrawFlags.None, 1f);
        ChatWindow.DrawMessagesPanelAt(previewList, previewFeed, chatMin + new Vector2(edge), chatMax - new Vector2(edge), Cfg.WindowOpacity);
        ImGui.SetCursorScreenPos(after);
    }

    private static ChatFeed PreviewFeed()
    {
        var now = DateTime.UtcNow;
        var yesterday = DateTime.Today.AddDays(-1).AddHours(21).AddMinutes(14).ToUniversalTime();

        var log = new ChatLog();
        log.Add(PreviewLine(yesterday, ChatKind.FreeCompany, "Lyra Sunfall", 24, 27, "Bonne soirée à tous, à demain !"));
        log.Add(PreviewLine(now.AddMinutes(-12), ChatKind.Party, "Kaël Ardent", 21, 0, "Je pull dans 5 secondes."));
        log.Add(PreviewLine(now.AddMinutes(-12), ChatKind.Party, "Kaël Ardent", 21, 0, "Pensez aux réductions de dégâts."));
        log.Add(PreviewLine(now.AddMinutes(-3), ChatKind.TellIncoming, "Mira Ombrelune", 38, 32, "Tu viens au raid ce soir ?"));

        var feed = new ChatFeed(new ChatTabSettings
        {
            Name = "Aperçu",
            Kinds = new List<ChatKind> { ChatKind.FreeCompany, ChatKind.Party, ChatKind.TellIncoming },
        });
        feed.Update(log, 0, _ => false);
        return feed;
    }

    private static ChatLine PreviewLine(DateTime timeUtc, ChatKind kind, string author, uint job, uint status, string text)
    {
        var link = ChatLink.Player(author, string.Empty);
        return new ChatLine
        {
            TimeUtc = timeUtc,
            Kind = kind,
            Author = link,
            AuthorJob = job,
            AuthorStatus = status,
            Sender = { new ChatSpan(author, link: link) },
            Body = { new ChatSpan(text) },
            FromHistory = true,
        };
    }
}
