using System;
using System.Collections.Generic;
using Dalamud.Bindings.ImGui;

namespace BetterChat.Windows;

/// <summary>Petites animations de la fenêtre de réglages (glissements, fondus, interrupteurs...).</summary>
public sealed partial class ConfigWindow
{
    private const float PageTransitionSeconds = 0.25f;

    // Valeurs animées, indexées par identifiant ImGui.
    private readonly Dictionary<uint, float> animated = new();

    // Changement de page
    private Page lastPage = Page.Home;
    private double pageChangedAt = -10;


    /// <summary>
    /// Rapproche en douceur une valeur de sa cible (amortissement exponentiel, indépendant des FPS).
    /// La première fois, la valeur part directement de la cible.
    /// </summary>
    private float Animate(uint key, float target, float speed = 16f)
    {
        var dt = ImGui.GetIO().DeltaTime;
        if (!animated.TryGetValue(key, out var value))
            value = target;

        value += (target - value) * (1f - MathF.Exp(-speed * dt));
        if (MathF.Abs(target - value) < 0.0005f)
            value = target;

        animated[key] = value;
        return value;
    }

    /// <summary>Courbe de ralentissement en fin de mouvement.</summary>
    private static float EaseOutCubic(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        var inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    /// <summary>Avancement (0 à 1, adouci) de l'apparition de la page courante.</summary>
    private float PageAppear()
    {
        if (page != lastPage)
        {
            lastPage = page;
            pageChangedAt = ImGui.GetTime();
        }

        return EaseOutCubic((float)(ImGui.GetTime() - pageChangedAt) / PageTransitionSeconds);
    }
}
