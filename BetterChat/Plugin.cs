using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using BetterChat.Chat;
using BetterChat.Core;
using BetterChat.Windows;

namespace BetterChat;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IPartyList PartyList { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInterop { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IGameConfig GameConfig { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/bchat";
    private const string LongCommandName = "/betterchat";

    // Les messages en attente partent sur le disque toutes les quelques secondes, sans bloquer le jeu.
    private static readonly TimeSpan HistoryFlushDelay = TimeSpan.FromSeconds(4);

    // Les commandes des autres plugins peuvent changer : la liste proposée est relue de temps en temps.
    private static readonly TimeSpan CommandsRefreshDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PluginCheckDelay = TimeSpan.FromSeconds(5);

    public Configuration Configuration { get; }
    public readonly WindowSystem WindowSystem = new("BetterChat");

    public ChatLog Messages { get; } = new();
    public GameChat Game { get; }
    public ChannelColors Colors { get; }
    internal SharedLook Look { get; }
    public ChatHistoryStore History { get; }
    public RecentTells RecentTells { get; } = new();
    public CommandSuggester Commands { get; } = new();

    /// <summary>Les personnes avec qui tu échanges des messages privés.</summary>
    public TellConversations Conversations { get; } = new();

    internal PlayerActions Players { get; }

    /// <summary>Les prix du marché (Universalis), demandés seulement si le réglage est activé.</summary>

    public MarketPrices Market { get; }

    /// <summary>Où tu te trouves : donjon, raid, ville ou ailleurs.</summary>
    public ChatContext Context { get; private set; } = ChatContext.Elsewhere;
    internal GameIconAtlas Icons { get; } = new();

    /// <summary>Les messages déjà envoyés, rappelés avec les flèches depuis n'importe quelle zone de saisie.</summary>
    public InputHistory SentMessages { get; } = new();

    public List<ChatFeed> Feeds { get; } = new();

    private readonly SpamFilter spam = new();
    private readonly Dictionary<string, DetachedTabWindow> detachedWindows = new();
    private readonly Dictionary<string, Vector4> playerColors = new(StringComparer.OrdinalIgnoreCase);
    private readonly FileDialogManager fileDialog = new();
    private readonly MentionMatcher mentions = new();
    private readonly HashSet<ChatKind> wantedKinds = new();
    private readonly ChatWindow chatWindow;
    private readonly ConfigWindow configWindow;

    private bool detachedWindowsDirty = true;

    // Disposition selon le contexte : la zone vue en dernier, l'onglet d'avant, les canaux masqués.
    private uint contextTerritory = uint.MaxValue;
    private string? tabBeforeContext;
    private string? contextTabId;
    private HashSet<ChatKind> contextHidden = new();
    private int filterVersion;
    private ulong loadedCharacter;
    private string mentionedName = string.Empty;
    private DateTime nextHistoryFlush = DateTime.MinValue;
    private DateTime nextCommandsRefresh = DateTime.MinValue;
    private DateTime nextPluginCheck = DateTime.MinValue;
    private bool otherChatPlugin;

    /// <summary>Identifiant du personnage connecté (0 si personne).</summary>
    public static ulong CurrentCharacterId => ClientState.IsLoggedIn && PlayerState.IsLoaded ? PlayerState.ContentId : 0;

    public string LocalName => PlayerState.IsLoaded && !string.IsNullOrEmpty(PlayerState.CharacterName) ? PlayerState.CharacterName : string.Empty;

    public ChatFeed ActiveFeed => Feeds[Math.Clamp(Configuration.ActiveTab, 0, Feeds.Count - 1)];

    /// <summary>Messages masqués par l'anti-spam depuis le lancement du jeu.</summary>
    public int SpamHidden { get; private set; }

    /// <summary>Le chat garde toujours au moins un onglet.</summary>
    public bool CanDetachTab => Configuration.Tabs.Count(t => !t.Detached) > 1;

    /// <summary>Un autre plugin de chat chargé en même temps se disputerait la fenêtre du jeu et la touche Entrée.</summary>
    public bool OtherChatPluginLoaded
    {
        get
        {
            var now = DateTime.UtcNow;
            if (now >= nextPluginCheck)
            {
                nextPluginCheck = now + PluginCheckDelay;
                otherChatPlugin = PluginInterface.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == "ChatTwo");
            }

            return otherChatPlugin;
        }
    }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        // Infobulles : même style dans les trois plugins, avec la couleur d'accent choisie.
        BetterChat.Windows.Tip.Fonts.Init(PluginInterface.UiBuilder.FontAtlas);
        if (Configuration.Tabs.Count == 0)
            Configuration.Tabs = ChatTabPresets.Default();

        // Version 2 : l'icône à côté du nom se choisit (job, rôle, statut). Les icônes coupées le restent.
        if (Configuration.Version < 2)
        {
            if (!Configuration.ShowJobIcons)
                Configuration.NameIcon = NameIconKind.None;
            Configuration.Version = 2;
        }

        // Une seule fois : les couleurs du thème Carbone. Le gris bleuté d'origine devient le gris du thème ; une couleur
        // choisie par le joueur ne change pas.
        if (Configuration.Theme < 1)
        {
            if (Vector4.Distance(Configuration.SecondaryColor, new Vector4(0.60f, 0.64f, 0.72f, 1f)) < 0.01f)
                Configuration.SecondaryColor = BetterChat.Windows.Tip.Graphite;
        }
        Look = new SharedLook(PluginInterface, Configuration, Configuration.Save);

        Game = new GameChat();
        Game.AutoTranslate.Preload();
        Players = new PlayerActions();
        Market = new MarketPrices(PluginInterface.Manifest.AssemblyVersion.ToString());
        Colors = new ChannelColors(Configuration);
        History = new ChatHistoryStore(
            Path.Combine(PluginInterface.GetPluginConfigDirectory(), "history"),
            (ex, what) => Log.Error(ex, what));

        Messages.Capacity = Configuration.MemoryLines;
        spam.SetRules(Configuration.SpamWords);
        foreach (var (name, color) in Configuration.PlayerColors)
            playerColors[name] = color;

        RebuildFeeds();
        RefreshMentions();

        chatWindow = new ChatWindow(this) { IsOpen = Configuration.ChatVisible };
        configWindow = new ConfigWindow(this);
        WindowSystem.AddWindow(chatWindow);
        WindowSystem.AddWindow(configWindow);

        Game.Activated += chatWindow.OnGameActivated;
        // Masqué par le bouton de l'en-tête, le chat reprend quand même la touche Entrée : elle le réaffiche.
        Game.CanTakeActivation = () => (chatWindow.IsShownNow || ((ChatCollapsed || HiddenByRule) && chatWindow.IsOpen)) && !ChatWindow.HiddenByGame;
        Game.BlockActivation = () => ChatWindow.HiddenByGame;

        var commandInfo = new CommandInfo(OnCommand)
        {
            HelpMessage = "Affiche/masque le chat. « /bchat config » : réglages. « /bchat lock » : verrouille la position.",
        };
        CommandManager.AddHandler(CommandName, commandInfo);
        CommandManager.AddHandler(LongCommandName, new CommandInfo(OnCommand) { HelpMessage = "Comme /bchat.", ShowInHelp = false });

        PluginInterface.UiBuilder.Draw += DrawUi;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleChat;
        ChatGui.ChatMessageUnhandled += OnChatMessage;
        Framework.Update += OnFrameworkUpdate;
    }

    public void Dispose()
    {
        Look.Dispose();
        BetterChat.Windows.Tip.Fonts.Dispose();
        Framework.Update -= OnFrameworkUpdate;
        ChatGui.ChatMessageUnhandled -= OnChatMessage;
        PluginInterface.UiBuilder.Draw -= DrawUi;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleChat;

        CommandManager.RemoveHandler(CommandName);
        CommandManager.RemoveHandler(LongCommandName);

        Game.Activated -= chatWindow.OnGameActivated;
        Game.CanTakeActivation = null;
        Game.BlockActivation = null;
        Game.Dispose(); // rend le chat du jeu
        Players.Dispose();
        Market.Dispose();

        WindowSystem.RemoveAllWindows();
        chatWindow.Dispose();
        configWindow.Dispose();

        History.Flush();
    }

    private void DrawUi()
    {
        WindowSystem.Draw();
        fileDialog.Draw();
    }

    // ---------------------------------------------------------------- Commande

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "config":
            case "reglages":
            case "réglages":
            case "settings":
                ToggleConfigUi();
                break;
            case "lock":
            case "verrou":
                Configuration.Locked = !Configuration.Locked;
                Configuration.Save();
                Common.Locked(ChatGui, "BetterChat", Configuration.Locked);
                break;
            case "debug":
                Print(DiagnosticLine());
                break;
            case "":
                // Masqué par le bouton de l'en-tête : /bchat le réaffiche au lieu de rendre la main au chat du jeu.
                if ((ChatCollapsed || HiddenByRule) && Configuration.ChatVisible)
                    WakeChat();
                else
                    ToggleChat();
                break;
            default:
                Common.Unknown(ChatGui, "BetterChat", command, args, "config", "lock", "debug");
                break;
        }
    }

    // ------------------------------------------------------- Événements du jeu

    private void OnChatMessage(IChatMessage message)
    {
        var line = MessageConverter.Convert(message);
        if (!wantedKinds.Contains(line.Kind))
            return;

        // Tes propres messages n'ont pas de lien sur ton nom, et il peut être précédé de ton numéro de groupe.
        var isOwn = LocalName.Length > 0 && line.AuthorKey.EndsWith(LocalName, StringComparison.Ordinal);
        (line.AuthorJob, line.AuthorStatus) = JobOfAuthor(line, isOwn);

        // Un message masqué reste en mémoire (retirer la règle le fait réapparaître), mais il n'alerte jamais.
        if (spam.Matches(line))
        {
            SpamHidden++;
        }
        else
        {
            if (!isOwn && ChatKinds.Info(line.Kind).HasAuthor && mentions.Matches(line.BodyText))
                line.Mentioned = true;

            if (ChatKinds.IsTell(line.Kind) && line.Author != null && !isOwn)
                RecentTells.Note(line.Author);

            if (!IsMuted(line))
            {
                if (TellConversations.KeyOf(line) is { } person)
                    Conversations.Note(line, seen: IsConversationShown(person));

                if (!contextHidden.Contains(line.Kind))
                    PlayAlertFor(line);
            }
        }

        Messages.Add(line);

        // Pendant le chargement de l'historique, les messages sont écrits une fois celui-ci fusionné.
        if (Configuration.KeepHistory && loadedCharacter != 0 && pendingHistory == null && !ChatKinds.IsBattle(line.Kind))
            History.Enqueue(line);
    }

    /// <summary>
    /// Le job et le statut en ligne de l'auteur, s'il est dans le groupe ou assez près pour que le jeu le connaisse.
    /// Le statut n'est connu que de toi et des joueurs à proximité. 0 : inconnu.
    /// </summary>
    private static (uint Job, uint Status) JobOfAuthor(ChatLine line, bool isOwn)
    {
        if (!ChatKinds.Info(line.Kind).HasAuthor)
            return (0, 0);

        if (isOwn && line.Kind != ChatKind.TellOutgoing)
            return (PlayerState.ClassJob.RowId, ObjectTable.LocalPlayer?.OnlineStatus.RowId ?? 0);

        var name = line.Author?.Text;
        if (string.IsNullOrEmpty(name))
            return (0, 0);

        foreach (var player in ObjectTable.PlayerObjects)
        {
            if (player.Name.TextValue == name)
                return (player.ClassJob.RowId, player.OnlineStatus.RowId);
        }

        foreach (var member in PartyList)
        {
            if (member.Name.TextValue == name)
                return (member.ClassJob.RowId, 0);
        }

        return (0, 0);
    }

    /// <summary>L'historique est lu : il passe avant les messages arrivés entre-temps, qui sont alors écrits à leur tour.</summary>
    private void MergeHistory()
    {
        var task = pendingHistory!;
        pendingHistory = null;
        if (pendingHistoryCharacter != loadedCharacter)
            return; // changé de personnage pendant la lecture

        List<ChatLine> loaded;
        try
        {
            loaded = task.Result;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Lecture de l'historique du chat impossible");
            loaded = new List<ChatLine>();
        }

        var current = Messages.Lines.ToList();
        Messages.Clear();
        foreach (var line in loaded)
        {
            if (wantedKinds.Contains(line.Kind))
                Messages.Add(line);
        }

        // Les conversations privées reprennent dans l'ordre, en gardant les non-lus de cette session.
        var unread = Conversations.All.ToDictionary(c => c.Key, c => c.Unread);
        Conversations.Clear();
        foreach (var line in loaded.Concat(current).Where(l => !IsMuted(l)))
            Conversations.Note(line, seen: true);
        foreach (var conversation in Conversations.All)
            conversation.Unread = unread.GetValueOrDefault(conversation.Key);

        foreach (var line in current)
        {
            Messages.Add(line);
            if (Configuration.KeepHistory && !ChatKinds.IsBattle(line.Kind))
                History.Enqueue(line);
        }
    }

    private void PlayAlertFor(ChatLine line)
    {
        if ((line.Kind == ChatKind.TellIncoming && Configuration.SoundOnTell) ||
            (line.Mentioned && Configuration.SoundOnMention))
            GameChat.PlayAlert(Configuration.AlertSound);

        if (line.Kind == ChatKind.TellIncoming && Configuration.FlashOnTell)
            WindowAlert.FlashIfInBackground();
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        Game.Update(Configuration.HideNativeChat && Configuration.ChatVisible && !OtherChatPluginLoaded);

        var character = CurrentCharacterId;
        if (character != 0 && character != loadedCharacter)
            LoadCharacter(character);
        if (pendingHistory is { IsCompleted: true })
            MergeHistory();

        if (detachedWindowsDirty)
            SyncDetachedWindows();

        UpdateContext();
        UpdateFeeds();

        var now = DateTime.UtcNow;
        if (now >= nextHistoryFlush)
        {
            nextHistoryFlush = now + HistoryFlushDelay;
            History.FlushInBackground();
        }
    }

    // Historique en cours de lecture (en arrière-plan), et le personnage auquel il appartient.
    private Task<List<ChatLine>>? pendingHistory;
    private ulong pendingHistoryCharacter;

    /// <summary>
    /// Un autre personnage : son historique remplace le précédent, sans perdre les messages déjà arrivés.
    /// Le fichier est lu en arrière-plan (le jeu ne se fige pas), puis fusionné dans MergeHistory.
    /// </summary>
    private void LoadCharacter(ulong character)
    {
        // Messages reçus avant que le personnage soit connu : gardés, ils ne sont dans aucun historique.
        var early = loadedCharacter == 0 ? Messages.Lines.ToList() : new List<ChatLine>();

        loadedCharacter = character;
        History.SelectCharacter(character);
        RecentTells.Clear();
        Conversations.Clear();
        Messages.Clear();
        foreach (var line in early)
            Messages.Add(line);

        if (Configuration.KeepHistory)
        {
            pendingHistory = History.LoadInBackground(Configuration.HistoryLines);
            pendingHistoryCharacter = character;
        }
        else
        {
            pendingHistory = null;
        }

        var name = LocalName;
        if (name != mentionedName)
            RefreshMentions();
    }

    private void UpdateFeeds()
    {
        var active = ActiveFeed;
        foreach (var feed in Feeds)
        {
            // Un onglet détaché est toujours à l'écran : il n'a pas de messages « non lus ».
            feed.IsActive = ReferenceEquals(feed, active) || feed.Settings.Detached;
            feed.CollapseRepeats = Configuration.CollapseRepeats;
            feed.Update(Messages, filterVersion, IsHidden);
        }
    }

    // ------------------------------------------------------------ Réglages et actions

    /// <summary>À appeler quand les onglets changent (ajout, suppression, filtres).</summary>
    public void RebuildFeeds()
    {
        Feeds.Clear();
        foreach (var tab in Configuration.Tabs)
            Feeds.Add(new ChatFeed(tab));

        wantedKinds.Clear();
        foreach (var kind in Configuration.Tabs.SelectMany(t => t.Kinds))
            wantedKinds.Add(kind);

        Configuration.ActiveTab = Math.Clamp(Configuration.ActiveTab, 0, Feeds.Count - 1);
        KeepActiveTabAttached();
        detachedWindowsDirty = true;
        filterVersion++;
        UpdateFeeds();
    }

    /// <summary>À appeler quand les filtres d'un onglet ou la liste des joueurs masqués changent.</summary>
    public void FiltersChanged()
    {
        wantedKinds.Clear();
        foreach (var kind in Configuration.Tabs.SelectMany(t => t.Kinds))
            wantedKinds.Add(kind);

        filterVersion++;
    }

    public void RefreshMentions()
    {
        var words = new List<string>(Configuration.MentionWords);
        mentionedName = LocalName;
        if (Configuration.MentionOwnName && mentionedName.Length > 0)
        {
            words.Add(mentionedName);
            words.Add(mentionedName.Split(' ')[0]); // le prénom seul, comme on s'appelle en jeu
        }

        mentions.SetWords(words);
    }

    public ChatFeed? FeedFor(ChatTabSettings tab) => Feeds.Find(f => ReferenceEquals(f.Settings, tab));

    /// <summary>Sort un onglet dans sa propre fenêtre, ou le remet dans le chat.</summary>
    public void SetDetached(ChatTabSettings tab, bool detached)
    {
        if (tab.Detached == detached || (detached && !CanDetachTab))
            return;

        tab.Detached = detached;
        if (detached)
            tab.Locked = false; // une fenêtre qui vient de sortir doit pouvoir être placée

        FeedFor(tab)?.SetSearch(string.Empty); // la recherche du chat ne le concerne plus
        KeepActiveTabAttached();
        detachedWindowsDirty = true;
        Configuration.Save();
    }

    /// <summary>L'onglet affiché dans le chat ne peut pas être détaché, et il en faut toujours un.</summary>
    private void KeepActiveTabAttached()
    {
        var tabs = Configuration.Tabs;
        if (tabs.All(t => t.Detached))
            tabs[0].Detached = false;

        if (tabs[Configuration.ActiveTab].Detached)
            Configuration.ActiveTab = tabs.FindIndex(t => !t.Detached);
    }

    /// <summary>Ajoute et retire les fenêtres, hors du dessin : on ne touche pas à la liste pendant qu'elle est parcourue.</summary>
    private void SyncDetachedWindows()
    {
        detachedWindowsDirty = false;

        foreach (var (id, window) in detachedWindows.ToList())
        {
            if (!window.Tab.Detached || !Configuration.Tabs.Contains(window.Tab))
            {
                WindowSystem.RemoveWindow(window);
                detachedWindows.Remove(id);
            }
        }

        foreach (var tab in Configuration.Tabs)
        {
            if (!tab.Detached || detachedWindows.ContainsKey(tab.Id))
                continue;

            var window = new DetachedTabWindow(this, chatWindow, tab) { IsOpen = true };
            detachedWindows[tab.Id] = window;
            WindowSystem.AddWindow(window);
        }
    }

    public void SelectTab(int index)
    {
        if (index < 0 || index >= Feeds.Count || Feeds[index].Settings.Detached)
            return;

        Configuration.ActiveTab = index;
        Configuration.Save();

        var feed = Feeds[index];
        feed.MarkRead();

        var channel = feed.Settings.InputChannel;
        if (channel != ChatKind.Other)
            Game.SwitchChannel(channel);
    }

    public bool IsMuted(ChatLine line) =>
        line.Author != null && Configuration.MutedPlayers.Count > 0 &&
        Configuration.MutedPlayers.Contains(line.Author.Text, StringComparer.OrdinalIgnoreCase);

    private bool IsHidden(ChatLine line) => IsMuted(line) || spam.Matches(line) || contextHidden.Contains(line.Kind);

    /// <summary>Le message privé est-il déjà à l'écran ? Alors il ne compte pas comme non lu sur sa pastille.</summary>
    private bool IsConversationShown(string person)
    {
        var feed = ActiveFeed;
        return Configuration.ChatVisible && feed.Settings.Kinds.Contains(ChatKind.TellIncoming) &&
               (feed.Partner == null || feed.Partner == person);
    }

    // ---------------------------------------------------------------- Selon le contexte

    private void UpdateContext()
    {
        var territory = (uint)ClientState.TerritoryType;
        if (territory == contextTerritory)
            return;

        contextTerritory = territory;
        var row = DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
        var next = row is { } zone
            ? ChatContexts.Classify(zone.TerritoryIntendedUse.RowId, zone.ContentFinderCondition.ValueNullable?.ContentType.RowId ?? 0)
            : ChatContext.Elsewhere;

        if (territory != 0 && next != Context)
            EnterContext(next);
    }

    private void EnterContext(ChatContext next)
    {
        // En sortant, l'onglet d'avant revient, si tu n'en as pas changé entre-temps.
        if (tabBeforeContext != null && ActiveFeed.Settings.Id == contextTabId)
            SelectTab(Configuration.Tabs.FindIndex(t => t.Id == tabBeforeContext));

        tabBeforeContext = null;
        contextTabId = null;
        Context = next;

        if (Configuration.RuleFor(next) is { TabId.Length: > 0 } rule)
        {
            var index = Configuration.Tabs.FindIndex(t => t.Id == rule.TabId && !t.Detached);
            if (index >= 0 && index != Configuration.ActiveTab)
            {
                tabBeforeContext = ActiveFeed.Settings.Id;
                contextTabId = rule.TabId;
                SelectTab(index);
            }
        }

        ContextRulesChanged();
    }

    /// <summary>À appeler quand les canaux masqués d'un contexte changent : la règle s'applique tout de suite.</summary>
    public void ContextRulesChanged()
    {
        var hidden = ChatContexts.HiddenKinds(Configuration.RuleFor(Context)?.Hidden ?? new List<ChatSection>());
        if (hidden.SetEquals(contextHidden))
            return;

        contextHidden = hidden;
        filterVersion++;
    }

    /// <summary>À appeler quand la liste de l'anti-spam change : les messages déjà reçus suivent la nouvelle règle.</summary>
    public void SpamRulesChanged()
    {
        spam.SetRules(Configuration.SpamWords);
        FiltersChanged();
    }

    public Vector4? PlayerColor(ChatLink? link) =>
        link is { Kind: LinkKind.Player } && playerColors.Count > 0 && playerColors.TryGetValue(link.Text, out var color) ? color : null;

    public void SetPlayerColor(string name, Vector4 color, bool save = true)
    {
        // Une seule entrée par joueur, quelle que soit la façon d'écrire son nom.
        foreach (var key in Configuration.PlayerColors.Keys.Where(k => k != name && string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList())
            Configuration.PlayerColors.Remove(key);

        Configuration.PlayerColors[name] = color;
        playerColors[name] = color;
        if (save)
            Configuration.Save();
    }

    public void RemovePlayerColor(string name)
    {
        Configuration.PlayerColors.Remove(name);
        playerColors.Remove(name);
        Configuration.Save();
    }

    /// <summary>Propose d'enregistrer ce que l'onglet affiche (recherche comprise) dans un fichier texte.</summary>
    public void ExportFeed(ChatFeed feed)
    {
        // Le texte est figé maintenant : ce qui s'exporte est ce qui était à l'écran au moment du clic.
        var text = ChatExporter.Format(feed.Visible, feed.RepeatCount);
        var count = feed.Visible.Count;

        var safeName = string.Concat(feed.Settings.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var fileName = $"BetterChat {safeName} {DateTime.Now:yyyy-MM-dd HH-mm}";
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        fileDialog.SaveFileDialog("Exporter la conversation", ".txt", fileName, ".txt", (confirmed, path) =>
        {
            if (!confirmed)
                return;

            Task.Run(() =>
            {
                try
                {
                    File.WriteAllText(path, text);
                    Framework.RunOnTick(() => Print($"{count} message(s) exporté(s) dans {path}"));
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Export de la conversation impossible");
                    Framework.RunOnTick(() => Print($"Export impossible : {ex.Message}"));
                }
            });
        }, folder, true);
    }

    public void MutePlayer(string name)
    {
        if (Configuration.MutedPlayers.Contains(name, StringComparer.OrdinalIgnoreCase))
            return;

        Configuration.MutedPlayers.Add(name);
        Configuration.Save();
        FiltersChanged();
    }

    public void UnmutePlayer(string name)
    {
        Configuration.MutedPlayers.RemoveAll(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        Configuration.Save();
        FiltersChanged();
    }

    /// <summary>Efface les messages affichés et ceux du disque pour ce personnage.</summary>
    /// <summary>La police du chat, à la taille choisie dans les réglages (null le temps qu'elle se construise).</summary>
    internal Dalamud.Interface.ManagedFontAtlas.IFontHandle? ChatFont() => chatWindow.ChatFont();

    public void ClearMessages()
    {
        History.Delete();
        Messages.Clear();
        foreach (var feed in Feeds)
            feed.MarkRead();
    }

    public void RefreshCommandsIfNeeded()
    {
        var now = DateTime.UtcNow;
        if (now < nextCommandsRefresh)
            return;
        nextCommandsRefresh = now + CommandsRefreshDelay;

        var list = new List<CommandSuggestion>();
        foreach (var row in DataManager.GetExcelSheet<TextCommand>())
        {
            var description = FirstLine(row.Description.ExtractText());
            list.Add(new CommandSuggestion(row.Command.ExtractText(), description));
            list.Add(new CommandSuggestion(row.ShortCommand.ExtractText(), description));
            list.Add(new CommandSuggestion(row.Alias.ExtractText(), description));
            list.Add(new CommandSuggestion(row.ShortAlias.ExtractText(), description));
        }

        foreach (var (command, info) in CommandManager.Commands)
            list.Add(new CommandSuggestion(command, FirstLine(info.HelpMessage)));

        Commands.SetCommands(list);
    }

    private static string FirstLine(string text)
    {
        var end = text.IndexOfAny(new[] { '\r', '\n' });
        return end < 0 ? text : text[..end];
    }

    public string DiagnosticLine() =>
        $"Ouvertures du chat vues : {Game.Activations}  |  " +
        $"canal : {GameChat.ChannelLabel(Game.CurrentChannel)}  |  messages en mémoire : {Messages.Lines.Count}";

    // ------------------------------------------------------------ Fenêtres

    public void ToggleConfigUi() => configWindow.Toggle();

    public void OpenConfigAtTabs()
    {
        configWindow.ShowTabsPage();
        configWindow.IsOpen = true;
    }

    /// <summary>
    /// Tout le chat est masqué (fenêtre principale et onglets détachés) sans que celui du jeu revienne. Entrée ou
    /// /bchat le réaffichent. Pas enregistré : au prochain lancement, le chat est là.
    /// </summary>
    public bool ChatCollapsed { get; set; }

    // Le joueur a réaffiché le chat alors qu'un réglage le masquait : il reste jusqu'à la fin du combat ou de l'instance.
    private bool awake;

    /// <summary>Masqué par le réglage « Masquer quand », en combat ou en instance.</summary>
    public bool HiddenByRule
    {
        get
        {
            var hide = (Configuration.HideInCombat && Common.InCombat(Condition)) || (Configuration.HideInDuty && Common.InDuty(Condition));
            if (!hide) awake = false;
            return hide && !awake;
        }
    }

    /// <summary>Réaffiche le chat, qu'il soit masqué par le bouton de l'en-tête ou par un réglage.</summary>
    public void WakeChat()
    {
        ChatCollapsed = false;
        awake = true;
    }

    internal void ResetChatPosition() => chatWindow.ResetPosition();

    public void ToggleChat()
    {
        ChatCollapsed = false;
        chatWindow.Toggle();
        Configuration.ChatVisible = chatWindow.IsOpen;
        Configuration.Save();
    }

    public static void Print(string message) => Common.Reply(ChatGui, "BetterChat", message);
}
