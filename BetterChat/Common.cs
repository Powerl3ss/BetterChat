using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace BetterChat;

/// <summary>
/// Ce que tous les plugins font de la même façon hors de leurs fenêtres : reconnaître l'état du jeu et répondre dans le
/// chat. Fichier identique partout, sauf l'espace de noms.
/// </summary>
internal static class Common
{
    /// <summary>Écran de chargement ou cinématique : le plugin s'efface comme le reste de l'interface du jeu.</summary>
    internal static bool HiddenByGame(ICondition condition) =>
        condition[ConditionFlag.OccupiedInCutSceneEvent] ||
        condition[ConditionFlag.WatchingCutscene] ||
        condition[ConditionFlag.WatchingCutscene78] ||
        condition[ConditionFlag.BetweenAreas] ||
        condition[ConditionFlag.BetweenAreas51];

    internal static bool InCombat(ICondition condition) => condition[ConditionFlag.InCombat];

    internal static bool InDuty(ICondition condition) =>
        condition[ConditionFlag.BoundByDuty] ||
        condition[ConditionFlag.BoundByDuty56] ||
        condition[ConditionFlag.BoundByDuty95];

    /// <summary>Une ligne dans le chat, visible de soi seul, précédée du nom du plugin.</summary>
    internal static void Reply(IChatGui chat, string plugin, string text) => chat.Print(text, plugin);

    /// <summary>Le résultat de la commande « lock ».</summary>
    internal static void Locked(IChatGui chat, string plugin, bool locked) =>
        Reply(chat, plugin, locked ? "Position verrouillée." : "Position déverrouillée.");

    /// <summary>Une commande mal tapée : rien ne change, et les commandes possibles sont rappelées.</summary>
    internal static void Unknown(IChatGui chat, string plugin, string command, string args, params string[] known) =>
        chat.PrintError($"« {command} {args.Trim()} » n'existe pas. Commandes : {command} {string.Join($", {command} ", known)}.", plugin);
}
