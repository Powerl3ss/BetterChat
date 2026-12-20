using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using BetterChat.Core;

namespace BetterChat.Windows;

/// <summary>L'aperçu de la page Affichage : quelques faux messages, dessinés exactement comme dans le chat.</summary>
public sealed partial class ConfigWindow
{
    private MessageList? previewList;
    private ChatFeed? previewFeed;

    private void DrawChatPreview()
    {
        previewList ??= new MessageList(plugin) { Interactive = false };
        previewFeed ??= PreviewFeed();

        SectionTitle("Aperçu", "En direct");
        Block(() =>
        {
            var font = plugin.ChatFont();
            using var pushed = font?.Push();
            // Le même cadre que la fenêtre de chat.
            using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero)
                                    .Push(ImGuiStyleVar.ScrollbarSize, 6f * S);

            var inset = 14f * S;
            var listH = previewList.LastContentHeight > 0f ? previewList.LastContentHeight : ImGui.GetTextLineHeight() * 7f;
            var edge = ChatWindow.EdgeMargin * S; // marges du panneau des messages dans le chat
            var min = ImGui.GetCursorScreenPos();
            var max = min + new Vector2(pageWidth, MathF.Round(listH + 2f + edge * 2f + inset * 2f));
            var drawList = ImGui.GetWindowDrawList();

            // Garder un contraste visible pour prévisualiser la transparence du chat.
            drawList.AddRectFilled(min, max, Col(new Vector4(0.24f, 0.24f, 0.26f, 1f)));

            var chatMin = min + new Vector2(inset, inset);
            var chatMax = max - new Vector2(inset, inset);
            drawList.AddRectFilled(chatMin, chatMax, Col(ChatWindow.WindowBg with { W = Math.Clamp(Cfg.WindowOpacity, 0f, 1f) }));
            drawList.AddRect(chatMin, chatMax, Col(Tip.Rule), 0f, ImDrawFlags.None, 1f);

            // Le même panneau que dans le chat, entre les marges de la fenêtre.
            ChatWindow.DrawMessagesPanelAt(previewList, previewFeed, chatMin + new Vector2(edge, edge), chatMax - new Vector2(edge, edge),
                                           Cfg.WindowOpacity);

            ImGui.SetCursorScreenPos(new Vector2(min.X, max.Y));
            ImGui.Dummy(new Vector2(pageWidth, 0f));
        });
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
