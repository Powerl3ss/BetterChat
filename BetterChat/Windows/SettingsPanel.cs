using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace BetterChat.Windows;

/// <summary>
/// La fenêtre de réglages commune à tous les plugins (fichier identique partout, sauf l'espace de noms) : à gauche les
/// plugins installés, en haut les onglets, une ligne de 34 px par réglage, l'explication en bas au survol. Un repère
/// de couleur marque un réglage modifié et le remet par défaut.
///
/// Chaque plugin décrit ses onglets dans <see cref="DrawTab"/>. La même description sert à dessiner, à compter les
/// réglages modifiés, à tout rétablir et à chercher : les lignes savent dans quel passage elles sont.
/// </summary>
internal abstract class SettingsPanel : Window, IDisposable
{
    private enum Pass { Draw, Count, Reset }

    private const string OpenGate = "Powerl3ss.Reglages.Ouvrir.";
    private const string IdleHelp = "Survoler un réglage pour voir ce qu'il fait. Le repère à gauche marque un réglage modifié : un clic le remet par défaut.";

    // Le logo de chaque plugin, dans une grille de 38 : des traits, et un carré ambre de 6.
    private static readonly (string Id, float[][] Lines, Vector2 Dot)[] Family =
    {
        ("DailyToDo", new[] { new[] { 10f, 17, 14, 21, 22, 11 }, new[] { 10f, 25.5f, 20, 25.5f } }, new(24, 23)),
        ("BigBrother", new[] { new[] { 6f, 19, 13, 12, 25, 12, 32, 19, 25, 26, 13, 26, 6, 19 } }, new(16.5f, 16.5f)),
        ("Pomme", new[] { new[] { 15f, 26, 15, 11, 27, 8.5f, 27, 23.5f }, new[] { 22f, 21.5f, 27, 21.5f, 27, 26.5f, 22, 26.5f, 22, 21.5f } }, new(10, 24)),
        ("BetterChat", new[] { new[] { 8f, 10, 30, 10, 30, 24, 17, 24, 12, 29, 12, 24, 8, 24, 8, 10 }, new[] { 20f, 17.5f, 26, 17.5f } }, new(12, 15)),
        ("MarketTip", new[] { new[] { 10f, 28, 10, 20 }, new[] { 16f, 28, 16, 15 }, new[] { 22f, 28, 22, 18 }, new[] { 28f, 28, 28, 13 } }, new(25.5f, 8)),
        ("MiniRadar", new[] { Circle(19f, 19f, 11.5f), new[] { 19f, 15.5f, 19, 22.5f }, new[] { 15.5f, 19, 22.5f, 19 } }, new(23, 10.5f)),
        ("Cartographe", new[] { new[] { 8f, 8, 18, 8, 18, 18, 8, 18, 8, 8 }, new[] { 20f, 20, 30, 20, 30, 30, 20, 30, 20, 20 }, new[] { 8f, 20, 18, 20, 18, 30, 8, 30, 8, 20 } }, new(22.5f, 10.5f)),
    };

    private const int CircleSides = 40;

    private static float[] Circle(float x, float y, float radius)
    {
        var points = new float[(CircleSides + 1) * 2];
        for (var i = 0; i <= CircleSides; i++)
        {
            var angle = MathF.Tau * i / CircleSides;
            points[i * 2] = x + MathF.Cos(angle) * radius;
            points[i * 2 + 1] = y + MathF.Sin(angle) * radius;
        }
        return points;
    }

    private static Vector4 FieldBorder => Tip.Field;
    private static Vector4 TrackOn => Tip.Track;

    private readonly IDalamudPluginInterface pi;
    private readonly Action save;
    private readonly string self;
    private readonly ICallGateProvider<Vector2, Vector2, string, object> gate;

    protected SettingsPanel(string name, IDalamudPluginInterface pi, Action save)
        : base($"{name} | Réglages###{name}Settings",
               ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.pi = pi;
        this.save = save;
        self = name;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(640f, 340f), MaximumSize = new Vector2(1200f, 1400f) };
        gate = pi.GetIpcProvider<Vector2, Vector2, string, object>(OpenGate + name);
        gate.RegisterAction(OpenFrom);
    }

    public virtual void Dispose()
    {
        gate.UnregisterAction();
        Flush();
    }

    // ------------------------------------------------------------------ À fournir par le plugin

    /// <summary>Les onglets, dans l'ordre.</summary>
    protected abstract IReadOnlyList<string> Tabs { get; }

    /// <summary>Décrit les lignes d'un onglet.</summary>
    protected abstract void DrawTab(int index);

    /// <summary>L'onglet règle le HUD : au survol d'une de ses lignes, le contour du HUD passe en ambre.</summary>
    protected virtual bool AffectsHud(int index) => false;

    // ------------------------------------------------------------------ État

    private Pass pass = Pass.Draw;
    private int tab;
    private int drawnTab;
    private int[] counts = Array.Empty<int>();
    private int counted;
    private bool dirty;

    private bool searching;
    private bool focusField;
    private string query = "";
    private string? filter;
    private bool anyResult;

    private string help = "";
    private bool helpAlert;

    private (Vector2 Pos, Vector2 Size)? handOver;
    private static int hudFrame = -10;

    /// <summary>Une ligne qui règle le HUD est survolée : son contour passe en ambre.</summary>
    internal static bool HudHighlighted => ImGui.GetFrameCount() - hudFrame <= 1;

    /// <summary>Vrai quand les lignes se dessinent vraiment, hors recherche : pour les contenus propres à un plugin.</summary>
    protected bool Drawing => pass == Pass.Draw && filter == null;

    /// <summary>Vrai quand les lignes se dessinent, recherche comprise : inutile de parcourir une liste sans réglage pour compter.</summary>
    protected bool Listing => pass == Pass.Draw;

    /// <summary>Ouvre la fenêtre sur un onglet.</summary>
    internal void OpenAt(int index)
    {
        Select(index);
        IsOpen = true;
    }

    private void Select(int index)
    {
        tab = Math.Clamp(index, 0, Tabs.Count - 1);
        searching = false;
        editing = null;
        Say("");
    }

    // Un autre plugin de la famille passe la main : même place, même taille, même onglet s'il existe ici.
    private void OpenFrom(Vector2 pos, Vector2 size, string label)
    {
        handOver = (pos, size);
        var index = Tabs.ToList().IndexOf(label);
        Select(Math.Max(index, 0));
        IsOpen = true;
    }

    /// <summary>Remplace l'explication du bas, en ambre si c'est un refus.</summary>
    protected void Say(string text, bool alert = false)
    {
        help = text;
        helpAlert = alert;
        // Un message tient quelques secondes, même si la souris est encore sur une ligne.
        helpUntil = text.Length > 0 ? ImGui.GetTime() + 3d : 0d;
    }

    private double helpUntil;

    private void Explain(string text)
    {
        if (ImGui.GetTime() < helpUntil) return;
        help = text;
        helpAlert = false;
    }

    /// <summary>Un réglage vient de changer : il est enregistré dès que le geste est fini.</summary>
    protected void Touch() => dirty = true;

    private void Flush()
    {
        if (!dirty) return;
        dirty = false;
        save();
    }

    public override void OnClose()
    {
        searching = false;
        editing = null;
        confirm = null;
        Say("");
        Flush();
    }

    // ------------------------------------------------------------------ Mesures et dessin

    protected static float S => ImGuiHelpers.GlobalScale;

    /// <summary>Une mesure de la maquette, à l'échelle de l'interface, sur un pixel entier.</summary>
    protected static float P(float value) => MathF.Max(1f, MathF.Round(value * S));

    protected static uint Col(Vector4 color) => ImGui.GetColorU32(color);

    private static float H => P(34f);

    // Les tailles de police sont celles d'ImGui, qui comptent toute la hauteur de ligne : 17 ici vaut 14 sur la maquette.

    /// <summary>Marge du texte des lignes : la place du carré ambre.</summary>
    protected static float Gutter => P(34f);

    protected static string Fit(string text, float width)
    {
        if (width <= 0f) return "";
        if (ImGui.CalcTextSize(text).X <= width) return text;
        const string dots = "…";
        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid] + dots).X <= width) lo = mid; else hi = mid - 1;
        }
        return lo == 0 ? dots : text[..lo].TrimEnd() + dots;
    }

    /// <summary>Texte dont les majuscules sont centrées sur la hauteur donnée.</summary>
    protected static void TextAt(float x, float middle, string text, Vector4 color) =>
        ImGui.GetWindowDrawList().AddText(new Vector2(Tip.Snap(x), Tip.Snap(middle - Tip.CapMiddle())), Col(color), text);

    /// <summary>Texte au centre exact d'une case.</summary>
    private static void TextIn(Vector2 min, Vector2 max, string text, Vector4 color) =>
        ImGui.GetWindowDrawList().AddText(Tip.CenterText(min, max, text), Col(color), text);

    /// <summary>Icône dont le dessin est centré sur un point.</summary>
    protected static void IconAt(FontAwesomeIcon icon, Vector2 center, Vector4 color, float size = 14f)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var px = P(size);
            var glyph = icon.ToIconString();
            var (min, max) = Tip.GlyphInk(glyph[0], px);
            var pos = center - (min + max) / 2f;
            ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), px, Tip.Snap(pos), Col(color), glyph);
        }
    }

    private static void Fill(Vector2 min, Vector2 max, Vector4 color, float radius = 0f) =>
        ImGui.GetWindowDrawList().AddRectFilled(min, max, Col(color), radius);

    /// <summary>Le fond d'une case active ou survolée.</summary>
    private static void CellFill(Vector2 min, Vector2 max, Vector4 color) => Tip.Cell(ImGui.GetWindowDrawList(), min, max, color);

    private static void Frame(Vector2 min, Vector2 max, Vector4 color) => Frame(min, max, color, Tip.ControlRadius);

    private static void Frame(Vector2 min, Vector2 max, Vector4 color, float radius) =>
        ImGui.GetWindowDrawList().AddRect(min, max, Col(color), radius, ImDrawFlags.None, 1f);

    // ------------------------------------------------------------------ Fenêtre

    private IDisposable? windowStyle;
    private IDisposable? windowColors;

    public override void PreDraw()
    {
        var viewport = ImGui.GetMainViewport();
        var size = new Vector2(782f, 680f) * S;
        size = Vector2.Min(size, viewport.WorkSize - new Vector2(40f) * S);
        if (handOver is { } from)
        {
            ImGui.SetNextWindowPos(from.Pos, ImGuiCond.Always);
            ImGui.SetNextWindowSize(from.Size, ImGuiCond.Always);
            ImGui.SetNextWindowFocus();
            handOver = null;
        }
        else
        {
            ImGui.SetNextWindowPos(viewport.WorkPos + (viewport.WorkSize - size) / 2f, ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(size, ImGuiCond.FirstUseEver);
        }

        windowStyle = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero)
                            .Push(ImGuiStyleVar.WindowRounding, Tip.WindowRadius)
                            .Push(ImGuiStyleVar.WindowBorderSize, 1f);
        windowColors = ImRaii.PushColor(ImGuiCol.WindowBg, Tip.Background)
                             .Push(ImGuiCol.Border, Tip.Rule)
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
        // Écrit une fois le geste fini, pas à chaque image pendant qu'un curseur glisse.
        if (dirty && !ImGui.IsAnyItemActive()) Flush();
    }

    public override void Draw()
    {
        using var font = Tip.Fonts.Push(true, P(17f));
        using var style = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero)
                                .Push(ImGuiStyleVar.FramePadding, new Vector2(P(6f), P(4f)))
                                .Push(ImGuiStyleVar.FrameBorderSize, 0f)
                                .Push(ImGuiStyleVar.FrameRounding, 0f)
                                .Push(ImGuiStyleVar.ChildRounding, 0f)
                                .Push(ImGuiStyleVar.PopupRounding, Tip.WindowRadius)
                                .Push(ImGuiStyleVar.ScrollbarRounding, Tip.PillRadius)
                                .Push(ImGuiStyleVar.ScrollbarSize, P(8f));
        using var colors = ImRaii.PushColor(ImGuiCol.Text, Tip.Mist)
                                 .Push(ImGuiCol.TextDisabled, Tip.Graphite)
                                 .Push(ImGuiCol.ChildBg, Vector4.Zero)
                                 .Push(ImGuiCol.FrameBg, Vector4.Zero)
                                 .Push(ImGuiCol.FrameBgHovered, Vector4.Zero)
                                 .Push(ImGuiCol.FrameBgActive, Vector4.Zero)
                                 .Push(ImGuiCol.TextSelectedBg, Tip.Mist with { W = 0.25f })
                                 .Push(ImGuiCol.PopupBg, Tip.Background)
                                 .Push(ImGuiCol.ScrollbarBg, Vector4.Zero)
                                 .Push(ImGuiCol.ScrollbarGrab, Tip.Thumb)
                                 .Push(ImGuiCol.ScrollbarGrabHovered, Tip.ThumbHover)
                                 .Push(ImGuiCol.ScrollbarGrabActive, Tip.ThumbActive);

        Count();
        // Le contour de la fenêtre occupe un pixel : tout commence juste à l'intérieur.
        var min = ImGui.GetWindowPos() + Vector2.One;
        var max = ImGui.GetWindowPos() + ImGui.GetWindowSize() - Vector2.One;
        var rail = P(51f);
        var foot = P(51f);

        DrawRail(min, new Vector2(min.X + rail, max.Y));
        var left = min.X + rail + 1f;
        DrawHeader(new Vector2(left, min.Y), max.X);

        var top = min.Y + H + 1f;
        var bottom = max.Y - foot - 1f;
        ImGui.SetCursorScreenPos(new Vector2(left, top));
        using (var body = ImRaii.Child(searching ? "##recherche" : $"##onglet{tab}", new Vector2(max.X - left, bottom - top), false))
            if (body.Success)
                DrawBody();

        DrawFooter(new Vector2(left, bottom), max);
        DrawConfirm();
    }

    private void Count()
    {
        if (counts.Length != Tabs.Count) counts = new int[Tabs.Count];
        pass = Pass.Count;
        for (var i = 0; i < counts.Length; i++)
        {
            counted = 0;
            drawnTab = i;
            DrawTab(i);
            counts[i] = counted;
        }
        pass = Pass.Draw;
    }

    private void ResetAll()
    {
        pass = Pass.Reset;
        for (var i = 0; i < Tabs.Count; i++)
        {
            drawnTab = i;
            DrawTab(i);
        }
        pass = Pass.Draw;
        Say("Réglages par défaut rétablis.");
    }

    private void DrawBody()
    {
        anyResult = false;
        bandPending = false;
        if (searching)
        {
            filter = Plain(query.Trim());
            for (var i = 0; i < Tabs.Count; i++)
            {
                drawnTab = i;
                Group(Tabs[i]);
                searchBand = true;
                DrawTab(i);
                searchBand = false;
            }
            filter = null;
            if (!anyResult) Note("Aucun réglage ne correspond.");
        }
        else
        {
            drawnTab = tab;
            DrawTab(tab);
        }
        ImGui.Dummy(new Vector2(1f, P(17f)));
    }

    // ------------------------------------------------------------------ Colonne des plugins

    private readonly HashSet<string> loaded = new();
    private double loadedAt = double.MinValue;

    private void DrawRail(Vector2 min, Vector2 max)
    {
        var now = ImGui.GetTime();
        if (now - loadedAt > 2d)
        {
            loadedAt = now;
            loaded.Clear();
            foreach (var plugin in pi.InstalledPlugins)
                if (plugin.IsLoaded) loaded.Add(Short(plugin.InternalName));
            loaded.Add(self);
        }

        var cell = max.X - min.X;
        var y = min.Y;
        foreach (var (id, lines, dot) in Family)
        {
            if (!loaded.Contains(id) || y + cell > max.Y) continue;
            var active = id == self;
            var a = new Vector2(min.X, y);
            var b = a + new Vector2(cell, cell);
            ImGui.SetCursorScreenPos(a);
            var clicked = ImGui.InvisibleButton("##plugin" + id, b - a);
            var hovered = ImGui.IsItemHovered();
            if (active || hovered) Tip.Fill(ImGui.GetWindowDrawList(), a, b, active ? Tip.RowActive : Tip.RowHover);
            Fill(new Vector2(a.X, b.Y), new Vector2(b.X, b.Y + 1f), Tip.RuleSoft);
            DrawLogo(lines, dot, (a + b) / 2f, active ? Tip.RowInk : Tip.Mist);
            if (hovered) Tip.Show(id);
            if (clicked && !active) SwitchTo(id);
            y += cell + 1f;
        }
        Fill(new Vector2(max.X, min.Y), new Vector2(max.X + 1f, max.Y), Tip.Rule);
    }

    // DailyToDo est enregistré sous « Powerl3ssDailyToDo », pour ne pas se confondre avec un autre plugin.
    private static string Short(string name) => name.StartsWith("Powerl3ss", StringComparison.Ordinal) ? name[9..] : name;

    private static void DrawLogo(float[][] lines, Vector2 dot, Vector2 center, Vector4 color)
    {
        var drawList = ImGui.GetWindowDrawList();
        var k = P(34f) / 38f;
        var side = P(5f);
        // Placé par son centre, pour rester au milieu des traits qui l'entourent (l'œil de BigBrother, par exemple).
        var square = Tip.Snap((dot + new Vector2(2.5f)) * k + new Vector2(0.5f - side / 2f));
        // Les traits droits tombent sur des pixels entiers ; un cercle y perdrait sa forme.
        Vector2 At(float[] line, int i) => line.Length > CircleSides
            ? new Vector2(line[i], line[i + 1]) * k
            : new Vector2(MathF.Round(line[i] * k), MathF.Round(line[i + 1] * k));

        // Le dessin entier, carré ambre compris, est au centre de la case : son cadre réel est mesuré, trait d'un pixel compris.
        var (low, high) = (square, square + new Vector2(side));
        foreach (var line in lines)
            for (var i = 0; i + 1 < line.Length; i += 2)
            {
                low = Vector2.Min(low, At(line, i));
                high = Vector2.Max(high, At(line, i) + Vector2.One);
            }
        var origin = Tip.Snap(center - (low + high) / 2f);
        foreach (var line in lines)
        {
            for (var i = 0; i + 1 < line.Length; i += 2)
                drawList.PathLineTo(origin + At(line, i) + new Vector2(0.5f));
            drawList.PathStroke(Col(color), ImDrawFlags.None, MathF.Max(1f, 1.3f * S));
        }
        drawList.AddRectFilled(origin + square, origin + square + new Vector2(side), Col(Tip.Mark));
    }

    /// <summary>Passe la main à un autre plugin de la famille, à la même place.</summary>
    private void SwitchTo(string id)
    {
        try
        {
            pi.GetIpcSubscriber<Vector2, Vector2, string, object>(OpenGate + id)
              .InvokeAction(ImGui.GetWindowPos(), ImGui.GetWindowSize(), Tabs[tab]);
            IsOpen = false;
        }
        catch (Exception)
        {
            // Une version plus ancienne, sans cette fenêtre : ses réglages s'ouvrent à leur façon.
            try
            {
                pi.InstalledPlugins.FirstOrDefault(p => p.IsLoaded && Short(p.InternalName) == id)?.OpenConfigUi();
            }
            catch (Exception)
            {
                Say($"{id} ne répond pas. Le mettre à jour.", true);
            }
        }
    }

    // ------------------------------------------------------------------ En-tête

    private void DrawHeader(Vector2 min, float right)
    {
        var h = H;
        var middle = min.Y + h / 2f;
        Fill(new Vector2(min.X, min.Y + h), new Vector2(right, min.Y + h + 1f), Tip.Rule);

        var x = right - h;
        if (HeaderCell("##fermer", FontAwesomeIcon.Times, new Vector2(x, min.Y), false)) IsOpen = false;
        x -= h + 1f;
        if (HeaderCell("##chercher", FontAwesomeIcon.Search, new Vector2(x, min.Y), searching))
        {
            searching = !searching;
            focusField = searching;
            query = "";
            editing = null;
            Say("");
        }
        var room = x - 1f - min.X;

        if (searching)
        {
            ImGui.SetCursorScreenPos(new Vector2(min.X + P(11f), MathF.Round(middle - ImGui.GetFrameHeight() / 2f)));
            ImGui.SetNextItemWidth(room - P(17f));
            if (focusField)
            {
                ImGui.SetKeyboardFocusHere();
                focusField = false;
            }
            ImGui.InputTextWithHint("##texteRecherche", "Chercher un réglage…", ref query, 60);
            return;
        }

        // Les onglets se resserrent quand la fenêtre est étroite, pour que tous les noms restent entiers.
        float nameW;
        using (Tip.Fonts.Push(true, P(17f)))
            nameW = ImGui.CalcTextSize(self).X;
        var badges = new float[Tabs.Count];
        var text = nameW;
        for (var i = 0; i < Tabs.Count; i++)
        {
            badges[i] = counts[i] > 0 ? P(8f) + BadgeWidth(counts[i]) : 0f;
            text += ImGui.CalcTextSize(Tabs[i]).X + badges[i];
        }
        var pad = Math.Clamp(MathF.Floor((room - text - Tabs.Count - 1f) / (2f * (Tabs.Count + 1))), P(5f), P(17f));

        using (Tip.Fonts.Push(true, P(17f)))
            TextAt(min.X + pad, middle, self, Tip.Mist);
        x = min.X + nameW + pad * 2f;
        Fill(new Vector2(MathF.Round(x), min.Y), new Vector2(MathF.Round(x) + 1f, min.Y + h), Tip.CellRule);
        x = MathF.Round(x) + 1f;
        for (var i = 0; i < Tabs.Count; i++)
        {
            var label = Tabs[i];
            var w = MathF.Round(ImGui.CalcTextSize(label).X + badges[i] + pad * 2f);
            var a = new Vector2(x, min.Y);
            var b = new Vector2(x + w, min.Y + h);
            ImGui.SetCursorScreenPos(a);
            if (ImGui.InvisibleButton($"##tab{i}", b - a)) Select(i);
            var active = i == tab;
            if (active) CellFill(a, b, Tip.Mist);
            else if (ImGui.IsItemHovered()) CellFill(a, b, Tip.RowHover);
            // Le nom est au centre ; avec un compte, c'est l'ensemble des deux qui l'est.
            TextIn(a, new Vector2(b.X - badges[i], b.Y), label, active ? Tip.Carbon : Tip.Mist);
            if (counts[i] > 0) Badge(new Vector2(b.X - pad - BadgeWidth(counts[i]), middle), counts[i]);
            Fill(new Vector2(b.X, min.Y), new Vector2(b.X + 1f, b.Y), Tip.CellRule);
            x = b.X + 1f;
        }
    }

    private static float BadgeWidth(int count)
    {
        using var font = Tip.Fonts.Push(true, P(13f));
        return MathF.Round(ImGui.CalcTextSize(count.ToString()).X + P(8f));
    }

    private static void Badge(Vector2 leftMiddle, int count)
    {
        using var font = Tip.Fonts.Push(true, P(13f));
        var half = MathF.Round(P(15f) / 2f);
        var min = new Vector2(MathF.Round(leftMiddle.X), MathF.Round(leftMiddle.Y) - half);
        var w = MathF.Round(ImGui.CalcTextSize(count.ToString()).X + P(8f));
        Fill(min, min + new Vector2(w, half * 2f), Tip.Notice, Tip.PillRadius);
        TextIn(min, min + new Vector2(w, half * 2f), count.ToString(), Tip.Carbon);
    }

    private static bool HeaderCell(string id, FontAwesomeIcon icon, Vector2 min, bool active)
    {
        var size = new Vector2(H, H);
        ImGui.SetCursorScreenPos(min);
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        if (active) CellFill(min, min + size, Tip.Mist);
        else if (hovered) CellFill(min, min + size, Tip.RowHover);
        IconAt(icon, min + size / 2f, active ? Tip.Carbon : hovered ? Tip.Mist : Tip.Graphite);
        Fill(new Vector2(min.X - 1f, min.Y), new Vector2(min.X, min.Y + size.Y), Tip.CellRule);
        return clicked;
    }

    // ------------------------------------------------------------------ Pied

    private void DrawFooter(Vector2 min, Vector2 max)
    {
        Fill(min, new Vector2(max.X, min.Y + 1f), Tip.Rule);
        var middle = MathF.Round((min.Y + 1f + max.Y) / 2f);
        var total = counts.Sum();
        const string label = "Tout rétablir";
        var w = ButtonWidth(label);
        var x = max.X - P(17f) - w;
        using (ImRaii.Disabled(total == 0))
            if (ButtonAt("##toutRetablir", label, new Vector2(x, middle - P(12f)), w))
                Confirm(total == 1 ? "Rétablir 1 réglage" : $"Rétablir {total} réglages", FontAwesomeIcon.Undo, ResetAll);

        using var font = Tip.Fonts.Push(helpAlert, P(16f));
        var text = help.Length > 0 ? help : IdleHelp;
        var room = x - P(17f) - min.X - Gutter;
        var size = ImGui.CalcTextSize(text, false, room);
        ImGui.SetCursorScreenPos(new Vector2(min.X + Gutter, MathF.Round(middle - size.Y / 2f)));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + room);
        ImGui.TextColored(helpAlert ? Tip.Amber : Tip.Graphite, text);
        ImGui.PopTextWrapPos();
    }

    // ------------------------------------------------------------------ Confirmation

    private (string Label, FontAwesomeIcon Icon, Action Action)? confirm;
    private bool confirmOpen;

    /// <summary>Ce qui efface quelque chose passe par un petit menu : un clic de plus, mais jamais par erreur.</summary>
    protected void Confirm(string label, FontAwesomeIcon icon, Action action)
    {
        confirm = (label, icon, action);
        confirmOpen = true;
    }

    private void DrawConfirm()
    {
        if (confirmOpen)
        {
            ImGui.OpenPopup("##confirmer");
            confirmOpen = false;
        }
        if (!Tip.BeginMenu("##confirmer")) return;
        if (confirm is { } c && Tip.MenuItem(c.Label, c.Icon, danger: true))
        {
            c.Action();
            Touch();
        }
        Tip.MenuItem("Annuler", FontAwesomeIcon.Times);
        Tip.EndMenu();
    }

    // ------------------------------------------------------------------ Bandes

    private (string Label, string Right, bool Alert) band;
    private bool bandPending;
    private bool searchBand;
    private string group = "";

    /// <summary>Bande de titre d'un groupe de lignes.</summary>
    protected void Group(string label, string right = "", bool alert = false)
    {
        // En recherche, une seule bande par onglet, et seulement s'il a un résultat.
        group = label;
        if (pass != Pass.Draw || searchBand) return;
        band = (label, right, alert);
        bandPending = true;
        if (filter == null) DrawBand();
    }

    private void DrawBand()
    {
        bandPending = false;
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, H);
        ImGui.Dummy(size);
        Fill(min, min + size, Tip.Band);
        using var font = Tip.Fonts.Push(true, P(15f));
        var middle = min.Y + size.Y / 2f;
        // Petites lettres, sauf les sigles.
        var label = band.Label.Length > 1 && char.IsUpper(band.Label[1]) ? band.Label : band.Label.ToLowerInvariant();
        TextAt(min.X + Gutter, middle, label, Tip.Graphite);
        if (band.Right.Length > 0)
            TextAt(min.X + size.X - P(17f) - ImGui.CalcTextSize(band.Right).X, middle, band.Right, band.Alert ? Tip.Amber : Tip.Graphite);
    }

    // ------------------------------------------------------------------ Lignes

    private Vector2 rowMin;
    private Vector2 rowMax;
    private float rowLeft;
    private float rowRight;
    private string rowLabel = "";
    private string? rowDetail;
    private Vector4 rowColor;
    private IDisposable? rowOff;

    /// <summary>La ligne en cours est survolée.</summary>
    protected bool RowHovered { get; private set; }

    /// <summary>Le haut et le bas de la ligne en cours, à l'écran.</summary>
    protected (float Top, float Bottom) RowSpan => (rowMin.Y, rowMax.Y);

    /// <summary>
    /// Ouvre une ligne ; ses contrôles se posent ensuite de droite à gauche. À fermer avec <see cref="End"/> seulement
    /// si elle renvoie vrai : ni en comptant, ni en rétablissant, ni quand la recherche l'écarte.
    /// </summary>
    protected bool Begin(string label, string help = "", bool on = true, bool modified = false, Action? reset = null,
                         string? detail = null, Vector4? color = null, bool selected = false)
    {
        if (pass == Pass.Count)
        {
            if (modified) counted++;
            return false;
        }
        if (pass == Pass.Reset)
        {
            if (modified && reset != null)
            {
                reset();
                Touch();
            }
            return false;
        }
        if (filter != null)
        {
            if (!Plain($"{group} {label} {detail} {help}").Contains(filter, StringComparison.Ordinal)) return false;
            // Deux réglages peuvent porter le même nom dans deux groupes : on dit duquel il s'agit.
            detail ??= group.ToLowerInvariant();
            if (bandPending) DrawBand();
        }
        anyResult = true;

        ImGui.PushID($"{drawnTab}/{group}/{label}");
        rowOff = ImRaii.Disabled(!on);
        rowMin = ImGui.GetCursorScreenPos();
        rowMax = rowMin + new Vector2(ImGui.GetContentRegionAvail().X, H);
        ImGui.Dummy(rowMax - rowMin);
        rowLeft = rowMin.X + Gutter;
        rowRight = rowMax.X - P(17f);
        rowLabel = label;
        rowDetail = detail;
        rowColor = color ?? Tip.Mist;
        RowHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) &&
                     ImGui.IsMouseHoveringRect(rowMin, rowMax, true);
        if (selected) Fill(rowMin, rowMax, Tip.Mist with { W = 0.13f });
        else if (RowHovered) Fill(rowMin, rowMax, Tip.Mist with { W = 0.07f });
        Fill(rowMin, new Vector2(rowMax.X, rowMin.Y + 1f), Tip.RuleSoft);
        if (RowHovered)
        {
            Explain(help);
            if (AffectsHud(drawnTab)) hudFrame = ImGui.GetFrameCount();
        }

        if (modified && reset != null)
        {
            ImGui.SetCursorScreenPos(rowMin);
            if (ImGui.InvisibleButton("##defaut", new Vector2(Gutter, H)))
            {
                reset();
                Touch();
            }
            var hovered = ImGui.IsItemHovered();
            var side = P(hovered ? 12f : 8f);
            var at = new Vector2(MathF.Round(rowMin.X + (Gutter - side) / 2f), MathF.Round(rowMin.Y + (H - side) / 2f));
            Fill(at, at + new Vector2(side), Tip.Mark, Tip.PillRadius);
            if (hovered) Tip.Show("Remettre par défaut");
        }
        return true;
    }

    /// <summary>Ferme la ligne : son nom prend la place laissée par les contrôles.</summary>
    protected void End()
    {
        var middle = rowMin.Y + H / 2f;
        var room = rowRight - P(8f) - rowLeft;
        var text = Fit(rowLabel, room);
        TextAt(rowLeft, middle, text, rowColor);
        if (text != rowLabel && RowHovered && ImGui.IsMouseHoveringRect(new Vector2(rowLeft, rowMin.Y), new Vector2(rowRight, rowMax.Y)))
            Tip.Show(rowLabel);
        if (!string.IsNullOrEmpty(rowDetail))
        {
            var x = rowLeft + ImGui.CalcTextSize(text).X + P(10f);
            using (Tip.Fonts.Push(false, P(16f)))
                if (rowRight - P(8f) - x > P(30f))
                    TextAt(x, middle, Fit(rowDetail, rowRight - P(8f) - x), Tip.Graphite);
        }
        rowOff?.Dispose();
        rowOff = null;
        ImGui.PopID();
        ImGui.SetCursorScreenPos(new Vector2(rowMin.X, rowMax.Y));
    }

    /// <summary>Réserve une place à droite de la ligne, centrée en hauteur, et avance vers la gauche.</summary>
    private Vector2 Place(float width, float height, float gap = 0f)
    {
        rowRight -= width;
        var at = new Vector2(MathF.Round(rowRight), MathF.Round(rowMin.Y + (H - height) / 2f));
        rowRight -= gap;
        return at;
    }

    /// <summary>Case carrée à droite de la ligne, collée au bord ou à la case précédente.</summary>
    protected bool Cell(string id, FontAwesomeIcon icon, string? tip = null, bool on = true, bool danger = false)
    {
        // La première case touche le bord de la ligne.
        if (rowRight >= rowMax.X - P(17f) - 0.5f) rowRight = rowMax.X;
        var min = Place(H, H);
        ImGui.SetCursorScreenPos(min);
        using var off = ImRaii.Disabled(!on);
        var clicked = ImGui.InvisibleButton(id, new Vector2(H, H));
        var hovered = ImGui.IsItemHovered();
        if (hovered) CellFill(min, min + new Vector2(H, H), danger ? Tip.Amber with { W = 0.18f } : Tip.RowHover);
        IconAt(icon, min + new Vector2(H, H) / 2f, hovered ? danger ? Tip.Amber : Tip.Mist : Tip.Graphite, 13f);
        if (hovered && tip != null) Tip.Show(tip);
        return clicked;
    }

    /// <summary>Colle le prochain contrôle au bord de la ligne.</summary>
    protected void ToEdge() => rowRight = rowMax.X;

    /// <summary>Laisse un vide avant le prochain contrôle.</summary>
    protected void Space(float width) => rowRight -= P(width);

    /// <summary>Rend cliquable ce qui reste de la ligne : son nom. À appeler après les contrôles.</summary>
    protected bool Body(string id)
    {
        ImGui.SetCursorScreenPos(new Vector2(rowLeft - P(8f), rowMin.Y));
        var clicked = ImGui.InvisibleButton(id, new Vector2(MathF.Max(1f, rowRight - rowLeft + P(8f)), H));
        if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return clicked;
    }

    /// <summary>Case carrée au début de la ligne, avant le nom : une poignée ou une case à cocher.</summary>
    protected (bool Clicked, bool Held, bool Hovered, Vector2 Center) LeadCell(string id, int index)
    {
        var min = new Vector2(rowMin.X + index * H, rowMin.Y);
        ImGui.SetCursorScreenPos(min);
        var clicked = ImGui.InvisibleButton(id, new Vector2(H, H));
        var held = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        rowLeft = MathF.Max(rowLeft, min.X + H + P(8f));
        if (hovered || held) CellFill(min, min + new Vector2(H, H), Tip.RowHover);
        return (clicked, held, hovered, min + new Vector2(H, H) / 2f);
    }

    /// <summary>Poignée d'ordre : renvoie -1 ou 1 quand la ligne doit passer au-dessus ou au-dessous de sa voisine.</summary>
    protected int Grip(string id, int index, bool first, bool last)
    {
        var (_, held, hovered, center) = LeadCell(id, index);
        var side = P(2f);
        for (var column = -1; column <= 1; column += 2)
            for (var line = -1; line <= 1; line++)
            {
                var at = Tip.Snap(new Vector2(center.X + column * 2f * S - side / 2f, center.Y + line * 5f * S - side / 2f));
                Fill(at, at + new Vector2(side), held || hovered ? Tip.Mist : Tip.Graphite);
            }
        if (held || hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        if (!held) return 0;
        var mouse = ImGui.GetIO().MousePos.Y;
        return mouse < rowMin.Y - H * 0.15f && !first ? -1 : mouse > rowMax.Y + H * 0.15f && !last ? 1 : 0;
    }

    /// <summary>Case à cocher au début de la ligne : pleine quand elle est cochée.</summary>
    protected bool Check(string id, int index, bool value, string tip)
    {
        var (clicked, _, hovered, center) = LeadCell(id, index);
        var half = P(6f);
        var min = new Vector2(MathF.Round(center.X) - half, MathF.Round(center.Y) - half);
        if (value) Fill(min, min + new Vector2(half * 2f), Tip.Done, Tip.CheckRadius);
        else Frame(min, min + new Vector2(half * 2f), hovered ? Tip.Mist : Tip.Graphite, Tip.CheckRadius);
        if (hovered) Tip.Show(tip);
        return clicked;
    }

    /// <summary>Chevron au début d'une ligne qui en ouvre d'autres.</summary>
    protected void Chevron(bool open) =>
        IconAt(open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, rowMin + new Vector2(H, H) / 2f, Tip.Graphite, 9f);

    /// <summary>Texte gris à droite de la ligne.</summary>
    protected void Trail(string text, Vector4? color = null)
    {
        using var font = Tip.Fonts.Push(false, P(17f));
        var w = ImGui.CalcTextSize(text).X;
        rowRight -= w;
        TextAt(rowRight, rowMin.Y + H / 2f, text, color ?? Tip.Graphite);
        rowRight -= P(8f);
    }

    // ------------------------------------------------------------------ Contrôles

    /// <summary>Interrupteur.</summary>
    protected void Toggle(string label, string help, bool value, bool initial, Action<bool> set, bool on = true)
    {
        if (!Begin(label, help, on, value != initial, () => set(initial))) return;
        if (SwitchControl("##interrupteur", value))
        {
            set(!value);
            Touch();
        }
        End();
    }

    /// <summary>Un interrupteur qui agit sans être un réglage (un aperçu, un repère) : jamais marqué comme modifié.</summary>
    protected void Toggle(string label, string help, bool value, Action<bool> set, bool on = true) => Toggle(label, help, value, value, set, on);

    protected bool SwitchControl(string id, bool value)
    {
        var min = Place(P(34f), P(17f), P(8f));
        var size = new Vector2(P(34f), P(17f));
        ImGui.SetCursorScreenPos(new Vector2(min.X, rowMin.Y));
        var clicked = ImGui.InvisibleButton(id, new Vector2(size.X, H));
        var hovered = ImGui.IsItemHovered();
        if (Tip.Soft)
        {
            Tip.SoftSwitch(ImGui.GetWindowDrawList(), min, min + size, value ? 1f : 0f, hovered);
        }
        else if (value)
        {
            Fill(min, min + size, TrackOn);
            Frame(min, min + size, Tip.Mist);
            Fill(new Vector2(min.X + size.X - size.Y, min.Y), min + size, Tip.Mist);
        }
        else
        {
            var tone = hovered ? Tip.Mist : Tip.Graphite;
            var inset = P(4f);
            Frame(min, min + size, tone);
            Fill(min + new Vector2(inset), min + new Vector2(size.Y - inset, size.Y - inset), tone);
        }
        return clicked;
    }

    // Le champ d'une valeur en cours de saisie au clavier.
    private string? editing;
    private string editText = "";
    private bool editFocus;

    /// <summary>Une valeur à droite de la ligne ; un clic permet de la taper. Renvoie la nouvelle valeur.</summary>
    private float? ValueText(string id, string text, float value, float width, bool centered)
    {
        var min = Place(width, H);
        var key = $"{ImGui.GetID(id)}";
        if (editing == key)
        {
            ImGui.SetCursorScreenPos(new Vector2(min.X, MathF.Round(rowMin.Y + (H - ImGui.GetFrameHeight()) / 2f)));
            ImGui.SetNextItemWidth(width);
            if (editFocus) ImGui.SetKeyboardFocusHere();
            var entered = ImGui.InputText(id, ref editText, 8, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
            Frame(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), FieldBorder);
            var left = ImGui.IsItemDeactivated();
            var wasFocus = editFocus;
            editFocus = false;
            if (!entered && (!left || wasFocus)) return null;
            editing = null;
            return float.TryParse(editText.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var typed) ? typed : null;
        }
        ImGui.SetCursorScreenPos(min);
        if (ImGui.InvisibleButton(id, new Vector2(width, H)))
        {
            editing = key;
            editText = value.ToString("0.##", CultureInfo.InvariantCulture);
            editFocus = true;
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.TextInput);
            Fill(new Vector2(min.X, min.Y + H - P(8f)), new Vector2(min.X + width, min.Y + H - P(8f) + 1f), FieldBorder);
        }
        var w = ImGui.CalcTextSize(text).X;
        if (centered) TextIn(new Vector2(min.X, rowMin.Y), new Vector2(min.X + width, rowMin.Y + H), text, Tip.Mist);
        else TextAt(min.X + width - w, rowMin.Y + H / 2f, text, Tip.Mist);
        return null;
    }

    /// <summary>
    /// Curseur : une barre qui se remplit, et sa valeur, qui se tape aussi au clavier. <paramref name="released"/> est
    /// appelé une fois le geste fini.
    /// </summary>
    protected void Slider(string label, string help, float value, float initial, float min, float max, float step, string unit,
                          Action<float> set, bool on = true, Action? released = null, Func<float, string>? text = null)
    {
        if (!Begin(label, help, on, MathF.Abs(value - initial) > step * 0.05f, () => set(initial))) return;
        var shown = text?.Invoke(value) ?? value.ToString("0.##") + unit;
        if (ValueText("##valeur", shown, value, MathF.Max(P(58f), ImGui.CalcTextSize(shown).X + P(4f)), false) is { } typed)
        {
            set(Math.Clamp(typed, min, max));
            Touch();
            released?.Invoke();
        }
        rowRight -= P(8f);

        var size = new Vector2(P(187f), P(17f));
        var at = Place(size.X, size.Y, P(8f));
        ImGui.SetCursorScreenPos(new Vector2(at.X, rowMin.Y));
        ImGui.InvisibleButton("##curseur", new Vector2(size.X, H));
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemActive())
        {
            var t = Math.Clamp((ImGui.GetIO().MousePos.X - at.X - 1f) / (size.X - 2f), 0f, 1f);
            var next = Math.Clamp(min + MathF.Round((max - min) * t / step) * step, min, max);
            if (MathF.Abs(next - value) > step * 0.05f)
            {
                set(next);
                value = next;
                Touch();
            }
        }
        if (ImGui.IsItemDeactivated()) released?.Invoke();
        if (hovered || ImGui.IsItemActive()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
        var share = Math.Clamp((value - min) / (max - min), 0f, 1f);
        if (Tip.Soft)
        {
            // Un trait fin, plein jusqu'à une pastille ronde.
            var line = MathF.Round(at.Y + size.Y / 2f);
            var knob = at.X + 1f + (size.X - 2f) * share;
            Fill(new Vector2(at.X, line), new Vector2(at.X + size.X, line + 1f), Tip.Rule);
            Fill(new Vector2(at.X, line - P(1f)), new Vector2(knob, line + 1f + P(1f)), Tip.Gauge, Tip.PillRadius);
            ImGui.GetWindowDrawList().AddCircleFilled(new Vector2(knob, line + 0.5f), hovered || ImGui.IsItemActive() ? P(7f) : P(5.5f), Col(Tip.Mist), 24);
        }
        else
        {
            Frame(at, at + size, hovered || ImGui.IsItemActive() ? Tip.Mist : FieldBorder);
            Fill(at + Vector2.One, at + new Vector2(1f + MathF.Max(MathF.Round((size.X - 2f) * share), P(2f)), size.Y - 1f), Tip.Gauge);
        }
        End();
    }

    /// <summary>Curseur en pourcentage pour une valeur enregistrée entre 0 et 1.</summary>
    protected void Percent(string label, string help, float value, float initial, float min, float max, Action<float> set, bool on = true) =>
        Slider(label, help, MathF.Round(value * 100f), MathF.Round(initial * 100f), min, max, 1f, " %", v => set(v / 100f), on);

    /// <summary>Un choix parmi quelques-uns, tous visibles.</summary>
    protected void Choice(string label, string help, IReadOnlyList<string> items, int value, int initial, Action<int> set, bool on = true)
    {
        if (!Begin(label, help, on, value != initial, () => set(initial))) return;
        var picked = Segments(items, i => i == value);
        if (picked >= 0 && picked != value)
        {
            set(picked);
            Touch();
        }
        End();
    }

    /// <summary>Plusieurs choix possibles sur une ligne.</summary>
    protected void Several(string label, string help, params (string Text, bool Value, bool Initial, Action<bool> Set)[] items)
    {
        var modified = items.Any(i => i.Value != i.Initial);
        if (!Begin(label, help, true, modified, () => { foreach (var i in items) i.Set(i.Initial); })) return;
        var picked = Segments(items.Select(i => i.Text).ToArray(), i => items[i].Value);
        if (picked >= 0)
        {
            items[picked].Set(!items[picked].Value);
            Touch();
        }
        End();
    }

    private int Segments(IReadOnlyList<string> items, Func<int, bool> on)
    {
        using var font = Tip.Fonts.Push(true, P(16f));
        var widths = items.Select(i => MathF.Round(ImGui.CalcTextSize(i).X + P(24f))).ToArray();
        var size = new Vector2(widths.Sum() + items.Count + 1f, P(26f));
        var min = Place(size.X, size.Y, P(8f));
        var x = min.X + 1f;
        var picked = -1;
        for (var i = 0; i < items.Count; i++)
        {
            var a = new Vector2(x, min.Y + 1f);
            var b = new Vector2(x + widths[i], min.Y + size.Y - 1f);
            ImGui.SetCursorScreenPos(a);
            if (ImGui.InvisibleButton($"##choix{i}", b - a)) picked = i;
            var active = on(i);
            if (active) SegmentFill(a, b, Tip.Mist);
            else if (ImGui.IsItemHovered()) SegmentFill(a, b, Tip.RowHover);
            TextIn(a, b, items[i], active ? Tip.Carbon : Tip.Mist);
            x = b.X + 1f;
            if (i < items.Count - 1) Fill(new Vector2(b.X, a.Y), new Vector2(b.X + 1f, b.Y), Tip.CellRule);
        }
        Frame(min, min + size, Tip.Rule);
        return picked;
    }

    // Avec des formes douces, le choix actif laisse un vide régulier dans son cadre.
    private static void SegmentFill(Vector2 min, Vector2 max, Vector4 color)
    {
        var inset = Tip.Soft ? new Vector2(P(2f)) : Vector2.Zero;
        Fill(min + inset, max - inset, color, MathF.Max(0f, Tip.ControlRadius - P(2f)));
    }

    /// <summary>Le thème et à qui il s'applique : les premières lignes de l'onglet Apparence, les mêmes partout.</summary>
    protected void ThemeRows()
    {
        if (Themes.Link is not { } link) return;
        Group("Thème");
        Choice("Thème", "Les couleurs et les formes de l'interface. Les tailles restent les mêmes.", Themes.Names, Themes.Index, 0, link.Choose);
        if (!Begin("Appliquer à", "Tous les plugins : le thème change partout. Ce plugin : il ne change qu'ici, et ce plugin ne suit plus les autres.",
                   true, link.Alone, link.Rejoin)) return;
        var alone = link.Alone ? 1 : 0;
        var picked = Segments(ThemeScopes, i => i == alone);
        if (picked >= 0 && picked != alone)
        {
            link.SetAlone(picked == 1);
            Touch();
        }
        End();
    }

    private static readonly string[] ThemeScopes = { "Tous les plugins", "Ce plugin" };

    /// <summary>Un choix dans une liste déroulante, quand il y en a trop pour les montrer tous.</summary>
    protected void Pick(string label, string help, IReadOnlyList<string> items, int value, int initial, Action<int> set, bool on = true)
    {
        if (!Begin(label, help, on, value != initial, () => set(initial))) return;
        var text = value >= 0 && value < items.Count ? items[value] : "";
        var width = MathF.Min(MathF.Round(ImGui.CalcTextSize(text).X + P(46f)), P(300f));
        var size = new Vector2(width, P(26f));
        var min = Place(size.X, size.Y, P(8f));
        ImGui.SetCursorScreenPos(min);
        var menu = "##liste" + label;
        if (ImGui.InvisibleButton("##ouvrir", size)) ImGui.OpenPopup(menu);
        var hovered = ImGui.IsItemHovered();
        if (hovered) Fill(min, min + size, Tip.RowHover, Tip.ControlRadius);
        Frame(min, min + size, hovered ? Tip.Mist : FieldBorder);
        TextAt(min.X + P(12f), min.Y + size.Y / 2f, Fit(text, size.X - P(42f)), Tip.Mist);
        IconAt(FontAwesomeIcon.ChevronDown, new Vector2(min.X + size.X - P(15f), min.Y + size.Y / 2f), Tip.Graphite, 10f);
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(P(420f), P(400f)));
        if (Tip.BeginMenu(menu))
        {
            for (var i = 0; i < items.Count; i++)
            {
                ImGui.PushID(i);
                if (Tip.MenuItem(items[i], FontAwesomeIcon.AngleRight, selected: i == value))
                {
                    set(i);
                    Touch();
                }
                ImGui.PopID();
            }
            Tip.EndMenu();
        }
        End();
    }

    /// <summary>Une couleur, avec sa palette au clic.</summary>
    protected void Color(string label, string help, Vector4 value, Vector4 initial, bool alpha, Action<Vector4> set, bool on = true)
    {
        if (!Begin(label, help, on, Vector4.Distance(value, initial) > 0.004f, () => set(initial))) return;
        Swatch("##couleur", value, alpha, set);
        End();
    }

    /// <summary>Le rectangle de couleur d'une ligne, qui ouvre la palette.</summary>
    protected void Swatch(string id, Vector4 value, bool alpha, Action<Vector4> set)
    {
        var size = new Vector2(P(51f), P(19f));
        var min = Place(size.X, size.Y, P(8f));
        ImGui.SetCursorScreenPos(min);
        if (ImGui.InvisibleButton(id, size)) ImGui.OpenPopup(id + "palette");
        Fill(min, min + size, alpha ? value : value with { W = 1f }, Tip.ControlRadius);
        Frame(min, min + size, ImGui.IsItemHovered() ? Tip.Mist : FieldBorder);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(P(10f))).Push(ImGuiStyleVar.ItemSpacing, new Vector2(P(6f)))
                                .Push(ImGuiStyleVar.PopupBorderSize, 1f);
        using var colors = ImRaii.PushColor(ImGuiCol.Border, Tip.Rule).Push(ImGuiCol.FrameBg, Tip.Mist with { W = 0.06f });
        if (!ImGui.BeginPopup(id + "palette")) return;
        var edited = value;
        ImGui.SetNextItemWidth(P(220f));
        var flags = ImGuiColorEditFlags.NoSidePreview | ImGuiColorEditFlags.NoLabel;
        flags |= alpha ? ImGuiColorEditFlags.AlphaBar : ImGuiColorEditFlags.NoAlpha;
        if (ImGui.ColorPicker4(id + "choix", ref edited, flags))
        {
            set(edited);
            Touch();
        }
        ImGui.EndPopup();
    }

    /// <summary>Nombre avec ses cases − et + : le clic répète si on le tient, et la valeur se tape au clavier.</summary>
    protected void Number(int value, int min, int max, Action<int> set)
    {
        var next = value;
        ImGui.PushButtonRepeat(true);
        if (Step("##plus", FontAwesomeIcon.Plus, value < max)) next++;
        ImGui.PopButtonRepeat();
        if (ValueText("##nombre", value.ToString(), value, H, true) is { } typed) next = (int)MathF.Round(typed);
        ImGui.PushButtonRepeat(true);
        if (Step("##moins", FontAwesomeIcon.Minus, value > min)) next--;
        ImGui.PopButtonRepeat();
        next = Math.Clamp(next, min, max);
        if (next == value) return;
        set(next);
        Touch();
    }

    private bool Step(string id, FontAwesomeIcon icon, bool on)
    {
        var min = Place(H, H);
        ImGui.SetCursorScreenPos(min);
        using var off = ImRaii.Disabled(!on);
        var clicked = ImGui.InvisibleButton(id, new Vector2(H, H));
        var hovered = ImGui.IsItemHovered();
        if (hovered) CellFill(min, min + new Vector2(H, H), Tip.RowHover);
        IconAt(icon, min + new Vector2(H, H) / 2f, hovered ? Tip.Mist : Tip.Graphite, 9f);
        return clicked;
    }

    private static float ButtonWidth(string text)
    {
        using var font = Tip.Fonts.Push(true, P(16f));
        return MathF.Round(ImGui.CalcTextSize(text).X + P(26f));
    }

    private static bool ButtonAt(string id, string text, Vector2 min, float width, bool danger = false)
    {
        min = new Vector2(MathF.Round(min.X), MathF.Round(min.Y));
        var size = new Vector2(width, P(24f));
        ImGui.SetCursorScreenPos(min);
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var tone = danger ? Tip.Amber : Tip.Mist;
        if (hovered) Fill(min, min + size, tone with { W = 0.13f }, Tip.ControlRadius);
        Frame(min, min + size, hovered ? tone : FieldBorder);
        using var font = Tip.Fonts.Push(true, P(16f));
        TextIn(min, min + size, text, tone);
        return clicked;
    }

    /// <summary>Bouton à droite de la ligne en cours.</summary>
    protected bool PushButton(string id, string text, bool on = true, bool danger = false)
    {
        var w = ButtonWidth(text);
        var at = Place(w, P(24f), P(8f));
        using var off = ImRaii.Disabled(!on);
        return ButtonAt(id, text, at, w, danger);
    }

    /// <summary>Une ligne avec un seul bouton.</summary>
    protected void Command(string label, string help, string button, Action action, bool on = true, bool danger = false, string? detail = null)
    {
        if (!Begin(label, help, on, detail: detail)) return;
        if (PushButton("##action", button, danger: danger)) action();
        End();
    }

    /// <summary>Une ligne qui informe seulement.</summary>
    protected void Info(string label, string right, string help = "", Vector4? color = null)
    {
        if (!Begin(label, help)) return;
        Trail(right, color);
        End();
    }

    /// <summary>Un texte gris sur plusieurs lignes, sous une bande.</summary>
    protected void Note(string text, bool alert = false)
    {
        if (pass != Pass.Draw || filter != null) return;
        using var font = Tip.Fonts.Push(false, P(16f));
        var min = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var room = width - Gutter - P(17f);
        var size = ImGui.CalcTextSize(text, false, room);
        var height = MathF.Max(H, MathF.Round(size.Y + P(16f)));
        ImGui.Dummy(new Vector2(width, height));
        var after = ImGui.GetCursorScreenPos();
        Fill(min, new Vector2(min.X + width, min.Y + 1f), Tip.RuleSoft);
        ImGui.SetCursorScreenPos(new Vector2(min.X + Gutter, MathF.Round(min.Y + (height - size.Y) / 2f)));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + room);
        ImGui.TextColored(alert ? Tip.Amber : Tip.Graphite, text);
        ImGui.PopTextWrapPos();
        ImGui.SetCursorScreenPos(after);
    }

    /// <summary>Réserve un rectangle pour un dessin propre au plugin. Renvoie faux quand rien ne se dessine.</summary>
    protected bool Block(float height, out Vector2 min, out float width)
    {
        min = default;
        width = 0f;
        if (!Drawing) return false;
        min = ImGui.GetCursorScreenPos();
        width = ImGui.GetContentRegionAvail().X;
        ImGui.Dummy(new Vector2(width, height));
        return true;
    }

    private readonly Dictionary<string, string> drafts = new();
    private string? openEntry;

    /// <summary>
    /// Ligne « + » qui devient un champ au clic. Renvoie le texte validé avec Entrée, ou null. Le champ reste ouvert
    /// pour enchaîner ; Échap ou un clic ailleurs le referme.
    /// </summary>
    protected string? Entry(string id, string label, string hint, int length)
    {
        if (!Drawing) return null;
        if (!Begin(label, hint, color: Tip.Graphite)) return null;
        string? result = null;
        var center = rowMin + new Vector2(H, H) / 2f;
        IconAt(FontAwesomeIcon.Plus, center, Tip.Graphite, 9f);
        if (openEntry == id)
        {
            var draft = drafts.GetValueOrDefault(id, "");
            ImGui.SetCursorScreenPos(new Vector2(rowLeft - P(6f), MathF.Round(rowMin.Y + (H - ImGui.GetFrameHeight()) / 2f)));
            ImGui.SetNextItemWidth(rowRight - rowLeft);
            var fresh = focusField;
            if (focusField)
            {
                ImGui.SetKeyboardFocusHere();
                focusField = false;
            }
            var entered = ImGui.InputTextWithHint("##saisie", hint, ref draft, length, ImGuiInputTextFlags.EnterReturnsTrue);
            drafts[id] = draft;
            if (entered)
            {
                if (draft.Trim().Length > 0)
                {
                    result = draft.Trim();
                    drafts[id] = "";
                }
                focusField = true;
            }
            else if (!fresh && ImGui.IsItemDeactivated())
            {
                openEntry = null;
            }
            rowLabel = "";
        }
        else
        {
            ImGui.SetCursorScreenPos(rowMin);
            if (ImGui.InvisibleButton("##ajouter", rowMax - rowMin))
            {
                openEntry = id;
                focusField = true;
            }
        }
        End();
        return result;
    }

    /// <summary>Un champ de texte à droite de la ligne en cours. Renvoie vrai quand le texte change.</summary>
    protected bool Field(string id, ref string text, int length, float width, bool focus = false)
    {
        var w = P(width);
        var at = Place(w, ImGui.GetFrameHeight(), P(8f));
        ImGui.SetCursorScreenPos(at);
        ImGui.SetNextItemWidth(w);
        if (focus) ImGui.SetKeyboardFocusHere();
        var changed = ImGui.InputText(id, ref text, length);
        Frame(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.IsItemActive() ? Tip.Mist : FieldBorder);
        return changed;
    }

    // Recherche sans majuscules ni accents.
    private static string Plain(string text)
    {
        var plain = text.Normalize(System.Text.NormalizationForm.FormD);
        return new string(plain.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
    }
}
