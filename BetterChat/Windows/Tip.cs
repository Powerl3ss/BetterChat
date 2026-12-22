using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace BetterChat.Windows;

/// <summary>
/// Infobulles et menus communs à tous les plugins, dans le style « catalogue industriel » : fond carbone, angles droits,
/// filets d'un pixel, texte Inter normal (fin pour le secondaire), une seule couleur (l'ambre) réservée à ce qui demande une action. Infobulles et
/// menus ont la même anatomie : un titre, un filet, puis des lignes séparées par des filets plus légers, chacune avec
/// une icône grise, un trait « | » et le texte. Dans un menu, la ligne survolée s'éclaire à peine : le plein clair est réservé à ce qui est actif.
/// Toutes les mesures suivent la taille du texte affiché.
/// </summary>
public static class Tip
{
    // ------------------------------------------------------------------ Palette

    // Tout vient du thème choisi (voir Theme). Aucune de ces valeurs ne doit être recopiée dans un champ : elle
    // garderait l'ancien thème.

    /// <summary>Fond des infobulles, des menus et du HUD ; texte posé sur du clair ou sur une couleur.</summary>
    public static Vector4 Carbon => Themes.Current.Carbon;

    /// <summary>Texte principal, et fond des éléments actifs (inversés).</summary>
    public static Vector4 Mist => Themes.Current.Mist;

    /// <summary>Texte secondaire, icônes au repos.</summary>
    public static Vector4 Graphite => Themes.Current.Graphite;

    /// <summary>Ce qui attend une action, ou ce qui est risqué.</summary>
    public static Vector4 Amber => Themes.Current.Amber;

    /// <summary>Notifications, mentions et valeurs mises en avant.</summary>
    public static Vector4 Notice => Themes.Current.Notice;

    /// <summary>Réglages modifiés, carré des logos, contour du HUD réglé.</summary>
    public static Vector4 Mark => Themes.Current.Mark;

    /// <summary>Ce qui est coché ou allumé.</summary>
    public static Vector4 Done => Themes.Current.Done;

    /// <summary>Remplissage des curseurs et des barres de progression.</summary>
    public static Vector4 Gauge => Themes.Current.Gauge;

    /// <summary>Bouton des nouveaux messages.</summary>
    public static Vector4 News => Themes.Current.News;

    /// <summary>Filet du cadre et sous les titres.</summary>
    public static Vector4 Rule => Mist with { W = 0.18f };

    /// <summary>Filet entre deux lignes.</summary>
    public static Vector4 RuleSoft => Mist with { W = 0.08f };

    /// <summary>Filet entre deux cases d'un en-tête : invisible quand les cases sont des boutons arrondis.</summary>
    public static Vector4 CellRule => Soft ? Vector4.Zero : Rule;

    /// <summary>Voile de la ligne survolée, dans les listes et les menus.</summary>
    public static Vector4 RowHover => Mist with { W = Themes.Current.HoverAlpha };

    /// <summary>Fond d'une bande de titre.</summary>
    public static Vector4 Band => Mist with { W = Themes.Current.BandAlpha };

    /// <summary>Fond d'une ligne ou d'une grande case active, et ce qui est écrit dessus.</summary>
    public static Vector4 RowActive => Soft ? RowHover : Mist;
    public static Vector4 RowInk => Soft ? Mist : Carbon;

    /// <summary>Barres de défilement et poignées, comme dans le thème : au repos, survolées, tenues.</summary>
    public static Vector4 Thumb => Rule;
    public static Vector4 ThumbHover => Themes.Current.ThumbHover;
    public static Vector4 ThumbActive => Graphite;

    /// <summary>Bordure d'un champ ou d'un contrôle.</summary>
    public static Vector4 Field => Themes.Current.Field;

    /// <summary>Piste d'un interrupteur allumé.</summary>
    public static Vector4 Track => ThumbHover;

    /// <summary>Contour du texte et voiles posés sur le décor.</summary>
    public static readonly Vector4 Shadow = new(0f, 0f, 0f, 1f);

    /// <summary>Le décor du jeu, dans les aperçus des réglages.</summary>
    public static readonly Vector4 Scene = new(0.24f, 0.24f, 0.26f, 1f);

    // Noms gardés pour le code des plugins.
    public static Vector4 Dim => Graphite;
    public static Vector4 Good => Graphite;
    public static Vector4 Background => Carbon with { W = 0.97f };
    public static Vector4 Border => Rule;

    // ------------------------------------------------------------------ Formes

    /// <summary>Le thème a des formes douces : voir Theme.Soft.</summary>
    internal static bool Soft => Themes.Current.Soft;

    /// <summary>Arrondi des fenêtres, des infobulles et des menus.</summary>
    internal static float WindowRadius => Soft ? 16f * S : 0f;

    /// <summary>Arrondi des boutons, des champs et des cases actives.</summary>
    internal static float ControlRadius => Soft ? 6f * S : 0f;

    /// <summary>Arrondi des petites cases à cocher.</summary>
    internal static float CheckRadius => Soft ? 3f * S : 0f;

    /// <summary>Étiquettes, notifications et interrupteurs : ImGui limite l'arrondi à la moitié de la hauteur.</summary>
    internal static float PillRadius => Soft ? 999f : 0f;

    /// <summary>
    /// Les coins d'un rectangle qui touchent ceux de la fenêtre en cours. ImGui n'arrondit que le fond de la fenêtre : ce
    /// qui est dessiné dans un coin doit s'arrondir lui-même pour ne pas en sortir.
    /// </summary>
    internal static ImDrawFlags Corners(Vector2 min, Vector2 max)
    {
        var low = ImGui.GetWindowPos();
        var high = low + ImGui.GetWindowSize();
        const float near = 2.5f;
        var left = min.X - low.X < near;
        var right = high.X - max.X < near;
        var top = min.Y - low.Y < near;
        var bottom = high.Y - max.Y < near;
        var flags = ImDrawFlags.None;
        if (left && top) flags |= ImDrawFlags.RoundCornersTopLeft;
        if (right && top) flags |= ImDrawFlags.RoundCornersTopRight;
        if (left && bottom) flags |= ImDrawFlags.RoundCornersBottomLeft;
        if (right && bottom) flags |= ImDrawFlags.RoundCornersBottomRight;
        return flags == ImDrawFlags.None ? ImDrawFlags.RoundCornersNone : flags;
    }

    /// <summary>Remplit une ligne ou une case qui va jusqu'au bord de la fenêtre, sans sortir de ses coins arrondis.</summary>
    internal static void Fill(ImDrawListPtr drawList, Vector2 min, Vector2 max, Vector4 color)
    {
        if (Soft) drawList.AddRectFilled(min, max, ImGui.GetColorU32(color), WindowRadius - 1f, Corners(min, max));
        else drawList.AddRectFilled(min, max, ImGui.GetColorU32(color));
    }

    /// <summary>
    /// Fond d'une case active ou survolée. À angles droits, il remplit la case ; avec des formes douces, c'est un bouton
    /// arrondi posé au milieu, avec la même marge de chaque côté. La case, elle, garde sa taille.
    /// </summary>
    internal static void Cell(ImDrawListPtr drawList, Vector2 min, Vector2 max, Vector4 color)
    {
        if (!Soft)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(color));
            return;
        }
        var inset = new Vector2(MathF.Max(1f, MathF.Round((max.Y - min.Y) * 0.12f)));
        drawList.AddRectFilled(min + inset, max - inset, ImGui.GetColorU32(color), ControlRadius);
    }

    /// <summary>Interrupteur en pilule, pour les formes douces. <paramref name="on"/> va de 0 (éteint) à 1 (allumé).</summary>
    internal static void SoftSwitch(ImDrawListPtr drawList, Vector2 min, Vector2 max, float on, bool hovered)
    {
        var height = max.Y - min.Y;
        var idle = hovered ? Mist : Graphite;
        if (on > 0.001f) drawList.AddRectFilled(min, max, ImGui.GetColorU32(Done with { W = on }), height / 2f);
        if (on < 0.999f) drawList.AddRect(min, max, ImGui.GetColorU32(idle with { W = 1f - on }), height / 2f, ImDrawFlags.None, 1f);
        var radius = height / 2f - MathF.Max(2f, MathF.Round(height * 0.2f));
        var x = min.X + height / 2f + (max.X - min.X - height) * on;
        drawList.AddCircleFilled(new Vector2(x, (min.Y + max.Y) / 2f), radius, ImGui.GetColorU32(Vector4.Lerp(idle, Carbon, on)), 24);
    }

    // ------------------------------------------------------------------ Mesures

    private static float S => ImGuiHelpers.GlobalScale;

    /// <summary>
    /// Une mesure pensée pour un texte de 13 px, à l'échelle du texte affiché, arrondie au pixel : infobulles et menus
    /// grandissent avec la police au lieu de garder des marges fixes.
    /// </summary>
    public static float U(float value) => MathF.Max(1f, MathF.Round(value * ImGui.GetFontSize() / 13f));

    /// <summary>
    /// Une mesure pensée pour un texte de 16 px, à l'échelle du texte affiché, sans arrondi : elle vaut exactement
    /// <paramref name="value"/> à la taille par défaut.
    /// </summary>
    public static float R(float value) => value * ImGui.GetFontSize() / 16f;

    /// <summary>
    /// Taille des icônes d'en-tête et de barre d'outils : 90 % de leur taille d'origine, et elles suivent la taille du
    /// texte. À lire avec la police du texte active.
    /// </summary>
    public static float HeaderIconPx
    {
        get
        {
            var text = ImGui.GetFontSize();
            using (ImRaii.PushFont(UiBuilder.IconFont))
                return MathF.Round(ImGui.GetFontSize() * 0.9f * text / (16f * S));
        }
    }

    public static Vector2 Padding => new(U(12f), U(7f));
    public static Vector2 Spacing => new(U(8f), U(6f));

    // ------------------------------------------------------------------ Police

    /// <summary>
    /// Inter, embarquée dans le plugin : normale (400) pour le texte et les titres, fine (300) pour le secondaire. Les caractères absents
    /// (japonais, symboles du jeu) viennent de la police du jeu, fusionnée derrière.
    /// </summary>
    public static class Fonts
    {
        private static IFontAtlas? atlas;
        private enum Face { Light, Regular, Serif }

        private static readonly Dictionary<(Face Face, int Px), IFontHandle> Handles = new();
        private static byte[]? light;
        private static byte[]? regular;
        private static byte[]? serif;

        private static readonly ushort[] Ranges =
        {
            0x0020, 0x017F, 0x2010, 0x2027, 0x2030, 0x203A, 0x20AC, 0x20AC, 0x2122, 0x2122,
            0x2190, 0x2193, 0x2212, 0x2212, 0,
        };

        private static readonly ushort[] GameRanges =
        {
            0x3000, 0x30FF, 0x31F0, 0x31FF, 0x4E00, 0x9FFF, 0xE000, 0xF8FF, 0xFF00, 0xFFEF, 0,
        };

        public static void Init(IFontAtlas fontAtlas)
        {
            atlas = fontAtlas;
            light = Load("Inter-Light.ttf");
            regular = Load("Inter-Regular.ttf");
            serif = Load("PTSerif-Regular.ttf");
        }

        private static byte[]? Load(string name)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null) return null;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        /// <summary>La police à cette taille, ou null le temps que Dalamud la prépare.</summary>
        public static IFontHandle? Get(bool isRegular, float px) => Get(isRegular ? Face.Regular : Face.Light, px);

        private static IFontHandle? Get(Face face, float px)
        {
            if (atlas == null) return null;
            var size = (int)MathF.Round(Math.Clamp(px, 8f, 64f));
            if (!Handles.TryGetValue((face, size), out var handle))
            {
                var data = face switch { Face.Serif => serif, Face.Regular => regular, _ => light };
                handle = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                {
                    if (data == null)
                    {
                        tk.Font = tk.AddDalamudDefaultFont(size);
                        return;
                    }
                    var font = tk.AddFontFromMemory(data, new SafeFontConfig
                    {
                        SizePx = size,
                        GlyphRanges = Ranges,
                        PixelSnapH = true,
                        OversampleH = 2,
                        OversampleV = 1,
                    }, face switch { Face.Serif => "PT Serif", Face.Regular => "Inter Regular", _ => "Inter Light" });
                    // Seulement ce qu'Inter n'a pas : japonais, pleine chasse et symboles du jeu.
                    tk.AddGameGlyphs(new GameFontStyle(GameFontFamily.Axis, size), GameRanges, font);
                    tk.Font = font;
                }));
                Handles[(face, size)] = handle;
            }
            return handle.Available ? handle : null;
        }

        /// <summary>La police des titres du thème : Inter normale, ou PT Serif.</summary>
        internal static IDisposable? PushTitle(float px) =>
            Themes.Current.SerifTitles ? Get(Face.Serif, px * SerifScale)?.Push() : Get(Face.Regular, px)?.Push();

        // À la même taille, PT Serif paraît plus petite qu'Inter : ses majuscules reprennent la même hauteur.
        private const float SerifScale = 1.14f;

        /// <summary>Pousse la police, ou ne fait rien si elle n'est pas encore prête.</summary>
        public static IDisposable? Push(bool isRegular, float px) => Get(isRegular, px)?.Push();

        public static void Dispose()
        {
            foreach (var handle in Handles.Values) handle.Dispose();
            Handles.Clear();
            atlas = null;
        }
    }

    // ------------------------------------------------------------------ Ouverture

    // Lignes déjà posées dans l'infobulle ouverte : un filet léger sépare chaque ligne de la précédente.
    private static int rows;

    /// <summary>Ouvre une infobulle ; tout ce qui est dessiné jusqu'au Dispose s'y affiche.</summary>
    public static IDisposable Begin() => Begin(1f);

    private static IDisposable Begin(float alpha)
    {
        var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Padding)
                          .Push(ImGuiStyleVar.WindowRounding, WindowRadius)
                          .Push(ImGuiStyleVar.WindowBorderSize, 1f)
                          .Push(ImGuiStyleVar.ItemSpacing, Spacing)
                          .Push(ImGuiStyleVar.Alpha, alpha);
        var colors = ImRaii.PushColor(ImGuiCol.PopupBg, Background)
                           .Push(ImGuiCol.Border, Rule)
                           .Push(ImGuiCol.Separator, RuleSoft)
                           .Push(ImGuiCol.Text, Mist);
        // Inter normale, à la taille du texte qui accompagne l'infobulle.
        var font = Fonts.Push(true, ImGui.GetFontSize());
        ImGui.BeginTooltip();
        ImGui.SetWindowFontScale(1f);
        rows = 0;
        return new Scope(style, colors, font);
    }

    // Infobulle ancrée : sa taille mesurée, l'élément sur lequel elle est posée,
    // et l'image où elle est apparue (elle reste invisible le temps d'être mesurée).
    private static Vector2 lastAnchoredSize;
    private static Vector2 lastAnchor = new(float.NaN);
    private static int lastAnchoredFrame = -10;
    private static int anchoredSinceFrame;

    /// <summary>
    /// Infobulle centrée sur un élément au lieu de suivre la souris : juste en dessous de lui, ou au-dessus s'il n'y a
    /// pas la place, sans sortir de l'écran. Elle reste invisible deux images, le temps que sa taille soit connue.
    /// </summary>
    public static IDisposable BeginAnchored(Vector2 itemMin, Vector2 itemMax)
    {
        var frame = ImGui.GetFrameCount();
        var moved = float.IsNaN(lastAnchor.X) || Vector2.Distance(itemMin, lastAnchor) > 2f * S;
        if (moved || frame - lastAnchoredFrame > 1)
            anchoredSinceFrame = frame;
        lastAnchor = itemMin;
        lastAnchoredFrame = frame;
        var measuring = frame - anchoredSinceFrame < 2;

        var viewport = ImGui.GetMainViewport();
        var screenMin = viewport.WorkPos;
        var screenMax = viewport.WorkPos + viewport.WorkSize;
        var gap = U(6f);
        var size = lastAnchoredSize;

        var x = (itemMin.X + itemMax.X) / 2f;
        var pivotX = 0.5f;
        if (x + size.X / 2f > screenMax.X)
        {
            x = screenMax.X;
            pivotX = 1f;
        }
        else if (x - size.X / 2f < screenMin.X)
        {
            x = screenMin.X;
            pivotX = 0f;
        }

        var y = itemMax.Y + gap;
        var pivotY = 0f;
        if (y + size.Y > screenMax.Y)
        {
            y = itemMin.Y - gap;
            pivotY = 1f;
        }

        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always, new Vector2(pivotX, pivotY));
        var scope = Begin(measuring ? 0f : 1f);
        lastAnchoredSize = ImGui.GetWindowSize();
        return scope;
    }

    /// <summary>Même apparence pour une fenêtre surgissante : à pousser avant ImGui.BeginPopup, à retirer après EndPopup.</summary>
    public static IDisposable PushPopupStyle()
    {
        var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero)
                          .Push(ImGuiStyleVar.PopupRounding, WindowRadius)
                          .Push(ImGuiStyleVar.PopupBorderSize, 1f)
                          .Push(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        var colors = ImRaii.PushColor(ImGuiCol.PopupBg, Background)
                           .Push(ImGuiCol.Border, Rule)
                           .Push(ImGuiCol.Separator, Rule)
                           .Push(ImGuiCol.Text, Mist);
        return new PopupScope(style, colors, Fonts.Push(true, ImGui.GetFontSize()));
    }

    private sealed class PopupScope(IDisposable style, IDisposable colors, IDisposable? font) : IDisposable
    {
        public void Dispose()
        {
            font?.Dispose();
            colors.Dispose();
            style.Dispose();
        }
    }

    private sealed class Scope(IDisposable style, IDisposable colors, IDisposable? font) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            ImGui.EndTooltip();
            font?.Dispose();
            colors.Dispose();
            style.Dispose();
        }
    }

    /// <summary>
    /// Remplace ImGui.SetTooltip. S'il y a plusieurs lignes, la première sert de titre et les autres de lignes. Les
    /// aides de clic ou de raccourci (« Clic : … », « Ctrl + clic : … ») ne sont plus affichées.
    /// </summary>
    public static void Show(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var content = new List<string>();
        foreach (var raw in text.Replace("\r", string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length > 0 && !IsHint(line))
                content.Add(line);
        }
        if (content.Count == 0)
            return;

        using (Begin())
        {
            if (content.Count == 1)
            {
                ImGui.TextUnformatted(content[0]);
                return;
            }
            Title(content[0]);
            for (var i = 1; i < content.Count; i++)
            {
                RowRule();
                ImGui.TextUnformatted(content[i]);
            }
        }
    }

    private static bool IsHint(string line)
    {
        return line.StartsWith("Clic", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Ctrl", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Double-clic", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Maj +", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Tab ", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Tab :", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ Éléments

    /// <summary>Titre : Inter normale, puis un filet sur toute la largeur.</summary>
    public static void Title(string text)
    {
        TitleText(text);
        RuleLine(Rule);
        rows = 0;
    }

    /// <summary>Titre suivi d'une étiquette d'état sur la même ligne.</summary>
    public static void Title(string text, string pill, Vector4 pillColor)
    {
        TitleText(text);
        ImGui.SameLine(0, U(10f));
        Pill(pill, pillColor);
        RuleLine(Rule);
        rows = 0;
    }

    // Le titre occupe une ligne de la taille du texte, quelle que soit sa police : l'infobulle ne grandit pas.
    private static void TitleText(string text)
    {
        if (!Themes.Current.SerifTitles)
        {
            using (Fonts.Push(true, ImGui.GetFontSize()))
                ImGui.TextUnformatted(text);
            return;
        }
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var middle = CapMiddle();
        float width;
        using (Fonts.PushTitle(ImGui.GetFontSize()))
        {
            width = ImGui.CalcTextSize(text).X;
            ImGui.GetWindowDrawList().AddText(new Vector2(pos.X, MathF.Round(pos.Y + middle - CapMiddle())), ImGui.GetColorU32(Mist), text);
        }
        ImGui.Dummy(new Vector2(width, lineH));
    }

    /// <summary>Texte secondaire, en gris, sur sa propre ligne.</summary>
    public static void Note(string text)
    {
        RowRule();
        using (Fonts.Push(false, ImGui.GetFontSize()))
            ImGui.TextColored(Graphite, text);
    }

    /// <summary>Ligne : icône grise (ou ambre si elle demande une action), trait « | », texte, puis un détail gris.</summary>
    public static void Line(FontAwesomeIcon icon, Vector4 iconColor, string text, string? detail = null, Vector4? color = null)
    {
        RowRule();
        var lineH = ImGui.GetTextLineHeight();
        var start = ImGui.GetCursorScreenPos();
        var glyph = icon.ToIconString();

        // Colonne fixe : chaque icône se centre sur l'axe de la colonne, et en hauteur sur le milieu des majuscules.
        var textMiddle = start.Y + CapMiddle();
        ImGui.Dummy(new Vector2(MarkColumn, lineH));
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var drawSize = IconPx(lineH);
            var (inkMin, inkMax) = GlyphInk(glyph[0], drawSize);
            var pos = new Vector2(MathF.Round(start.X + MarkAxis - (inkMin.X + inkMax.X) / 2f),
                                  MathF.Round(textMiddle - (inkMin.Y + inkMax.Y) / 2f));
            ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), drawSize, pos, ImGui.GetColorU32(Calm(iconColor)), glyph);
        }

        Bar(textMiddle);
        ImGui.TextColored(color is { } c ? Calm(c, text: true) : Mist, text);

        if (!string.IsNullOrEmpty(detail))
        {
            ImGui.SameLine(0, U(6f));
            using (Fonts.Push(false, ImGui.GetFontSize()))
                ImGui.TextColored(Graphite, detail);
        }
    }

    /// <summary>Ligne avec un petit carré de couleur à la place de l'icône, puis un détail gris.</summary>
    public static void DotLine(Vector4 color, string text, string? detail = null)
    {
        RowRule();
        var lineH = ImGui.GetTextLineHeight();
        var start = ImGui.GetCursorScreenPos();
        var half = MathF.Max(2f, U(3f));
        var middle = start.Y + CapMiddle();

        ImGui.Dummy(new Vector2(MarkColumn, lineH));
        var c = new Vector2(MathF.Round(start.X + MarkAxis), MathF.Round(middle));
        ImGui.GetWindowDrawList().AddRectFilled(c - new Vector2(half), c + new Vector2(half), ImGui.GetColorU32(color), PillRadius);

        Bar(middle);
        ImGui.TextColored(color, text);

        if (!string.IsNullOrEmpty(detail))
        {
            ImGui.SameLine(0, U(6f));
            using (Fonts.Push(false, ImGui.GetFontSize()))
                ImGui.TextColored(Graphite, detail);
        }
    }

    /// <summary>
    /// Les couleurs que les plugins donnaient aux icônes (vert, bleu…) deviennent du gris ; l'ambre (et le rouge, qui
    /// devient ambre) reste : c'est la seule couleur du style. Un texte coloré garde le blanc s'il n'est pas une alerte.
    /// </summary>
    private static Vector4 Calm(Vector4 color, bool text = false)
    {
        var warm = color.X > 0.85f && color.Z < 0.6f && color.X - color.Z > 0.35f;
        if (warm) return Amber with { W = color.W };
        if (text) return color.X + color.Y + color.Z < 2.2f ? Graphite : Mist;
        return Graphite;
    }

    // Filet léger entre deux lignes d'une infobulle (pas avant la première).
    private static void RowRule()
    {
        if (rows++ > 0)
            RuleLine(RuleSoft);
    }

    /// <summary>Un filet horizontal d'un pixel sur toute la largeur de la fenêtre, avec l'espacement normal autour.</summary>
    private static void RuleLine(Vector4 color)
    {
        using (ImRaii.PushColor(ImGuiCol.Separator, color))
            ImGui.Separator();
    }

    /// <summary>Trait vertical « | » entre la colonne des icônes et le texte, avec le même écart de chaque côté.</summary>
    private static void Bar(float middle)
    {
        var gap = U(7f);
        ImGui.SameLine(0, gap);
        DrawBar(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos().X, middle, float.MaxValue);
        ImGui.Dummy(new Vector2(1f, ImGui.GetTextLineHeight()));
        ImGui.SameLine(0, gap);
    }

    /// <summary>
    /// Le trait « | » lui-même, à l'abscisse <paramref name="x"/>, centré sur <paramref name="middle"/> : un peu plus
    /// haut que les majuscules, et jamais plus long que l'écart entre deux lignes (<paramref name="pitch"/>) moins un
    /// petit vide.
    /// </summary>
    internal static void DrawBar(ImDrawListPtr drawList, float x, float middle, float pitch)
    {
        var (min, max) = GlyphInk('E', ImGui.GetFontSize());
        var cap = max.Y > min.Y ? max.Y - min.Y : ImGui.GetTextLineHeight() * 0.6f;
        var half = MathF.Min(MathF.Round(cap * 0.65f), MathF.Floor((pitch - BarBreak) / 2f));
        var px = MathF.Round(x) + 0.5f;
        var y = MathF.Round(middle);
        drawList.AddLine(new Vector2(px, y - half), new Vector2(px, y + half), ImGui.GetColorU32(Mist with { W = 0.22f }), 1f);
    }

    private static float BarBreak => MathF.Max(3f, MathF.Round(3f * S));

    // Taille des icônes des lignes : un peu moins que la hauteur des majuscules allongée, comme le texte fin.
    private static float IconPx(float lineH)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var native = ImGui.GetFontSize();
            return MathF.Round(native * Math.Min(1f, lineH * 0.78f / Math.Max(native, 1f)));
        }
    }

    // La colonne des icônes, et son axe vertical commun.
    private static float MarkColumn => MathF.Round(ImGui.GetTextLineHeight() * 0.8f);
    private static float MarkAxis => MathF.Round(ImGui.GetTextLineHeight() * 0.4f);

    /// <summary>Le dessin réel d'un caractère de la police active, écrit à la taille <paramref name="drawSize"/>.</summary>
    internal static unsafe (Vector2 Min, Vector2 Max) GlyphInk(char c, float drawSize)
    {
        var font = ImGui.GetFont();
        var found = font.FindGlyph(c);
        if (found == null || font.FontSize <= 0f)
            return (Vector2.Zero, ImGui.CalcTextSize(c.ToString()) * drawSize / MathF.Max(ImGui.GetFontSize(), 1f));

        var k = drawSize / font.FontSize;
        return (new Vector2(found->X0, found->Y0) * k, new Vector2(found->X1, found->Y1) * k);
    }

    /// <summary>
    /// Pixel entier le plus proche. Un demi-pixel va toujours du même côté (en haut, à gauche) : avec l'arrondi habituel,
    /// il changeait de côté selon la place de la fenêtre à l'écran.
    /// </summary>
    internal static float Snap(float value) => MathF.Ceiling(value - 0.501f);

    internal static Vector2 Snap(Vector2 value) => new(Snap(value.X), Snap(value.Y));

    /// <summary>Bords réels du dessin d'un texte par rapport à sa position d'écriture, sans les vides aux extrémités.</summary>
    internal static unsafe (float Left, float Right) TextInk(string text)
    {
        var width = ImGui.CalcTextSize(text).X;
        var font = ImGui.GetFont();
        if (text.Length == 0 || font.FontSize <= 0f)
            return (0f, width);

        var scale = ImGui.GetFontSize() / font.FontSize;
        var first = font.FindGlyph(text[0]);
        var last = font.FindGlyph(text[^1]);
        var left = first != null ? first->X0 * scale : 0f;
        var rightGap = last != null ? (last->AdvanceX - last->X1) * scale : 0f;
        return (left, width - rightGap);
    }

    /// <summary>
    /// Où écrire un texte pour que son dessin soit au centre d'une case : ses lettres en largeur, ses majuscules en
    /// hauteur. Tout texte placé dans une case passe par ici.
    /// </summary>
    internal static Vector2 CenterText(Vector2 min, Vector2 max, string text)
    {
        var (left, right) = TextInk(text);
        return Snap(new Vector2((min.X + max.X - left - right) / 2f, (min.Y + max.Y) / 2f - CapMiddle()));
    }

    /// <summary>Milieu des majuscules de la police active, depuis le haut de la ligne : le centre visuel du texte.</summary>
    internal static float CapMiddle()
    {
        var (min, max) = GlyphInk('E', ImGui.GetFontSize());
        return max.Y > min.Y ? (min.Y + max.Y) / 2f : ImGui.GetTextLineHeight() / 2f;
    }

    /// <summary>Petite étiquette à angles droits, cerclée d'un filet ; une alerte est pleine, en ambre, texte sombre.</summary>
    public static void Pill(string text, Vector4 color)
    {
        var pad = new Vector2(U(6f), U(1f));
        var size = ImGui.CalcTextSize(text) + pad * 2f;
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var dl = ImGui.GetWindowDrawList();
        ImGui.Dummy(new Vector2(size.X, lineH));
        var min = new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y + (lineH - size.Y) / 2f));
        var tint = Calm(color, text: true);
        var alert = tint.X == Amber.X && tint.Z == Amber.Z;
        if (alert)
            dl.AddRectFilled(min, min + size, ImGui.GetColorU32(tint), PillRadius);
        else
            dl.AddRect(min, min + size, ImGui.GetColorU32(tint with { W = 0.6f }), PillRadius, ImDrawFlags.None, 1f);
        dl.AddText(CenterText(min, min + size, text), ImGui.GetColorU32(alert ? Carbon : tint), text);
    }

    /// <summary>Une case par étape (3 pour le Mini Cactpot), ou une barre au-delà de 12.</summary>
    public static void Pips(int count, int target)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var h = U(6f);

        if (target <= 12)
        {
            var w = U(target <= 4 ? 24f : 12f);
            var gap = U(3f);
            for (var i = 0; i < target; i++)
            {
                var min = pos + new Vector2(i * (w + gap), 0);
                if (i < count)
                    dl.AddRectFilled(min, min + new Vector2(w, h), ImGui.GetColorU32(Done), PillRadius);
                else
                    dl.AddRect(min, min + new Vector2(w, h), ImGui.GetColorU32(Rule), PillRadius, ImDrawFlags.None, 1f);
            }
            ImGui.Dummy(new Vector2(target * (w + gap) - gap, h));
        }
        else
        {
            Bar((float)count / Math.Max(target, 1), U(170f));
        }
    }

    /// <summary>Petite barre de progression à angles droits.</summary>
    public static void Bar(float fraction, float width, Vector4? color = null)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var h = U(6f);
        dl.AddRect(pos, pos + new Vector2(width, h), ImGui.GetColorU32(Rule), PillRadius, ImDrawFlags.None, 1f);
        var fill = width * Math.Clamp(fraction, 0f, 1f);
        if (fill > 0)
        {
            // Au tout début, le remplissage est plus étroit que l'arrondi : il est coupé dans la forme de la barre.
            fill = MathF.Max(fill, 1f);
            var narrow = PillRadius > 0f && fill < h;
            if (narrow) dl.PushClipRect(pos, pos + new Vector2(MathF.Ceiling(fill), h), true);
            dl.AddRectFilled(pos, pos + new Vector2(narrow ? h : fill, h), ImGui.GetColorU32(color is { } c ? Calm(c, text: true) : Gauge), PillRadius);
            if (narrow) dl.PopClipRect();
        }
        ImGui.Dummy(new Vector2(width, h));
    }

    // ------------------------------------------------------------------ Menus (clic droit)

    // Largeur des lignes du menu ouvert : la plus grande mesurée à l'image précédente.
    private static readonly Dictionary<string, float> MenuWidths = new();
    private static string? menuId;
    private static float menuNeeded;
    private static IDisposable? menuStyle;

    // Une ligne vient d'être posée : la suivante commence par un filet léger.
    private static bool menuRowAbove;

    /// <summary>Ouvre un menu (clic droit). À fermer avec EndMenu seulement s'il renvoie vrai.</summary>
    public static bool BeginMenu(string id)
    {
        var style = PushPopupStyle();
        if (!ImGui.BeginPopup(id))
        {
            style.Dispose();
            return false;
        }

        menuStyle = style;
        menuId = id;
        menuNeeded = 0f;
        menuRowAbove = false;
        return true;
    }

    public static void EndMenu()
    {
        if (menuId != null)
            MenuWidths[menuId] = menuNeeded;
        menuId = null;
        ImGui.EndPopup();
        menuStyle?.Dispose();
        menuStyle = null;
    }

    private static float MenuWidth => MathF.Max(MenuWidths.TryGetValue(menuId ?? string.Empty, out var w) ? w : 0f, U(180f));
    private static float MenuRowHeight => MathF.Round(ImGui.GetTextLineHeight() + U(12f));
    private static float MenuEdge => U(12f);

    /// <summary>En-tête du menu (nom du joueur, de l'objectif…), en Inter normale.</summary>
    public static void MenuTitle(string text)
    {
        var rowH = MenuRowHeight;
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(MenuWidth, rowH));
        var lineH = ImGui.GetTextLineHeight();
        // Les majuscules du titre restent à la hauteur de celles du texte, quelle que soit sa police.
        var capMiddle = CapMiddle();
        using (Fonts.PushTitle(ImGui.GetFontSize()))
        {
            ImGui.GetWindowDrawList().AddText(new Vector2(MathF.Round(min.X + MenuEdge), MathF.Round(min.Y + (rowH - lineH) / 2f + capMiddle - CapMiddle())),
                                              ImGui.GetColorU32(Mist), text);
            menuNeeded = MathF.Max(menuNeeded, ImGui.CalcTextSize(text).X + MenuEdge * 2f + U(4f));
        }
        menuRowAbove = false;
    }

    /// <summary>Texte gris sous le titre d'un menu, sur plusieurs lignes s'il est long (une adresse, par exemple).</summary>
    public static void MenuNote(string text)
    {
        var edge = MenuEdge;
        var pad = U(6f);
        var width = MathF.Min(MathF.Ceiling(ImGui.CalcTextSize(text).X) + 1f, U(420f));
        var height = ImGui.CalcTextSize(text, false, width).Y;
        menuNeeded = MathF.Max(menuNeeded, width + edge * 2f);
        var pos = ImGui.GetCursorPos();
        ImGui.SetCursorPos(pos + new Vector2(edge, pad));
        ImGui.PushTextWrapPos(pos.X + edge + width);
        ImGui.TextColored(Graphite, text);
        ImGui.PopTextWrapPos();
        ImGui.SetCursorPos(pos);
        ImGui.Dummy(new Vector2(MenuWidth, height + pad * 2f));
        menuRowAbove = true;
    }

    /// <summary>Titre discret d'un groupe de lignes, en petites lettres grises.</summary>
    public static void MenuSection(string text)
    {
        var label = text.ToLowerInvariant();
        var rowH = MathF.Round(ImGui.GetTextLineHeight() + U(6f));
        var min = ImGui.GetCursorScreenPos();
        if (menuRowAbove)
            HLine(min, MenuWidth, RuleSoft);
        ImGui.Dummy(new Vector2(MenuWidth, rowH));
        ImGui.GetWindowDrawList().AddText(new Vector2(MathF.Round(min.X + MenuEdge), MathF.Round(min.Y + U(4f))),
                                          ImGui.GetColorU32(Graphite), label);
        menuNeeded = MathF.Max(menuNeeded, ImGui.CalcTextSize(label).X + MenuEdge * 2f);
        menuRowAbove = false;
    }

    // Colonnes des lignes : le centre des icônes, le trait, puis le texte.
    private static float MenuIconX => MenuEdge + MathF.Round(ImGui.GetTextLineHeight() * 0.4f);
    private static float MenuGap => U(7f);
    private static float MenuBarX => MathF.Round(MenuIconX + ImGui.GetTextLineHeight() * 0.4f + MenuGap);
    private static float MenuTextX => MenuBarX + 1f + MenuGap;

    /// <summary>Le filet plein entre le titre du menu et le reste.</summary>
    public static void MenuSeparator()
    {
        var min = ImGui.GetCursorScreenPos();
        HLine(min, MenuWidth, Rule);
        ImGui.Dummy(new Vector2(MenuWidth, 1f));
        menuRowAbove = false;
    }

    private static void HLine(Vector2 at, float width, Vector4 color) =>
        ImGui.GetWindowDrawList().AddRectFilled(new Vector2(at.X, MathF.Round(at.Y)), new Vector2(at.X + width, MathF.Round(at.Y) + 1f),
                                                ImGui.GetColorU32(color));

    /// <summary>
    /// Ligne de menu : icône, trait, texte, puis à droite un raccourci, un interrupteur ou une coche. Survolée, elle
    /// s'éclaire légèrement. Une action risquée est en ambre. Le menu se ferme au clic ; renvoie vrai si on a cliqué.
    /// </summary>
    public static bool MenuItem(string label, FontAwesomeIcon icon, string? shortcut = null,
                                bool? toggled = null, bool selected = false, bool danger = false)
    {
        var rowH = MenuRowHeight;
        var lineH = ImGui.GetTextLineHeight();
        var labelW = ImGui.CalcTextSize(label).X;
        var rightW = toggled.HasValue ? lineH * 1.6f : selected ? lineH : shortcut is { Length: > 0 } ? ImGui.CalcTextSize(shortcut).X : 0f;
        menuNeeded = MathF.Max(menuNeeded, MenuTextX + labelW + (rightW > 0 ? U(24f) + rightW : 0f) + MenuEdge);

        var width = MenuWidth;
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(width, rowH);
        if (menuRowAbove)
            HLine(min, width, RuleSoft);
        var clicked = ImGui.InvisibleButton($"##menu{label}", new Vector2(width, rowH));
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        menuRowAbove = true;

        // Survol : un voile gris, ambre pour une action risquée.
        var fg = danger ? Amber : Mist;
        var iconColor = danger ? Amber : Graphite;
        var barColor = Mist with { W = 0.22f };
        if (hovered)
        {
            Fill(dl, min, max, danger ? Amber with { W = 0.18f } : RowHover);
            if (!danger) iconColor = Mist;
        }

        var textPos = new Vector2(min.X + MenuTextX, min.Y + MathF.Floor((rowH - lineH) / 2f));
        var textMiddle = textPos.Y + CapMiddle();

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = icon.ToIconString();
            var drawSize = IconPx(lineH);
            var (inkMin, inkMax) = GlyphInk(glyph[0], drawSize);
            var pos = new Vector2(MathF.Round(min.X + MenuIconX - (inkMin.X + inkMax.X) / 2f),
                                  MathF.Round(textMiddle - (inkMin.Y + inkMax.Y) / 2f));
            dl.AddText(ImGui.GetFont(), drawSize, pos, ImGui.GetColorU32(iconColor), glyph);
        }

        var (cMin, cMax) = GlyphInk('E', ImGui.GetFontSize());
        var half = MathF.Round(MathF.Max(cMax.Y - cMin.Y, lineH * 0.6f) * 0.65f);
        var barX = MathF.Round(min.X + MenuBarX) + 0.5f;
        dl.AddLine(new Vector2(barX, MathF.Round(textMiddle) - half), new Vector2(barX, MathF.Round(textMiddle) + half), ImGui.GetColorU32(barColor), 1f);
        dl.AddText(textPos, ImGui.GetColorU32(fg), label);

        var right = max.X - MenuEdge;
        var centerY = MathF.Round(textMiddle);
        if (toggled is { } on)
        {
            // Interrupteur à angles droits : allumé, plein clair avec un carré sombre ; éteint, un cadre et un carré gris.
            var trackH = MathF.Round(lineH * 0.62f);
            var trackW = MathF.Round(trackH * 1.8f);
            var tMin = new Vector2(right - trackW, centerY - MathF.Round(trackH / 2f));
            var tMax = tMin + new Vector2(trackW, trackH);
            var ink = Mist;
            var inset = MathF.Max(2f, U(2f));
            var knob = trackH - inset * 2f;
            if (Soft)
            {
                SoftSwitch(dl, tMin, tMax, on ? 1f : 0f, false);
            }
            else if (on)
            {
                dl.AddRectFilled(tMin, tMax, ImGui.GetColorU32(ink));
                var kMin = new Vector2(tMax.X - inset - knob, tMin.Y + inset);
                dl.AddRectFilled(kMin, kMin + new Vector2(knob), ImGui.GetColorU32(Carbon));
            }
            else
            {
                dl.AddRect(tMin, tMax, ImGui.GetColorU32(ink with { W = 0.5f }), 0f, ImDrawFlags.None, 1f);
                var kMin = new Vector2(tMin.X + inset, tMin.Y + inset);
                dl.AddRectFilled(kMin, kMin + new Vector2(knob), ImGui.GetColorU32(ink with { W = 0.5f }));
            }
        }
        else if (selected)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var glyph = FontAwesomeIcon.Check.ToIconString();
                var drawSize = IconPx(lineH);
                var (inkMin, inkMax) = GlyphInk(glyph[0], drawSize);
                dl.AddText(ImGui.GetFont(), drawSize,
                           new Vector2(MathF.Round(right - inkMax.X), MathF.Round(textMiddle - (inkMin.Y + inkMax.Y) / 2f)),
                           ImGui.GetColorU32(Mist), glyph);
            }
        }
        else if (shortcut is { Length: > 0 })
        {
            using (Fonts.Push(false, ImGui.GetFontSize()))
            {
                var size = ImGui.CalcTextSize(shortcut);
                dl.AddText(new Vector2(right - size.X, textPos.Y), ImGui.GetColorU32(Graphite), shortcut);
            }
        }

        if (clicked)
            ImGui.CloseCurrentPopup();
        return clicked;
    }

    /// <summary>Un peu d'air entre deux parties d'une infobulle.</summary>
    public static void Gap() => ImGui.Dummy(new Vector2(0, U(2f)));
}
