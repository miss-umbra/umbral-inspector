using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using UmbraInspector.Handlers;

namespace UmbraInspector.GUI
{
    public class PeepingTomWindow : Window, IDisposable
    {
        private const string WindowId = "###UmbraInspectorPeepingTom";
        private static PeepingTomWindow _instance = null!;
        public static PeepingTomWindow Instance => _instance;

        // Harmonized dark violet theme matching NearbyPlayersWindow
        private static readonly Vector4 ColWindowBg = new(0.075f, 0.064f, 0.118f, 0.30f);
        private static readonly Vector4 ColToolbarBg = new(0.105f, 0.090f, 0.165f, 0.86f);
        private static readonly Vector4 ColCardBg = new(0.118f, 0.100f, 0.190f, 0.88f);
        private static readonly Vector4 ColCardBorder = new(0.360f, 0.295f, 0.560f, 0.55f);
        private static readonly Vector4 ColCardBorderActive = new(0.880f, 0.640f, 0.320f, 0.68f);
        private static readonly Vector4 ColRowHover = new(0.200f, 0.165f, 0.315f, 0.65f);
        private static readonly Vector4 ColRowActive = new(0.275f, 0.220f, 0.435f, 0.80f);
        private static readonly Vector4 ColActiveTargetBg = new(0.380f, 0.240f, 0.580f, 0.32f);
        private static readonly Vector4 ColSeparator = new(0.285f, 0.235f, 0.445f, 0.38f);
        private static readonly Vector4 ColTextPrimary = new(0.950f, 0.942f, 0.980f, 1.0f);
        private static readonly Vector4 ColTextSecondary = new(0.675f, 0.642f, 0.795f, 1.0f);
        private static readonly Vector4 ColTextDimmed = new(0.620f, 0.595f, 0.720f, 0.85f);
        private static readonly Vector4 ColTextMuted = new(0.510f, 0.485f, 0.610f, 1.0f);
        private static readonly Vector4 ColAccent = new(0.715f, 0.575f, 0.965f, 1.0f);
        private static readonly Vector4 ColEyeActive = new(0.980f, 0.720f, 0.340f, 1.0f);
        private static readonly Vector4 ColDestructive = new(0.62f, 0.18f, 0.24f, 0.88f);

        private Configuration Config => Plugin.Instance.Configuration;

        public PeepingTomWindow() : base($"Targeters{WindowId}", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
        {
            _instance = this;

            ShowCloseButton = false;
            AllowBackgroundBlur = false;
            BgAlpha = 0.30f;
            RespectCloseHotkey = false;
            IsTopMost = Config.PeepingTomAlwaysOnTop;

            Size = new Vector2(250, 220);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(210, 90),
                MaximumSize = new Vector2(600, 900)
            };

            IsOpen = Config.PeepingTomDetached && Config.ShowPeepingTomWindow;
        }

        public override bool DrawConditions()
        {
            if (!Config.PeepingTomDetached)
                return false;

            var handler = PeepingTomHandler.Instance;
            if (handler != null && !handler.ShouldDrawWindow(
                Config.PeepingTomShowInCombat,
                Config.PeepingTomShowInInstance,
                Config.PeepingTomShowInCutscene))
            {
                return false;
            }

            return true;
        }

        public override void PreDraw()
        {
            float scale = ImGuiHelpers.GlobalScale;
            IsTopMost = Config.PeepingTomAlwaysOnTop;

            if (!Config.PeepingTomExpanded)
            {
                SizeConstraints = new WindowSizeConstraints
                {
                    MinimumSize = new Vector2(230 * scale, 34 * scale),
                    MaximumSize = new Vector2(600 * scale, 38 * scale)
                };
            }
            else
            {
                SizeConstraints = new WindowSizeConstraints
                {
                    MinimumSize = new Vector2(230 * scale, 90 * scale),
                    MaximumSize = new Vector2(600 * scale, 900 * scale)
                };
            }

            ImGui.PushStyleColor(ImGuiCol.WindowBg, ColWindowBg);
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.32f, 0.26f, 0.50f, 0.45f));
            ImGui.PushStyleColor(ImGuiCol.FrameBg, ColToolbarBg);
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, ColRowHover);
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, ColRowActive);
            ImGui.PushStyleColor(ImGuiCol.Button, ColToolbarBg);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColRowHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColRowActive);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.095f, 0.082f, 0.150f, 0.97f));
            ImGui.PushStyleColor(ImGuiCol.Header, ColRowHover);
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, ColRowHover);
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, ColRowActive);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, new Vector4(0.06f, 0.05f, 0.10f, 0.20f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(0.32f, 0.26f, 0.50f, 0.58f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.48f, 0.38f, 0.75f, 0.80f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, new Vector4(0.66f, 0.52f, 0.94f, 0.95f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 9f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 6f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f * scale, 6f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(5f * scale, 3f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 6f * scale);
        }

        public override void PostDraw()
        {
            ImGui.PopStyleVar(7);
            ImGui.PopStyleColor(16);
        }

        public override void OnOpen()
        {
            base.OnOpen();
            bool changed = false;
            if (!Config.PeepingTomDetached)
            {
                Config.PeepingTomDetached = true;
                changed = true;
            }
            if (!Config.ShowPeepingTomWindow)
            {
                Config.ShowPeepingTomWindow = true;
                changed = true;
            }
            if (changed)
                Config.Save();
        }

        public override void OnClose()
        {
            base.OnClose();
            if (Config.ShowPeepingTomWindow)
            {
                Config.ShowPeepingTomWindow = false;
                Config.Save();
            }
        }

        public void OpenStandalone()
        {
            if (!Config.PeepingTomDetached)
            {
                Config.PeepingTomDetached = true;
                Config.Save();
            }
            IsOpen = true;
        }

        public void AttachToNearby()
        {
            Config.PeepingTomDetached = false;
            Config.ShowPeepingTomWindow = false;
            Config.Save();
            IsOpen = false;
        }

        public override void Draw()
        {
            float scale = ImGuiHelpers.GlobalScale;
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            ImGuiHelpers.PrependBlurBehind(
                ImGui.GetWindowDrawList(),
                winPos,
                winPos + winSize,
                0.03f,
                9f * scale,
                Vector4.Zero,
                Vector4.Zero,
                0f);

            var handler = PeepingTomHandler.Instance;
            int maxHistory = Math.Clamp(Config.PeepingTomMaxHistory, 1, 100);
            var (activeCount, recent10Min, entries) = handler != null
                ? handler.GetSnapshot(maxHistory)
                : (0, 0, new List<PeepingTomHandler.TargeterEntry>());

            DrawDetachedHeader(activeCount, recent10Min);

            if (!Config.PeepingTomExpanded)
                return;

            using (ImRaii.PushColor(ImGuiCol.Separator, ColSeparator))
                ImGui.Separator();

            if (!PersistenceContext._clientState.IsLoggedIn)
            {
                ImGuiHelpers.ScaledDummy(4f);
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                    ImGui.TextUnformatted("Not logged in.");
                return;
            }

            DrawTargeterList(entries, ImGui.GetContentRegionAvail().Y, "##PeepingDetachedList");
        }

        private void DrawDetachedHeader(int activeCount, int recent10Min)
        {
            float scale = ImGuiHelpers.GlobalScale;

            // Left: Eye icon + count of targeting / last 10 min
            Vector4 eyeCol = activeCount > 0 ? ColEyeActive : ColAccent;
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, eyeCol))
                ImGui.TextUnformatted(FontAwesomeIcon.Eye.ToIconString());

            ImGui.SameLine(0, 6f * scale);
            using (ImRaii.PushColor(ImGuiCol.Text, activeCount > 0 ? ColTextPrimary : ColTextSecondary))
                ImGui.TextUnformatted($"{activeCount}/{recent10Min}");
            Utils.SetHoverTooltip($"{activeCount} currently targeting you\n{recent10Min} target(s) in the last 10 minutes");

            // Right-aligned compact buttons: (Filter when expanded), Sound, Pin, Attach, Settings, Collapse, Close
            bool showFilter = Config.PeepingTomExpanded;
            int btnCount = showFilter ? 7 : 6;
            float btnSize = 18f * scale;
            float gap = 3f * scale;
            float rightMargin = 6f * scale;
            float totalRightW = btnSize * btnCount + gap * (btnCount - 1) + rightMargin;
            float contentRight = ImGui.GetWindowContentRegionMax().X;
            ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + 6f * scale, contentRight - totalRightW));

            if (showFilter)
            {
                DrawFilterButton("##PTDetachedFilter", btnSize);
                ImGui.SameLine(0, gap);
            }

            DrawSoundButton("##PTDetachedSound", btnSize);

            ImGui.SameLine(0, gap);
            bool pinned = Config.PeepingTomAlwaysOnTop;
            if (DrawCompactIconButton("##PTPin", FontAwesomeIcon.Thumbtack, pinned ? ColAccent : ColTextMuted, btnSize))
            {
                Config.PeepingTomAlwaysOnTop = !pinned;
                IsTopMost = Config.PeepingTomAlwaysOnTop;
                Config.Save();
            }
            Utils.SetHoverTooltip(pinned ? "Always on top: ON (click to disable)" : "Always on top: OFF (click to enable)");

            ImGui.SameLine(0, gap);
            if (DrawCompactIconButton("##PTAttach", FontAwesomeIcon.CompressArrowsAlt, ColTextSecondary, btnSize))
                AttachToNearby();
            Utils.SetHoverTooltip("Attach to bottom of Nearby Players window");

            ImGui.SameLine(0, gap);
            if (DrawCompactIconButton("##PTCfg", FontAwesomeIcon.Cog, ColTextSecondary, btnSize))
                SettingsWindow.Instance.IsOpen = true;
            Utils.SetHoverTooltip("Open Settings");

            ImGui.SameLine(0, gap);
            if (DrawCompactIconButton("##PTCollapse", Config.PeepingTomExpanded ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown, ColTextSecondary, btnSize))
            {
                Config.PeepingTomExpanded = !Config.PeepingTomExpanded;
                Config.Save();
            }
            Utils.SetHoverTooltip(Config.PeepingTomExpanded ? "Collapse" : "Expand");

            ImGui.SameLine(0, gap);
            if (DrawCompactIconButton("##PTClose", FontAwesomeIcon.Times, ColTextSecondary, btnSize, ColDestructive))
                IsOpen = false;
            Utils.SetHoverTooltip("Close");
        }

        /// <summary>
        /// Computes the height needed for the docked PeepingTom collapsible card anchored at the bottom of NearbyPlayersWindow.
        /// </summary>
        public static float CalculateDockedHeight(float availableTotalHeight)
        {
            var config = Plugin.Instance.Configuration;
            if (config.PeepingTomDetached)
                return 0f;

            float scale = ImGuiHelpers.GlobalScale;
            float topGap = 5f * scale;

            if (!config.PeepingTomExpanded)
            {
                // Generous card padding when collapsed
                float collapsedCardH = 36f * scale;
                return topGap + collapsedCardH;
            }

            float expandedPadY = 12f * scale; // 6px top + 6px bottom
            float headerRowH = 22f * scale;
            float innerGap = 4f * scale;

            int maxHistory = Math.Clamp(config.PeepingTomMaxHistory, 1, 100);
            int entryCount = PeepingTomHandler.Instance?.GetSnapshot(maxHistory).Entries.Count ?? 0;
            int visibleRows = Math.Clamp(entryCount == 0 ? 1 : entryCount, 1, Math.Min(maxHistory, 8));
            float rowH = 20f * scale;
            float desiredListH = visibleRows * rowH + 4f * scale;
            float maxListH = Math.Max(40f * scale, availableTotalHeight * 0.42f);
            float listH = Math.Min(desiredListH, maxListH);

            return topGap + expandedPadY + headerRowH + innerGap + listH;
        }

        /// <summary>
        /// Renders the collapsible PeepingTom card anchored to the very bottom of NearbyPlayersWindow.
        /// Header and body share a single unified card background.
        /// </summary>
        public static void DrawDockedSection(float sectionHeight)
        {
            var config = Plugin.Instance.Configuration;
            if (config.PeepingTomDetached)
                return;

            float scale = ImGuiHelpers.GlobalScale;
            var handler = PeepingTomHandler.Instance;
            int maxHistory = Math.Clamp(config.PeepingTomMaxHistory, 1, 100);
            var (activeCount, recent10Min, entries) = handler != null
                ? handler.GetSnapshot(maxHistory)
                : (0, 0, new List<PeepingTomHandler.TargeterEntry>());

            bool expanded = config.PeepingTomExpanded;
            float topGap = 5f * scale;
            ImGui.Dummy(new Vector2(0f, topGap - ImGui.GetStyle().ItemSpacing.Y));

            float cardHeight = Math.Max(32f * scale, ImGui.GetContentRegionAvail().Y);
            Vector2 cardPadding = expanded
                ? new Vector2(8f * scale, 6f * scale)
                : new Vector2(10f * scale, 7f * scale);
            Vector4 borderCol = activeCount > 0 ? ColCardBorderActive : ColCardBorder;

            using var bgColor = ImRaii.PushColor(ImGuiCol.ChildBg, ColCardBg);
            using var bdrColor = ImRaii.PushColor(ImGuiCol.Border, borderCol);
            using var rounding = ImRaii.PushStyle(ImGuiStyleVar.ChildRounding, 7f * scale);
            using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, cardPadding);
            using var card = ImRaii.Child("##PTDockedCard", new Vector2(0f, cardHeight), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            if (!card)
                return;

            // Top row inside the unified card (seamless with the body below)
            float availW = ImGui.GetContentRegionAvail().X;
            float rowH = 20f * scale;
            float btnSize = 18f * scale;
            float gap = 3f * scale;
            float rightMargin = 4f * scale;
            int btnCount = expanded ? 3 : 2; // Filter button only shown on expanded view
            float rightControlsW = btnSize * btnCount + gap * (btnCount - 1) + rightMargin + 4f * scale;
            float toggleW = Math.Max(60f * scale, availW - rightControlsW);

            var pos = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();

            if (ImGui.InvisibleButton("##PTDockedToggle", new Vector2(toggleW, rowH)))
            {
                config.PeepingTomExpanded = !expanded;
                config.Save();
            }

            bool toggleHovered = ImGui.IsItemHovered();
            if (toggleHovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip($"{activeCount} currently targeting you\n{recent10Min} target(s) in the last 10 minutes\nClick to {(expanded ? "collapse" : "expand")}");
            }

            float cursorX = pos.X + 2f * scale;
            string chev = (expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight).ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var chevSz = ImGui.CalcTextSize(chev);
                var chevCol = toggleHovered ? ColTextPrimary : ColTextMuted;
                dl.AddText(new Vector2(cursorX, pos.Y + (rowH - chevSz.Y) * 0.5f), ImGui.ColorConvertFloat4ToU32(chevCol), chev);
                cursorX += chevSz.X + 7f * scale;

                string eye = FontAwesomeIcon.Eye.ToIconString();
                var eyeSz = ImGui.CalcTextSize(eye);
                Vector4 eyeCol = activeCount > 0 ? ColEyeActive : ColAccent;
                dl.AddText(new Vector2(cursorX, pos.Y + (rowH - eyeSz.Y) * 0.5f), ImGui.ColorConvertFloat4ToU32(eyeCol), eye);
                cursorX += eyeSz.X + 6f * scale;
            }

            string countLabel = $"{activeCount}/{recent10Min}";
            float textY = pos.Y + (rowH - ImGui.GetTextLineHeight()) * 0.5f;
            var countCol = activeCount > 0 || toggleHovered ? ColTextPrimary : ColTextSecondary;
            dl.AddText(new Vector2(cursorX, textY), ImGui.ColorConvertFloat4ToU32(countCol), countLabel);

            // Right-side compact action buttons: transparent chrome so they blend seamlessly into the card
            ImGui.SameLine(0, 4f * scale);
            using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero))
            {
                if (expanded)
                {
                    DrawFilterButton("##PTDockedFilter", btnSize);
                    ImGui.SameLine(0, gap);
                }

                DrawSoundButton("##PTDockedSound", btnSize);

                ImGui.SameLine(0, gap);
                if (DrawCompactIconButton("##PTDetach", FontAwesomeIcon.ExternalLinkAlt, ColTextSecondary, btnSize))
                {
                    Instance.OpenStandalone();
                }
                Utils.SetHoverTooltip("Detach into standalone window");
            }

            if (expanded)
            {
                ImGui.Dummy(new Vector2(0f, 1f * scale));
                float listH = Math.Max(22f * scale, ImGui.GetContentRegionAvail().Y);
                using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
                using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero))
                    DrawTargeterList(entries, listH, "##PeepingDockedList");
            }
        }

        private static bool DrawCompactIconButton(string id, FontAwesomeIcon icon, Vector4 iconColor, float btnSize, Vector4? hoverBg = null)
        {
            var pos = ImGui.GetCursorScreenPos();
            bool clicked;

            if (hoverBg.HasValue)
            {
                using (ImRaii.PushColor(ImGuiCol.ButtonHovered, hoverBg.Value))
                    clicked = ImGui.Button(id, new Vector2(btnSize, btnSize));
            }
            else
            {
                clicked = ImGui.Button(id, new Vector2(btnSize, btnSize));
            }

            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                const float iconScale = 0.78f;
                var font = ImGui.GetFont();
                float fontSize = ImGui.GetFontSize() * iconScale;
                string glyph = icon.ToIconString();
                var glyphSz = ImGui.CalcTextSize(glyph) * iconScale;
                var drawPos = new Vector2(
                    pos.X + (btnSize - glyphSz.X) * 0.5f,
                    pos.Y + (btnSize - glyphSz.Y) * 0.5f);
                ImGui.GetWindowDrawList().AddText(font, fontSize, drawPos, ImGui.ColorConvertFloat4ToU32(iconColor), glyph);
            }

            return clicked;
        }

        private static void DrawFilterButton(string id, float btnSize)
        {
            var config = Plugin.Instance.Configuration;
            bool anyFilterActive = config.PeepingTomFilterPartyMembers
                || config.PeepingTomFilterAllianceMembers
                || config.PeepingTomFilterInCombat
                || config.PeepingTomFilterBlacklisted;

            if (DrawCompactIconButton(id, FontAwesomeIcon.Filter, anyFilterActive ? ColAccent : ColTextMuted, btnSize))
                ImGui.OpenPopup($"{id}_Popup");
            Utils.SetHoverTooltip(anyFilterActive ? "Targeter filters active (click to configure)" : "Filter targeters");

            using var popup = ImRaii.Popup($"{id}_Popup");
            if (!popup)
                return;

            using (ImRaii.PushColor(ImGuiCol.Text, ColAccent))
                ImGui.TextUnformatted("Exclude Targeters");
            ImGui.Separator();

            bool fParty = config.PeepingTomFilterPartyMembers;
            if (ImGui.Checkbox("Party members##PTFParty", ref fParty))
            {
                config.PeepingTomFilterPartyMembers = fParty;
                config.Save();
            }

            bool fAlli = config.PeepingTomFilterAllianceMembers;
            if (ImGui.Checkbox("Alliance members##PTFAlli", ref fAlli))
            {
                config.PeepingTomFilterAllianceMembers = fAlli;
                config.Save();
            }

            bool fCombat = config.PeepingTomFilterInCombat;
            if (ImGui.Checkbox("Engaged in combat##PTFCombat", ref fCombat))
            {
                config.PeepingTomFilterInCombat = fCombat;
                config.Save();
            }

            bool fBlack = config.PeepingTomFilterBlacklisted;
            if (ImGui.Checkbox("Blacklisted players##PTFBlack", ref fBlack))
            {
                config.PeepingTomFilterBlacklisted = fBlack;
                config.Save();
            }

            ImGui.Separator();
            if (ImGui.SmallButton("Clear Session History##PTClearHist"))
            {
                PeepingTomHandler.Instance?.ClearSessionHistory();
                ImGui.CloseCurrentPopup();
            }
        }

        private static void DrawSoundButton(string id, float btnSize)
        {
            var config = Plugin.Instance.Configuration;
            bool enabled = config.PeepingTomSoundEnabled;
            if (DrawCompactIconButton(id, enabled ? FontAwesomeIcon.VolumeUp : FontAwesomeIcon.VolumeMute, enabled ? ColAccent : ColTextMuted, btnSize))
            {
                config.PeepingTomSoundEnabled = !enabled;
                config.Save();
            }
            Utils.SetHoverTooltip(enabled
                ? $"Target sound: ON ({MathF.Round(config.PeepingTomSoundVolume * 100f):F0}%)"
                : "Target sound: OFF");
        }

        private static void DrawTargeterList(List<PeepingTomHandler.TargeterEntry> entries, float height, string childId)
        {
            float scale = ImGuiHelpers.GlobalScale;
            using var child = ImRaii.Child(childId, new Vector2(0, height), false, ImGuiWindowFlags.AlwaysVerticalScrollbar);
            if (!child)
                return;

            if (entries.Count == 0)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                    ImGui.TextUnformatted("No targeters this session.");
                return;
            }

            float rowHeight = 20f * scale;
            for (int i = 0; i < entries.Count; i++)
            {
                DrawTargeterRow(entries[i], rowHeight, i);
            }
        }

        private static void DrawTargeterRow(PeepingTomHandler.TargeterEntry entry, float rowHeight, int index)
        {
            float scale = ImGuiHelpers.GlobalScale;
            float width = ImGui.GetContentRegionAvail().X;
            var pos = ImGui.GetCursorScreenPos();

            ImGui.PushID((int)(entry.ContentId & 0x7FFFFFFF) ^ (int)(entry.ContentId >> 32) ^ index);
            try
            {
                if (ImGui.Selectable("##TargeterRow", false, ImGuiSelectableFlags.None, new Vector2(width, rowHeight)))
                {
                    if (!TryTargetPlayer(entry.EntityId, entry.ContentId))
                        Plugin.Instance.OpenDetailsWindow(entry.ContentId);
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    DrawTargeterTooltip(entry);
                }

                DrawTargeterContextMenu(entry);

                var dl = ImGui.GetWindowDrawList();
                if (entry.IsCurrentlyTargeting)
                {
                    dl.AddRectFilled(
                        pos,
                        new Vector2(pos.X + width, pos.Y + rowHeight - 1f * scale),
                        ImGui.ColorConvertFloat4ToU32(ColActiveTargetBg),
                        3f * scale);
                }

                float textY = pos.Y + (rowHeight - ImGui.GetTextLineHeight()) * 0.5f;
                float leftX = pos.X + 5f * scale;

                // Right-aligned small HH:mm timestamp
                string timeText = entry.TargetedAt.ToString("HH:mm");
                float timeW = ImGui.CalcTextSize(timeText).X;
                float timeX = pos.X + width - timeW - 5f * scale;
                Vector4 mutedCol = entry.IsCurrentlyTargeting
                    ? ColTextMuted
                    : new Vector4(ColTextMuted.X, ColTextMuted.Y, ColTextMuted.Z, ColTextMuted.W * 0.50f);
                dl.AddText(new Vector2(timeX, textY), ImGui.ColorConvertFloat4ToU32(mutedCol), timeText);

                // Active targeting eye dot on the left
                if (entry.IsCurrentlyTargeting)
                {
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                    {
                        string eye = FontAwesomeIcon.Eye.ToIconString();
                        var eyeSz = ImGui.CalcTextSize(eye);
                        dl.AddText(new Vector2(leftX, pos.Y + (rowHeight - eyeSz.Y) * 0.5f), ImGui.ColorConvertFloat4ToU32(ColEyeActive), eye);
                        leftX += eyeSz.X + 4f * scale;
                    }
                }

                float maxContentX = Math.Max(leftX + 16f * scale, timeX - 5f * scale);
                dl.PushClipRect(new Vector2(leftX, pos.Y), new Vector2(maxContentX, pos.Y + rowHeight), true);

                string dispName = Anonymizer.PlayerName(entry.Name);
                Vector4 nameCol = entry.IsCurrentlyTargeting
                    ? entry.NameColor
                    : new Vector4(entry.NameColor.X, entry.NameColor.Y, entry.NameColor.Z, entry.NameColor.W * 0.50f);
                dl.AddText(new Vector2(leftX, textY), ImGui.ColorConvertFloat4ToU32(nameCol), dispName);

                if (!string.IsNullOrEmpty(entry.FcTag))
                {
                    float fcX = leftX + ImGui.CalcTextSize(dispName).X + 4f * scale;
                    if (fcX + 12f * scale < maxContentX)
                        dl.AddText(new Vector2(fcX, textY), ImGui.ColorConvertFloat4ToU32(mutedCol), Anonymizer.FcTagBracketed(entry.FcTag));
                }

                dl.PopClipRect();
            }
            finally
            {
                ImGui.PopID();
            }
        }

        private static void DrawTargeterTooltip(PeepingTomHandler.TargeterEntry entry)
        {
            ImGui.BeginTooltip();

            using (ImRaii.PushColor(ImGuiCol.Text, entry.NameColor))
                ImGui.TextUnformatted($"{Anonymizer.PlayerName(entry.Name)}@{entry.WorldName}");

            if (entry.IsCurrentlyTargeting)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColEyeActive))
                    ImGui.TextUnformatted($"Currently targeting you (since {entry.TargetedAt:HH:mm})");
            }
            else
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextSecondary))
                    ImGui.TextUnformatted($"Targeted at {entry.TargetedAt:HH:mm}");
            }

            if (!string.IsNullOrEmpty(entry.FcTag))
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextSecondary))
                    ImGui.TextUnformatted($"Free Company: {Anonymizer.FcTagBracketed(entry.FcTag)}");
            }

            using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                ImGui.TextUnformatted("Left-click: Target  ·  Right-click: Actions");

            ImGui.EndTooltip();
        }

        private static void DrawTargeterContextMenu(PeepingTomHandler.TargeterEntry entry)
        {
            using var popup = ImRaii.ContextPopupItem("##TargeterCtx");
            if (!popup)
                return;

            using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                ImGui.TextUnformatted($"{Anonymizer.PlayerName(entry.Name)}@{entry.WorldName}");
            ImGui.Separator();

            if (ImGui.MenuItem("Target"))
                TryTargetPlayer(entry.EntityId, entry.ContentId);

            if (ImGui.MenuItem("Inspect Character"))
                Plugin.Instance.OpenDetailsWindow(entry.ContentId);

            using (ImRaii.Disabled(!PersistenceContext._clientState.IsLoggedIn || entry.EntityId == 0))
            {
                if (ImGui.MenuItem("Examine"))
                    ExaminePlayer(entry.EntityId);
            }

            using (ImRaii.Disabled(!PersistenceContext._clientState.IsLoggedIn))
            {
                if (ImGui.MenuItem("Open Adventure Plate"))
                    MainWindow.Instance.OpenAdventurePlate(entry.ContentId);
            }

            if (ImGui.MenuItem("Open on Lodestone"))
            {
                string url = LodestonePortraitService.GetLodestoneUrl(entry.ContentId, entry.Name, entry.WorldName);
                try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
            }

            if (ImGui.MenuItem("Copy Name@World"))
                ImGui.SetClipboardText($"{entry.Name}@{entry.WorldName}");

            ImGui.Separator();
            if (ImGui.MenuItem("Clear Session History"))
                PeepingTomHandler.Instance?.ClearSessionHistory();
        }

        private static unsafe bool TryTargetPlayer(uint entityId, ulong contentId)
        {
            if (!PersistenceContext._clientState.IsLoggedIn)
                return false;

            if (entityId != 0)
            {
                var obj = PersistenceContext._objectTable.SearchByEntityId(entityId);
                if (obj != null)
                {
                    Plugin.TargetManager.Target = obj;
                    return true;
                }
            }

            if (contentId != 0)
            {
                foreach (var obj in PersistenceContext._objectTable)
                {
                    if (obj is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter)
                    {
                        var bc = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)obj.Address;
                        if (bc != null && bc->ContentId == contentId)
                        {
                            Plugin.TargetManager.Target = obj;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static unsafe void ExaminePlayer(uint entityId)
        {
            if (entityId == 0)
                return;

            var agent = AgentInspect.Instance();
            if (agent != null)
                agent->ExamineCharacter(entityId, false);
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }
    }
}
