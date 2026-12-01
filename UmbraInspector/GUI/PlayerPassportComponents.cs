using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace UmbraInspector.GUI
{
    /// <summary>
    /// Presentation-only ImGui helper primitives for the Player Passport UI.
    /// Compact cosmic-violet rounded borderless cards using native ImGui and ImDrawList.
    /// Does not perform any database, network, or state mutations.
    /// </summary>
    internal static class PlayerPassportComponents
    {
        // Deep cosmic violet-indigo palette (90% default window opacity)
        public static readonly Vector4 WindowBg = new(0.072f, 0.060f, 0.118f, 0.90f);
        public static readonly Vector4 CardBg = new(0.112f, 0.095f, 0.178f, 0.88f);
        public static readonly Vector4 CardBgInner = new(0.086f, 0.072f, 0.140f, 0.88f);
        public static readonly Vector4 CardBgHover = new(0.152f, 0.128f, 0.238f, 0.92f);
        public static readonly Vector4 HeroBg = new(0.148f, 0.112f, 0.245f, 0.90f);

        public static readonly Vector4 PillBg = new(0.092f, 0.076f, 0.152f, 0.94f);
        public static readonly Vector4 SeparatorSubtle = new(0.285f, 0.235f, 0.445f, 0.35f);

        public static readonly Vector4 TextPrimary = new(0.955f, 0.945f, 0.985f, 1.0f);
        public static readonly Vector4 TextSecondary = new(0.675f, 0.640f, 0.805f, 1.0f);
        public static readonly Vector4 TextMuted = new(0.495f, 0.460f, 0.625f, 1.0f);

        public static readonly Vector4 Accent = new(0.715f, 0.575f, 0.965f, 1.0f);
        public static readonly Vector4 AccentBright = new(0.805f, 0.665f, 1.0f, 1.0f);
        public static readonly Vector4 AccentBg = new(0.410f, 0.300f, 0.680f, 0.50f);
        public static readonly Vector4 AccentBgHovered = new(0.495f, 0.370f, 0.785f, 0.70f);
        public static readonly Vector4 CurrentHighlightBg = new(0.400f, 0.295f, 0.660f, 0.26f);

        public static readonly Vector4 ManualBadgeBg = new(0.150f, 0.380f, 0.250f, 0.62f);
        public static readonly Vector4 ManualBadgeText = new(0.540f, 0.920f, 0.660f, 1.0f);
        public static readonly Vector4 AutoBadgeBg = new(0.320f, 0.240f, 0.540f, 0.55f);
        public static readonly Vector4 AutoBadgeText = new(0.800f, 0.730f, 0.960f, 1.0f);

        public static readonly Vector4 DestructiveBg = new(0.58f, 0.16f, 0.22f, 0.85f);
        public static readonly Vector4 DestructiveBgHovered = new(0.74f, 0.21f, 0.28f, 0.95f);
        public static readonly Vector4 RecentDot = new(0.24f, 0.88f, 0.46f, 1.0f);
        public static readonly Vector4 FavoritePink = new(0.92f, 0.42f, 0.78f, 1.0f);

        private static readonly Dictionary<uint, float> CardHeightCache = new();

        public static float Scale => ImGuiHelpers.GlobalScale;

        public static uint U32(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

        /// <summary>
        /// Draws a compact borderless pill-style top navigation tab button with an icon and a lavender bottom bar when active.
        /// </summary>
        public static bool DrawNavTab(FontAwesomeIcon icon, string label, bool isActive, string id, bool disabled = false)
        {
            float scale = Scale;
            float padX = 9f * scale;
            float padY = 5f * scale;
            float iconGap = 5f * scale;

            string iconStr = icon.ToIconString();
            Vector2 iconSize;
            using (ImRaii.PushFont(UiBuilder.IconFont))
                iconSize = ImGui.CalcTextSize(iconStr);

            Vector2 textSize = ImGui.CalcTextSize(label);
            float width = padX * 2f + iconSize.X + iconGap + textSize.X;
            float height = Math.Max(iconSize.Y, textSize.Y) + padY * 2f;

            var pos = ImGui.GetCursorScreenPos();
            bool clicked;
            using (ImRaii.Disabled(disabled))
            {
                clicked = ImGui.InvisibleButton($"##NavTab_{id}", new Vector2(width, height));
            }
            bool hovered = ImGui.IsItemHovered() && !disabled;

            var dl = ImGui.GetWindowDrawList();
            float rounding = 7f * scale;
            var bg = isActive
                ? new Vector4(0.180f, 0.145f, 0.295f, 0.98f)
                : (hovered ? CardBgHover : new Vector4(0.112f, 0.095f, 0.178f, 0.85f));

            dl.AddRectFilled(pos, pos + new Vector2(width, height), U32(bg), rounding);

            if (isActive)
            {
                float barH = 2.2f * scale;
                dl.AddRectFilled(
                    new Vector2(pos.X + 6f * scale, pos.Y + height - barH),
                    new Vector2(pos.X + width - 6f * scale, pos.Y + height),
                    U32(AccentBright),
                    2f * scale);
            }

            var iconCol = disabled ? TextMuted : (isActive ? AccentBright : Accent);
            var textCol = disabled ? TextMuted : (isActive ? TextPrimary : TextSecondary);

            float iconY = pos.Y + (height - iconSize.Y) * 0.5f;
            float textY = pos.Y + (height - textSize.Y) * 0.5f;

            using (ImRaii.PushFont(UiBuilder.IconFont))
                dl.AddText(new Vector2(pos.X + padX, iconY), U32(iconCol), iconStr);

            dl.AddText(new Vector2(pos.X + padX + iconSize.X + iconGap, textY), U32(textCol), label);

            if (hovered)
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

            return clicked;
        }

        /// <summary>
        /// Draws a compact segmented tab pill inside a card (e.g. Name / FC / Homeworld).
        /// </summary>
        public static bool DrawSegmentedTab(FontAwesomeIcon icon, string label, int count, bool selected, string id)
        {
            float scale = Scale;
            string text = $"{label} ({count})";
            string iconStr = icon.ToIconString();

            Vector2 iconSize;
            using (ImRaii.PushFont(UiBuilder.IconFont))
                iconSize = ImGui.CalcTextSize(iconStr);
            Vector2 textSize = ImGui.CalcTextSize(text);

            float padX = 6.5f * scale;
            float padY = 3.5f * scale;
            float gap = 4f * scale;
            float w = padX * 2f + iconSize.X + gap + textSize.X;
            float h = Math.Max(iconSize.Y, textSize.Y) + padY * 2f;

            var pos = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton($"##SegTab_{id}", new Vector2(w, h));
            bool hovered = ImGui.IsItemHovered();

            var dl = ImGui.GetWindowDrawList();
            var bg = selected ? AccentBg : (hovered ? CardBgHover : CardBgInner);
            dl.AddRectFilled(pos, pos + new Vector2(w, h), U32(bg), 6f * scale);

            var iconCol = selected ? AccentBright : Accent;
            var textCol = selected ? TextPrimary : TextSecondary;
            using (ImRaii.PushFont(UiBuilder.IconFont))
                dl.AddText(new Vector2(pos.X + padX, pos.Y + (h - iconSize.Y) * 0.5f), U32(iconCol), iconStr);
            dl.AddText(new Vector2(pos.X + padX + iconSize.X + gap, pos.Y + (h - textSize.Y) * 0.5f), U32(textCol), text);

            if (hovered)
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

            return clicked;
        }

        /// <summary>
        /// Draws a circular Lodestone character portrait when available, falling back seamlessly to a monogram crest.
        /// </summary>
        public static void DrawAvatar(string displayName, float diameter, IDalamudTextureWrap? texture)
        {
            if (texture != null)
            {
                var pos = ImGui.GetCursorScreenPos();
                var size = new Vector2(diameter, diameter);
                var dl = ImGui.GetWindowDrawList();
                dl.AddImageRounded(texture.Handle, pos, pos + size, Vector2.Zero, Vector2.One, 0xFFFFFFFF, diameter * 0.5f);
                ImGui.Dummy(size);
                return;
            }

            DrawMonogramCrest(displayName, diameter);
        }

        /// <summary>
        /// Draws a rounded circular monogram crest (e.g. "DP") without hard borders.
        /// </summary>
        public static void DrawMonogramCrest(string displayName, float diameter)
        {
            float scale = Scale;
            float r = diameter * 0.5f;
            var pos = ImGui.GetCursorScreenPos();
            var center = new Vector2(pos.X + r, pos.Y + r);
            var dl = ImGui.GetWindowDrawList();

            var fill = new Vector4(0.27f, 0.20f, 0.44f, 0.96f);
            dl.AddCircleFilled(center, r, U32(fill), 32);

            string initials = ExtractInitials(displayName);
            float fontScale = diameter >= 42f * scale ? 1.25f : 0.95f;
            ImGui.SetWindowFontScale(fontScale);
            try
            {
                var txtSize = ImGui.CalcTextSize(initials);
                dl.AddText(new Vector2(center.X - txtSize.X * 0.5f, center.Y - txtSize.Y * 0.5f), U32(TextPrimary), initials);
            }
            finally
            {
                ImGui.SetWindowFontScale(1.0f);
            }

            ImGui.Dummy(new Vector2(diameter, diameter));
        }

        private static string ExtractInitials(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "?";

            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";

            return parts[0].Length >= 2
                ? $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[0][1])}"
                : char.ToUpperInvariant(parts[0][0]).ToString();
        }

        /// <summary>
        /// Draws a compact borderless status pill (e.g. Last Seen pill in the top-right of the overview card).
        /// </summary>
        public static void DrawStatusPill(string label, string value, bool isRecent)
        {
            float scale = Scale;
            float padX = 9f * scale;
            float padY = 4.5f * scale;
            float dotR = 3.8f * scale;
            float dotGap = 7f * scale;

            var labelSize = ImGui.CalcTextSize(label);
            var valSize = ImGui.CalcTextSize(value);
            float textColW = Math.Max(labelSize.X, valSize.X);
            float width = padX * 2f + dotR * 2f + dotGap + textColW;
            float height = padY * 2f + labelSize.Y + valSize.Y + 1f * scale;

            var pos = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(pos, pos + new Vector2(width, height), U32(PillBg), height * 0.5f);

            var dotCenter = new Vector2(pos.X + padX + dotR, pos.Y + height * 0.5f);
            dl.AddCircleFilled(dotCenter, dotR, U32(isRecent ? RecentDot : TextMuted), 16);

            float textX = pos.X + padX + dotR * 2f + dotGap;
            dl.AddText(new Vector2(textX, pos.Y + padY), U32(TextSecondary), label);
            dl.AddText(new Vector2(textX, pos.Y + padY + labelSize.Y + 1f * scale), U32(TextPrimary), value);

            ImGui.Dummy(new Vector2(width, height));
        }

        /// <summary>
        /// Draws a compact overview stat cell with icon, muted label, and crisp value.
        /// </summary>
        public static bool DrawIconMetric(FontAwesomeIcon icon, string label, string value, bool clickable = false, string? tooltip = null)
        {
            float scale = Scale;

            ImGui.BeginGroup();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, Accent))
            {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3f * scale);
                ImGui.TextUnformatted(icon.ToIconString());
            }

            ImGui.SameLine(0, 6f * scale);
            ImGui.BeginGroup();
            using (ImRaii.PushColor(ImGuiCol.Text, TextMuted))
                ImGui.TextUnformatted(label);

            using (ImRaii.PushColor(ImGuiCol.Text, clickable ? AccentBright : TextPrimary))
                ImGui.TextUnformatted(value);
            ImGui.EndGroup();
            ImGui.EndGroup();

            bool clicked = false;
            if (clickable)
            {
                if (ImGui.IsItemHovered())
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                    clicked = true;
            }

            if (!string.IsNullOrEmpty(tooltip))
                Utils.SetHoverTooltip(tooltip);

            return clicked;
        }

        /// <summary>
        /// Draws a genuinely rounded, borderless card using previous-frame measured height so nested
        /// ImGui tables work safely with zero splitter conflicts and zero scrollbars.
        /// Explicitly enables PadOuterX so text and inner controls always have crisp padding from card edges.
        /// </summary>
        public static void DrawRoundedCard(string id, float width, Vector4 bgColor, Action drawContent, float padXUnscaled = 14f, float padYUnscaled = 10f, bool topAccentLine = false, float minHeight = 0f)
        {
            float scale = Scale;
            float padX = padXUnscaled * scale;
            float padY = padYUnscaled * scale;
            float rounding = 9f * scale;
            float cardW = width > 0f ? width : ImGui.GetContentRegionAvail().X;

            uint key = ImGui.GetID($"##CardCache_{id}");
            var startPos = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();

            float drawH = 0f;
            if (CardHeightCache.TryGetValue(key, out float cachedH) && cachedH > 0f)
                drawH = Math.Max(cachedH, minHeight);
            else if (minHeight > 0f)
                drawH = minHeight;

            if (drawH > 0f)
            {
                dl.AddRectFilled(startPos, new Vector2(startPos.X + cardW, startPos.Y + drawH), U32(bgColor), rounding);
                if (topAccentLine)
                {
                    dl.AddRectFilled(
                        new Vector2(startPos.X + rounding, startPos.Y),
                        new Vector2(startPos.X + cardW - rounding, startPos.Y + 2f * scale),
                        U32(Accent),
                        2f * scale);
                }
            }

            // PadOuterX is required when BordersOuter is omitted, otherwise ImGui collapses outer X padding to 0.
            using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(padX, padY)))
            {
                if (ImGui.BeginTable($"##CardTbl_{id}", 1, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.PadOuterX, new Vector2(cardW, 0f)))
                {
                    ImGui.TableSetupColumn("##CardCol", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();

                    // Restore comfortable inner table cell padding so nested tables inside the card don't inherit card outer padding
                    using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(6f * scale, 3f * scale)))
                    {
                        ImGui.PushID(id);
                        try
                        {
                            drawContent();
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }

                    ImGui.EndTable();
                }
            }

            var endPos = ImGui.GetItemRectMax();
            float measuredH = Math.Max(endPos.Y - startPos.Y, padY * 2f);
            CardHeightCache[key] = measuredH;

            if (minHeight > measuredH)
            {
                ImGui.Dummy(new Vector2(0f, minHeight - measuredH));
            }
        }

        /// <summary>
        /// Draws a rounded, borderless collapsible card with icon, title, optional count, chevron, and optional right action.
        /// </summary>
        public static void DrawCollapsibleCard(
            string id,
            FontAwesomeIcon icon,
            string title,
            int? count,
            ref bool isOpen,
            float width,
            Action drawBody,
            Action? drawHeaderRight = null,
            float minHeight = 0f)
        {
            float scale = Scale;
            bool openState = isOpen;

            DrawRoundedCard(id, width, CardBg, () =>
            {
                using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(0f, 0f)))
                {
                    if (ImGui.BeginTable("##CardHdr", drawHeaderRight != null ? 3 : 2, ImGuiTableFlags.SizingStretchProp))
                    {
                        ImGui.TableSetupColumn("##HdrTitle", ImGuiTableColumnFlags.WidthStretch);
                        if (drawHeaderRight != null)
                            ImGui.TableSetupColumn("##HdrExtra", ImGuiTableColumnFlags.WidthFixed);
                        ImGui.TableSetupColumn("##HdrChev", ImGuiTableColumnFlags.WidthFixed);
                        ImGui.TableNextRow();

                        ImGui.TableNextColumn();
                        ImGui.BeginGroup();
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        using (ImRaii.PushColor(ImGuiCol.Text, Accent))
                            ImGui.TextUnformatted(icon.ToIconString());
                        ImGui.SameLine(0, 7f * scale);
                        using (ImRaii.PushColor(ImGuiCol.Text, TextPrimary))
                        {
                            string fullTitle = count.HasValue ? $"{title} ({count.Value})" : title;
                            ImGui.TextUnformatted(fullTitle);
                        }
                        ImGui.EndGroup();
                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            openState = !openState;

                        if (drawHeaderRight != null)
                        {
                            ImGui.TableNextColumn();
                            drawHeaderRight();
                        }

                        ImGui.TableNextColumn();
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        using (ImRaii.PushColor(ImGuiCol.Text, TextSecondary))
                            ImGui.TextUnformatted((openState ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown).ToIconString());
                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            openState = !openState;

                        ImGui.EndTable();
                    }
                }

                if (openState)
                {
                    ImGuiHelpers.ScaledDummy(2f);
                    DrawSubtleSeparator();
                    ImGuiHelpers.ScaledDummy(3f);
                    drawBody();
                }
            }, padXUnscaled: 13f, padYUnscaled: 9f, minHeight: openState ? minHeight : 0f);

            isOpen = openState;
        }

        public static void DrawSectionHeader(string title, int? count = null)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, TextSecondary))
            {
                string text = count.HasValue ? $"{title} ({count.Value})" : title;
                ImGui.TextUnformatted(text.ToUpperInvariant());
            }
        }

        public static void DrawSubtleSeparator()
        {
            using (ImRaii.PushColor(ImGuiCol.Separator, SeparatorSubtle))
            {
                ImGui.Separator();
            }
        }

        public static void DrawBadge(string text, Vector4 bgColor, Vector4 textColor)
        {
            var drawList = ImGui.GetWindowDrawList();
            var padX = 5.5f * Scale;
            var padY = 1f * Scale;
            var textSize = ImGui.CalcTextSize(text);
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(textSize.X + padX * 2f, textSize.Y + padY * 2f);

            drawList.AddRectFilled(pos, pos + size, U32(bgColor), size.Y * 0.5f);
            drawList.AddText(new Vector2(pos.X + padX, pos.Y + padY), U32(textColor), text);
            ImGui.Dummy(size);
        }

        public static void DrawCopyableMonoValue(string label, string? value, string id)
        {
            string display = string.IsNullOrWhiteSpace(value) ? "---" : value;

            using (ImRaii.PushColor(ImGuiCol.Text, TextSecondary))
                ImGui.TextUnformatted(label);

            ImGui.SameLine(115f * Scale);

            using (ImRaii.PushFont(UiBuilder.MonoFont))
            using (ImRaii.PushColor(ImGuiCol.Text, string.IsNullOrWhiteSpace(value) ? TextMuted : TextPrimary))
                ImGui.TextUnformatted(display);

            if (!string.IsNullOrWhiteSpace(value))
            {
                ImGui.SameLine();
                using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(4f * Scale, 1f * Scale)))
                using (ImRaii.PushColor(ImGuiCol.Button, CardBgInner))
                using (ImRaii.PushColor(ImGuiCol.ButtonHovered, AccentBg))
                {
                    if (ImGuiComponents.IconButton($"##Copy_{id}", FontAwesomeIcon.Copy))
                        ImGui.SetClipboardText(value);
                }
                Utils.SetHoverTooltip($"Copy {label}");
            }
        }

        public static void DrawEmptyState(string message)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, TextMuted))
            {
                ImGui.TextWrapped(message);
            }
        }

        public static void DrawTimestampWithIcon(string text)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, TextMuted))
                ImGui.TextUnformatted(FontAwesomeIcon.CalendarAlt.ToIconString());
            ImGui.SameLine(0, 5f * Scale);
            using (ImRaii.PushColor(ImGuiCol.Text, TextSecondary))
                ImGui.TextUnformatted(text);
        }
    }
}
