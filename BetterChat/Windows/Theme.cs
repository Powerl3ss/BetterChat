using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace BetterChat.Windows;

/// <summary>
/// Un thème : des couleurs et des formes, jamais des tailles. Tip les donne à tout le reste du code, qui ne connaît pas
/// le thème choisi.
/// </summary>
internal sealed record Theme(string Name)
{
    /// <summary>Fond, et texte posé sur du clair ou sur une couleur.</summary>
    internal Vector4 Carbon { get; init; } = new(0.059f, 0.055f, 0.071f, 1f);

    /// <summary>Texte principal, et fond des éléments actifs.</summary>
    internal Vector4 Mist { get; init; } = new(0.965f, 0.973f, 0.969f, 1f);

    /// <summary>Texte secondaire, icônes au repos.</summary>
    internal Vector4 Graphite { get; init; } = new(0.698f, 0.698f, 0.698f, 1f);

    /// <summary>Ce qui attend une action ou ce qui est risqué.</summary>
    internal Vector4 Amber { get; init; } = new(0.941f, 0.659f, 0f, 1f);

    /// <summary>Notifications, mentions et valeurs mises en avant.</summary>
    internal Vector4 Notice { get; init; } = new(0.941f, 0.659f, 0f, 1f);

    /// <summary>Réglages modifiés, carré des logos, contour du HUD réglé.</summary>
    internal Vector4 Mark { get; init; } = new(0.941f, 0.659f, 0f, 1f);

    /// <summary>Ce qui est coché ou allumé.</summary>
    internal Vector4 Done { get; init; } = new(0.965f, 0.973f, 0.969f, 1f);

    /// <summary>Le remplissage des curseurs et des barres de progression.</summary>
    internal Vector4 Gauge { get; init; } = new(0.965f, 0.973f, 0.969f, 1f);

    /// <summary>Le bouton des nouveaux messages du chat.</summary>
    internal Vector4 News { get; init; } = new(0.941f, 0.659f, 0f, 1f);

    internal Vector4 Field { get; init; } = new(0.42f, 0.416f, 0.435f, 1f);
    internal Vector4 ThumbHover { get; init; } = new(0.467f, 0.463f, 0.482f, 1f);

    /// <summary>Voile d'une ligne survolée, et d'une bande de titre.</summary>
    internal float HoverAlpha { get; init; } = 0.13f;
    internal float BandAlpha { get; init; } = 0.06f;

    /// <summary>
    /// Formes douces : fenêtres et boutons arrondis, cases sans filet entre elles, interrupteurs en pilule. Sinon, tout
    /// est à angles droits et séparé par des filets.
    /// </summary>
    internal bool Soft { get; init; }

    /// <summary>Les titres (nom du plugin, infobulles, menus) sont en PT Serif.</summary>
    internal bool SerifTitles { get; init; }
}

/// <summary>Les thèmes disponibles, et celui de ce plugin.</summary>
internal static class Themes
{
    private static readonly Theme[] All =
    {
        new("Carbone"),
        new("Observatoire")
        {
            Carbon = new(0.020f, 0.024f, 0.027f, 1f),
            Mist = new(1f, 1f, 1f, 1f),
            Graphite = new(0.702f, 0.702f, 0.702f, 1f),
            Notice = new(0.247f, 0.796f, 0.498f, 1f),
            Mark = new(0.600f, 0.518f, 0.847f, 1f),
            Done = new(0.247f, 0.796f, 0.498f, 1f),
            Gauge = new(0.600f, 0.518f, 0.847f, 1f),
            News = new(1f, 1f, 1f, 1f),
            Field = new(0.502f, 0.502f, 0.502f, 1f),
            ThumbHover = new(0.502f, 0.502f, 0.502f, 1f),
            HoverAlpha = 0.09f,
            BandAlpha = 0f,
            Soft = true,
            SerifTitles = true,
        },
    };

    internal static readonly string[] Names = All.Select(t => t.Name).ToArray();

    internal static Theme Current { get; private set; } = All[0];

    internal static int Index => Math.Max(0, Array.IndexOf(All, Current));

    /// <summary>Le lien avec les autres plugins ; null tant que le plugin n'est pas chargé.</summary>
    internal static ThemeLink? Link { get; set; }

    /// <summary>Applique un thème. Un nom inconnu (thème d'une version plus récente) ne change rien.</summary>
    internal static bool Use(string name)
    {
        var theme = Array.Find(All, t => t.Name == name);
        if (theme == null) return false;
        Current = theme;
        return true;
    }
}

/// <summary>Ce que chaque plugin retient de son thème.</summary>
internal interface IThemeConfig
{
    string ThemeName { get; set; }

    /// <summary>Vrai : le thème ne vaut que pour ce plugin.</summary>
    bool ThemeAlone { get; set; }

    /// <summary>Date du dernier choix commun : le plus récent gagne.</summary>
    long ThemeStamp { get; set; }
}

/// <summary>
/// « Appliquer à » : les plugins réglés sur « Tous les plugins » se transmettent le thème choisi, même si l'un d'eux
/// était désactivé au moment du choix. Un plugin réglé sur « Ce plugin » n'envoie rien et ne suit personne.
/// </summary>
internal sealed class ThemeLink : IDisposable
{
    private const string ThemeGate = "Powerl3ss.Theme";
    private const string AskGate = "Powerl3ss.Theme.Demande";

    private readonly IThemeConfig cfg;
    private readonly Action save;
    private readonly ICallGateProvider<long, string, object> sender;
    private readonly ICallGateSubscriber<long, string, object> receiver;
    private readonly ICallGateProvider<bool, object> asker;
    private readonly ICallGateSubscriber<bool, object> asked;

    public ThemeLink(IDalamudPluginInterface pi, IThemeConfig cfg, Action save)
    {
        this.cfg = cfg;
        this.save = save;
        Themes.Use(cfg.ThemeName);
        Themes.Link = this;
        sender = pi.GetIpcProvider<long, string, object>(ThemeGate);
        receiver = pi.GetIpcSubscriber<long, string, object>(ThemeGate);
        asker = pi.GetIpcProvider<bool, object>(AskGate);
        asked = pi.GetIpcSubscriber<bool, object>(AskGate);
        receiver.Subscribe(Receive);
        asked.Subscribe(Answer);
        // Au chargement, chacun donne son thème : le choix le plus récent l'emporte.
        asker.SendMessage(true);
    }

    public void Dispose()
    {
        receiver.Unsubscribe(Receive);
        asked.Unsubscribe(Answer);
        if (Themes.Link == this) Themes.Link = null;
    }

    internal bool Alone => cfg.ThemeAlone;

    /// <summary>Choisit un thème, pour ce plugin ou pour tous.</summary>
    internal void Choose(int index)
    {
        if (index < 0 || index >= Themes.Names.Length) return;
        cfg.ThemeName = Themes.Names[index];
        Themes.Use(cfg.ThemeName);
        Share();
    }

    /// <summary>« Tous les plugins » donne tout de suite le thème de ce plugin aux autres.</summary>
    internal void SetAlone(bool alone)
    {
        cfg.ThemeAlone = alone;
        Share();
    }

    /// <summary>Rétablir « Tous les plugins » : ce plugin reprend le thème des autres, sans leur imposer le sien.</summary>
    internal void Rejoin()
    {
        cfg.ThemeAlone = false;
        cfg.ThemeStamp = 0;
        asker.SendMessage(true);
    }

    private void Share()
    {
        if (cfg.ThemeAlone) return;
        cfg.ThemeStamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Send();
    }

    private void Answer(bool _) => Send();

    private void Send()
    {
        if (!cfg.ThemeAlone && cfg.ThemeStamp > 0) sender.SendMessage(cfg.ThemeStamp, cfg.ThemeName);
    }

    private void Receive(long stamp, string name)
    {
        if (cfg.ThemeAlone || stamp <= cfg.ThemeStamp || !Themes.Use(name)) return;
        cfg.ThemeStamp = stamp;
        cfg.ThemeName = name;
        save();
    }
}
