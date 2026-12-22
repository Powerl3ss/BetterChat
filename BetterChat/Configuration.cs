using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Configuration;
using BetterChat.Core;

namespace BetterChat;

/// <summary>Présentation des messages.</summary>
public enum ChatStyle
{
    /// <summary>Le nom au-dessus des messages, comme une messagerie moderne.</summary>
    Modern,

    /// <summary>Tout sur une ligne, pour voir plus de messages.</summary>
    Compact,
}

[Serializable]
public class Configuration : IPluginConfiguration, Windows.IThemeConfig
{
    // --- Thème (voir ThemeLink) ---
    public string ThemeName { get; set; } = "Carbone";
    public bool ThemeAlone { get; set; }
    public long ThemeStamp { get; set; }

    public int Version { get; set; } = 2;

    // --- Fenêtre ---
    public bool ChatVisible { get; set; } = true;
    public bool HideNativeChat { get; set; } = true;
    public bool Locked { get; set; } = false;
    public bool HideInCombat { get; set; }
    public bool HideInDuty { get; set; }
    public float WindowOpacity { get; set; } = 0.97f;

    // --- Apparence commune aux plugins (voir SharedLook) ---
    public int Theme { get; set; } // 1 : apparence du thème Carbone appliquée
    public bool SharedLook { get; set; }
    public long LookStamp { get; set; } // date du dernier changement, pour que le plus récent gagne
    public bool HudBorder { get; set; } = true; // seulement transmis aux HUD

    // --- Messages ---
    public ChatStyle Style { get; set; } = ChatStyle.Modern;
    public float FontSize { get; set; } = 16f;
    public bool ShowTimestamps { get; set; } = true;
    public bool ShowChannelTags { get; set; } = true;
    public bool UseGameColors { get; set; } = true;
    public bool TextOutline { get; set; } = true;
    public float OutlineStrength { get; set; } = 0.90f;
    public Dictionary<ChatKind, Vector4> ChannelColors { get; set; } = new();
    public bool ShowSeparators { get; set; } = true;
    public int MessageSpacing { get; set; } = 0; // pixels entre deux messages
    public bool ShowJobIcons { get; set; } = true; // ancien réglage, remplacé par NameIcon (version 2)
    public NameIconKind NameIcon { get; set; } = NameIconKind.Job;
    public Dictionary<string, Vector4> PlayerColors { get; set; } = new();
    public bool MarketPrices { get; set; } = false; // demande les prix à Universalis, un site extérieur

    // --- Saisie ---
    public bool KeepFocusAfterSend { get; set; } = false;
    public bool CommandSuggestions { get; set; } = true;
    public bool ShowMacroPreview { get; set; } = true;

    // --- Onglets ---
    // Vide par défaut : le fichier relu s'ajouterait à une liste préremplie. Le plugin la remplit au premier lancement.
    public List<ChatTabSettings> Tabs { get; set; } = new();
    public int ActiveTab { get; set; } = 0;

    // --- Alertes ---
    public bool MentionOwnName { get; set; } = true;
    public List<string> MentionWords { get; set; } = new();
    public bool SoundOnMention { get; set; } = true;
    public bool SoundOnTell { get; set; } = true;
    public bool FlashOnTell { get; set; } = true;
    public int AlertSound { get; set; } = 1; // de 1 à 16, comme <se.1> dans le jeu

    // --- Joueurs masqués ---
    public List<string> MutedPlayers { get; set; } = new();

    // --- Selon le contexte ---
    public ContextRule DungeonRule { get; set; } = new();
    public ContextRule RaidRule { get; set; } = new();
    public ContextRule TownRule { get; set; } = new();

    public ContextRule? RuleFor(ChatContext context) => context switch
    {
        ChatContext.Dungeon => DungeonRule,
        ChatContext.Raid => RaidRule,
        ChatContext.Town => TownRule,
        _ => null,
    };

    // --- Anti-spam ---
    public List<string> SpamWords { get; set; } = new();
    public bool CollapseRepeats { get; set; } = true;

    // --- Historique ---
    public bool KeepHistory { get; set; } = true;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
