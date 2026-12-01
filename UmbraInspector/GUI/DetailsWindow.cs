using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using UmbraInspector.Database;
using UmbraInspector.Handlers;
using UmbraInspector.Models;
using UmbraInspector.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using static UmbraInspector.Handlers.PersistenceContext;

namespace UmbraInspector.GUI
{
    public class DetailsWindow : Window, IDisposable
    {
        private enum MainTab
        {
            PlayerInfo,
            LocationHistory,
        }

        private enum IdentityHistoryTab
        {
            Name,
            FreeCompany,
            World,
            Race,
        }

        private readonly string _windowId;

        public Configuration Config => Plugin.Instance.Configuration;

        public ulong SelectedPlayerContentId { get; private set; }
        public string _LastMessage { get; private set; } = string.Empty;

        private PlayerPassportViewModel? _viewModel;
        private LocalRetainerDetails? _seeExtraDetailsOfRetainer;

        private MainTab _activeTab = MainTab.PlayerInfo;
        private IdentityHistoryTab _activeHistoryTab = IdentityHistoryTab.Name;
        private bool _showDetailedDate;
        private string _notesBuffer = string.Empty;
        private string _psyncIdBuffer = string.Empty;
        private string _categoryPickerFilter = string.Empty;
        private string _tagPickerFilter = string.Empty;
        private bool _notesDirty;
        private bool _psyncIdDirty;
        private bool _notesExpanded;

        private bool _showLinkAltPanel;
        private string _linkAltSearchInput = string.Empty;
        private string _linkAltStatusMessage = string.Empty;

        // Window collapse state (mini card mode)
        private bool _isCollapsed;
        private Vector2 _expandedSize;
        private bool _restoreExpandedSize;

        // Collapsible card states
        private bool _altCharactersOpen = true;
        private bool _identityHistoryOpen = true;
        private bool _metadataOpen = true;
        private bool _technicalDetailsOpen = false; // Collapsed by default
        private bool _retainersOpen = false;
        private bool _notesOpen = true;

        // Location history sorting & filtering state
        private string _locationFilterInput = string.Empty;
        private bool _locationPartyOnly;
        private bool _lastLocationPartyOnly;
        private List<LocationHistoryRow> _displayedLocations = new();
        private string _lastLocationFilter = string.Empty;
        private int _locationSortColumn = 4; // Last Seen descending
        private ImGuiSortDirection _locationSortDirection = ImGuiSortDirection.Descending;
        private PlayerPassportViewModel? _locationsBuiltForVm;

        private static readonly string[] AlertOverrideLabels = ["Inherit Category", "Always Alert", "Mute Alert"];

        private string[] DetailedRetainerNamesTableColumn = null!;
        private string[] DetailedPlayerWorldsTableColumn = null!;
        private string[] DetailedPlayerAccountsTableColumn = null!;
        private string[] DetailedPlayerRetainerTableColumn = null!;

        public DetailsWindow(ulong contentId) : base($"###UmbraInspectorDetails_{contentId}", ImGuiWindowFlags.NoTitleBar)
        {
            _windowId = $"###UmbraInspectorDetails_{contentId}";
            SelectedPlayerContentId = contentId;
            LanguageChanged();
            ShowCloseButton = false;
            AllowBackgroundBlur = false;
            BgAlpha = 0.90f;
            RespectCloseHotkey = true;
            Size = new Vector2(780, 620);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(460, 420),
                MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
            };
        }

        public override void PreDraw()
        {
            float scale = PlayerPassportComponents.Scale;

            if (_isCollapsed)
            {
                Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysAutoResize;
                SizeConstraints = new WindowSizeConstraints
                {
                    MinimumSize = new Vector2(280f * scale, 54f * scale),
                    MaximumSize = new Vector2(360f * scale, 220f * scale)
                };
            }
            else
            {
                Flags = ImGuiWindowFlags.NoTitleBar;
                SizeConstraints = new WindowSizeConstraints
                {
                    MinimumSize = new Vector2(460, 420),
                    MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
                };

                if (_restoreExpandedSize)
                {
                    _restoreExpandedSize = false;
                    Size = _expandedSize.X >= 460 && _expandedSize.Y >= 420
                        ? _expandedSize
                        : new Vector2(780, 620);
                    SizeCondition = ImGuiCond.Always;
                }
                else if (SizeCondition == ImGuiCond.Always)
                {
                    SizeCondition = ImGuiCond.FirstUseEver;
                }
            }

            ImGui.PushStyleColor(ImGuiCol.WindowBg, PlayerPassportComponents.WindowBg);
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0f, 0f, 0f, 0f));
            ImGui.PushStyleColor(ImGuiCol.FrameBg, PlayerPassportComponents.CardBgInner);
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, PlayerPassportComponents.CardBgHover);
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, PlayerPassportComponents.AccentBg);
            ImGui.PushStyleColor(ImGuiCol.Button, PlayerPassportComponents.CardBgHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, PlayerPassportComponents.AccentBg);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, PlayerPassportComponents.AccentBgHovered);
            ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, PlayerPassportComponents.CardBgInner);
            ImGui.PushStyleColor(ImGuiCol.TableRowBg, new Vector4(0f, 0f, 0f, 0f));
            ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, new Vector4(0.14f, 0.115f, 0.22f, 0.30f));
            ImGui.PushStyleColor(ImGuiCol.TableBorderLight, PlayerPassportComponents.SeparatorSubtle);
            ImGui.PushStyleColor(ImGuiCol.TableBorderStrong, PlayerPassportComponents.SeparatorSubtle);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, new Vector4(0.06f, 0.05f, 0.10f, 0.22f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(0.32f, 0.26f, 0.50f, 0.60f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.48f, 0.38f, 0.75f, 0.82f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, new Vector4(0.66f, 0.52f, 0.94f, 0.95f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f * scale, 8f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f * scale, 4f * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 8f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 6f * scale);
        }

        public override void PostDraw()
        {
            ImGui.PopStyleVar(6);
            ImGui.PopStyleColor(17);
        }

        public void UpdateWindowTitle()
        {
            string? name = _viewModel?.Details.Player.Name;
            WindowName = !string.IsNullOrWhiteSpace(name)
                ? $"{Loc.TitleDetailsMenu} - {name}{_windowId}"
                : $"{Loc.TitleDetailsMenu} ({SelectedPlayerContentId}){_windowId}";
        }

        public void LanguageChanged()
        {
            UpdateWindowTitle();

            DetailedRetainerNamesTableColumn =
            [
                Loc.DtRetainerName, Loc.MnAddedAt
            ];

            DetailedPlayerWorldsTableColumn =
            [
                Loc.MnHomeWorldColumn, Loc.MnAddedAt
            ];

            DetailedPlayerAccountsTableColumn =
            [
                Loc.MnAccountId, Loc.DtFirstSeen, Loc.DtLastSeen
            ];

            DetailedPlayerRetainerTableColumn =
            [
                Loc.DtRetainerName, Loc.MnHomeWorldColumn, Loc.DtLastSeen, Loc.MnAddedAt, Loc.DtOwnerName, Loc.MnContentId
            ];
        }

        public void OpenDetailedPlayerWindow(ulong playerContentId, bool forceRefreshPortrait = false)
        {
            if (SelectedPlayerContentId != playerContentId)
            {
                _activeTab = MainTab.PlayerInfo;
                _locationFilterInput = string.Empty;
            }

            SelectedPlayerContentId = playerContentId;
            _seeExtraDetailsOfRetainer = null;
            _LastMessage = Loc.DtLoading;
            _viewModel = null;
            _showDetailedDate = Config.bShowDetailedDate;

            _ = Task.Run(() =>
            {
                try
                {
                    var details = PersistenceContext.GetLocalPlayerDetails(playerContentId);
                    if (details == null)
                    {
                        _LastMessage = $"No local SQLite record found for ContentId {playerContentId}.";
                    }
                    else
                    {
                        var vm = PlayerPassportViewModel.Build(details);
                        _notesBuffer = details.Player.Notes ?? string.Empty;
                        _psyncIdBuffer = details.Player.PSyncId ?? string.Empty;
                        _notesDirty = false;
                        _psyncIdDirty = false;
                        _categoryPickerFilter = string.Empty;
                        _tagPickerFilter = string.Empty;
                        _viewModel = vm;
                        _LastMessage = string.Empty;
                        UpdateWindowTitle();

                        // Trigger async Lodestone mugshot fetches off the render thread
                        LodestonePortraitService.RequestPortrait(details.Player.LocalContentId, vm.DisplayName, vm.HomeWorldName, forceRefreshPortrait);
                        int altLimit = Math.Min(vm.AltCharacters.Count, 6);
                        for (int i = 0; i < altLimit; i++)
                        {
                            var alt = vm.AltCharacters[i];
                            LodestonePortraitService.RequestPortrait(alt.Player.LocalContentId, alt.DisplayName, alt.WorldName);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _LastMessage = $"Error loading local record: {ex.Message}";
                }
            });
        }

        public override void Draw()
        {
            // Apply 5% background blur behind the frameless rounded window
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            ImGuiHelpers.PrependBlurBehind(
                ImGui.GetWindowDrawList(),
                winPos,
                winPos + winSize,
                0.05f,
                10f * PlayerPassportComponents.Scale,
                Vector4.Zero,
                Vector4.Zero,
                0f);

            var vm = _viewModel;
            if (vm != null)
            {
                if (_isCollapsed)
                {
                    DrawCollapsedCard(vm);
                    return;
                }

                if (_activeTab == MainTab.LocationHistory && vm.Details.TerritoryHistories.Count == 0)
                    _activeTab = MainTab.PlayerInfo;

                DrawTopNavigationBar(vm);
                ImGuiHelpers.ScaledDummy(3f);

                switch (_activeTab)
                {
                    case MainTab.PlayerInfo:
                        DrawPlayerInfo(vm);
                        break;
                    case MainTab.LocationHistory:
                        DrawLocationHistory(vm);
                        break;
                }
            }
            else if (!string.IsNullOrWhiteSpace(_LastMessage))
            {
                float scale = PlayerPassportComponents.Scale;
                if (_LastMessage == Loc.DtLoading)
                    ImGui.TextColored(PlayerPassportComponents.AccentBright, _LastMessage);
                else
                    ImGui.TextColored(ImGuiColors.DalamudRed, _LastMessage);

                ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - 28f * scale);
                using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(6f * scale, 4.5f * scale)))
                {
                    if (ImGuiComponents.IconButton("##CloseLoadingBtn", FontAwesomeIcon.Times))
                        IsOpen = false;
                }
            }
        }

        private void DrawTopNavigationBar(PlayerPassportViewModel vm)
        {
            var details = vm.Details;
            var player = details.Player;
            float scale = PlayerPassportComponents.Scale;

            if (PlayerPassportComponents.DrawNavTab(FontAwesomeIcon.User, Loc.DtPlayerInfo, _activeTab == MainTab.PlayerInfo, "Info"))
                _activeTab = MainTab.PlayerInfo;

            if (details.TerritoryHistories.Count > 0)
            {
                ImGui.SameLine(0, 5f * scale);
                if (PlayerPassportComponents.DrawNavTab(
                    FontAwesomeIcon.MapMarkerAlt,
                    $"{Loc.DtLocationHistory} ({details.TerritoryHistories.Count})",
                    _activeTab == MainTab.LocationHistory,
                    "Loc"))
                {
                    _activeTab = MainTab.LocationHistory;
                }
            }

            ImGui.SameLine(0, 5f * scale);
            if (PlayerPassportComponents.DrawNavTab(
                FontAwesomeIcon.IdCard,
                "Adv. Plate",
                false,
                "AdvPlate",
                disabled: !_clientState.IsLoggedIn))
            {
                MainWindow.Instance.OpenAdventurePlate(player.LocalContentId);
            }
            if (!_clientState.IsLoggedIn)
                Utils.SetHoverTooltip("Log in to open Adventure Plate.");

            ImGui.SameLine(0, 5f * scale);
            if (PlayerPassportComponents.DrawNavTab(
                FontAwesomeIcon.ExternalLinkAlt,
                "Lodestone",
                false,
                "OpenLodestone"))
            {
                string url = LodestonePortraitService.GetLodestoneUrl(player.LocalContentId, vm.DisplayName, vm.HomeWorldName);
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true,
                    });
                }
                catch { }
            }
            Utils.SetHoverTooltip("Open character on Lodestone in browser.");

            // Right-aligned compact icons: Date Detail toggle + Refresh + Collapse + Close
            float rightWidth = 116f * scale;
            float leftUsed = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X;
            float contentRight = ImGui.GetWindowContentRegionMax().X;
            if (contentRight - leftUsed > rightWidth + 8f * scale)
            {
                ImGui.SameLine(contentRight - rightWidth);
            }

            using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(6f * scale, 4.5f * scale)))
            {
                using (ImRaii.PushColor(ImGuiCol.Text, _showDetailedDate ? PlayerPassportComponents.AccentBright : PlayerPassportComponents.TextSecondary))
                {
                    if (ImGuiComponents.IconButton("##ToggleDateDetail", FontAwesomeIcon.Clock))
                    {
                        _showDetailedDate = !_showDetailedDate;
                        Config.bShowDetailedDate = _showDetailedDate;
                        Config.Save();
                    }
                }
                Utils.SetHoverTooltip($"{Loc.DtShowTheDateDetail}: {(_showDetailedDate ? "ON" : "OFF")}");

                ImGui.SameLine(0, 4f * scale);

                using (ImRaii.Disabled(_LastMessage == Loc.DtLoading))
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                {
                    if (ImGuiComponents.IconButton("##RefreshTopBtn", FontAwesomeIcon.Sync))
                    {
                        OpenDetailedPlayerWindow(player.LocalContentId, forceRefreshPortrait: true);
                    }
                }
                Utils.SetHoverTooltip(Loc.DtRefreshProfile);

                ImGui.SameLine(0, 4f * scale);

                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                {
                    if (ImGuiComponents.IconButton("##CollapseTopBtn", FontAwesomeIcon.ChevronUp))
                    {
                        _expandedSize = ImGui.GetWindowSize();
                        _isCollapsed = true;
                    }
                }
                Utils.SetHoverTooltip("Collapse to mini card");

                ImGui.SameLine(0, 4f * scale);

                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PlayerPassportComponents.DestructiveBg))
                using (ImRaii.PushColor(ImGuiCol.ButtonActive, PlayerPassportComponents.DestructiveBgHovered))
                {
                    if (ImGuiComponents.IconButton("##CloseTopBtn", FontAwesomeIcon.Times))
                    {
                        IsOpen = false;
                    }
                }
                Utils.SetHoverTooltip("Close");
            }
        }

        private void DrawCollapsedCard(PlayerPassportViewModel vm)
        {
            var details = vm.Details;
            var player = details.Player;
            float scale = PlayerPassportComponents.Scale;
            float cardWidth = 296f * scale;
            long contentIdKey = (long)player.LocalContentId;
            bool isFavorited = Config.FavoritedPlayer.ContainsKey(contentIdKey);
            bool isRecent = player.LastSeenAt > 0 && (Tools.UnixTime - player.LastSeenAt) <= 600;

            uint effectiveColorId = player.CustomColor != 0
                ? player.CustomColor
                : (details.Categories.FirstOrDefault(c => c.Color != 0)?.Color ?? 0);
            Vector4 nameColor = effectiveColorId != 0
                ? Utils.GetUiColor(effectiveColorId, PlayerPassportComponents.TextPrimary)
                : PlayerPassportComponents.TextPrimary;

            using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(0f, 0f)))
            {
                if (ImGui.BeginTable("##MiniCardTop", 3, ImGuiTableFlags.SizingStretchProp, new Vector2(cardWidth, 0f)))
                {
                    ImGui.TableSetupColumn("##MiniAvatar", ImGuiTableColumnFlags.WidthFixed, 40f * scale);
                    ImGui.TableSetupColumn("##MiniInfo", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("##MiniActions", ImGuiTableColumnFlags.WidthFixed, 52f * scale);
                    ImGui.TableNextRow();

                    ImGui.TableNextColumn();
                    var portrait = Config.FetchLodestonePortraits && !Anonymizer.Enabled
                        ? LodestonePortraitService.TryGetTexture(player.LocalContentId)
                        : null;
                    PlayerPassportComponents.DrawAvatar(vm.DisplayName, 34f * scale, portrait);
                    if (!string.IsNullOrEmpty(vm.RaceSummary))
                        Utils.SetHoverTooltip(vm.RaceSummary);

                    ImGui.TableNextColumn();
                    using (ImRaii.PushColor(ImGuiCol.Text, nameColor))
                        ImGui.TextUnformatted(vm.DisplayName);

                    string nameAtWorld = vm.HomeWorldName != "---" ? $"{vm.DisplayName}@{vm.HomeWorldName}" : vm.DisplayName;
                    if (ImGui.IsItemHovered())
                        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                        ImGui.SetClipboardText(nameAtWorld);
                    Utils.SetHoverTooltip($"Click to copy: {nameAtWorld}");

                    if (isFavorited)
                    {
                        ImGui.SameLine(0, 5f * scale);
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.FavoritePink))
                            ImGui.TextUnformatted(FontAwesomeIcon.Star.ToIconString());
                    }

                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted(vm.HomeWorldName);

                    if (!string.IsNullOrEmpty(vm.FcTagDisplay))
                    {
                        ImGui.SameLine(0, 5f * scale);
                        PlayerPassportComponents.DrawBadge(vm.FcTagDisplay, PlayerPassportComponents.AccentBg, PlayerPassportComponents.AccentBright);
                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            Plugin.Instance.OpenFreeCompanyWindowByTag(player.FreeCompanyId, player.FreeCompanyTag, player.HomeWorldId);
                        Utils.SetHoverTooltip($"Click to view Free Company {vm.FcTagDisplay}");
                    }

                    if (player.LastSeenAt > 0)
                    {
                        ImGui.SameLine(0, 5f * scale);
                        var dotPos = ImGui.GetCursorScreenPos();
                        float dotR = 3f * scale;
                        float dotY = dotPos.Y + ImGui.GetTextLineHeight() * 0.5f;
                        ImGui.GetWindowDrawList().AddCircleFilled(
                            new Vector2(dotPos.X + dotR, dotY),
                            dotR,
                            PlayerPassportComponents.U32(isRecent ? PlayerPassportComponents.RecentDot : PlayerPassportComponents.TextMuted),
                            12);
                        ImGui.Dummy(new Vector2(dotR * 2f, ImGui.GetTextLineHeight()));
                        ImGui.SameLine(0, 4f * scale);
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                            ImGui.TextUnformatted(Tools.ToTimeSinceString(player.LastSeenAt));
                    }

                    ImGui.TableNextColumn();
                    using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(5f * scale, 3.5f * scale)))
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        {
                            if (ImGuiComponents.IconButton("##ExpandMiniBtn", FontAwesomeIcon.ChevronDown))
                            {
                                _isCollapsed = false;
                                _restoreExpandedSize = true;
                            }
                        }
                        Utils.SetHoverTooltip("Expand player info");

                        ImGui.SameLine(0, 3f * scale);

                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PlayerPassportComponents.DestructiveBg))
                        using (ImRaii.PushColor(ImGuiCol.ButtonActive, PlayerPassportComponents.DestructiveBgHovered))
                        {
                            if (ImGuiComponents.IconButton("##CloseMiniBtn", FontAwesomeIcon.Times))
                                IsOpen = false;
                        }
                        Utils.SetHoverTooltip("Close");
                    }

                    ImGui.EndTable();
                }
            }

            bool hasCats = details.Categories.Count > 0;
            bool hasTags = details.Tags.Count > 0;
            bool hasAlts = vm.AltCharacters.Count > 0;
            bool hasNotes = !string.IsNullOrWhiteSpace(player.Notes);

            if (hasCats || hasTags || hasAlts || hasNotes)
            {
                ImGuiHelpers.ScaledDummy(2f);
                PlayerPassportComponents.DrawSubtleSeparator();
                ImGuiHelpers.ScaledDummy(2f);
            }

            if (hasCats || hasTags || hasAlts)
            {
                float maxRightX = ImGui.GetWindowPos().X + cardWidth;
                bool firstPill = true;

                void PlaceNextPill(string text)
                {
                    if (firstPill)
                    {
                        firstPill = false;
                        return;
                    }
                    float pillW = ImGui.CalcTextSize(text).X + 11f * scale;
                    if (ImGui.GetItemRectMax().X + 4f * scale + pillW <= maxRightX)
                        ImGui.SameLine(0, 4f * scale);
                }

                int maxCats = Math.Min(details.Categories.Count, 2);
                for (int i = 0; i < maxCats; i++)
                {
                    var cat = details.Categories[i];
                    PlaceNextPill(cat.Name);
                    var col = Utils.GetUiColor(cat.Color, PlayerPassportComponents.AccentBright);
                    PlayerPassportComponents.DrawBadge(cat.Name, new Vector4(col.X, col.Y, col.Z, 0.24f), col);
                }
                if (details.Categories.Count > maxCats)
                {
                    string extra = $"+{details.Categories.Count - maxCats}";
                    PlaceNextPill(extra);
                    PlayerPassportComponents.DrawBadge(extra, PlayerPassportComponents.CardBgInner, PlayerPassportComponents.TextMuted);
                }

                int maxTags = Math.Min(details.Tags.Count, 2);
                for (int i = 0; i < maxTags; i++)
                {
                    var tag = details.Tags[i];
                    string label = $"#{tag.Name}";
                    PlaceNextPill(label);
                    var col = Utils.GetUiColor(tag.Color, PlayerPassportComponents.Accent);
                    PlayerPassportComponents.DrawBadge(label, new Vector4(col.X, col.Y, col.Z, 0.22f), col);
                }
                if (details.Tags.Count > maxTags)
                {
                    string extra = $"+{details.Tags.Count - maxTags}";
                    PlaceNextPill(extra);
                    PlayerPassportComponents.DrawBadge(extra, PlayerPassportComponents.CardBgInner, PlayerPassportComponents.TextMuted);
                }

                if (hasAlts)
                {
                    string altLabel = $"{vm.AltCharacters.Count} {(vm.AltCharacters.Count == 1 ? "alt" : "alts")}";
                    PlaceNextPill(altLabel);
                    PlayerPassportComponents.DrawBadge(altLabel, PlayerPassportComponents.AutoBadgeBg, PlayerPassportComponents.AutoBadgeText);
                }
            }

            if (hasNotes)
            {
                string rawNote = player.Notes!.Replace('\r', ' ').Replace('\n', ' ').Trim();
                string preview = rawNote.Length > 42 ? $"{rawNote[..42]}..." : rawNote;

                using (ImRaii.PushFont(UiBuilder.IconFont))
                using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(0.96f, 0.78f, 0.32f, 1.0f)))
                    ImGui.TextUnformatted(FontAwesomeIcon.StickyNote.ToIconString());

                ImGui.SameLine(0, 5f * scale);
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                    ImGui.TextUnformatted(preview);

                if (rawNote.Length > 42)
                    Utils.SetHoverTooltip(player.Notes!);
            }
        }

        private void DrawPlayerInfo(PlayerPassportViewModel vm)
        {
            float scale = PlayerPassportComponents.Scale;

            using var scroll = ImRaii.Child("##PlayerInfoScroll", Vector2.Zero, false);
            if (!scroll)
                return;

            // Top Card: Overview (Identity + Name/FC/World Changes + Alt Characters + Seen Count)
            DrawOverviewCard(vm);
            ImGuiHelpers.ScaledDummy(5f);

            float availWidth = ImGui.GetContentRegionAvail().X;
            bool twoColumn = availWidth >= 620f * scale;

            if (twoColumn)
            {
                using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(0f, 0f)))
                {
                    if (ImGui.BeginTable("##MainGrid", 2, ImGuiTableFlags.SizingStretchSame))
                    {
                        ImGui.TableSetupColumn("##LeftCol", ImGuiTableColumnFlags.WidthStretch, 0.48f);
                        ImGui.TableSetupColumn("##RightCol", ImGuiTableColumnFlags.WidthStretch, 0.52f);
                        ImGui.TableNextRow();

                        float colGap = 4f * scale;

                        // Left column: Alt Characters + Notes stacked
                        ImGui.TableNextColumn();
                        float leftWidth = ImGui.GetContentRegionAvail().X - colGap;
                        float leftStartY = ImGui.GetCursorScreenPos().Y;
                        DrawAltCharactersCard(vm, leftWidth);
                        ImGuiHelpers.ScaledDummy(5f);
                        DrawNotesCard(vm, leftWidth);
                        float leftColHeight = Math.Max(0f, ImGui.GetItemRectMax().Y - leftStartY);

                        // Right column: Identity History expands to fill the height beside Alt Characters + Notes
                        ImGui.TableNextColumn();
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + colGap);
                        DrawIdentityHistoryCard(vm, ImGui.GetContentRegionAvail().X, minHeight: leftColHeight);

                        ImGui.EndTable();
                    }
                }
            }
            else
            {
                DrawAltCharactersCard(vm, 0f);
                ImGuiHelpers.ScaledDummy(5f);
                DrawNotesCard(vm, 0f);
                ImGuiHelpers.ScaledDummy(5f);
                DrawIdentityHistoryCard(vm, 0f);
            }

            ImGuiHelpers.ScaledDummy(5f);
            DrawMetadataCard(vm, 0f);

            ImGuiHelpers.ScaledDummy(5f);
            DrawTechnicalDetailsCard(vm);

            if (vm.Details.Retainers.Count > 0)
            {
                ImGuiHelpers.ScaledDummy(5f);
                DrawRetainersCard(vm.Details.Retainers);
            }

            ImGuiHelpers.ScaledDummy(4f);
        }

        private void DrawOverviewCard(PlayerPassportViewModel vm)
        {
            var details = vm.Details;
            var player = details.Player;
            float scale = PlayerPassportComponents.Scale;
            long contentIdKey = (long)player.LocalContentId;
            bool isFavorited = Config.FavoritedPlayer.ContainsKey(contentIdKey);
            bool isRecent = player.LastSeenAt > 0 && (Tools.UnixTime - player.LastSeenAt) <= 600;

            PlayerPassportComponents.DrawRoundedCard("HeroOverview", 0f, PlayerPassportComponents.HeroBg, () =>
            {
                bool showCrest = ImGui.GetContentRegionAvail().X >= 480f * scale;
                int topCols = showCrest ? 3 : 2;

                using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(0f, 0f)))
                {
                    if (ImGui.BeginTable("##HeroTopRow", topCols, ImGuiTableFlags.SizingStretchProp))
                    {
                        if (showCrest)
                            ImGui.TableSetupColumn("##CrestCol", ImGuiTableColumnFlags.WidthFixed, 54f * scale);
                        ImGui.TableSetupColumn("##IdentityCol", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("##PillCol", ImGuiTableColumnFlags.WidthFixed);
                        ImGui.TableNextRow();

                        if (showCrest)
                        {
                            ImGui.TableNextColumn();
                            var portrait = Config.FetchLodestonePortraits && !Anonymizer.Enabled
                                ? LodestonePortraitService.TryGetTexture(player.LocalContentId)
                                : null;
                            PlayerPassportComponents.DrawAvatar(vm.DisplayName, 48f * scale, portrait);
                            if (!string.IsNullOrEmpty(vm.RaceSummary))
                                Utils.SetHoverTooltip(vm.RaceSummary);
                        }

                        // Identity block
                        ImGui.TableNextColumn();
                        ImGui.SetWindowFontScale(1.32f);
                        try
                        {
                            using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                                ImGui.TextUnformatted(vm.DisplayName);
                        }
                        finally
                        {
                            ImGui.SetWindowFontScale(1.0f);
                        }

                        string nameAtWorld = vm.HomeWorldName != "---" ? $"{vm.DisplayName}@{vm.HomeWorldName}" : vm.DisplayName;
                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            ImGui.SetClipboardText(nameAtWorld);
                        Utils.SetHoverTooltip($"Click to copy: {nameAtWorld}");

                        ImGui.SameLine(0, 7f * scale);
                        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3f * scale);
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        using (ImRaii.PushColor(ImGuiCol.Text, isFavorited ? PlayerPassportComponents.FavoritePink : PlayerPassportComponents.TextMuted))
                        {
                            ImGui.TextUnformatted((isFavorited ? FontAwesomeIcon.Star : FontAwesomeIcon.StarHalfAlt).ToIconString());
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                        {
                            string playerName = player.Name ?? "(NO-NAME)";
                            if (isFavorited)
                                Config.FavoritedPlayer.TryRemove(contentIdKey, out _);
                            else
                                Config.FavoritedPlayer.GetOrAdd(contentIdKey, new Configuration.CachedFavoritedPlayer
                                {
                                    AccountId = player.AccountId,
                                    Name = playerName
                                });
                            Config.Save();
                        }
                        Utils.SetHoverTooltip(isFavorited ? Loc.DtRemoveFromFavorites : Loc.DtAddToFavorites);

                        // Subtitle: Homeworld · <FC> · Last Location (clickable)
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.Accent))
                            ImGui.TextUnformatted(FontAwesomeIcon.Globe.ToIconString());
                        ImGui.SameLine(0, 5f * scale);
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                            ImGui.TextUnformatted(vm.HomeWorldName);
                        if (!string.IsNullOrEmpty(vm.HomeWorldTooltip))
                            Utils.SetHoverTooltip(vm.HomeWorldTooltip);

                        if (!string.IsNullOrEmpty(vm.FcTagDisplay))
                        {
                            ImGui.SameLine(0, 6f * scale);
                            PlayerPassportComponents.DrawBadge(vm.FcTagDisplay, PlayerPassportComponents.AccentBg, PlayerPassportComponents.AccentBright);
                            if (ImGui.IsItemHovered())
                                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                                Plugin.Instance.OpenFreeCompanyWindowByTag(player.FreeCompanyId, player.FreeCompanyTag, player.HomeWorldId);
                            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                                ImGui.SetClipboardText(player.FreeCompanyTag!);
                            Utils.SetHoverTooltip($"Click to open Free Company {vm.FcTagDisplay}\nRight-click to copy tag");
                        }

                        var latest = vm.LatestLocation;
                        if (latest != null)
                        {
                            ImGui.SameLine(0, 6f * scale);
                            using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                                ImGui.TextUnformatted("·");
                            ImGui.SameLine(0, 6f * scale);
                            using (ImRaii.PushFont(UiBuilder.IconFont))
                            using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.Accent))
                                ImGui.TextUnformatted((latest.IsDuty ? FontAwesomeIcon.Dungeon : FontAwesomeIcon.MapMarkerAlt).ToIconString());
                            ImGui.SameLine(0, 4f * scale);
                            string locStr = latest.WorldName != "---" ? $"{latest.ZoneName} ({latest.WorldName})" : latest.ZoneName;
                            using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.AccentBright))
                                ImGui.TextUnformatted(locStr);
                            if (ImGui.IsItemHovered())
                                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                                _activeTab = MainTab.LocationHistory;
                            Utils.SetHoverTooltip($"{latest.ZoneTooltip}\nClick to view all {vm.SeenCount} locations");
                        }

                        // First seen · Seen count subline
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        {
                            string racePart = !string.IsNullOrEmpty(vm.RaceSummary) ? $"  ·  {vm.RaceSummary}" : string.Empty;
                            ImGui.TextUnformatted($"First seen {FormatTimestamp(player.FirstSeenAt)}  ·  Seen {vm.SeenCount:N0}x{racePart}");
                        }

                        // Right: Last Seen status pill
                        ImGui.TableNextColumn();
                        PlayerPassportComponents.DrawStatusPill(
                            "Last Seen",
                            player.LastSeenAt > 0 ? Tools.ToTimeSinceString(player.LastSeenAt) : "---",
                            isRecent);

                        ImGui.EndTable();
                    }
                }

                ImGuiHelpers.ScaledDummy(4f);
                PlayerPassportComponents.DrawSubtleSeparator();
                ImGuiHelpers.ScaledDummy(4f);

                // Overview metrics bar: Name Changes, FC Changes, World Changes, Alt Characters
                int nameChanges = Math.Max(0, details.NameHistories.Count - 1);
                int fcChanges = Math.Max(0, details.FcHistories.Count - 1);
                int worldChanges = Math.Max(0, vm.HomeworldHistory.Count - 1);
                int altCount = vm.AltCharacters.Count;

                bool wideMetrics = ImGui.GetContentRegionAvail().X >= 460f * scale;
                int cols = wideMetrics ? 4 : 2;

                using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(6f * scale, 2f * scale)))
                {
                    if (ImGui.BeginTable("##OverviewStats", cols, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchSame))
                    {
                        ImGui.TableNextRow();

                        ImGui.TableNextColumn();
                        if (PlayerPassportComponents.DrawIconMetric(
                            FontAwesomeIcon.Pen,
                            "Name Changes",
                            nameChanges.ToString("N0"),
                            clickable: true,
                            tooltip: $"{details.NameHistories.Count} recorded name(s) — click to view Name History"))
                        {
                            _identityHistoryOpen = true;
                            _activeHistoryTab = IdentityHistoryTab.Name;
                        }

                        ImGui.TableNextColumn();
                        if (PlayerPassportComponents.DrawIconMetric(
                            FontAwesomeIcon.ShieldAlt,
                            "FC Changes",
                            fcChanges.ToString("N0"),
                            clickable: true,
                            tooltip: $"{details.FcHistories.Count} recorded FC(s) — click to view FC History"))
                        {
                            _identityHistoryOpen = true;
                            _activeHistoryTab = IdentityHistoryTab.FreeCompany;
                        }

                        if (!wideMetrics) ImGui.TableNextRow();

                        ImGui.TableNextColumn();
                        if (PlayerPassportComponents.DrawIconMetric(
                            FontAwesomeIcon.Globe,
                            "World Changes",
                            worldChanges.ToString("N0"),
                            clickable: true,
                            tooltip: $"{vm.HomeworldHistory.Count} recorded homeworld(s) — click to view World History"))
                        {
                            _identityHistoryOpen = true;
                            _activeHistoryTab = IdentityHistoryTab.World;
                        }

                        ImGui.TableNextColumn();
                        if (PlayerPassportComponents.DrawIconMetric(
                            FontAwesomeIcon.Users,
                            "Alt Characters",
                            altCount.ToString("N0"),
                            clickable: true,
                            tooltip: $"{altCount} linked alt character(s) — click to toggle Alt Characters"))
                        {
                            _altCharactersOpen = !_altCharactersOpen;
                        }

                        ImGui.EndTable();
                    }
                }
            }, padXUnscaled: 14f, padYUnscaled: 11f, topAccentLine: true);
        }

        private void DrawAltCharactersCard(PlayerPassportViewModel vm, float width)
        {
            float scale = PlayerPassportComponents.Scale;

            PlayerPassportComponents.DrawCollapsibleCard(
                "AltCharsCard",
                FontAwesomeIcon.Users,
                "Alt Characters",
                vm.AltCharacters.Count,
                ref _altCharactersOpen,
                width,
                drawHeaderRight: () =>
                {
                    using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(5f * scale, 1f * scale)))
                    {
                        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Link, _showLinkAltPanel ? "Close##ToggleLinkAlt" : "Link##ToggleLinkAlt"))
                        {
                            _showLinkAltPanel = !_showLinkAltPanel;
                            _linkAltStatusMessage = string.Empty;
                            if (_showLinkAltPanel)
                                _altCharactersOpen = true;
                        }
                    }
                    Utils.SetHoverTooltip("Manually link another character as an alt.");
                },
                drawBody: () =>
                {
                    if (!string.IsNullOrWhiteSpace(_linkAltStatusMessage))
                    {
                        ImGui.TextColored(PlayerPassportComponents.ManualBadgeText, _linkAltStatusMessage);
                        ImGuiHelpers.ScaledDummy(2f);
                    }

                    if (_showLinkAltPanel)
                    {
                        DrawManualAltLinkControls(vm.Details);
                        ImGuiHelpers.ScaledDummy(3f);
                        PlayerPassportComponents.DrawSubtleSeparator();
                        ImGuiHelpers.ScaledDummy(3f);
                    }

                    if (vm.AltCharacters.Count == 0)
                    {
                        PlayerPassportComponents.DrawEmptyState("No linked alt characters detected.");
                        if (!_showLinkAltPanel)
                        {
                            ImGuiHelpers.ScaledDummy(2f);
                            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, "Link Alt##EmptyLinkAlt"))
                            {
                                _showLinkAltPanel = true;
                                _linkAltStatusMessage = string.Empty;
                            }
                        }
                        return;
                    }

                    bool useScroll = vm.AltCharacters.Count > 5;
                    if (useScroll)
                    {
                        if (!ImGui.BeginChild("##AltCharScroll", new Vector2(0f, 210f * scale), false))
                        {
                            ImGui.EndChild();
                            return;
                        }
                    }

                    try
                    {
                        for (int i = 0; i < vm.AltCharacters.Count; i++)
                        {
                            if (i > 0)
                            {
                                ImGuiHelpers.ScaledDummy(2f);
                                PlayerPassportComponents.DrawSubtleSeparator();
                                ImGuiHelpers.ScaledDummy(2f);
                            }

                            DrawAltCharacterRow(vm.Details.Player.LocalContentId, vm.AltCharacters[i], i);
                        }
                    }
                    finally
                    {
                        if (useScroll)
                            ImGui.EndChild();
                    }
                });
        }

        private void DrawAltCharacterRow(ulong ownerContentId, AltCharacterRow altRow, int index)
        {
            var alt = altRow.Player;
            float scale = PlayerPassportComponents.Scale;

            ImGui.PushID((int)(alt.LocalContentId & 0x7FFFFFFF) ^ (index * 397));
            try
            {
                using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(2f * scale, 1f * scale)))
                {
                    if (ImGui.BeginTable("##AltRow", 3, ImGuiTableFlags.SizingStretchProp))
                    {
                        ImGui.TableSetupColumn("##AltCrest", ImGuiTableColumnFlags.WidthFixed, 34f * scale);
                        ImGui.TableSetupColumn("##AltInfo", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("##AltActions", ImGuiTableColumnFlags.WidthFixed);
                        ImGui.TableNextRow();

                        ImGui.TableNextColumn();
                        var altPortrait = Config.FetchLodestonePortraits
                            ? LodestonePortraitService.TryGetTexture(alt.LocalContentId)
                            : null;
                        PlayerPassportComponents.DrawAvatar(altRow.DisplayName, 30f * scale, altPortrait);

                        ImGui.TableNextColumn();
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                            ImGui.TextUnformatted(altRow.DisplayName);

                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            ImGui.SetClipboardText(altRow.DisplayName);
                        Utils.SetHoverTooltip($"Click to copy name\nContent ID: {alt.LocalContentId}");

                        ImGui.SameLine(0, 5f * scale);
                        if (altRow.IsManualLink)
                            PlayerPassportComponents.DrawBadge("Manual", PlayerPassportComponents.ManualBadgeBg, PlayerPassportComponents.ManualBadgeText);
                        else
                            PlayerPassportComponents.DrawBadge("Auto", PlayerPassportComponents.AutoBadgeBg, PlayerPassportComponents.AutoBadgeText);

                        if (altRow.AccountIds.Count > 1)
                        {
                            ImGui.SameLine(0, 4f * scale);
                            ImGui.TextColored(ImGuiColors.DalamudYellow, $"(+{altRow.AccountIds.Count - 1})");
                            Utils.SetHoverTooltip($"Known Account IDs ({altRow.AccountIds.Count}):\n{string.Join("\n", altRow.AccountIds)}");
                        }

                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                            ImGui.TextUnformatted(altRow.WorldName);
                        if (!string.IsNullOrEmpty(altRow.WorldTooltip))
                            Utils.SetHoverTooltip(altRow.WorldTooltip);

                        if (!string.IsNullOrEmpty(altRow.FcTagDisplay))
                        {
                            ImGui.SameLine(0, 4f * scale);
                            using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                                ImGui.TextUnformatted($"· {altRow.FcTagDisplay}");
                        }

                        if (alt.LastSeenAt > 0)
                        {
                            ImGui.SameLine(0, 4f * scale);
                            using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                                ImGui.TextUnformatted($"· {Tools.ToTimeSinceString(alt.LastSeenAt)}");
                        }

                        ImGui.TableNextColumn();
                        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3f * scale);
                        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(5f * scale, 2f * scale)))
                        {
                            if (altRow.IsManualLink)
                            {
                                using (ImRaii.PushColor(ImGuiCol.Button, PlayerPassportComponents.DestructiveBg))
                                using (ImRaii.PushColor(ImGuiCol.ButtonHovered, PlayerPassportComponents.DestructiveBgHovered))
                                using (ImRaii.PushColor(ImGuiCol.ButtonActive, PlayerPassportComponents.DestructiveBgHovered))
                                {
                                    if (ImGui.Button("Unlink##UnlinkAlt"))
                                    {
                                        PersistenceContext.RemoveManualAltLink(ownerContentId, alt.LocalContentId);
                                        Plugin.Instance.RefreshOpenDetailsWindows();
                                        MainWindow.Instance.InvalidateSearchCache();
                                    }
                                }
                                Utils.SetHoverTooltip("Remove manual alt association.");
                                ImGui.SameLine(0, 4f * scale);
                            }

                            if (ImGuiComponents.IconButton("##OpenAltBtn", FontAwesomeIcon.ChevronRight))
                            {
                                Plugin.Instance.OpenDetailsWindow(alt.LocalContentId);
                            }
                            Utils.SetHoverTooltip($"Open {altRow.DisplayName}");
                        }

                        ImGui.EndTable();
                    }
                }
            }
            finally
            {
                ImGui.PopID();
            }
        }

        private void DrawIdentityHistoryCard(PlayerPassportViewModel vm, float width, float minHeight = 0f)
        {
            var details = vm.Details;
            float scale = PlayerPassportComponents.Scale;
            float maxTableHeight = minHeight > 0f
                ? Math.Max(165f * scale, minHeight - 92f * scale)
                : 220f * scale;

            int validRaceCount = 0;
            for (int i = 0; i < details.CustomizationHistories.Count; i++)
            {
                if (PlayerPassportViewModel.IsCustomizationValid(details.CustomizationHistories[i]))
                    validRaceCount++;
            }

            PlayerPassportComponents.DrawCollapsibleCard(
                "IdentityHistoryCard",
                FontAwesomeIcon.History,
                "Identity History",
                null,
                ref _identityHistoryOpen,
                width,
                minHeight: minHeight,
                drawBody: () =>
                {
                    if (PlayerPassportComponents.DrawSegmentedTab(FontAwesomeIcon.Pen, "Name", details.NameHistories.Count, _activeHistoryTab == IdentityHistoryTab.Name, "HistName"))
                        _activeHistoryTab = IdentityHistoryTab.Name;

                    ImGui.SameLine(0, 4f * scale);
                    if (PlayerPassportComponents.DrawSegmentedTab(FontAwesomeIcon.ShieldAlt, "FC", details.FcHistories.Count, _activeHistoryTab == IdentityHistoryTab.FreeCompany, "HistFc"))
                        _activeHistoryTab = IdentityHistoryTab.FreeCompany;

                    ImGui.SameLine(0, 4f * scale);
                    if (PlayerPassportComponents.DrawSegmentedTab(FontAwesomeIcon.Home, "World", vm.HomeworldHistory.Count, _activeHistoryTab == IdentityHistoryTab.World, "HistWorld"))
                        _activeHistoryTab = IdentityHistoryTab.World;
                    Utils.SetHoverTooltip("Homeworld history");

                    if (ImGui.GetContentRegionAvail().X > 85f * scale)
                        ImGui.SameLine(0, 4f * scale);

                    if (PlayerPassportComponents.DrawSegmentedTab(FontAwesomeIcon.UserAstronaut, "Race", validRaceCount, _activeHistoryTab == IdentityHistoryTab.Race, "HistRace"))
                        _activeHistoryTab = IdentityHistoryTab.Race;
                    Utils.SetHoverTooltip("Character race & customization history");

                    ImGuiHelpers.ScaledDummy(3f);

                    switch (_activeHistoryTab)
                    {
                        case IdentityHistoryTab.Name:
                            DrawNameHistoryRows(details.NameHistories, maxTableHeight);
                            break;
                        case IdentityHistoryTab.FreeCompany:
                            DrawFcHistoryRows(details.FcHistories, maxTableHeight);
                            break;
                        case IdentityHistoryTab.World:
                            DrawHomeworldHistoryRows(vm.HomeworldHistory, maxTableHeight);
                            break;
                        case IdentityHistoryTab.Race:
                            DrawRaceHistoryRows(details.CustomizationHistories, maxTableHeight);
                            break;
                    }
                });
        }

        private void DrawNameHistoryRows(List<PlayerNameHistory> entries, float maxTableHeight)
        {
            if (entries.Count == 0)
            {
                PlayerPassportComponents.DrawEmptyState("No recorded name history.");
                return;
            }

            float scale = PlayerPassportComponents.Scale;
            float estimatedH = entries.Count * (ImGui.GetTextLineHeightWithSpacing() + 4f * scale);
            bool needsScroll = estimatedH > maxTableHeight;
            var flags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;
            Vector2 size = needsScroll ? new Vector2(0f, maxTableHeight) : Vector2.Zero;
            if (needsScroll) flags |= ImGuiTableFlags.ScrollY;

            if (ImGui.BeginTable("##NameHistTbl", 2, flags, size))
            {
                ImGui.TableSetupColumn("##NameVal", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("##NameDate", ImGuiTableColumnFlags.WidthFixed);

                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    var entry = entries[i];
                    bool isCurrent = i == entries.Count - 1;

                    ImGui.TableNextRow();
                    if (isCurrent && entries.Count > 1)
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, PlayerPassportComponents.U32(PlayerPassportComponents.CurrentHighlightBg));

                    ImGui.TableNextColumn();
                    string dispEntryName = Anonymizer.PlayerName(entry.Name);
                    using (ImRaii.PushColor(ImGuiCol.Text, isCurrent ? PlayerPassportComponents.TextPrimary : PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted(dispEntryName);

                    if (ImGui.IsItemHovered())
                        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                        ImGui.SetClipboardText(dispEntryName);
                    Utils.SetHoverTooltip($"Click to copy: {dispEntryName}");

                    if (isCurrent && entries.Count > 1)
                    {
                        ImGui.SameLine(0, 5f * scale);
                        PlayerPassportComponents.DrawBadge("Current", PlayerPassportComponents.AccentBg, PlayerPassportComponents.AccentBright);
                    }

                    ImGui.TableNextColumn();
                    PlayerPassportComponents.DrawTimestampWithIcon(FormatTimestamp(entry.CreatedAt));
                }

                ImGui.EndTable();
            }
        }

        private void DrawFcHistoryRows(List<PlayerFcHistory> entries, float maxTableHeight)
        {
            if (entries.Count == 0)
            {
                PlayerPassportComponents.DrawEmptyState("No recorded Free Company history.");
                return;
            }

            float scale = PlayerPassportComponents.Scale;
            float estimatedH = (entries.Count + 1) * (ImGui.GetTextLineHeightWithSpacing() + 4f * scale);
            bool needsScroll = estimatedH > maxTableHeight;
            var flags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;
            Vector2 size = needsScroll ? new Vector2(0f, maxTableHeight) : Vector2.Zero;
            if (needsScroll) flags |= ImGuiTableFlags.ScrollY;

            if (ImGui.BeginTable("##FcHistTbl", 3, flags, size))
            {
                ImGui.TableSetupColumn("FC Tag", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn(Loc.DtFirstSeen, ImGuiTableColumnFlags.WidthFixed, 100f * scale);
                ImGui.TableSetupColumn(Loc.DtLastSeen, ImGuiTableColumnFlags.WidthFixed, 100f * scale);
                ImGui.TableHeadersRow();

                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    var entry = entries[i];
                    bool isCurrent = i == entries.Count - 1;

                    ImGui.TableNextRow();
                    if (isCurrent && entries.Count > 1)
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, PlayerPassportComponents.U32(PlayerPassportComponents.CurrentHighlightBg));

                    ImGui.TableNextColumn();
                    if (string.IsNullOrEmpty(entry.FcTag) && string.IsNullOrEmpty(entry.FcName))
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                            ImGui.TextUnformatted("(No FC)");
                    }
                    else
                    {
                        string dispTag = Anonymizer.FcTag(entry.FcTag);
                        string dispFcName = Anonymizer.FcName(entry.FcName);
                        string displayLabel = !string.IsNullOrEmpty(dispTag) && !string.IsNullOrEmpty(dispFcName)
                            ? $"<{dispTag}> {dispFcName}"
                            : (!string.IsNullOrEmpty(dispTag) ? $"<{dispTag}>" : dispFcName);
                        string copyVal = !string.IsNullOrEmpty(dispTag) ? dispTag : dispFcName;

                        using (ImRaii.PushColor(ImGuiCol.Text, isCurrent ? PlayerPassportComponents.TextPrimary : PlayerPassportComponents.TextSecondary))
                            ImGui.TextUnformatted(displayLabel);
                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            Plugin.Instance.OpenFreeCompanyWindowByTag(entry.FreeCompanyId, entry.FcTag, _viewModel?.Details.Player.HomeWorldId);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                            ImGui.SetClipboardText(copyVal);
                        string tip = entry.FreeCompanyId.HasValue
                            ? $"FC ID: {entry.FreeCompanyId.Value}\nLeft-click to open Free Company info · Right-click to copy"
                            : "Left-click to open Free Company info · Right-click to copy";
                        Utils.SetHoverTooltip(tip);
                    }

                    if (isCurrent && entries.Count > 1)
                    {
                        ImGui.SameLine(0, 5f * scale);
                        PlayerPassportComponents.DrawBadge("Current", PlayerPassportComponents.AccentBg, PlayerPassportComponents.AccentBright);
                    }

                    ImGui.TableNextColumn();
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted(FormatTimestamp(entry.FirstSeenAt));

                    ImGui.TableNextColumn();
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted(FormatTimestamp(entry.LastSeenAt));
                }

                ImGui.EndTable();
            }
        }

        private void DrawHomeworldHistoryRows(IReadOnlyList<WorldHistoryRow> entries, float maxTableHeight)
        {
            if (entries.Count == 0)
            {
                PlayerPassportComponents.DrawEmptyState("No recorded homeworld history.");
                return;
            }

            float scale = PlayerPassportComponents.Scale;
            float estimatedH = entries.Count * (ImGui.GetTextLineHeightWithSpacing() + 4f * scale);
            bool needsScroll = estimatedH > maxTableHeight;
            var flags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;
            Vector2 size = needsScroll ? new Vector2(0f, maxTableHeight) : Vector2.Zero;
            if (needsScroll) flags |= ImGuiTableFlags.ScrollY;

            if (ImGui.BeginTable("##HomeworldHistTbl", 2, flags, size))
            {
                ImGui.TableSetupColumn("##WorldVal", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("##WorldDate", ImGuiTableColumnFlags.WidthFixed);

                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    var row = entries[i];
                    bool isCurrent = i == entries.Count - 1;

                    ImGui.TableNextRow();
                    if (isCurrent && entries.Count > 1)
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, PlayerPassportComponents.U32(PlayerPassportComponents.CurrentHighlightBg));

                    ImGui.TableNextColumn();
                    using (ImRaii.PushColor(ImGuiCol.Text, isCurrent ? PlayerPassportComponents.TextPrimary : PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted(row.WorldName);
                    if (!string.IsNullOrEmpty(row.WorldTooltip))
                        Utils.SetHoverTooltip(row.WorldTooltip);

                    if (isCurrent && entries.Count > 1)
                    {
                        ImGui.SameLine(0, 5f * scale);
                        PlayerPassportComponents.DrawBadge("Current", PlayerPassportComponents.AccentBg, PlayerPassportComponents.AccentBright);
                    }

                    ImGui.TableNextColumn();
                    PlayerPassportComponents.DrawTimestampWithIcon(FormatTimestamp(row.Entry.CreatedAt));
                }

                ImGui.EndTable();
            }
        }

        private void DrawMetadataCard(PlayerPassportViewModel vm, float width)
        {
            var details = vm.Details;
            float scale = PlayerPassportComponents.Scale;

            PlayerPassportComponents.DrawCollapsibleCard(
                "MetadataCard",
                FontAwesomeIcon.Tags,
                "Categories, Tags & Overrides",
                details.Categories.Count + details.Tags.Count,
                ref _metadataOpen,
                width,
                drawHeaderRight: () =>
                {
                    using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(5f * scale, 1f * scale)))
                    {
                        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.SlidersH, "Manage##OpenCatTagMgr"))
                            CategoryTagManagerWindow.Instance.IsOpen = true;
                    }
                    Utils.SetHoverTooltip("Open Categories & Tags Manager (colors, ranks, proximity alerts).");
                },
                drawBody: () =>
                {
                    // Categories (assigned from pre-existing configured categories)
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                        ImGui.TextUnformatted("Categories");

                    ImGui.SameLine(72f * scale);
                    if (details.Categories.Count == 0)
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                            ImGui.TextUnformatted("None");
                    }
                    else
                    {
                        float maxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
                        long? removeCategoryId = null;
                        for (int i = 0; i < details.Categories.Count; i++)
                        {
                            var cat = details.Categories[i];
                            var catCol = Utils.GetUiColor(cat.Color, ImGuiColors.TankBlue);
                            float approxW = ImGui.CalcTextSize($"{cat.Name} ×").X + 18f * scale;
                            if (i > 0)
                            {
                                if (ImGui.GetItemRectMax().X + 5f * scale + approxW < maxX)
                                    ImGui.SameLine(0, 5f * scale);
                                else
                                    ImGui.SetCursorPosX(72f * scale);
                            }

                            if (!string.IsNullOrEmpty(cat.Icon))
                            {
                                Utils.DrawIconGlyph(cat.Icon, catCol);
                                ImGui.SameLine(0, 3f * scale);
                            }

                            using (ImRaii.PushColor(ImGuiCol.Text, catCol))
                            {
                                if (ImGui.SmallButton($"{cat.Name} ×##RmCat{cat.Id}"))
                                    removeCategoryId = cat.Id;
                            }
                            Utils.SetHoverTooltip($"Click to remove category '{cat.Name}'");
                        }

                        if (removeCategoryId.HasValue)
                        {
                            PersistenceContext.RemoveCategoryFromPlayer(details.Player.LocalContentId, removeCategoryId.Value);
                            SyncDetailsCategoriesFromCache(details);
                            MainWindow.Instance.InvalidateSearchCache();
                            NearbyPlayersWindow.Instance.RequestRebuild();
                            NameplateHandler.RequestRedraw();
                        }
                    }

                    var allCategories = PersistenceContext._allCategories;
                    if (ImGui.GetContentRegionAvail().X > 110f * scale)
                        ImGui.SameLine(0, 6f * scale);
                    else
                        ImGui.SetCursorPosX(72f * scale);

                    if (allCategories.Count == 0)
                    {
                        if (ImGui.SmallButton("Configure...##ConfigCatsEmpty"))
                            CategoryTagManagerWindow.Instance.OpenToTab(tagsTab: false);
                        Utils.SetHoverTooltip("No categories configured yet. Click to create categories in the Manager.");
                    }
                    else
                    {
                        if (ImGui.SmallButton("+ Assign##AssignCatBtn"))
                        {
                            _categoryPickerFilter = string.Empty;
                            ImGui.OpenPopup("##CategoryPickerPopup");
                        }
                        Utils.SetHoverTooltip("Assign or remove pre-existing configured categories.");

                        using var catPopup = ImRaii.Popup("##CategoryPickerPopup");
                        if (catPopup)
                        {
                            if (allCategories.Count > 8)
                            {
                                ImGui.SetNextItemWidth(170f * scale);
                                ImGui.InputTextWithHint("##CatPickerFilter", "Filter categories...", ref _categoryPickerFilter, 64);
                                ImGui.Separator();
                            }

                            string filter = _categoryPickerFilter.Trim();
                            bool anyShown = false;
                            for (int i = 0; i < allCategories.Count; i++)
                            {
                                var cat = allCategories[i];
                                if (!string.IsNullOrEmpty(filter) && !cat.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                                    continue;

                                anyShown = true;
                                bool isAssigned = details.Categories.Any(c => c.Id == cat.Id);
                                var catCol = Utils.GetUiColor(cat.Color, ImGuiColors.TankBlue);

                                if (cat.Color != 0)
                                {
                                    ImGui.ColorButton($"##CatPickDot{cat.Id}", catCol, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoPicker, new Vector2(10f * scale, 10f * scale));
                                    ImGui.SameLine(0, 5f * scale);
                                }

                                if (!string.IsNullOrEmpty(cat.Icon))
                                {
                                    Utils.DrawIconGlyph(cat.Icon, catCol);
                                    ImGui.SameLine(0, 4f * scale);
                                }

                                using (ImRaii.PushColor(ImGuiCol.Text, catCol))
                                {
                                    if (ImGui.Selectable($"{cat.Name}##PickCat{cat.Id}", isAssigned, ImGuiSelectableFlags.DontClosePopups))
                                    {
                                        if (isAssigned)
                                            PersistenceContext.RemoveCategoryFromPlayer(details.Player.LocalContentId, cat.Id);
                                        else
                                            PersistenceContext.AddCategoryToPlayer(details.Player.LocalContentId, cat.Id);

                                        SyncDetailsCategoriesFromCache(details);
                                        MainWindow.Instance.InvalidateSearchCache();
                                        NearbyPlayersWindow.Instance.RequestRebuild();
                                        NameplateHandler.RequestRedraw();
                                    }
                                }
                            }

                            if (!anyShown)
                                ImGui.TextDisabled("No matching categories.");

                            ImGui.Separator();
                            if (ImGui.Selectable("Manage Categories...##CatPickerManage"))
                                CategoryTagManagerWindow.Instance.OpenToTab(tagsTab: false);
                        }
                    }

                    ImGuiHelpers.ScaledDummy(2f);

                    // Tags (assigned from pre-existing configured tags)
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                        ImGui.TextUnformatted("Tags");

                    ImGui.SameLine(72f * scale);
                    if (details.Tags.Count == 0)
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                            ImGui.TextUnformatted("None");
                    }
                    else
                    {
                        float maxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
                        long? removeTagId = null;
                        for (int i = 0; i < details.Tags.Count; i++)
                        {
                            var tag = details.Tags[i];
                            var tagCol = Utils.GetUiColor(tag.Color, PlayerPassportComponents.AccentBright);
                            float approxW = ImGui.CalcTextSize($"#{tag.Name} ×").X + 18f * scale;
                            if (i > 0)
                            {
                                if (ImGui.GetItemRectMax().X + 5f * scale + approxW < maxX)
                                    ImGui.SameLine(0, 5f * scale);
                                else
                                    ImGui.SetCursorPosX(72f * scale);
                            }

                            if (!string.IsNullOrEmpty(tag.Icon))
                            {
                                Utils.DrawIconGlyph(tag.Icon, tagCol);
                                ImGui.SameLine(0, 3f * scale);
                            }

                            using (ImRaii.PushColor(ImGuiCol.Text, tagCol))
                            {
                                if (ImGui.SmallButton($"#{tag.Name} ×##RmTag{tag.Id}"))
                                    removeTagId = tag.Id;
                            }
                            Utils.SetHoverTooltip($"Click to remove tag '{tag.Name}'");
                        }

                        if (removeTagId.HasValue)
                        {
                            PersistenceContext.RemoveTagFromPlayer(details.Player.LocalContentId, removeTagId.Value);
                            SyncDetailsTagsFromCache(details);
                            MainWindow.Instance.InvalidateSearchCache();
                            NearbyPlayersWindow.Instance.RequestRebuild();
                        }
                    }

                    var allTags = PersistenceContext._allTags;
                    if (ImGui.GetContentRegionAvail().X > 110f * scale)
                        ImGui.SameLine(0, 6f * scale);
                    else
                        ImGui.SetCursorPosX(72f * scale);

                    if (allTags.Count == 0)
                    {
                        if (ImGui.SmallButton("Configure...##ConfigTagsEmpty"))
                            CategoryTagManagerWindow.Instance.OpenToTab(tagsTab: true);
                        Utils.SetHoverTooltip("No tags configured yet. Click to create tags in the Manager.");
                    }
                    else
                    {
                        if (ImGui.SmallButton("+ Assign##AssignTagBtn"))
                        {
                            _tagPickerFilter = string.Empty;
                            ImGui.OpenPopup("##TagPickerPopup");
                        }
                        Utils.SetHoverTooltip("Assign or remove pre-existing configured tags.");

                        using var tagPopup = ImRaii.Popup("##TagPickerPopup");
                        if (tagPopup)
                        {
                            if (allTags.Count > 8)
                            {
                                ImGui.SetNextItemWidth(170f * scale);
                                ImGui.InputTextWithHint("##TagPickerFilter", "Filter tags...", ref _tagPickerFilter, 64);
                                ImGui.Separator();
                            }

                            string filter = _tagPickerFilter.Trim();
                            bool anyShown = false;
                            for (int i = 0; i < allTags.Count; i++)
                            {
                                var tag = allTags[i];
                                if (!string.IsNullOrEmpty(filter) && !tag.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                                    continue;

                                anyShown = true;
                                bool isAssigned = details.Tags.Any(t => t.Id == tag.Id);
                                var tagCol = Utils.GetUiColor(tag.Color, PlayerPassportComponents.AccentBright);

                                ImGui.ColorButton($"##TagPickDot{tag.Id}", tagCol, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoPicker, new Vector2(10f * scale, 10f * scale));
                                ImGui.SameLine(0, 5f * scale);

                                if (!string.IsNullOrEmpty(tag.Icon))
                                {
                                    Utils.DrawIconGlyph(tag.Icon, tagCol);
                                    ImGui.SameLine(0, 4f * scale);
                                }

                                using (ImRaii.PushColor(ImGuiCol.Text, tagCol))
                                {
                                    if (ImGui.Selectable($"#{tag.Name}##PickTag{tag.Id}", isAssigned, ImGuiSelectableFlags.DontClosePopups))
                                    {
                                        if (isAssigned)
                                            PersistenceContext.RemoveTagFromPlayer(details.Player.LocalContentId, tag.Id);
                                        else
                                            PersistenceContext.AddTagToPlayer(details.Player.LocalContentId, tag.Id);

                                        SyncDetailsTagsFromCache(details);
                                        MainWindow.Instance.InvalidateSearchCache();
                                        NearbyPlayersWindow.Instance.RequestRebuild();
                                    }
                                }
                            }

                            if (!anyShown)
                                ImGui.TextDisabled("No matching tags.");

                            ImGui.Separator();
                            if (ImGui.Selectable("Manage Tags...##TagPickerManage"))
                                CategoryTagManagerWindow.Instance.OpenToTab(tagsTab: true);
                        }
                    }

                    ImGuiHelpers.ScaledDummy(3f);
                    PlayerPassportComponents.DrawSubtleSeparator();
                    ImGuiHelpers.ScaledDummy(3f);

                    // Per-player Proximity Alert Override & Nameplate Color Override
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                        ImGui.TextUnformatted("Alert");

                    ImGui.SameLine(72f * scale);
                    int alertOverride = Math.Clamp(details.Player.ProximityAlertOverride, 0, 2);
                    ImGui.SetNextItemWidth(135f * scale);
                    if (ImGui.Combo("##PlayerAlertOverride", ref alertOverride, AlertOverrideLabels, AlertOverrideLabels.Length))
                    {
                        details.Player.ProximityAlertOverride = alertOverride;
                        PersistenceContext.UpdatePlayerAlertOverride(details.Player.LocalContentId, alertOverride);
                    }
                    Utils.SetHoverTooltip("Override category proximity alert behavior for this specific character.");

                    ImGui.SameLine(0, 12f * scale);
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                        ImGui.TextUnformatted("Name Color");

                    ImGui.SameLine(0, 6f * scale);
                    uint customCol = details.Player.CustomColor;
                    var colVec = customCol == 0 ? new Vector4(0.25f, 0.25f, 0.30f, 1f) : Utils.GetUiColor(customCol, ImGuiColors.DalamudWhite);
                    if (ImGui.ColorButton("##PlayerColorBtn", colVec, ImGuiColorEditFlags.NoTooltip, new Vector2(18f * scale, 18f * scale)))
                    {
                        ImGui.OpenPopup("##PlayerColorPopup");
                    }
                    Utils.SetHoverTooltip(customCol == 0 ? "Nameplate color override: Inherit category (click to pick)" : $"Nameplate color override: UIColor #{customCol} (click to change)");

                    if (customCol != 0)
                    {
                        ImGui.SameLine(0, 4f * scale);
                        if (ImGui.SmallButton("Reset##ResetPlayerCol"))
                        {
                            details.Player.CustomColor = 0;
                            PersistenceContext.UpdatePlayerCustomColor(details.Player.LocalContentId, 0);
                            NameplateHandler.RequestRedraw();
                        }
                    }

                    using (var popup = ImRaii.Popup("##PlayerColorPopup"))
                    {
                        if (popup)
                        {
                            uint picked = details.Player.CustomColor;
                            CategoryTagManagerWindow.DrawColorSwatchPicker("Color", ref picked, "PlayerOverride");
                            if (picked != details.Player.CustomColor)
                            {
                                details.Player.CustomColor = picked;
                                PersistenceContext.UpdatePlayerCustomColor(details.Player.LocalContentId, picked);
                                NameplateHandler.RequestRedraw();
                            }
                        }
                    }
                });
        }

        private static void SyncDetailsCategoriesFromCache(LocalPlayerDetails details)
        {
            details.Categories.Clear();
            if (PersistenceContext._playerCategoriesCache.TryGetValue(details.Player.LocalContentId, out var cached))
                details.Categories.AddRange(cached);
        }

        private static void SyncDetailsTagsFromCache(LocalPlayerDetails details)
        {
            details.Tags.Clear();
            if (PersistenceContext._playerTagsCache.TryGetValue(details.Player.LocalContentId, out var cached))
                details.Tags.AddRange(cached);
        }

        private void DrawNotesCard(PlayerPassportViewModel vm, float width)
        {
            var details = vm.Details;
            float scale = PlayerPassportComponents.Scale;

            PlayerPassportComponents.DrawCollapsibleCard(
                "NotesCard",
                FontAwesomeIcon.FileAlt,
                "Notes",
                null,
                ref _notesOpen,
                width,
                drawHeaderRight: () =>
                {
                    using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(5f * scale, 1f * scale)))
                    {
                        if (_notesDirty)
                        {
                            using (ImRaii.PushColor(ImGuiCol.Button, PlayerPassportComponents.AccentBg))
                            {
                                if (ImGui.SmallButton("Save##SavePlayerNotes"))
                                {
                                    PersistenceContext.UpdatePlayerNotes(details.Player.LocalContentId, _notesBuffer);
                                    details.Player.Notes = string.IsNullOrWhiteSpace(_notesBuffer) ? null : _notesBuffer.Trim();
                                    _notesDirty = false;
                                    MainWindow.Instance.InvalidateSearchCache();
                                }
                            }
                            ImGui.SameLine(0, 4f * scale);
                        }

                        if (ImGuiComponents.IconButton("##ToggleNotesSize", _notesExpanded ? FontAwesomeIcon.CompressAlt : FontAwesomeIcon.Pen))
                        {
                            _notesExpanded = !_notesExpanded;
                            _notesOpen = true;
                        }
                        Utils.SetHoverTooltip(_notesExpanded ? "Compact notes editor" : "Expand notes editor");
                    }
                },
                drawBody: () =>
                {
                    float notesHeight = (_notesExpanded ? 120f : (string.IsNullOrWhiteSpace(_notesBuffer) ? 40f : 56f)) * scale;
                    if (ImGui.InputTextMultiline("##PlayerNotesInput", ref _notesBuffer, 4096, new Vector2(ImGui.GetContentRegionAvail().X, notesHeight)))
                    {
                        _notesDirty = true;
                    }

                    if (string.IsNullOrWhiteSpace(_notesBuffer) && !ImGui.IsItemActive())
                    {
                        var min = ImGui.GetItemRectMin();
                        var dl = ImGui.GetWindowDrawList();
                        dl.AddText(
                            new Vector2(min.X + 7f * scale, min.Y + 5f * scale),
                            PlayerPassportComponents.U32(PlayerPassportComponents.TextMuted),
                            "No notes added...");
                    }
                });
        }

        private void DrawTechnicalDetailsCard(PlayerPassportViewModel vm)
        {
            var details = vm.Details;
            var player = details.Player;
            float scale = PlayerPassportComponents.Scale;

            PlayerPassportComponents.DrawCollapsibleCard(
                "AccountIdHistoryCard",
                FontAwesomeIcon.Database,
                "Technical Details  ·  Account ID History",
                details.AccountHistories.Count,
                ref _technicalDetailsOpen,
                0f,
                drawBody: () =>
                {
                    PlayerPassportComponents.DrawCopyableMonoValue("Content ID", player.LocalContentId.ToString(), "ContentId");
                    PlayerPassportComponents.DrawCopyableMonoValue("Account ID", player.AccountId?.ToString(), "AccountId");

                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted("PSync ID");

                    ImGui.SameLine(115f * scale);
                    float psyncWidth = Math.Min(210f * scale, Math.Max(95f * scale, ImGui.GetContentRegionAvail().X - 95f * scale));
                    ImGui.SetNextItemWidth(psyncWidth);
                    using (ImRaii.PushFont(UiBuilder.MonoFont))
                    {
                        if (ImGui.InputTextWithHint("##PSyncIdInput", "Enter PSync / Mare UID...", ref _psyncIdBuffer, 64))
                            _psyncIdDirty = true;
                    }

                    ImGui.SameLine(0, 4f * scale);
                    using (ImRaii.Disabled(!_psyncIdDirty))
                    {
                        if (ImGui.SmallButton("Save##SavePSyncId"))
                        {
                            PersistenceContext.UpdatePlayerPSyncId(player.LocalContentId, _psyncIdBuffer);
                            player.PSyncId = string.IsNullOrWhiteSpace(_psyncIdBuffer) ? null : _psyncIdBuffer.Trim();
                            _psyncIdDirty = false;
                            MainWindow.Instance.InvalidateSearchCache();
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(player.PSyncId))
                    {
                        ImGui.SameLine(0, 4f * scale);
                        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(4f * scale, 1f * scale)))
                        {
                            if (ImGuiComponents.IconButton("##CopyPSyncId", FontAwesomeIcon.Copy))
                                ImGui.SetClipboardText(player.PSyncId);
                        }
                        Utils.SetHoverTooltip("Copy PSync ID");
                    }

                    ImGuiHelpers.ScaledDummy(4f);
                    PlayerPassportComponents.DrawSubtleSeparator();
                    ImGuiHelpers.ScaledDummy(3f);

                    if (details.AccountHistories.Count > 1)
                        ImGui.TextColored(ImGuiColors.DalamudYellow, $"Rotated Account IDs ({details.AccountHistories.Count})");
                    else
                        PlayerPassportComponents.DrawSectionHeader("Account ID History", details.AccountHistories.Count);

                    if (details.ClusterAccountIds.Count > details.AccountHistories.Count)
                    {
                        ImGui.SameLine(0, 6f * scale);
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                            ImGui.TextUnformatted($"({details.ClusterAccountIds.Count} total across linked alts)");
                    }

                    ImGuiHelpers.ScaledDummy(2f);

                    if (details.AccountHistories.Count == 0)
                    {
                        PlayerPassportComponents.DrawEmptyState("No Account ID history recorded.");
                    }
                    else
                    {
                        var flags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;
                        if (ImGui.BeginTable("_CharacterAccounts", 4, flags))
                        {
                            ImGui.TableSetupColumn(Loc.MnAccountId, ImGuiTableColumnFlags.WidthStretch);
                            ImGui.TableSetupColumn(Loc.DtFirstSeen, ImGuiTableColumnFlags.WidthFixed, 120f * scale);
                            ImGui.TableSetupColumn(Loc.DtLastSeen, ImGuiTableColumnFlags.WidthFixed, 120f * scale);
                            ImGui.TableSetupColumn("##CopyCol", ImGuiTableColumnFlags.WidthFixed, 26f * scale);

                            for (int i = details.AccountHistories.Count - 1; i >= 0; i--)
                            {
                                var accEntry = details.AccountHistories[i];
                                string accIdStr = accEntry.AccountId.ToString();

                                ImGui.TableNextRow();
                                ImGui.TableNextColumn();
                                using (ImRaii.PushFont(UiBuilder.MonoFont))
                                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                                    ImGui.TextUnformatted(accIdStr);

                                ImGui.TableNextColumn();
                                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                                    ImGui.TextUnformatted(FormatTimestamp(accEntry.FirstSeenAt));

                                ImGui.TableNextColumn();
                                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                                    ImGui.TextUnformatted(FormatTimestamp(accEntry.LastSeenAt));

                                ImGui.TableNextColumn();
                                using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(4f * scale, 1f * scale)))
                                {
                                    if (ImGuiComponents.IconButton($"##CopyAccHist_{i}", FontAwesomeIcon.Copy))
                                        ImGui.SetClipboardText(accIdStr);
                                }
                                Utils.SetHoverTooltip($"Copy Account ID {accIdStr}");
                            }

                            ImGui.EndTable();
                        }
                    }
                });
        }

        private void DrawManualAltLinkControls(LocalPlayerDetails details)
        {
            float scale = PlayerPassportComponents.Scale;

            ImGui.SetNextItemWidth(Math.Min(220f * scale, ImGui.GetContentRegionAvail().X));
            ImGui.InputTextWithHint("##LinkAltSearch", "Search player name or ContentId...", ref _linkAltSearchInput, 64);

            string trimmed = _linkAltSearchInput.Trim();
            if (ulong.TryParse(trimmed, out ulong directCid) && directCid != 0 && directCid != details.Player.LocalContentId)
            {
                ImGui.SameLine(0, 5f * scale);
                if (ImGui.Button($"Link {directCid}##LinkDirectCid"))
                {
                    if (PersistenceContext.AddManualAltLink(details.Player.LocalContentId, directCid))
                    {
                        _linkAltStatusMessage = $"Linked ContentId {directCid} as alt.";
                        _linkAltSearchInput = string.Empty;
                        Plugin.Instance.RefreshOpenDetailsWindows();
                        MainWindow.Instance.InvalidateSearchCache();
                    }
                }
            }

            if (trimmed.Length >= 2)
            {
                string lower = trimmed.ToLowerInvariant();
                var matches = PersistenceContext._playerCache
                    .Where(kvp => kvp.Key != details.Player.LocalContentId
                        && !PersistenceContext.IsDirectlyManuallyLinked(details.Player.LocalContentId, kvp.Key)
                        && (kvp.Value.Name.ToLowerInvariant().Contains(lower) || kvp.Key.ToString().Contains(lower)))
                    .OrderByDescending(kvp => kvp.Value.LastSeenAt)
                    .Take(10)
                    .ToList();

                if (matches.Count > 0)
                {
                    using var child = ImRaii.Child("##LinkAltMatches", new Vector2(ImGui.GetContentRegionAvail().X, Math.Min(135, matches.Count * 24 + 8) * scale), false);
                    if (child)
                    {
                        int mIdx = 0;
                        foreach (var (cid, cached) in matches)
                        {
                            string worldName = cached.HomeWorldId.HasValue ? Utils.GetWorldName(cached.HomeWorldId.Value) : "Unknown";
                            if (ImGui.SmallButton($"Link##LinkMatch{mIdx}"))
                            {
                                if (PersistenceContext.AddManualAltLink(details.Player.LocalContentId, cid))
                                {
                                    _linkAltStatusMessage = $"Linked {cached.Name}@{worldName} as alt.";
                                    _linkAltSearchInput = string.Empty;
                                    Plugin.Instance.RefreshOpenDetailsWindows();
                                    MainWindow.Instance.InvalidateSearchCache();
                                }
                            }
                            ImGui.SameLine();
                            ImGui.TextUnformatted($"{cached.Name}@{worldName}");
                            ImGui.SameLine();
                            ImGui.TextDisabled($"({cid})");
                            mIdx++;
                        }
                    }
                }
                else if (!ulong.TryParse(trimmed, out _))
                {
                    ImGui.TextDisabled("No matching characters found in local SQLite.");
                }
            }
        }

        private void DrawRetainersCard(List<LocalRetainerDetails> retainers)
        {
            PlayerPassportComponents.DrawCollapsibleCard(
                "RetainersCard",
                FontAwesomeIcon.ShoppingBag,
                Loc.MnRetainers,
                retainers.Count,
                ref _retainersOpen,
                0f,
                drawBody: () =>
                {
                    if (_seeExtraDetailsOfRetainer != null)
                    {
                        if (_seeExtraDetailsOfRetainer.NameHistories.Count > 0)
                        {
                            ImGui.BeginGroup();
                            ImGui.TextUnformatted(Loc.DtNameHistory);
                            if (ImGui.BeginTable("_RetainerNames", DetailedRetainerNamesTableColumn.Length, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg))
                            {
                                Utils.SetupTableColumns(DetailedRetainerNamesTableColumn);
                                int idx = 0;
                                foreach (var nameEntry in _seeExtraDetailsOfRetainer.NameHistories)
                                {
                                    ImGui.TableNextRow();
                                    ImGui.TableNextColumn();
                                    string dispRetHistName = Anonymizer.RetainerName(nameEntry.Name);
                                    Utils.CopyButton(dispRetHistName, $"##RetainerDetailName{idx}");
                                    ImGui.TextUnformatted(dispRetHistName);

                                    ImGui.TableNextColumn();
                                    ImGui.TextUnformatted(FormatTimestamp(nameEntry.CreatedAt));
                                    idx++;
                                }
                                ImGui.EndTable();
                            }
                            ImGui.EndGroup();
                        }

                        if (_seeExtraDetailsOfRetainer.WorldHistories.Count > 0)
                        {
                            ImGui.SameLine();
                            ImGui.BeginGroup();
                            ImGui.TextUnformatted(Loc.DtHomeworldHistory);
                            if (ImGui.BeginTable("_RetainerWorlds", DetailedPlayerWorldsTableColumn.Length, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg))
                            {
                                Utils.SetupTableColumns(DetailedPlayerWorldsTableColumn);
                                foreach (var worldEntry in _seeExtraDetailsOfRetainer.WorldHistories)
                                {
                                    ImGui.TableNextRow();
                                    ImGui.TableNextColumn();
                                    Utils.DisplayWorldInfo(worldEntry.WorldId);

                                    ImGui.TableNextColumn();
                                    ImGui.TextUnformatted(FormatTimestamp(worldEntry.CreatedAt));
                                }
                                ImGui.EndTable();
                            }
                            ImGui.EndGroup();
                        }

                        ImGuiHelpers.ScaledDummy(3f);
                        PlayerPassportComponents.DrawSubtleSeparator();
                        ImGuiHelpers.ScaledDummy(3f);
                    }

                    if (ImGui.BeginTable("_Retainers", DetailedPlayerRetainerTableColumn.Length, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                    {
                        Utils.SetupTableColumns(DetailedPlayerRetainerTableColumn);

                        int index = 0;
                        foreach (var entry in retainers)
                        {
                            var retainer = entry.Retainer;
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();

                            if (entry.NameHistories.Count > 1 || entry.WorldHistories.Count > 1)
                            {
                                if (ImGui.SmallButton($"{Loc.DtRetainerInfo}##RetInfo{index}"))
                                    _seeExtraDetailsOfRetainer = entry;
                                ImGui.SameLine();
                            }

                            string retainerName = string.IsNullOrEmpty(retainer.Name) ? "---" : Anonymizer.RetainerName(retainer.Name);
                            Utils.CopyButton(retainerName, $"##RetainerName{index}");
                            ImGui.TextUnformatted(retainerName);

                            ImGui.TableNextColumn();
                            Utils.DisplayWorldInfo(retainer.WorldId);

                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(FormatTimestamp(retainer.LastSeenAt));

                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(FormatTimestamp(retainer.FirstSeenAt));

                            ImGui.TableNextColumn();
                            string dispOwner = Anonymizer.PlayerName(entry.OwnerName);
                            Utils.CopyButton(dispOwner, $"##RetainerOwnerName{index}");
                            ImGui.TextUnformatted(dispOwner);

                            ImGui.TableNextColumn();
                            using (ImRaii.PushFont(UiBuilder.MonoFont))
                                ImGui.TextUnformatted(retainer.LocalContentId.ToString());

                            index++;
                        }

                        ImGui.EndTable();
                    }
                });
        }

        private void DrawLocationHistory(PlayerPassportViewModel vm)
        {
            float scale = PlayerPassportComponents.Scale;

            PlayerPassportComponents.DrawSectionHeader(Loc.DtLocationHistory, vm.Locations.Count);

            float filterWidth = Math.Min(190f * scale, Math.Max(110f * scale, ImGui.GetContentRegionAvail().X * 0.34f));
            float partyChkW = 86f * scale;
            if (ImGui.GetContentRegionAvail().X > filterWidth + partyChkW + 140f * scale)
            {
                ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - filterWidth - partyChkW - 8f * scale);
            }
            ImGui.Checkbox("Party Only##LocPartyOnly", ref _locationPartyOnly);
            ImGui.SameLine(0, 8f * scale);
            ImGui.SetNextItemWidth(filterWidth);
            ImGui.InputTextWithHint("##LocFilter", "Filter zone, world, job...", ref _locationFilterInput, 64);

            ImGuiHelpers.ScaledDummy(3f);

            bool filterChanged = !string.Equals(_locationFilterInput, _lastLocationFilter, StringComparison.Ordinal)
                || _locationPartyOnly != _lastLocationPartyOnly;
            bool vmChanged = !ReferenceEquals(_locationsBuiltForVm, vm);
            if (vmChanged || filterChanged)
                RebuildLocationRows(vm);

            var tableFlags = ImGuiTableFlags.BordersInnerH
                | ImGuiTableFlags.RowBg
                | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.Sortable
                | ImGuiTableFlags.Resizable
                | ImGuiTableFlags.SizingStretchProp;

            if (ImGui.BeginTable("_Territories", 6, tableFlags, Vector2.Zero))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn(Loc.DtLastSeenZoneName, ImGuiTableColumnFlags.WidthStretch, 0f, 0);
                ImGui.TableSetupColumn("Job / Party", ImGuiTableColumnFlags.WidthFixed, 108f * scale, 1);
                ImGui.TableSetupColumn(Loc.MnWorld, ImGuiTableColumnFlags.WidthFixed, 100f * scale, 2);
                ImGui.TableSetupColumn(Loc.DtFirstSeen, ImGuiTableColumnFlags.WidthFixed, 118f * scale, 3);
                ImGui.TableSetupColumn(Loc.DtLastSeen, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending, 118f * scale, 4);
                ImGui.TableSetupColumn("##LocActions", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort, 50f * scale, 5);
                ImGui.TableHeadersRow();

                var sortSpecs = ImGui.TableGetSortSpecs();
                if (sortSpecs.SpecsDirty)
                {
                    if (sortSpecs.SpecsCount > 0)
                    {
                        var spec = sortSpecs.Specs;
                        _locationSortColumn = spec.ColumnIndex;
                        _locationSortDirection = spec.SortDirection;
                        SortLocationRows();
                    }
                    sortSpecs.SpecsDirty = false;
                }

                if (_displayedLocations.Count > 0)
                {
                    unsafe
                    {
                        var clipper = new ImGuiListClipper();
                        clipper.Begin(_displayedLocations.Count);
                        try
                        {
                            while (clipper.Step())
                            {
                                for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                                {
                                    DrawLocationHistoryRow(_displayedLocations[i], i);
                                }
                            }
                        }
                        finally
                        {
                            clipper.End();
                        }
                    }
                }

                ImGui.EndTable();
            }

            if (_displayedLocations.Count == 0 && vm.Locations.Count > 0)
                PlayerPassportComponents.DrawEmptyState("No location entries match the current filter.");
        }

        private void DrawLocationHistoryRow(LocationHistoryRow row, int index)
        {
            var entry = row.Entry;
            float scale = PlayerPassportComponents.Scale;

            ImGui.TableNextRow();
            ImGui.PushID((int)(entry.Id & 0x7FFFFFFF) ^ (index * 31));
            try
            {
                ImGui.TableNextColumn();
                if (row.IsDuty)
                {
                    Utils.IconText(PlayerPassportComponents.Accent, FontAwesomeIcon.Dungeon);
                    ImGui.SameLine(0, 5f * scale);
                }

                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                    ImGui.TextUnformatted(row.ZoneName);
                if (!string.IsNullOrEmpty(row.ZoneTooltip))
                    Utils.SetHoverTooltip(row.ZoneTooltip);

                // Job / Party context
                ImGui.TableNextColumn();
                if (row.InParty)
                {
                    PlayerPassportComponents.DrawBadge("Party", PlayerPassportComponents.ManualBadgeBg, PlayerPassportComponents.ManualBadgeText);
                    if (!string.IsNullOrEmpty(row.JobDisplay))
                        ImGui.SameLine(0, 4f * scale);
                }
                if (!string.IsNullOrEmpty(row.JobDisplay))
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted(row.JobDisplay);
                }
                else if (!row.InParty)
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextMuted))
                        ImGui.TextUnformatted("---");
                }

                ImGui.TableNextColumn();
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                    ImGui.TextUnformatted(row.WorldName);
                if (!string.IsNullOrEmpty(row.WorldTooltip))
                    Utils.SetHoverTooltip(row.WorldTooltip);

                ImGui.TableNextColumn();
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                    ImGui.TextUnformatted(FormatTimestamp(entry.FirstSeenAt));

                ImGui.TableNextColumn();
                using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextPrimary))
                    ImGui.TextUnformatted(FormatTimestamp(entry.LastSeenAt));

                ImGui.TableNextColumn();
                using (ImRaii.Disabled(!row.HasPosition))
                {
                    if (ImGui.SmallButton($"{Loc.DtMapButton}##MapBtn"))
                    {
                        var playerPos = Utils.Vector3FromString(entry.PlayerPos!);
                        var mapLink = new MapLinkPayload(
                            row.TerritoryRowId,
                            row.MapRowId,
                            playerPos.X,
                            playerPos.Z
                        );
                        Plugin._gameGui.OpenMapWithMapLink(mapLink);
                    }
                }
            }
            finally
            {
                ImGui.PopID();
            }
        }

        private void RebuildLocationRows(PlayerPassportViewModel vm)
        {
            _locationsBuiltForVm = vm;
            _lastLocationFilter = _locationFilterInput;
            _lastLocationPartyOnly = _locationPartyOnly;
            _displayedLocations.Clear();

            string filter = _locationFilterInput.Trim();
            foreach (var row in vm.Locations)
            {
                if (_locationPartyOnly && !row.InParty)
                    continue;

                if (!string.IsNullOrEmpty(filter)
                    && !row.ZoneName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !row.WorldName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !row.JobDisplay.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _displayedLocations.Add(row);
            }

            SortLocationRows();
        }

        private void SortLocationRows()
        {
            bool asc = _locationSortDirection == ImGuiSortDirection.Ascending;
            _displayedLocations.Sort((a, b) =>
            {
                int cmp = _locationSortColumn switch
                {
                    0 => string.Compare(a.ZoneName, b.ZoneName, StringComparison.OrdinalIgnoreCase),
                    1 => string.Compare(a.JobDisplay, b.JobDisplay, StringComparison.OrdinalIgnoreCase),
                    2 => string.Compare(a.WorldName, b.WorldName, StringComparison.OrdinalIgnoreCase),
                    3 => a.Entry.FirstSeenAt.CompareTo(b.Entry.FirstSeenAt),
                    _ => a.Entry.LastSeenAt.CompareTo(b.Entry.LastSeenAt),
                };

                if (cmp == 0)
                    cmp = a.Entry.LastSeenAt.CompareTo(b.Entry.LastSeenAt);

                return asc ? cmp : -cmp;
            });
        }

        private void DrawRaceHistoryRows(List<PlayerCustomizationHistory> entries, float maxTableHeight)
        {
            float scale = PlayerPassportComponents.Scale;
            int validCount = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                if (PlayerPassportViewModel.IsCustomizationValid(entries[i]))
                    validCount++;
            }

            if (validCount == 0)
            {
                PlayerPassportComponents.DrawEmptyState("No recorded race / customization history.");
                return;
            }

            float estimatedH = (validCount + 1) * (ImGui.GetTextLineHeightWithSpacing() + 4f * scale);
            bool needsScroll = estimatedH > maxTableHeight;
            var flags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;
            Vector2 size = needsScroll ? new Vector2(0f, maxTableHeight) : Vector2.Zero;
            if (needsScroll) flags |= ImGuiTableFlags.ScrollY;

            if (ImGui.BeginTable("##RaceHistTbl", 5, flags, size))
            {
                ImGui.TableSetupColumn("Race", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Ht", ImGuiTableColumnFlags.WidthFixed, 34f * scale);
                ImGui.TableSetupColumn("Mus", ImGuiTableColumnFlags.WidthFixed, 36f * scale);
                ImGui.TableSetupColumn("Bust", ImGuiTableColumnFlags.WidthFixed, 36f * scale);
                ImGui.TableSetupColumn(Loc.MnAddedAt, ImGuiTableColumnFlags.WidthFixed, 92f * scale);
                ImGui.TableHeadersRow();

                bool firstValid = true;
                foreach (var customization in entries)
                {
                    if (!PlayerPassportViewModel.IsCustomizationValid(customization))
                        continue;

                    ImGui.TableNextRow();
                    if (firstValid && validCount > 1)
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, PlayerPassportComponents.U32(PlayerPassportComponents.CurrentHighlightBg));

                    ImGui.TableNextColumn();
                    var race = (GenderSubRace)(customization.GenderRace ?? (int)GenderSubRace.Unknown);
                    var gender = race.SplitRace().Gender;
                    var genderIcon = gender == Gender.Male ? FontAwesomeIcon.Mars : FontAwesomeIcon.Venus;
                    var genderColor = gender == Gender.Male ? ImGuiColors.ParsedBlue : ImGuiColors.ParsedPink;

                    Utils.IconText(genderColor, genderIcon);
                    ImGui.SameLine(0, 4f * scale);
                    string raceText = $"{race.ToRaceName()} · {race.ToSubRaceName()}";
                    using (ImRaii.PushColor(ImGuiCol.Text, firstValid ? PlayerPassportComponents.TextPrimary : PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted(raceText);
                    Utils.SetHoverTooltip($"{gender.ToName()} {race.ToRaceName()} ({race.ToSubRaceName()})");

                    ImGui.TableNextColumn();
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted($"{customization.Height}%");

                    ImGui.TableNextColumn();
                    if (gender == Gender.Male || race == GenderSubRace.SeawolfFemale || race == GenderSubRace.HellsguardFemale)
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                            ImGui.TextUnformatted($"{customization.MuscleMass}%");
                    }
                    else
                    {
                        ImGui.TextDisabled("---");
                    }

                    ImGui.TableNextColumn();
                    if (gender == Gender.Male)
                    {
                        ImGui.TextDisabled("---");
                    }
                    else
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                            ImGui.TextUnformatted($"{customization.BustSize}%");
                    }

                    ImGui.TableNextColumn();
                    using (ImRaii.PushColor(ImGuiCol.Text, PlayerPassportComponents.TextSecondary))
                        ImGui.TextUnformatted(FormatTimestamp(customization.CreatedAt));

                    firstValid = false;
                }

                ImGui.EndTable();
            }
        }

        private string FormatTimestamp(long unixTime)
        {
            if (unixTime <= 0)
                return "---";

            return Config.bShowDetailedDate
                ? $"{Tools.UnixTimeConverter(unixTime)} ({Tools.ToTimeSinceString(unixTime)})"
                : Tools.ToTimeSinceString(unixTime);
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }
    }
}
