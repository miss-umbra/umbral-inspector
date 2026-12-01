using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using UmbraInspector.Database;
using UmbraInspector.Handlers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;

namespace UmbraInspector.GUI
{
    public class NearbyPlayersWindow : Window, IDisposable
    {
        private const string WindowId = "###UmbraInspectorNearby";
        private static NearbyPlayersWindow _instance = null!;
        public static NearbyPlayersWindow Instance => _instance;

        // Existing FFXIV communication range thresholds (preserved exactly)
        private const float SayRangeMeters = 20f;
        private const float YellRangeMeters = 100f;
        private const long SnapshotRefreshIntervalMs = 250;
        private const long SyncIpcPollIntervalMs = 2000;

        // Dedicated color tokens harmonized with the modernized UmbraInspector dark violet theme
        private static readonly Vector4 ColWindowBg = new(0.075f, 0.064f, 0.118f, 0.50f);
        private static readonly Vector4 ColToolbarBg = new(0.105f, 0.090f, 0.165f, 0.86f);
        private static readonly Vector4 ColGroupBg = new(0.125f, 0.106f, 0.195f, 0.72f);
        private static readonly Vector4 ColRowHover = new(0.200f, 0.165f, 0.315f, 0.65f);
        private static readonly Vector4 ColRowActive = new(0.275f, 0.220f, 0.435f, 0.80f);
        private static readonly Vector4 ColSeparator = new(0.285f, 0.235f, 0.445f, 0.38f);
        private static readonly Vector4 ColTextPrimary = new(0.950f, 0.942f, 0.980f, 1.0f);
        private static readonly Vector4 ColTextSecondary = new(0.675f, 0.642f, 0.795f, 1.0f);
        private static readonly Vector4 ColTextDimmed = new(0.620f, 0.595f, 0.720f, 0.85f);
        private static readonly Vector4 ColTextMuted = new(0.510f, 0.485f, 0.610f, 1.0f);
        private static readonly Vector4 ColAccent = new(0.715f, 0.575f, 0.965f, 1.0f);
        private static readonly Vector4 ColAccentBg = new(0.410f, 0.300f, 0.680f, 0.52f);
        private static readonly Vector4 ColSayRange = new(0.48f, 0.80f, 1.0f, 1.0f);
        private static readonly Vector4 ColYellRange = new(0.26f, 0.52f, 0.92f, 0.6f);
        private static readonly Vector4 ColOutOfRange = new(0.52f, 0.50f, 0.60f, 1.0f);
        private static readonly Vector4 ColSynced = new(0.36f, 0.86f, 0.54f, 1.0f);
        private static readonly Vector4 ColNotes = new(0.96f, 0.78f, 0.32f, 1.0f);
        private static readonly Vector4 ColFavorite = new(0.92f, 0.42f, 0.78f, 1.0f);
        private static readonly Vector4 ColDestructive = new(0.62f, 0.18f, 0.24f, 0.88f);

        private enum NearbySortMode
        {
            Distance = 0,
            Name = 1,
        }

        private string _searchInput = string.Empty;
        private NearbySortMode _sortMode = NearbySortMode.Distance;
        private bool _trackedOnly;
        private long _selectedCategoryFilterId = -1; // -1 = All, 0 = Uncategorized, >0 = specific category
        private bool _isMinimized;

        // Per-session group collapse states (key: Sticky Category.Id, or 0 for Others; absent => expanded by default)
        private readonly Dictionary<long, bool> _groupExpanded = new();

        // Throttled snapshot & flattened list for ImGuiListClipper
        private readonly List<NearbyEntry> _rawSnapshot = new();
        private readonly List<VisibleRow> _visibleRows = new();
        private int _totalNearbyCount;
        private int _visiblePlayerCount;
        private long _lastSnapshotTicks;
        private bool _forceRebuild = true;

        private HashSet<nint> _syncedAddresses = new();
        private long _lastSyncIpcPollTicks;
        private static readonly string[] SyncIpcEndpoints =
        [
            "PlayerSync.GetHandledAddresses",
            "MareSynchronos.GetHandledAddresses",
            "MareSempiterne.GetHandledAddresses",
        ];

        private Configuration Config => Plugin.Instance.Configuration;

        public NearbyPlayersWindow() : base($"Nearby Players{WindowId}", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
        {
            _instance = this;

            // Clamp legacy sort modes (e.g. old 2=Alts / 3=Category) cleanly to Distance (default) or Name
            _sortMode = Config.NearbySortMode == 1 ? NearbySortMode.Name : NearbySortMode.Distance;
            _trackedOnly = Config.NearbyTrackedOnly;
            _selectedCategoryFilterId = Config.NearbyCategoryFilterId;

            ShowCloseButton = false;
            AllowBackgroundBlur = false;
            BgAlpha = 0.50f;
            RespectCloseHotkey = false;
            IsTopMost = Config.NearbyAlwaysOnTop;

            Size = new Vector2(280, 600);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(250, 140),
                MaximumSize = new Vector2(700, 1200)
            };

            IsOpen = Config.ShowNearbyWindow;
        }

        public override bool DrawConditions()
        {
            var handler = PeepingTomHandler.Instance;
            if (handler != null && !handler.ShouldDrawWindow(
                Config.NearbyShowInCombat,
                Config.NearbyShowInInstance,
                Config.NearbyShowInCutscene))
            {
                return false;
            }

            return true;
        }

        public override void PreDraw()
        {
            float scale = ImGuiHelpers.GlobalScale;
            IsTopMost = Config.NearbyAlwaysOnTop;

            if (_isMinimized)
            {
                SizeConstraints = new WindowSizeConstraints
                {
                    MinimumSize = new Vector2(220, 34 * scale),
                    MaximumSize = new Vector2(700, 38 * scale)
                };
            }
            else
            {
                SizeConstraints = new WindowSizeConstraints
                {
                    MinimumSize = new Vector2(250, 140),
                    MaximumSize = new Vector2(700, 1200)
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
            _forceRebuild = true;
            if (!Config.ShowNearbyWindow)
            {
                Config.ShowNearbyWindow = true;
                Config.Save();
            }
        }

        public override void OnClose()
        {
            base.OnClose();
            if (Config.ShowNearbyWindow)
            {
                Config.ShowNearbyWindow = false;
                Config.Save();
            }
        }

        public void RequestRefresh()
        {
            _forceRebuild = true;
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

            DrawWidgetHeader();

            if (_isMinimized)
                return;

            if (!PersistenceContext._clientState.IsLoggedIn)
            {
                ImGuiHelpers.ScaledDummy(8f);
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                    ImGui.TextUnformatted("Not logged in.");
                return;
            }

            RefreshSyncedAddressesIfNeeded();
            UpdateSnapshotIfNeeded();

            DrawFilterToolbar();
            DrawSortingControls();
            DrawSubtleSeparator();

            float availY = ImGui.GetContentRegionAvail().Y;
            float dockedHeight = PeepingTomWindow.CalculateDockedHeight(availY);
            float listHeight = dockedHeight > 0f ? Math.Max(40f * scale, availY - dockedHeight) : 0f;

            DrawPlayerGroups(listHeight);

            if (dockedHeight > 0f)
                PeepingTomWindow.DrawDockedSection(dockedHeight);
        }

        private void DrawWidgetHeader()
        {
            float scale = ImGuiHelpers.GlobalScale;

            // Left: Icon + compact title + total nearby count
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, ColAccent))
                ImGui.TextUnformatted(FontAwesomeIcon.Users.ToIconString());

            ImGui.SameLine(0, 6f * scale);
            using (ImRaii.PushColor(ImGuiCol.Text, ColTextPrimary))
                ImGui.TextUnformatted("Nearby");

            if (PersistenceContext._clientState.IsLoggedIn)
            {
                ImGui.SameLine(0, 5f * scale);
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                    ImGui.TextUnformatted($"({_totalNearbyCount})");
            }

            // Right-aligned compact header actions: (optional Eye when detached), Pin, Main Window, Settings, Collapse, Close
            bool showDetachedEye = Config.PeepingTomDetached;
            int btnCount = showDetachedEye ? 6 : 5;
            float btnW = 21f * scale;
            float gap = 3f * scale;
            float totalRightW = btnW * btnCount + gap * (btnCount - 1);
            float contentRight = ImGui.GetWindowContentRegionMax().X;
            ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + 4f * scale, contentRight - totalRightW));

            using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(4f * scale, 2.5f * scale)))
            {
                if (showDetachedEye)
                {
                    bool ptOpen = PeepingTomWindow.Instance.IsOpen;
                    using (ImRaii.PushColor(ImGuiCol.Text, ptOpen ? ColAccent : ColTextMuted))
                    {
                        if (ImGuiComponents.IconButton("##NearbyPeeping", FontAwesomeIcon.Eye))
                            PeepingTomWindow.Instance.IsOpen = !ptOpen;
                    }
                    Utils.SetHoverTooltip(ptOpen ? "Hide detached Targeters window" : "Show detached Targeters window");
                    ImGui.SameLine(0, gap);
                }

                // Always-on-top pin toggle
                bool pinned = Config.NearbyAlwaysOnTop;
                using (ImRaii.PushColor(ImGuiCol.Text, pinned ? ColAccent : ColTextMuted))
                {
                    if (ImGuiComponents.IconButton("##NearbyPin", FontAwesomeIcon.Thumbtack))
                    {
                        Config.NearbyAlwaysOnTop = !pinned;
                        IsTopMost = Config.NearbyAlwaysOnTop;
                        Config.Save();
                    }
                }
                Utils.SetHoverTooltip(pinned ? "Always on top: ON (click to disable)" : "Always on top: OFF (click to enable)");

                ImGui.SameLine(0, gap);
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextSecondary))
                {
                    if (ImGuiComponents.IconButton("##NearbyMain", FontAwesomeIcon.Database))
                        MainWindow.Instance.IsOpen = true;
                }
                Utils.SetHoverTooltip("Open Umbral Inspector Main Window");

                ImGui.SameLine(0, gap);
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextSecondary))
                {
                    if (ImGuiComponents.IconButton("##NearbyCfg", FontAwesomeIcon.Cog))
                        SettingsWindow.Instance.IsOpen = true;
                }
                Utils.SetHoverTooltip("Open Settings");

                ImGui.SameLine(0, gap);
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextSecondary))
                {
                    if (ImGuiComponents.IconButton("##NearbyMin", _isMinimized ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronUp))
                        _isMinimized = !_isMinimized;
                }
                Utils.SetHoverTooltip(_isMinimized ? "Expand widget" : "Collapse widget");

                ImGui.SameLine(0, gap);
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextSecondary))
                using (ImRaii.PushColor(ImGuiCol.ButtonHovered, ColDestructive))
                {
                    if (ImGuiComponents.IconButton("##NearbyClose", FontAwesomeIcon.Times))
                        IsOpen = false;
                }
                Utils.SetHoverTooltip("Close");
            }
        }

        private void DrawFilterToolbar()
        {
            float scale = ImGuiHelpers.GlobalScale;
            float avail = ImGui.GetContentRegionAvail().X;
            float catComboW = Math.Clamp(avail * 0.34f, 84f * scale, 124f * scale);
            float clearW = string.IsNullOrEmpty(_searchInput) ? 0f : 22f * scale;
            float searchW = Math.Max(80f * scale, avail - catComboW - clearW - (clearW > 0f ? 8f : 5f) * scale);

            using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(6f * scale, 3f * scale)))
            {
                ImGui.SetNextItemWidth(searchW);
                if (ImGui.InputTextWithHint("##NearbySearch", "Search player, FC, tag...", ref _searchInput, 48))
                    _forceRebuild = true;

                if (!string.IsNullOrEmpty(_searchInput))
                {
                    ImGui.SameLine(0, 3f * scale);
                    if (ImGuiComponents.IconButton("##NearbyClearSearch", FontAwesomeIcon.Times))
                    {
                        _searchInput = string.Empty;
                        _forceRebuild = true;
                    }
                    Utils.SetHoverTooltip("Clear search");
                }

                ImGui.SameLine(0, 5f * scale);
                ImGui.SetNextItemWidth(catComboW);
                string currentCatLabel = GetCategoryFilterLabel(_selectedCategoryFilterId);
                using (var combo = ImRaii.Combo("##NearbyCatFilter", currentCatLabel))
                {
                    if (combo)
                    {
                        if (ImGui.Selectable("All Categories", _selectedCategoryFilterId == -1))
                            SetCategoryFilter(-1);

                        if (ImGui.Selectable("Uncategorized", _selectedCategoryFilterId == 0))
                            SetCategoryFilter(0);

                        var allCats = PersistenceContext._allCategories;
                        if (allCats.Count > 0)
                        {
                            ImGui.Separator();
                            for (int i = 0; i < allCats.Count; i++)
                            {
                                var cat = allCats[i];
                                var col = Utils.GetUiColor(cat.Color, ColTextPrimary);
                                using (ImRaii.PushColor(ImGuiCol.Text, col))
                                {
                                    if (ImGui.Selectable($"{cat.Name}##CatOpt{cat.Id}", _selectedCategoryFilterId == cat.Id))
                                        SetCategoryFilter(cat.Id);
                                }
                            }
                        }
                    }
                }
                Utils.SetHoverTooltip("Filter by category");
            }
        }

        private void DrawSortingControls()
        {
            float scale = ImGuiHelpers.GlobalScale;

            using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(5f * scale, 2f * scale)))
            {
                // Tracked-only toggle
                if (ImGui.Checkbox("Tracked##NearbyTracked", ref _trackedOnly))
                {
                    Config.NearbyTrackedOnly = _trackedOnly;
                    Config.Save();
                    _forceRebuild = true;
                }
                Utils.SetHoverTooltip("Show only players with categories, tags, notes, favorites, or linked alts.");

                ImGui.SameLine(0, 8f * scale);

                // Compact Distance / Name segmented selector
                if (DrawSortPill("Dist", _sortMode == NearbySortMode.Distance, "SortDist"))
                {
                    _sortMode = NearbySortMode.Distance;
                    Config.NearbySortMode = (int)_sortMode;
                    Config.Save();
                    _forceRebuild = true;
                }
                Utils.SetHoverTooltip("Sort closest first within each group");

                ImGui.SameLine(0, 2f * scale);
                if (DrawSortPill("Name", _sortMode == NearbySortMode.Name, "SortName"))
                {
                    _sortMode = NearbySortMode.Name;
                    Config.NearbySortMode = (int)_sortMode;
                    Config.Save();
                    _forceRebuild = true;
                }
                Utils.SetHoverTooltip("Sort alphabetically within each group");

                // Right-aligned subtle visible player count
                string countText = _visiblePlayerCount == _totalNearbyCount
                    ? $"{_visiblePlayerCount}"
                    : $"{_visiblePlayerCount}/{_totalNearbyCount}";
                float countW = ImGui.CalcTextSize(countText).X;
                float contentRight = ImGui.GetWindowContentRegionMax().X;
                if (contentRight - ImGui.GetCursorPosX() > countW + 8f * scale)
                {
                    ImGui.SameLine(contentRight - countW);
                    using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                        ImGui.TextUnformatted(countText);
                    Utils.SetHoverTooltip($"Showing {_visiblePlayerCount} of {_totalNearbyCount} nearby players");
                }
            }
        }

        private static bool DrawSortPill(string label, bool active, string id)
        {
            float scale = ImGuiHelpers.GlobalScale;
            using (ImRaii.PushColor(ImGuiCol.Button, active ? ColAccentBg : ColToolbarBg))
            using (ImRaii.PushColor(ImGuiCol.ButtonHovered, active ? ColAccentBg : ColRowHover))
            using (ImRaii.PushColor(ImGuiCol.Text, active ? ColTextPrimary : ColTextSecondary))
            using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(6f * scale, 2f * scale)))
            {
                return ImGui.Button($"{label}##{id}");
            }
        }

        private void DrawPlayerGroups(float height = 0f)
        {
            float scale = ImGuiHelpers.GlobalScale;

            using var child = ImRaii.Child("##NearbyListScroll", new Vector2(0f, height), false, ImGuiWindowFlags.AlwaysVerticalScrollbar);
            if (!child)
                return;

            if (_visibleRows.Count == 0)
            {
                ImGuiHelpers.ScaledDummy(8f);
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                {
                    string emptyMsg = _totalNearbyCount == 0
                        ? "No other players nearby."
                        : "No players match the current filter.";
                    ImGui.TextUnformatted(emptyMsg);
                }
                return;
            }

            float rowHeight = 22f * scale;
            unsafe
            {
                var clipper = new ImGuiListClipper();
                clipper.Begin(_visibleRows.Count, rowHeight);
                try
                {
                    while (clipper.Step())
                    {
                        for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                        {
                            var row = _visibleRows[i];
                            if (row.IsGroupHeader)
                                DrawGroupHeader(row, rowHeight);
                            else if (row.Player != null)
                                DrawPlayerRow(row.Player, rowHeight);
                        }
                    }
                }
                finally
                {
                    clipper.End();
                }
            }
        }

        private void DrawGroupHeader(VisibleRow header, float rowHeight)
        {
            float scale = ImGuiHelpers.GlobalScale;
            float width = ImGui.GetContentRegionAvail().X;
            var pos = ImGui.GetCursorScreenPos();
            bool expanded = IsGroupExpanded(header.GroupId);

            ImGui.PushID((int)(header.GroupId ^ 0x5A5A5A));
            try
            {
                if (ImGui.InvisibleButton("##GrpHdr", new Vector2(width, rowHeight)))
                {
                    _groupExpanded[header.GroupId] = !expanded;
                    _forceRebuild = true;
                }

                bool hovered = ImGui.IsItemHovered();
                if (hovered)
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

                var dl = ImGui.GetWindowDrawList();
                var bg = hovered ? ColRowHover : ColGroupBg;
                dl.AddRectFilled(pos, new Vector2(pos.X + width, pos.Y + rowHeight - 2f * scale), ImGui.ColorConvertFloat4ToU32(bg), 4f * scale);

                // Subtle left color accent bar for categorized groups
                if (header.GroupId > 0)
                {
                    dl.AddRectFilled(
                        new Vector2(pos.X, pos.Y + 2f * scale),
                        new Vector2(pos.X + 2.5f * scale, pos.Y + rowHeight - 4f * scale),
                        ImGui.ColorConvertFloat4ToU32(header.GroupColor),
                        2f * scale);
                }

                float textY = pos.Y + (rowHeight - 2f * scale - ImGui.GetTextLineHeight()) * 0.5f;
                float cursorX = pos.X + 7f * scale;

                string chev = (expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight).ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var chevSize = ImGui.CalcTextSize(chev);
                    dl.AddText(new Vector2(cursorX, pos.Y + (rowHeight - 2f * scale - chevSize.Y) * 0.5f), ImGui.ColorConvertFloat4ToU32(ColTextMuted), chev);
                    cursorX += chevSize.X + 5f * scale;
                }

                var labelCol = header.GroupId > 0 ? header.GroupColor : ColTextSecondary;
                dl.AddText(new Vector2(cursorX, textY), ImGui.ColorConvertFloat4ToU32(labelCol), header.GroupTitle);

                string countBadge = header.GroupCount.ToString();
                float countW = ImGui.CalcTextSize(countBadge).X;
                dl.AddText(new Vector2(pos.X + width - countW - 7f * scale, textY), ImGui.ColorConvertFloat4ToU32(ColTextMuted), countBadge);
            }
            finally
            {
                ImGui.PopID();
            }
        }

        private void DrawPlayerRow(NearbyEntry entry, float rowHeight)
        {
            float scale = ImGuiHelpers.GlobalScale;
            float width = ImGui.GetContentRegionAvail().X;
            var pos = ImGui.GetCursorScreenPos();

            // Stable ID from ContentId (never display name)
            ImGui.PushID((int)(entry.ContentId & 0x7FFFFFFF) ^ (int)(entry.ContentId >> 32));
            try
            {
                // Full-row selectable hit area
                if (ImGui.Selectable("##PlayerRow", false, ImGuiSelectableFlags.None, new Vector2(width, rowHeight)))
                {
                    Plugin.Instance.OpenDetailsWindow(entry.ContentId);
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    DrawPlayerTooltip(entry);
                }

                DrawPlayerContextMenu(entry);

                // Draw compact row content directly over the selectable using clean layout math (zero extra layout overhead)
                var dl = ImGui.GetWindowDrawList();
                float textY = pos.Y + (rowHeight - ImGui.GetTextLineHeight()) * 0.5f;
                float leftX = pos.X + 6f * scale;

                // Right side: numeric distance (right-aligned, colored by /say, /yell, or out of range)
                string distText = $"{entry.Distance:F0}m";
                float distW = ImGui.CalcTextSize(distText).X;
                float rightX = pos.X + width - 6f * scale;
                float distX = rightX - distW;
                Vector4 distColor = GetDistanceColor(entry.Distance);
                dl.AddText(new Vector2(distX, textY), ImGui.ColorConvertFloat4ToU32(distColor), distText);

                // Compact status icons right before distance (right-to-left)
                float iconRightX = distX - 6f * scale;
                if (entry.IsSynced)
                {
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                        iconRightX = DrawRightIcon(dl, FontAwesomeIcon.Sync, ColSynced, iconRightX, pos.Y, rowHeight, scale);
                }
                if (!string.IsNullOrWhiteSpace(entry.Notes))
                {
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                        iconRightX = DrawRightIcon(dl, FontAwesomeIcon.StickyNote, ColNotes, iconRightX, pos.Y, rowHeight, scale);
                }
                if (entry.AltCount > 1)
                {
                    // Draw alt count number + Users icon
                    string altNum = entry.AltCount.ToString();
                    float numW = ImGui.CalcTextSize(altNum).X;
                    float numX = iconRightX - numW;
                    dl.AddText(new Vector2(numX, textY), ImGui.ColorConvertFloat4ToU32(ColSynced), altNum);
                    iconRightX = numX - 2f * scale;

                    using (ImRaii.PushFont(UiBuilder.IconFont))
                        iconRightX = DrawRightIcon(dl, FontAwesomeIcon.Users, ColSynced, iconRightX, pos.Y, rowHeight, scale);
                }
                if (entry.IsFavorited)
                {
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                        iconRightX = DrawRightIcon(dl, FontAwesomeIcon.Star, ColFavorite, iconRightX, pos.Y, rowHeight, scale);
                }

                // Optional leading category/player custom icon
                if (!string.IsNullOrEmpty(entry.EffectiveIcon))
                {
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                    {
                        var iconSize = ImGui.CalcTextSize(entry.EffectiveIcon);
                        dl.AddText(new Vector2(leftX, pos.Y + (rowHeight - iconSize.Y) * 0.5f), ImGui.ColorConvertFloat4ToU32(entry.NameColor), entry.EffectiveIcon);
                        leftX += iconSize.X + 4f * scale;
                    }
                }

                // Player Name + colored tag dots + muted grey FC tag, all clipped cleanly before indicators + distance
                float maxContentX = Math.Max(leftX + 20f * scale, iconRightX - 4f * scale);
                dl.PushClipRect(new Vector2(leftX, pos.Y), new Vector2(maxContentX, pos.Y + rowHeight), true);

                string dispName = Anonymizer.PlayerName(entry.Name);
                dl.AddText(new Vector2(leftX, textY), ImGui.ColorConvertFloat4ToU32(entry.NameColor), dispName);
                float cursorX = leftX + ImGui.CalcTextSize(dispName).X;

                // Small colored dots representing player tags
                if (entry.Tags is { Count: > 0 })
                {
                    float dotR = 2.8f * scale;
                    float dotY = pos.Y + rowHeight * 0.5f;
                    cursorX += 5f * scale;
                    int maxDots = Math.Min(entry.Tags.Count, 5);
                    for (int t = 0; t < maxDots && cursorX + dotR < maxContentX; t++)
                    {
                        var tagCol = Utils.GetUiColor(entry.Tags[t].Color, ColAccent);
                        dl.AddCircleFilled(new Vector2(cursorX + dotR, dotY), dotR, ImGui.ColorConvertFloat4ToU32(tagCol), 12);
                        cursorX += dotR * 2f + 2.5f * scale;
                    }
                }

                // Small muted grey FC tag
                if (!string.IsNullOrEmpty(entry.FcTag) && cursorX + 12f * scale < maxContentX)
                {
                    cursorX += 5f * scale;
                    dl.AddText(new Vector2(cursorX, textY), ImGui.ColorConvertFloat4ToU32(ColTextMuted), Anonymizer.FcTagBracketed(entry.FcTag));
                }

                dl.PopClipRect();
            }
            finally
            {
                ImGui.PopID();
            }
        }

        private static float DrawRightIcon(ImDrawListPtr dl, FontAwesomeIcon icon, Vector4 color, float rightEdgeX, float rowY, float rowH, float scale)
        {
            string glyph = icon.ToIconString();
            var size = ImGui.CalcTextSize(glyph);
            float x = rightEdgeX - size.X;
            float y = rowY + (rowH - size.Y) * 0.5f;
            dl.AddText(new Vector2(x, y), ImGui.ColorConvertFloat4ToU32(color), glyph);
            return x - 4f * scale;
        }

        private static void DrawPlayerTooltip(NearbyEntry entry)
        {
            ImGui.BeginTooltip();

            using (ImRaii.PushColor(ImGuiCol.Text, entry.NameColor))
                ImGui.TextUnformatted($"{Anonymizer.PlayerName(entry.Name)}@{entry.WorldName}");

            string rangeLabel = entry.Distance <= SayRangeMeters
                ? "/say range"
                : (entry.Distance <= YellRangeMeters ? "/yell range" : "Outside comm range");

            using (ImRaii.PushColor(ImGuiCol.Text, GetDistanceColor(entry.Distance)))
                ImGui.TextUnformatted($"{entry.Distance:F1}m ({rangeLabel})");

            if (!string.IsNullOrEmpty(entry.FcTag))
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextSecondary))
                    ImGui.TextUnformatted($"Free Company: {Anonymizer.FcTagBracketed(entry.FcTag)}");
            }

            if (entry.AltCount > 1)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColSynced))
                    ImGui.TextUnformatted($"Linked characters: {entry.AltCount}");
            }

            if (entry.Tags is { Count: > 0 })
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColAccent))
                    ImGui.TextUnformatted($"Tags: {string.Join(" ", entry.Tags.Select(t => $"#{t.Name}"))}");
            }

            if (entry.IsSynced)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColSynced))
                    ImGui.TextUnformatted("Status: Actively synced (PSync/Mare)");
            }

            if (!string.IsNullOrWhiteSpace(entry.PSyncId))
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ColTextSecondary))
                    ImGui.TextUnformatted($"PSync ID: {entry.PSyncId}");
            }

            if (!string.IsNullOrWhiteSpace(entry.Notes))
            {
                ImGui.Separator();
                using (ImRaii.PushColor(ImGuiCol.Text, ColNotes))
                    ImGui.TextWrapped(entry.Notes);
            }

            using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                ImGui.TextUnformatted("Left-click: Inspect  ·  Right-click: Actions");

            ImGui.EndTooltip();
        }

        private void DrawPlayerContextMenu(NearbyEntry entry)
        {
            using var popup = ImRaii.ContextPopupItem("##PlayerCtx");
            if (!popup)
                return;

            using (ImRaii.PushColor(ImGuiCol.Text, ColTextMuted))
                ImGui.TextUnformatted($"{Anonymizer.PlayerName(entry.Name)}@{entry.WorldName}");
            ImGui.Separator();

            if (ImGui.MenuItem("Inspect Character"))
                Plugin.Instance.OpenDetailsWindow(entry.ContentId);

            using (ImRaii.Disabled(!PersistenceContext._clientState.IsLoggedIn || entry.EntityId == 0))
            {
                if (ImGui.MenuItem("Target"))
                    TargetPlayer(entry.EntityId);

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

            long favKey = (long)entry.ContentId;
            if (ImGui.MenuItem(entry.IsFavorited ? "Remove Favorite" : "Add Favorite"))
            {
                if (entry.IsFavorited)
                {
                    Config.FavoritedPlayer.TryRemove(favKey, out _);
                }
                else
                {
                    ulong? accId = PersistenceContext._playerCache.TryGetValue(entry.ContentId, out var c) ? c.AccountId : null;
                    Config.FavoritedPlayer.GetOrAdd(favKey, new Configuration.CachedFavoritedPlayer
                    {
                        AccountId = accId,
                        Name = entry.Name,
                    });
                }
                Config.Save();
                _forceRebuild = true;
            }

            using (var alertMenu = ImRaii.Menu("Proximity Alert"))
            {
                if (alertMenu)
                {
                    int current = PersistenceContext._playerCache.TryGetValue(entry.ContentId, out var c) ? c.ProximityAlertOverride : 0;
                    if (ImGui.MenuItem("Inherit Category", string.Empty, current == 0))
                    {
                        ulong cid = entry.ContentId;
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            PersistenceContext.UpdatePlayerAlertOverride(cid, 0);
                            Plugin.Instance.RefreshOpenDetailsWindows();
                        });
                    }
                    if (ImGui.MenuItem("Always Alert", string.Empty, current == 1))
                    {
                        ulong cid = entry.ContentId;
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            PersistenceContext.UpdatePlayerAlertOverride(cid, 1);
                            Plugin.Instance.RefreshOpenDetailsWindows();
                        });
                    }
                    if (ImGui.MenuItem("Mute Alert", string.Empty, current == 2))
                    {
                        ulong cid = entry.ContentId;
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            PersistenceContext.UpdatePlayerAlertOverride(cid, 2);
                            Plugin.Instance.RefreshOpenDetailsWindows();
                        });
                    }
                }
            }

            using (var catMenu = ImRaii.Menu("Categories"))
            {
                if (catMenu)
                {
                    var allCategories = PersistenceContext._allCategories;
                    if (allCategories.Count == 0)
                    {
                        ImGui.TextDisabled("No categories configured");
                    }
                    else
                    {
                        for (int i = 0; i < allCategories.Count; i++)
                        {
                            var cat = allCategories[i];
                            bool hasCat = entry.Categories != null && entry.Categories.Any(c => c.Id == cat.Id);
                            var catCol = Utils.GetUiColor(cat.Color, ColTextPrimary);
                            using (ImRaii.PushColor(ImGuiCol.Text, catCol))
                            {
                                if (ImGui.MenuItem($"{cat.Name}##CtxCat{cat.Id}", string.Empty, hasCat))
                                {
                                    ulong cid = entry.ContentId;
                                    long catId = cat.Id;
                                    bool remove = hasCat;
                                    _ = System.Threading.Tasks.Task.Run(() =>
                                    {
                                        if (remove)
                                            PersistenceContext.RemoveCategoryFromPlayer(cid, catId);
                                        else
                                            PersistenceContext.AddCategoryToPlayer(cid, catId);

                                        MainWindow.Instance.InvalidateSearchCache();
                                        Plugin.Instance.RefreshOpenDetailsWindows();
                                        NameplateHandler.RequestRedraw();
                                        _forceRebuild = true;
                                    });
                                }
                            }
                        }
                    }

                    ImGui.Separator();
                    if (ImGui.MenuItem("Manage Categories..."))
                        CategoryTagManagerWindow.Instance.OpenToTab(tagsTab: false);
                }
            }

            using (var tagMenu = ImRaii.Menu("Tags"))
            {
                if (tagMenu)
                {
                    var allTags = PersistenceContext._allTags;
                    if (allTags.Count == 0)
                    {
                        ImGui.TextDisabled("No tags configured");
                    }
                    else
                    {
                        for (int i = 0; i < allTags.Count; i++)
                        {
                            var tag = allTags[i];
                            bool hasTag = entry.Tags != null && entry.Tags.Any(t => t.Id == tag.Id);
                            var tagCol = Utils.GetUiColor(tag.Color, ColAccent);
                            using (ImRaii.PushColor(ImGuiCol.Text, tagCol))
                            {
                                if (ImGui.MenuItem($"#{tag.Name}##CtxTag{tag.Id}", string.Empty, hasTag))
                                {
                                    ulong cid = entry.ContentId;
                                    long tagId = tag.Id;
                                    bool remove = hasTag;
                                    _ = System.Threading.Tasks.Task.Run(() =>
                                    {
                                        if (remove)
                                            PersistenceContext.RemoveTagFromPlayer(cid, tagId);
                                        else
                                            PersistenceContext.AddTagToPlayer(cid, tagId);

                                        MainWindow.Instance.InvalidateSearchCache();
                                        Plugin.Instance.RefreshOpenDetailsWindows();
                                        _forceRebuild = true;
                                    });
                                }
                            }
                        }
                    }

                    ImGui.Separator();
                    if (ImGui.MenuItem("Manage Tags..."))
                        CategoryTagManagerWindow.Instance.OpenToTab(tagsTab: true);
                }
            }
        }

        public void RequestRebuild()
        {
            _forceRebuild = true;
        }

        private unsafe void UpdateSnapshotIfNeeded()
        {
            long now = Environment.TickCount64;
            if (!_forceRebuild && (now - _lastSnapshotTicks) < SnapshotRefreshIntervalMs)
                return;

            _lastSnapshotTicks = now;
            _forceRebuild = false;

            _rawSnapshot.Clear();

            var localPlayer = PersistenceContext._objectTable.LocalPlayer;
            Vector3 localPos = localPlayer?.Position ?? Vector3.Zero;
            ulong localCid = PersistenceContext._playerState.ContentId;

            foreach (var obj in PersistenceContext._objectTable)
            {
                if (obj is not IPlayerCharacter playerChar)
                    continue;

                var bc = (Character*)obj.Address;
                if (bc == null || bc->ContentId == 0)
                    continue;

                ulong cid = bc->ContentId;
                if (cid == localCid)
                    continue;

                string name = bc->NameString;
                PersistenceContext._playerCache.TryGetValue(cid, out var cachedPlayer);
                string fcTag = playerChar.CompanyTag.TextValue.Trim();
                if (string.IsNullOrEmpty(fcTag) && cachedPlayer != null && !string.IsNullOrEmpty(cachedPlayer.FreeCompanyTag))
                    fcTag = cachedPlayer.FreeCompanyTag;

                PersistenceContext._playerCategoriesCache.TryGetValue(cid, out var categories);
                PersistenceContext._playerTagsCache.TryGetValue(cid, out var tags);

                int altCount = PersistenceContext.GetLinkedCharacterCount(cid);
                float dist = localPlayer != null ? Vector3.Distance(localPos, obj.Position) : 0f;
                bool hasManualMetadata = !string.IsNullOrWhiteSpace(cachedPlayer?.Notes)
                    || (categories is { Count: > 0 })
                    || (tags is { Count: > 0 });
                uint customColor = cachedPlayer?.CustomColor ?? 0;
                uint effectiveColorId = customColor != 0
                    ? customColor
                    : (categories?.FirstOrDefault(c => c.Color != 0)?.Color ?? 0);
                Vector4 fallbackNameColor = hasManualMetadata ? ColTextPrimary : ColTextDimmed;
                Vector4 nameColor = effectiveColorId != 0
                    ? Utils.GetUiColor(effectiveColorId, fallbackNameColor)
                    : fallbackNameColor;

                string? effectiveIcon = !string.IsNullOrEmpty(cachedPlayer?.CustomIcon)
                    ? cachedPlayer!.CustomIcon
                    : categories?.FirstOrDefault(c => !string.IsNullOrEmpty(c.Icon))?.Icon;

                _rawSnapshot.Add(new NearbyEntry
                {
                    ContentId = cid,
                    EntityId = playerChar.EntityId,
                    Name = name,
                    HomeWorldId = bc->HomeWorld,
                    WorldName = Utils.GetWorldName(bc->HomeWorld),
                    FcTag = fcTag,
                    Distance = dist,
                    AltCount = altCount,
                    Notes = cachedPlayer?.Notes,
                    PSyncId = cachedPlayer?.PSyncId,
                    IsSynced = _syncedAddresses.Contains(obj.Address),
                    IsFavorited = Config.FavoritedPlayer.ContainsKey((long)cid),
                    NameColor = nameColor,
                    EffectiveIcon = effectiveIcon,
                    Categories = categories,
                    Tags = tags,
                });
            }

            _totalNearbyCount = _rawSnapshot.Count;
            BuildVisiblePlayerGroups();
        }

        private void BuildVisiblePlayerGroups()
        {
            _visibleRows.Clear();
            _visiblePlayerCount = 0;

            string search = _searchInput.Trim().ToLowerInvariant();
            string cleanFc = search.Trim('<', '>');

            // Group players deterministically by highest-priority sticky category (Rank asc, Name asc);
            // non-sticky categories and uncategorized players are grouped together under "Others" (key 0).
            // Each player appears in at most ONE group.
            var grouped = new Dictionary<long, (Category? Category, List<NearbyEntry> Players)>();

            for (int i = 0; i < _rawSnapshot.Count; i++)
            {
                var entry = _rawSnapshot[i];

                if (_trackedOnly && !IsTrackedEntry(entry))
                    continue;

                if (_selectedCategoryFilterId == 0 && entry.PrimaryCategory != null)
                    continue;
                if (_selectedCategoryFilterId > 0 && (entry.Categories == null || !entry.Categories.Any(c => c.Id == _selectedCategoryFilterId)))
                    continue;

                if (!string.IsNullOrEmpty(search) && !MatchesSearch(entry, search, cleanFc))
                    continue;

                var stickyCat = entry.StickyCategory;
                long groupKey = stickyCat?.Id ?? 0;
                if (!grouped.TryGetValue(groupKey, out var bucket))
                {
                    bucket = (stickyCat, new List<NearbyEntry>());
                    grouped[groupKey] = bucket;
                }
                bucket.Players.Add(entry);
                _visiblePlayerCount++;
            }

            if (grouped.Count == 0)
                return;

            // Sort groups: sticky category groups first by Category.Rank asc then Category.Name asc; Others (0) ALWAYS last.
            var orderedGroups = grouped.Values
                .OrderBy(g => g.Category == null ? 1 : 0)
                .ThenBy(g => g.Category?.Rank ?? int.MaxValue)
                .ThenBy(g => g.Category?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase);

            foreach (var (category, players) in orderedGroups)
            {
                if (players.Count == 0)
                    continue;

                players.Sort(ComparePlayers);

                long groupId = category?.Id ?? 0;
                string title = category?.Name ?? "Others";
                Vector4 groupColor = category != null && category.Color != 0
                    ? Utils.GetUiColor(category.Color, ColAccent)
                    : ColTextSecondary;

                _visibleRows.Add(new VisibleRow
                {
                    IsGroupHeader = true,
                    GroupId = groupId,
                    GroupTitle = title,
                    GroupCount = players.Count,
                    GroupColor = groupColor,
                });

                if (IsGroupExpanded(groupId))
                {
                    for (int p = 0; p < players.Count; p++)
                    {
                        _visibleRows.Add(new VisibleRow
                        {
                            IsGroupHeader = false,
                            GroupId = groupId,
                            Player = players[p],
                        });
                    }
                }
            }
        }

        private int ComparePlayers(NearbyEntry a, NearbyEntry b)
        {
            int cmp;
            if (_sortMode == NearbySortMode.Name)
            {
                cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                if (cmp == 0)
                    cmp = a.Distance.CompareTo(b.Distance);
            }
            else
            {
                cmp = a.Distance.CompareTo(b.Distance);
                if (cmp == 0)
                    cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            }

            return cmp != 0 ? cmp : a.ContentId.CompareTo(b.ContentId);
        }

        private static bool IsTrackedEntry(NearbyEntry e)
        {
            return e.IsFavorited
                || e.AltCount > 1
                || (e.Categories != null && e.Categories.Count > 0)
                || (e.Tags != null && e.Tags.Count > 0)
                || !string.IsNullOrWhiteSpace(e.Notes);
        }

        private static bool MatchesSearch(NearbyEntry e, string searchLower, string cleanFc)
        {
            if (e.Name.Contains(searchLower, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(e.FcTag) && e.FcTag.Contains(cleanFc, StringComparison.OrdinalIgnoreCase))
                return true;
            if (e.WorldName.Contains(searchLower, StringComparison.OrdinalIgnoreCase))
                return true;
            if (e.Categories != null && e.Categories.Any(c => c.Name.Contains(searchLower, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (e.Tags != null && e.Tags.Any(t => t.Name.Contains(searchLower, StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        private static Vector4 GetDistanceColor(float distance)
        {
            if (distance <= SayRangeMeters)
                return ColSayRange;
            if (distance <= YellRangeMeters)
                return ColYellRange;
            return ColOutOfRange;
        }

        private bool IsGroupExpanded(long groupId)
        {
            return !_groupExpanded.TryGetValue(groupId, out bool expanded) || expanded;
        }

        private void SetCategoryFilter(long categoryId)
        {
            _selectedCategoryFilterId = categoryId;
            Config.NearbyCategoryFilterId = categoryId;
            Config.Save();
            _forceRebuild = true;
        }

        private static string GetCategoryFilterLabel(long filterId)
        {
            if (filterId == -1) return "All";
            if (filterId == 0) return "Uncat.";
            var cat = PersistenceContext._allCategories.FirstOrDefault(c => c.Id == filterId);
            return cat?.Name ?? "All";
        }

        private static void TargetPlayer(uint entityId)
        {
            if (entityId == 0)
                return;

            var obj = PersistenceContext._objectTable.SearchByEntityId(entityId);
            if (obj != null)
                Plugin.TargetManager.Target = obj;
        }

        private static unsafe void ExaminePlayer(uint entityId)
        {
            if (entityId == 0)
                return;

            var agent = AgentInspect.Instance();
            if (agent != null)
                agent->ExamineCharacter(entityId, false);
        }

        private static void DrawSubtleSeparator()
        {
            using (ImRaii.PushColor(ImGuiCol.Separator, ColSeparator))
                ImGui.Separator();
        }

        private void RefreshSyncedAddressesIfNeeded()
        {
            long now = Environment.TickCount64;
            if (now - _lastSyncIpcPollTicks < SyncIpcPollIntervalMs)
                return;

            _lastSyncIpcPollTicks = now;
            var addresses = new HashSet<nint>();

            foreach (string endpoint in SyncIpcEndpoints)
            {
                try
                {
                    var sub = Plugin.Instance._pluginInterface.GetIpcSubscriber<List<nint>>(endpoint);
                    var result = sub.InvokeFunc();
                    if (result != null)
                    {
                        foreach (nint addr in result)
                            addresses.Add(addr);
                    }
                }
                catch
                {
                    // Sync plugin not installed or endpoint unavailable
                }
            }

            _syncedAddresses = addresses;
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }

        private sealed class VisibleRow
        {
            public bool IsGroupHeader { get; init; }
            public long GroupId { get; init; }
            public string GroupTitle { get; init; } = string.Empty;
            public int GroupCount { get; init; }
            public Vector4 GroupColor { get; init; }
            public NearbyEntry? Player { get; init; }
        }

        private sealed class NearbyEntry
        {
            public ulong ContentId { get; init; }
            public uint EntityId { get; init; }
            public required string Name { get; init; }
            public ushort HomeWorldId { get; init; }
            public required string WorldName { get; init; }
            public string FcTag { get; init; } = string.Empty;
            public float Distance { get; init; }
            public int AltCount { get; init; }
            public string? Notes { get; init; }
            public string? PSyncId { get; init; }
            public bool IsSynced { get; init; }
            public bool IsFavorited { get; init; }
            public Vector4 NameColor { get; init; }
            public string? EffectiveIcon { get; init; }
            public List<Category>? Categories { get; init; }
            public List<Tag>? Tags { get; init; }
            public Category? PrimaryCategory => Categories is { Count: > 0 } ? Categories[0] : null;
            public Category? StickyCategory => Categories?.FirstOrDefault(c => c.Sticky);
        }
    }
}
