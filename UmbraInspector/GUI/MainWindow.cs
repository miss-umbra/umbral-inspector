using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Microsoft.Extensions.Logging;
using UmbraInspector.Database;
using UmbraInspector.GUI.MainWindowTab;
using UmbraInspector.Handlers;
using UmbraInspector.Properties;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using static UmbraInspector.Handlers.PersistenceContext;

namespace UmbraInspector.GUI
{
    public class MainWindow : Window, IDisposable
    {
        private const string WindowId = "###UmbraInspectorMain";
        private static MainWindow _instance = null!;
        public static MainWindow Instance => _instance;

        public Configuration Config => Plugin.Instance.Configuration;

        private string[] PlayerSearchTableColumns = null!;
        private string[] RetainerSearchTableColumns = null!;
        private string[] AltFinderTableColumns = null!;
        private string[] WorldsTableColumns = null!;
        private string[] FavoritedPlayersColumns = null!;

        public string _searchContent = string.Empty;
        public int TablePlayerMaxLimit = 200;

        public static int _TotalPlayers_Value;
        public static int _TotalRetainers_Value;
        private long _lastStatsRefreshUnix;

        private int _selectedPlayerOrRetainer;
        private int _selectedNameOrId;
        private bool _filterMatchAnyPartOfName = true;
        private bool _showFilters;
        private string _selectedCategoryFilter = string.Empty;
        private string _selectedTagFilter = string.Empty;

        private string[] _entityComboItems = null!;
        private string[] _searchModeComboItems = null!;

        private List<LocalPlayerSearchResult> _playerResults = new();
        private List<LocalRetainerSearchResult> _retainerResults = new();
        private string _lastQueryKey = string.Empty;

        private List<AltClusterSummary> _altClusters = new();
        private List<AltClusterSummary> _filteredAltClusters = new();
        private int _altFilteredCharCount;
        private volatile bool _altClustersDirty = true;
        private volatile bool _altClustersLoading;
        private bool _altFilterDirty = true;
        private string _altFinderFilter = string.Empty;
        private int _altFinderSortMode;
        private bool _altFinderRotatedOnly;
        private bool _altFinderManualOnly;
        private readonly string[] _altFinderSortItems = ["Most Alts", "Recently Seen", "Most Account IDs"];

        private List<FreeCompanySummary> _trackedFcs = new();
        private List<FreeCompanySummary> _filteredFcs = new();
        private int _solidFcCount;
        private int _softFcCount;
        private volatile bool _fcTrackerDirty = true;
        private volatile bool _fcTrackerLoading;
        private bool _fcFilterDirty = true;
        private string _fcTrackerFilter = string.Empty;
        private int _fcTrackerSortMode;
        private int _fcTrackerMatchFilter; // 0=All, 1=Solid (ID), 2=Soft (Tag), 3=Conflicts / Potential
        private readonly string[] _fcTrackerSortItems = ["Recently Seen", "Most Members", "Most Changes", "Name"];
        private readonly string[] _fcTrackerMatchFilterItems = ["All Matches", "Solid (ID)", "Soft (Tag)", "Conflicts / Potential"];
        private ulong _selectedFcId;
        private string _selectedFcTag = string.Empty;
        private ushort? _selectedFcWorldId;
        private FcTrackKind _selectedFcKind;
        private FreeCompanyDetails? _selectedFcDetails;
        private volatile bool _selectedFcDetailsDirty;
        private volatile bool _selectedFcDetailsLoading;

        private string _myFavoritesTabTitle = string.Empty;
        private readonly Dictionary<int, bool> _favoritedCharacterNoteVisibility = new();
        private bool _showRemoveConfirmation;
        private long _playerIdToRemove = -1;
        private int _selectedFavoriteIndex = -1;

        private bool _isDatabasePendingDeletion;
        private long _databaseLastRefreshTicks;
        private long _databaseSize;
        private long _databaseLogSize;

        private string _playerTrackDbPath = string.Empty;
        private bool _isImportingPlayerTrack;
        private string _playerTrackImportStatus = string.Empty;
        private bool _playerTrackImportFailed;

        private string _echoPath = string.Empty;
        private string _lastCheckedEchoPath = string.Empty;
        private bool _echoPathHasFiles;
        private bool _isImportingEcho;
        private string _echoImportStatus = string.Empty;
        private bool _echoImportFailed;

        private string _psyncLogPath = string.Empty;
        private string _lastCheckedPSyncPath = string.Empty;
        private bool _psyncPathHasFiles;
        private bool _isImportingPSync;
        private string _psyncImportStatus = string.Empty;
        private bool _psyncImportFailed;

        private List<WorldStatRow> _worldStats = new();

        public MainWindow() : base(WindowId, ImGuiWindowFlags.None)
        {
            _instance = this;
            LanguageChanged();
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(770, 545),
                MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
            };

            TitleBarButtons.Add(new()
            {
                Click = (m) => { if (m == ImGuiMouseButton.Left) NearbyPlayersWindow.Instance.Toggle(); },
                Icon = FontAwesomeIcon.Users,
                IconOffset = new(1, 2),
                ShowTooltip = () => ImGui.SetTooltip("Toggle Nearby Players Window (/umbra nearby)"),
            });
            TitleBarButtons.Add(new()
            {
                Click = (m) => { if (m == ImGuiMouseButton.Left) CategoryTagManagerWindow.Instance.Toggle(); },
                Icon = FontAwesomeIcon.Tags,
                IconOffset = new(2, 2),
                ShowTooltip = () => ImGui.SetTooltip("Open Categories & Tags Manager"),
            });
            TitleBarButtons.Add(new()
            {
                Click = (m) =>
                {
                    if (m == ImGuiMouseButton.Left)
                    {
                        Config.AnonymousMode = !Config.AnonymousMode;
                        Config.Save();
                        Plugin.Instance.RefreshOpenDetailsWindows();
                        NameplateHandler.RequestRedraw();
                    }
                    else if (m == ImGuiMouseButton.Right && Config.AnonymousMode)
                    {
                        Anonymizer.Reroll();
                        Plugin.Instance.RefreshOpenDetailsWindows();
                        NameplateHandler.RequestRedraw();
                    }
                },
                Icon = FontAwesomeIcon.UserSecret,
                IconOffset = new(2, 2),
                ShowTooltip = () => ImGui.SetTooltip(Config.AnonymousMode
                    ? "Anonymous Mode: ON (/umbra anon)\nLeft-click to disable\nRight-click to re-roll names"
                    : "Anonymous Mode: OFF (/umbra anon)\nLeft-click to hide real names & FC tags for screenshots"),
            });
            TitleBarButtons.Add(new()
            {
                Click = (m) => { if (m == ImGuiMouseButton.Left) SettingsWindow.Instance.IsOpen = true; },
                Icon = FontAwesomeIcon.Cog,
                IconOffset = new(2, 2),
                ShowTooltip = () => ImGui.SetTooltip(Loc.MnOpenSettingsMenu),
            });
        }

        private void UpdateWindowTitle()
            => WindowName = $"{Loc.TitleMainMenu}{WindowId}";

        public void LanguageChanged()
        {
            UpdateWindowTitle();

            _entityComboItems = [Loc.MnCharacter, "Retainer"];
            _searchModeComboItems = [Loc.MnByName, Loc.MnById];

            PlayerSearchTableColumns =
            [
                Loc.MnName, "FC", Loc.MnHomeWorldColumn, "Categories / Tags", Loc.MnAccountCount, Loc.MnRetainerCount, Loc.MnRetainers, Loc.MnContentId, Loc.MnAccountId
            ];

            RetainerSearchTableColumns =
            [
                Loc.MnName, Loc.MnHomeWorldColumn, Loc.DtOwnerName, Loc.MnOwnerContentId, Loc.MnContentId
            ];

            AltFinderTableColumns =
            [
                "Alts", "Characters", "Worlds", Loc.MnAccountId, Loc.MnRetainerCount, Loc.DtLastSeen
            ];

            WorldsTableColumns =
            [
                Loc.MnWorld, "DataCenter", Loc.StCharacterCountColumn, Loc.StRetainerCountColumn
            ];

            FavoritedPlayersColumns =
            [
                Loc.MnName, Loc.MnContentId, Loc.MnAccountId, Loc.MnAddNote, Loc.MnRemove
            ];
        }

        public override void OnOpen()
        {
            base.OnOpen();
            ReloadMainWindowStats();
            InvalidateSearchCache();
        }

        public static void ReloadMainWindowStats()
        {
            UpdateStatisticsValues();
            _ = Task.Run(() =>
            {
                UpdateRetainers();
                Instance?.RebuildWorldStats();
            });
        }

        public static void UpdateStatisticsValues()
        {
            _TotalPlayers_Value = PersistenceContext._playerCache.Count;
            _TotalRetainers_Value = PersistenceContext._retainerCache.Count;
        }

        public void SearchLocalPlayerByName(string name)
        {
            IsOpen = true;
            _selectedPlayerOrRetainer = 0;
            _selectedNameOrId = 0;
            _searchContent = name;
            InvalidateSearchCache();
        }

        public void InvalidateSearchCache()
        {
            _lastQueryKey = string.Empty;
            _altClustersDirty = true;
            _fcTrackerDirty = true;
            _selectedFcDetailsDirty = true;
        }

        public void InvalidateFcTrackerCache()
        {
            _fcTrackerDirty = true;
            _selectedFcDetailsDirty = true;
        }

        public unsafe void OpenAdventurePlate(ulong contentId)
        {
            try
            {
                AgentCharaCard.Instance()->OpenCharaCard(contentId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to open adventurer plate");
            }
        }

        public override void Draw()
        {
            using var tabBar = ImRaii.TabBar("TabsMain");
            if (!tabBar)
                return;

            using (var tabSearch = ImRaii.TabItem(Loc.MnTabSearchCharacterAndRetainer))
            {
                if (tabSearch)
                    DrawLocalSearchTab();
            }

            string altFinderTitle = _altClusters.Count > 0
                ? $"Alt Finder ({_altClusters.Count})###AltFinderTab"
                : "Alt Finder###AltFinderTab";
            using (var tabAltFinder = ImRaii.TabItem(altFinderTitle))
            {
                if (tabAltFinder)
                    DrawAltFinderTab();
            }

            string fcTrackerTitle = _trackedFcs.Count > 0
                ? $"FC Tracker ({_trackedFcs.Count})###FcTrackerTab"
                : "FC Tracker###FcTrackerTab";
            using (var tabFcTracker = ImRaii.TabItem(fcTrackerTitle))
            {
                if (tabFcTracker)
                    DrawFcTrackerTab();
            }

            _myFavoritesTabTitle = Config.FavoritedPlayer.Count > 0
                ? $"{Loc.MnTabMyFavorites} ({Config.FavoritedPlayer.Count})"
                : Loc.MnTabMyFavorites;

            using (var tabFav = ImRaii.TabItem($"{_myFavoritesTabTitle}###FavoritesTab"))
            {
                if (tabFav)
                    DrawMyFavoritesTab();
            }

            using (var tabStats = ImRaii.TabItem(Loc.MnDatabaseStats))
            {
                if (tabStats)
                    DrawLocalStatisticsTab();
            }
        }

        private void DrawLocalSearchTab()
        {
            var arrowDir = _showFilters ? ImGuiDir.Up : ImGuiDir.Down;
            bool filtersActive = !_filterMatchAnyPartOfName
                || WorldSelectorWindow.Instance.SelectedWorlds.Count > 0
                || !string.IsNullOrEmpty(_selectedCategoryFilter)
                || !string.IsNullOrEmpty(_selectedTagFilter);

            using (ImRaii.PushColor(ImGuiCol.Button, filtersActive ? ImGuiColors.TankBlue : ImGuiColors.DalamudGrey3))
            {
                if (ImGui.ArrowButton("filtersArrow", arrowDir))
                    _showFilters = !_showFilters;
                Utils.SetHoverTooltip(Loc.MnFilters);
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(100 * ImGuiHelpers.GlobalScale);
            if (ImGui.Combo("##entityType", ref _selectedPlayerOrRetainer, _entityComboItems, _entityComboItems.Length))
            {
                InvalidateSearchCache();
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(100 * ImGuiHelpers.GlobalScale);
            if (ImGui.Combo("##searchMode", ref _selectedNameOrId, _searchModeComboItems, _searchModeComboItems.Length))
            {
                InvalidateSearchCache();
            }

            string entityLabel = _selectedPlayerOrRetainer == 0 ? Loc.MnCharacter : "Retainer";
            string modeLabel = _selectedNameOrId == 0 ? Loc.MnNameComboBox : Loc.MnId;

            ImGui.SameLine();
            ImGui.Text("->");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
            if (ImGui.InputTextWithHint("##searchC", string.Format(Loc.MnTextInputEnterHere, entityLabel, modeLabel), ref _searchContent, 64, ImGuiInputTextFlags.AutoSelectAll))
            {
                InvalidateSearchCache();
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Sync, "Refresh"))
            {
                UpdateRetainers();
                InvalidateSearchCache();
            }

            if (_showFilters)
            {
                ImGuiHelpers.ScaledDummy(2.0f);
                ImGui.Separator();
                ImGuiHelpers.ScaledDummy(2.0f);

                if (ImGui.Checkbox(Loc.MnFilterMatchAnyPartOfName, ref _filterMatchAnyPartOfName))
                {
                    InvalidateSearchCache();
                }

                ImGui.SameLine();
                Utils.ColoredTextWrapped(ImGuiColors.HealerGreen, " --- ");
                ImGui.SameLine();

                if (ImGui.Button(Loc.MnSearchByWorld))
                {
                    WorldSelectorWindow.Instance.IsOpen = !WorldSelectorWindow.Instance.IsOpen;
                }

                var selectedWorlds = WorldSelectorWindow.Instance.SelectedWorlds;
                if (selectedWorlds.Count > 0)
                {
                    ImGui.SameLine();
                    ImGui.Text($"{Loc.MnSelectedWorlds} {selectedWorlds.Count}");
                    Utils.SetHoverTooltip(string.Join(", ", selectedWorlds.Select(w => w.WorldName)));
                    ImGui.SameLine();
                    if (ImGui.Button("Clear###WorldSelector"))
                    {
                        WorldSelectorWindow.Instance.ResetSelectedWorlds();
                        InvalidateSearchCache();
                    }
                }

                // Category & Tag filters (populated from PlayerTrack import or manual edits)
                if (_selectedPlayerOrRetainer == 0 && (_allCategories.Count > 0 || _allTags.Count > 0))
                {
                    if (_allCategories.Count > 0)
                    {
                        ImGui.Text("Category:");
                        ImGui.SameLine();
                        ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
                        string catPreview = string.IsNullOrEmpty(_selectedCategoryFilter) ? "(All)" : _selectedCategoryFilter;
                        if (ImGui.BeginCombo("##CategoryFilter", catPreview))
                        {
                            if (ImGui.Selectable("(All)", string.IsNullOrEmpty(_selectedCategoryFilter)))
                            {
                                _selectedCategoryFilter = string.Empty;
                                InvalidateSearchCache();
                            }
                            foreach (var cat in _allCategories)
                            {
                                bool isSelected = string.Equals(_selectedCategoryFilter, cat.Name, StringComparison.OrdinalIgnoreCase);
                                var col = Utils.GetUiColor(cat.Color, ImGuiColors.DalamudWhite);
                                using (ImRaii.PushColor(ImGuiCol.Text, col))
                                {
                                    if (ImGui.Selectable($"{cat.Name}##CatFilter{cat.Id}", isSelected))
                                    {
                                        _selectedCategoryFilter = cat.Name;
                                        InvalidateSearchCache();
                                    }
                                }
                            }
                            ImGui.EndCombo();
                        }
                    }

                    if (_allTags.Count > 0)
                    {
                        if (_allCategories.Count > 0) ImGui.SameLine();
                        ImGui.Text("Tag:");
                        ImGui.SameLine();
                        ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
                        string tagPreview = string.IsNullOrEmpty(_selectedTagFilter) ? "(All)" : _selectedTagFilter;
                        if (ImGui.BeginCombo("##TagFilter", tagPreview))
                        {
                            if (ImGui.Selectable("(All)", string.IsNullOrEmpty(_selectedTagFilter)))
                            {
                                _selectedTagFilter = string.Empty;
                                InvalidateSearchCache();
                            }
                            foreach (var tag in _allTags)
                            {
                                bool isSelected = string.Equals(_selectedTagFilter, tag.Name, StringComparison.OrdinalIgnoreCase);
                                var col = Utils.GetUiColor(tag.Color, ImGuiColors.ParsedPurple);
                                using (ImRaii.PushColor(ImGuiCol.Text, col))
                                {
                                    if (ImGui.Selectable($"#{tag.Name}##TagFilter{tag.Id}", isSelected))
                                    {
                                        _selectedTagFilter = tag.Name;
                                        InvalidateSearchCache();
                                    }
                                }
                            }
                            ImGui.EndCombo();
                        }
                    }
                }
            }

            ImGuiHelpers.ScaledDummy(5.0f);
            ImGui.Separator();
            ImGuiHelpers.ScaledDummy(5.0f);

            string trimmed = _searchContent.Trim();
            bool hasCategoryOrTagFilter = _selectedPlayerOrRetainer == 0
                && (!string.IsNullOrEmpty(_selectedCategoryFilter) || !string.IsNullOrEmpty(_selectedTagFilter));
            if (trimmed.Length < 2 && !hasCategoryOrTagFilter)
            {
                ImGui.TextDisabled($"Enter at least 2 characters to search local SQLite ({_playerCache.Count:N0} players, {_retainerCache.Count:N0} retainers), or filter by Category/Tag.");
                return;
            }

            var selectedWorldIds = WorldSelectorWindow.Instance.SelectedWorlds.Select(w => w.WorldId).ToHashSet();
            string queryKey = $"{_selectedPlayerOrRetainer}|{_selectedNameOrId}|{_filterMatchAnyPartOfName}|{string.Join(",", selectedWorldIds.OrderBy(x => x))}|{_selectedCategoryFilter}|{_selectedTagFilter}|{trimmed.ToLowerInvariant()}|{_playerCache.Count}|{_retainerCache.Count}";
            if (queryKey != _lastQueryKey)
            {
                ExecuteLocalSearch(trimmed, selectedWorldIds);
                _lastQueryKey = queryKey;
            }

            if (_selectedPlayerOrRetainer == 0)
                DrawPlayerSearchResultsTable();
            else
                DrawRetainerSearchResultsTable();
        }

        private void ExecuteLocalSearch(string query, HashSet<uint> worldFilter)
        {
            string lowerQuery = query.ToLowerInvariant();

            if (_selectedPlayerOrRetainer == 0)
            {
                var results = new List<LocalPlayerSearchResult>();
                foreach (var (contentId, entry) in PersistenceContext._playerWithRetainersCache)
                {
                    if (worldFilter.Count > 0 && (!entry.Player.HomeWorldId.HasValue || !worldFilter.Contains(entry.Player.HomeWorldId.Value)))
                        continue;

                    _playerCategoriesCache.TryGetValue(contentId, out var cats);
                    _playerTagsCache.TryGetValue(contentId, out var tags);

                    if (!string.IsNullOrEmpty(_selectedCategoryFilter)
                        && (cats == null || !cats.Any(c => string.Equals(c.Name, _selectedCategoryFilter, StringComparison.OrdinalIgnoreCase))))
                        continue;

                    if (!string.IsNullOrEmpty(_selectedTagFilter)
                        && (tags == null || !tags.Any(t => string.Equals(t.Name, _selectedTagFilter, StringComparison.OrdinalIgnoreCase))))
                        continue;

                    bool matched;
                    if (string.IsNullOrEmpty(lowerQuery))
                    {
                        matched = true;
                    }
                    else if (_selectedNameOrId == 0)
                    {
                        string nameLower = entry.Player.Name.ToLowerInvariant();
                        string fcLower = (entry.Player.FreeCompanyTag ?? string.Empty).ToLowerInvariant();
                        string cleanQuery = lowerQuery.Trim('<', '>');
                        matched = (_filterMatchAnyPartOfName ? nameLower.Contains(lowerQuery) : nameLower.StartsWith(lowerQuery))
                            || (!string.IsNullOrEmpty(fcLower) && fcLower.Contains(cleanQuery))
                            || (!string.IsNullOrEmpty(entry.Player.Notes) && entry.Player.Notes.Contains(lowerQuery, StringComparison.OrdinalIgnoreCase))
                            || (!string.IsNullOrEmpty(entry.Player.PSyncId) && entry.Player.PSyncId.Contains(lowerQuery, StringComparison.OrdinalIgnoreCase));
                    }
                    else
                    {
                        var charAccountIds = PersistenceContext.GetAccountIdsForCharacter(contentId);
                        matched = contentId.ToString().Contains(lowerQuery)
                            || charAccountIds.Any(acc => acc.ToString().Contains(lowerQuery));
                    }

                    if (!matched)
                        continue;

                    int altCount = PersistenceContext.GetLinkedCharacterCount(contentId);
                    var allAccs = PersistenceContext.GetAccountIdsForCharacter(contentId);

                    results.Add(new LocalPlayerSearchResult
                    {
                        ContentId = contentId,
                        Player = entry.Player,
                        Retainers = entry.Retainers,
                        AccountCharacterCount = altCount,
                        AccountIds = allAccs,
                        Categories = cats ?? (IReadOnlyList<Category>)Array.Empty<Category>(),
                        Tags = tags ?? (IReadOnlyList<Tag>)Array.Empty<Tag>(),
                    });

                    if (results.Count >= TablePlayerMaxLimit)
                        break;
                }

                _playerResults = results.OrderByDescending(r => r.Player.LastSeenAt).ThenBy(r => r.Player.Name).ToList();
            }
            else
            {
                var results = new List<LocalRetainerSearchResult>();
                foreach (var retainer in _retainerCache.Values)
                {
                    if (worldFilter.Count > 0 && !worldFilter.Contains(retainer.WorldId))
                        continue;

                    bool matched;
                    if (_selectedNameOrId == 0)
                    {
                        string nameLower = (retainer.Name ?? string.Empty).ToLowerInvariant();
                        matched = _filterMatchAnyPartOfName
                            ? nameLower.Contains(lowerQuery)
                            : nameLower.StartsWith(lowerQuery);
                    }
                    else
                    {
                        matched = retainer.LocalContentId.ToString().Contains(lowerQuery)
                            || retainer.OwnerLocalContentId.ToString().Contains(lowerQuery);
                    }

                    if (!matched)
                        continue;

                    string ownerName = _playerCache.TryGetValue(retainer.OwnerLocalContentId, out var owner)
                        ? owner.Name
                        : "---";

                    results.Add(new LocalRetainerSearchResult
                    {
                        Retainer = retainer,
                        OwnerName = ownerName,
                    });

                    if (results.Count >= TablePlayerMaxLimit)
                        break;
                }

                _retainerResults = results.OrderByDescending(r => r.Retainer.LastSeenAt).ThenBy(r => r.Retainer.Name).ToList();
            }
        }

        private void DrawPlayerSearchResultsTable()
        {
            if (_playerResults.Count == 0)
            {
                ImGui.TextDisabled("No matching characters in local database.");
                return;
            }

            if (ImGui.BeginTable("LocalPlayerSearchTable", PlayerSearchTableColumns.Length, ImGuiTableFlags.BordersInner | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg))
            {
                Utils.SetupTableColumns(PlayerSearchTableColumns);

                int index = 0;
                foreach (var item in _playerResults)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();

                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.LongArrowAltRight, $"{Loc.DtOpenRightArrow}##P{index}"))
                    {
                        Plugin.Instance.OpenDetailsWindow(item.ContentId);
                    }

                    ImGui.SameLine();
                    string dispPlayerName = string.IsNullOrEmpty(item.Player.Name) ? "-" : Anonymizer.PlayerName(item.Player.Name);
                    Utils.CopyButton(dispPlayerName, $"##PName{index}");
                    ImGui.Text(dispPlayerName);

                    if (!string.IsNullOrWhiteSpace(item.Player.Notes))
                    {
                        ImGui.SameLine();
                        Utils.IconWithTooltip(FontAwesomeIcon.StickyNote, item.Player.Notes);
                    }

                    ImGui.TableNextColumn();
                    if (!string.IsNullOrEmpty(item.Player.FreeCompanyTag))
                    {
                        string dispFcTag = Anonymizer.FcTagBracketed(item.Player.FreeCompanyTag);
                        ImGui.TextColored(ImGuiColors.DalamudViolet, dispFcTag);
                        if (ImGui.IsItemHovered())
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                            Plugin.Instance.OpenFreeCompanyWindowByTag(item.Player.FreeCompanyId, item.Player.FreeCompanyTag, item.Player.HomeWorldId);
                        Utils.SetHoverTooltip($"Click to open Free Company {dispFcTag}");
                    }
                    else
                    {
                        ImGui.TextDisabled("---");
                    }

                    ImGui.TableNextColumn();
                    Utils.DisplayWorldInfo(item.Player.HomeWorldId);

                    ImGui.TableNextColumn();
                    if (item.Categories.Count > 0 || item.Tags.Count > 0)
                    {
                        bool wrote = false;
                        foreach (var cat in item.Categories)
                        {
                            if (wrote) ImGui.SameLine(0, 6);
                            var col = Utils.GetUiColor(cat.Color, ImGuiColors.TankBlue);
                            if (!string.IsNullOrEmpty(cat.Icon))
                            {
                                Utils.DrawIconGlyph(cat.Icon, col);
                                ImGui.SameLine(0, 2);
                            }
                            ImGui.TextColored(col, cat.Name);
                            wrote = true;
                        }
                        foreach (var tag in item.Tags)
                        {
                            if (wrote) ImGui.SameLine(0, 6);
                            var col = Utils.GetUiColor(tag.Color, ImGuiColors.ParsedPurple);
                            if (!string.IsNullOrEmpty(tag.Icon))
                            {
                                Utils.DrawIconGlyph(tag.Icon, col);
                                ImGui.SameLine(0, 2);
                            }
                            ImGui.TextColored(col, $"#{tag.Name}");
                            wrote = true;
                        }
                    }

                    ImGui.TableNextColumn();
                    ImGui.Text(item.AccountCharacterCount > 0 ? item.AccountCharacterCount.ToString() : string.Empty);

                    ImGui.TableNextColumn();
                    ImGui.Text(item.Retainers.Count > 0 ? item.Retainers.Count.ToString() : string.Empty);

                    ImGui.TableNextColumn();
                    if (item.Retainers.Count > 0)
                        ImGui.Text(string.Join(", ", item.Retainers.Select(r => Anonymizer.RetainerName(r.Name))));

                    ImGui.TableNextColumn();
                    Utils.CopyButton(item.ContentId.ToString(), $"##PCId{index}");
                    ImGui.Text(item.ContentId.ToString());

                    if (_clientState.IsLoggedIn)
                    {
                        ImGui.SameLine();
                        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Panorama, $"Adv. Plate##Adv{index}"))
                        {
                            OpenAdventurePlate(item.ContentId);
                        }
                        Utils.SetHoverTooltip(Loc.MnOpenAdventurerPlate);
                    }

                    ImGui.TableNextColumn();
                    string accStr = item.Player.AccountId?.ToString() ?? (item.AccountIds.Count > 0 ? item.AccountIds.First().ToString() : string.Empty);
                    Utils.CopyButton(accStr, $"##PAcc{index}");
                    ImGui.Text(accStr);
                    if (item.AccountIds.Count > 1)
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(ImGuiColors.DalamudYellow, $"(+{item.AccountIds.Count - 1})");
                        Utils.SetHoverTooltip($"Known Account IDs ({item.AccountIds.Count}):\n{string.Join("\n", item.AccountIds)}");
                    }

                    index++;
                }

                ImGui.EndTable();
            }
        }

        private void DrawRetainerSearchResultsTable()
        {
            if (_retainerResults.Count == 0)
            {
                ImGui.TextDisabled("No matching retainers in local database.");
                return;
            }

            if (ImGui.BeginTable("LocalRetainerSearchTable", RetainerSearchTableColumns.Length, ImGuiTableFlags.BordersInner | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg))
            {
                Utils.SetupTableColumns(RetainerSearchTableColumns);

                int index = 0;
                foreach (var item in _retainerResults)
                {
                    var retainer = item.Retainer;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();

                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.LongArrowAltRight, $"{Loc.DtOpenRightArrow}##R{index}"))
                    {
                        Plugin.Instance.OpenDetailsWindow(retainer.OwnerLocalContentId);
                    }

                    ImGui.SameLine();
                    string dispRetainerName = string.IsNullOrEmpty(retainer.Name) ? "---" : Anonymizer.RetainerName(retainer.Name);
                    Utils.CopyButton(dispRetainerName, $"##RName{index}");
                    ImGui.Text(dispRetainerName);

                    ImGui.TableNextColumn();
                    Utils.DisplayWorldInfo(retainer.WorldId);

                    ImGui.TableNextColumn();
                    string dispOwnerName = item.OwnerName == "---" ? "---" : Anonymizer.PlayerName(item.OwnerName);
                    Utils.CopyButton(dispOwnerName, $"##ROwner{index}");
                    ImGui.Text(dispOwnerName);

                    ImGui.TableNextColumn();
                    Utils.CopyButton(retainer.OwnerLocalContentId.ToString(), $"##ROwnerId{index}");
                    ImGui.Text(retainer.OwnerLocalContentId.ToString());

                    ImGui.TableNextColumn();
                    Utils.CopyButton(retainer.LocalContentId.ToString(), $"##RCId{index}");
                    ImGui.Text(retainer.LocalContentId.ToString());

                    index++;
                }

                ImGui.EndTable();
            }
        }

        private void DrawFcTrackerTab()
        {
            if (_fcTrackerDirty && !_fcTrackerLoading)
            {
                _fcTrackerDirty = false;
                _fcTrackerLoading = true;
                _ = Task.Run(() =>
                {
                    try
                    {
                        var loaded = PersistenceContext.GetTrackedFreeCompanies();
                        int solid = 0;
                        int soft = 0;
                        for (int i = 0; i < loaded.Count; i++)
                        {
                            if (loaded[i].Kind == FcTrackKind.Solid) solid++;
                            else if (loaded[i].Kind == FcTrackKind.SoftTag) soft++;
                        }
                        _trackedFcs = loaded;
                        _solidFcCount = solid;
                        _softFcCount = soft;
                        _fcFilterDirty = true;
                    }
                    finally
                    {
                        _fcTrackerLoading = false;
                    }
                });
            }

            bool hasSelection = _selectedFcId != 0 || !string.IsNullOrEmpty(_selectedFcTag);
            if (hasSelection && !_selectedFcDetailsLoading && (_selectedFcDetails == null
                || _selectedFcDetails.Kind != _selectedFcKind
                || _selectedFcDetails.FreeCompany.FreeCompanyId != _selectedFcId
                || (_selectedFcId == 0 && (!string.Equals(_selectedFcDetails.FreeCompany.Tag, _selectedFcTag, StringComparison.Ordinal) || _selectedFcDetails.FreeCompany.WorldId != _selectedFcWorldId))
                || _selectedFcDetailsDirty))
            {
                _selectedFcDetailsDirty = false;
                _selectedFcDetailsLoading = true;
                ulong reqId = _selectedFcId;
                string reqTag = _selectedFcTag;
                ushort? reqWorld = _selectedFcWorldId;
                FcTrackKind reqKind = _selectedFcKind;
                _ = Task.Run(() =>
                {
                    try
                    {
                        _selectedFcDetails = PersistenceContext.GetFreeCompanyDetails(reqId, reqTag, reqWorld, reqKind);
                    }
                    finally
                    {
                        _selectedFcDetailsLoading = false;
                    }
                });
            }

            float scale = ImGuiHelpers.GlobalScale;

            // Top filter & sort bar
            ImGui.SetNextItemWidth(230f * scale);
            if (ImGui.InputTextWithHint("##FcTrackerFilter", "Filter by FC name, <tag>, master, world, member...", ref _fcTrackerFilter, 64))
                _fcFilterDirty = true;

            ImGui.SameLine();
            ImGui.SetNextItemWidth(135f * scale);
            if (ImGui.Combo("##FcTrackerMatchFilter", ref _fcTrackerMatchFilter, _fcTrackerMatchFilterItems, _fcTrackerMatchFilterItems.Length))
                _fcFilterDirty = true;

            ImGui.SameLine();
            ImGui.SetNextItemWidth(125f * scale);
            if (ImGui.Combo("##FcTrackerSort", ref _fcTrackerSortMode, _fcTrackerSortItems, _fcTrackerSortItems.Length))
                _fcFilterDirty = true;

            ImGui.SameLine();
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Sync, "Refresh##FcTrackerRefresh"))
            {
                _fcTrackerDirty = true;
                _selectedFcDetailsDirty = true;
            }

            ImGui.SameLine();
            if (_fcTrackerLoading)
                ImGui.TextColored(ImGuiColors.DalamudViolet, "Loading...");
            else
                ImGui.TextDisabled($"Solid: {_solidFcCount:N0} · Soft: {_softFcCount:N0}");
            Utils.SetHoverTooltip(
                "Solid: Confirmed by Free Company ID (from Examine, Company Profile, or your own FC).\n" +
                "Soft: Matched by <Tag> only until an FC ID is observed.\n" +
                "If 2+ distinct FC IDs share the same <Tag> on the same world, soft-matching stops for that tag and non-ID'd players are grouped under Potential Members.");

            var trackedSnapshot = _trackedFcs;
            if (trackedSnapshot.Count == 0)
            {
                ImGuiHelpers.ScaledDummy(8f);
                ImGui.TextWrapped(_fcTrackerLoading
                    ? "Loading Free Companies..."
                    : "No Free Companies tracked yet. Sight players with FC tags for soft matching, or examine players / view Company Profiles to confirm FCs by ID.");
                return;
            }

            // Recompute filtered & sorted list only when data or filters change (zero per-frame LINQ/sorting)
            if (_fcFilterDirty)
            {
                _fcFilterDirty = false;
                IEnumerable<FreeCompanySummary> filtered = trackedSnapshot;
                filtered = _fcTrackerMatchFilter switch
                {
                    1 => filtered.Where(s => s.Kind == FcTrackKind.Solid),
                    2 => filtered.Where(s => s.Kind == FcTrackKind.SoftTag),
                    3 => filtered.Where(s => s.HasTagConflict || s.Kind == FcTrackKind.Potential),
                    _ => filtered,
                };

                string q = _fcTrackerFilter.Trim().ToLowerInvariant();
                string cleanTagQ = q.Trim('<', '>');
                if (!string.IsNullOrEmpty(q))
                {
                    filtered = filtered.Where(s =>
                        s.FreeCompany.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || s.FreeCompany.Tag.Contains(cleanTagQ, StringComparison.OrdinalIgnoreCase)
                        || (s.FreeCompany.MasterName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                        || (s.FreeCompany.WorldId.HasValue && Utils.GetWorldName(s.FreeCompany.WorldId.Value).Contains(q, StringComparison.OrdinalIgnoreCase))
                        || (s.FreeCompany.FreeCompanyId != 0 && s.FreeCompany.FreeCompanyId.ToString().Contains(q, StringComparison.Ordinal))
                        || s.MemberNames.Any(m => m.Contains(q, StringComparison.OrdinalIgnoreCase)));
                }

                filtered = _fcTrackerSortMode switch
                {
                    1 => filtered.OrderByDescending(s => s.CurrentMemberCount + s.PastMemberCount).ThenBy(s => s.Kind).ThenByDescending(s => s.FreeCompany.LastSeenAt),
                    2 => filtered.OrderByDescending(s => s.NameChangeCount + s.TagChangeCount).ThenBy(s => s.Kind).ThenByDescending(s => s.FreeCompany.LastSeenAt),
                    3 => filtered.OrderBy(s => s.FreeCompany.Name, StringComparer.OrdinalIgnoreCase),
                    _ => filtered.OrderBy(s => s.Kind == FcTrackKind.Solid ? 0 : (s.Kind == FcTrackKind.Potential ? 1 : 2)).ThenByDescending(s => s.FreeCompany.LastSeenAt),
                };

                _filteredFcs = filtered.ToList();
            }

            var fcList = _filteredFcs;
            float availY = ImGui.GetContentRegionAvail().Y;
            var detailsSnapshot = _selectedFcDetails;
            float listHeight = detailsSnapshot != null ? Math.Max(150f * scale, availY * 0.44f) : availY;

            if (ImGui.BeginTable("##FcTrackerTable", 8,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0, listHeight)))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Match", ImGuiTableColumnFlags.WidthFixed, 76f * scale);
                ImGui.TableSetupColumn("Free Company", ImGuiTableColumnFlags.WidthStretch, 2.2f);
                ImGui.TableSetupColumn("Tag", ImGuiTableColumnFlags.WidthFixed, 72f * scale);
                ImGui.TableSetupColumn("World", ImGuiTableColumnFlags.WidthFixed, 90f * scale);
                ImGui.TableSetupColumn("Master", ImGuiTableColumnFlags.WidthStretch, 1.2f);
                ImGui.TableSetupColumn("Members", ImGuiTableColumnFlags.WidthFixed, 105f * scale);
                ImGui.TableSetupColumn("Changes", ImGuiTableColumnFlags.WidthFixed, 68f * scale);
                ImGui.TableSetupColumn("Last Seen", ImGuiTableColumnFlags.WidthFixed, 85f * scale);
                ImGui.TableHeadersRow();

                unsafe
                {
                    var clipper = new ImGuiListClipper();
                    clipper.Begin(fcList.Count);
                    try
                    {
                        while (clipper.Step())
                        {
                            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                            {
                                var item = fcList[i];
                                var fc = item.FreeCompany;
                                bool isSelected = _selectedFcKind == item.Kind
                                    && _selectedFcId == fc.FreeCompanyId
                                    && (fc.FreeCompanyId != 0 || (string.Equals(_selectedFcTag, fc.Tag, StringComparison.Ordinal) && _selectedFcWorldId == fc.WorldId));

                                ImGui.TableNextRow();
                                ImGui.TableNextColumn();

                                string rowId = fc.FreeCompanyId != 0
                                    ? $"FcRow_{fc.FreeCompanyId}"
                                    : $"FcRow_{item.Kind}_{fc.Tag}_{fc.WorldId ?? 0}";
                                string matchLabel = item.Kind switch
                                {
                                    FcTrackKind.Solid => item.HasTagConflict ? "Solid (!)" : "Solid",
                                    FcTrackKind.Potential => "Potential",
                                    _ => "Soft",
                                };
                                var matchColor = item.Kind switch
                                {
                                    FcTrackKind.Solid => item.HasTagConflict ? ImGuiColors.DalamudYellow : ImGuiColors.HealerGreen,
                                    FcTrackKind.Potential => ImGuiColors.DalamudYellow,
                                    _ => ImGuiColors.DalamudGrey,
                                };

                                using (ImRaii.PushColor(ImGuiCol.Text, matchColor))
                                {
                                    if (ImGui.Selectable($"{matchLabel}##{rowId}", isSelected, ImGuiSelectableFlags.SpanAllColumns))
                                    {
                                        _selectedFcId = fc.FreeCompanyId;
                                        _selectedFcTag = fc.Tag;
                                        _selectedFcWorldId = fc.WorldId;
                                        _selectedFcKind = item.Kind;
                                        _selectedFcDetailsDirty = true;
                                    }
                                }
                                if (ImGui.IsItemHovered())
                                {
                                    string matchTip = item.Kind switch
                                    {
                                        FcTrackKind.Solid when item.HasTagConflict =>
                                            "Solid match (FC ID confirmed).\nTag conflict detected: 2+ distinct FCs share this <Tag> on this world, so soft-matching is disabled.",
                                        FcTrackKind.Solid =>
                                            $"Solid match (FC ID #{fc.FreeCompanyId}).\nSolid current: {item.SolidCurrentCount} · Soft-matched current: {item.SoftCurrentCount}",
                                        FcTrackKind.Potential =>
                                            "Potential members: non-ID'd players sharing an ambiguous <Tag> with 2+ distinct ID'd FCs.\nExamine these players in-game to confirm which FC they belong to.",
                                        _ =>
                                            "Soft match (Tag only — no FC ID captured yet).\nExamine any member or view their Company Profile to upgrade to a Solid match.",
                                    };
                                    ImGui.SetTooltip(matchTip);
                                }

                                ImGui.TableNextColumn();
                                string displayName = !string.IsNullOrWhiteSpace(fc.Name) ? Anonymizer.FcName(fc.Name) : $"FC #{fc.FreeCompanyId}";
                                ImGui.TextUnformatted(displayName);

                                ImGui.TableNextColumn();
                                if (!string.IsNullOrEmpty(fc.Tag))
                                    ImGui.TextColored(ImGuiColors.DalamudViolet, Anonymizer.FcTagBracketed(fc.Tag));
                                else
                                    ImGui.TextDisabled("---");

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(fc.WorldId.HasValue ? Utils.GetWorldName(fc.WorldId.Value) : "---");

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(string.IsNullOrWhiteSpace(fc.MasterName) ? "---" : Anonymizer.PlayerName(fc.MasterName));

                                ImGui.TableNextColumn();
                                string memberSummary = item.Kind == FcTrackKind.Solid && item.SoftCurrentCount > 0
                                    ? $"{item.CurrentMemberCount} ({item.SolidCurrentCount} ID)"
                                    : (item.PastMemberCount > 0 ? $"{item.CurrentMemberCount} (+{item.PastMemberCount} past)" : $"{item.CurrentMemberCount}");
                                ImGui.TextUnformatted(memberSummary);
                                if (item.Kind == FcTrackKind.Solid && ImGui.IsItemHovered())
                                {
                                    string memTip = $"Solid current: {item.SolidCurrentCount}\nSoft current: {item.SoftCurrentCount}\nPast tracked: {item.PastMemberCount}";
                                    if (item.PotentialMemberCount > 0)
                                        memTip += $"\nPotential (un-ID'd {Anonymizer.FcTagBracketed(fc.Tag)}): {item.PotentialMemberCount}";
                                    if (fc.MemberCount is > 0)
                                        memTip += $"\nIn-game roster total: {fc.MemberCount.Value}";
                                    ImGui.SetTooltip(memTip);
                                }

                                ImGui.TableNextColumn();
                                int totalChanges = item.NameChangeCount + item.TagChangeCount;
                                if (totalChanges > 0)
                                    ImGui.TextColored(ImGuiColors.DalamudYellow, $"{totalChanges}");
                                else
                                    ImGui.TextDisabled("0");
                                if (totalChanges > 0 && ImGui.IsItemHovered())
                                    ImGui.SetTooltip($"Name changes: {item.NameChangeCount}\nTag changes: {item.TagChangeCount}");

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(fc.LastSeenAt > 0 ? Tools.ToTimeSinceString(fc.LastSeenAt) : "---");
                            }
                        }
                    }
                    finally
                    {
                        clipper.End();
                    }
                }

                ImGui.EndTable();
            }

            // Detail pane for selected FC
            if (detailsSnapshot != null)
            {
                var d = detailsSnapshot;
                var fc = d.FreeCompany;

                ImGuiHelpers.ScaledDummy(4f);
                ImGui.Separator();
                ImGuiHelpers.ScaledDummy(3f);

                // Match status badge
                if (d.Kind == FcTrackKind.Solid)
                    ImGui.TextColored(ImGuiColors.HealerGreen, "[Solid · FC ID]");
                else if (d.Kind == FcTrackKind.Potential)
                    ImGui.TextColored(ImGuiColors.DalamudYellow, "[Potential · Ambiguous Tag]");
                else
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "[Soft · Tag Only]");

                ImGui.SameLine();
                string headerName = string.IsNullOrWhiteSpace(fc.Name) ? $"FC #{fc.FreeCompanyId}" : Anonymizer.FcName(fc.Name);
                ImGui.TextColored(ImGuiColors.DalamudViolet, headerName);
                if (!string.IsNullOrEmpty(fc.Tag) && d.Kind == FcTrackKind.Solid)
                {
                    ImGui.SameLine();
                    ImGui.TextUnformatted(Anonymizer.FcTagBracketed(fc.Tag));
                }
                if (fc.WorldId.HasValue)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled($"· {Utils.GetWorldName(fc.WorldId.Value)}");
                }

                if (d.Kind == FcTrackKind.Solid && fc.FreeCompanyId != 0)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled($"· ID: {fc.FreeCompanyId}");
                    ImGui.SameLine();
                    Utils.CopyButton(fc.FreeCompanyId.ToString(), "##CopyFcIdBtn");

                    ImGui.SameLine();
                    if (ImGui.SmallButton("Lodestone##FcLodestoneBtn"))
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = $"https://na.finalfantasyxiv.com/lodestone/freecompany/{fc.FreeCompanyId}/",
                                UseShellExecute = true,
                            });
                        }
                        catch { }
                    }
                }

                // Tag conflict callout with quick-jump buttons to the conflicting ID'd FCs
                if (d.HasTagConflict && d.ConflictingFreeCompanies.Count > 0)
                {
                    string dispConflictTag = Anonymizer.FcTagBracketed(fc.Tag);
                    ImGui.TextColored(ImGuiColors.DalamudYellow,
                        d.Kind == FcTrackKind.Potential
                            ? $"Tag {dispConflictTag} is shared by {d.ConflictingFreeCompanies.Count} distinct FCs (soft-matching disabled):"
                            : $"Tag {dispConflictTag} is also used by {d.ConflictingFreeCompanies.Count} other ID'd FC(s) — soft-matching disabled:");
                    for (int c = 0; c < d.ConflictingFreeCompanies.Count; c++)
                    {
                        var other = d.ConflictingFreeCompanies[c];
                        ImGui.SameLine();
                        string btnLabel = !string.IsNullOrWhiteSpace(other.Name) ? Anonymizer.FcName(other.Name) : $"FC #{other.FreeCompanyId}";
                        if (ImGui.SmallButton($"{btnLabel}##JumpFc_{other.FreeCompanyId}"))
                        {
                            _selectedFcId = other.FreeCompanyId;
                            _selectedFcTag = other.Tag;
                            _selectedFcWorldId = other.WorldId;
                            _selectedFcKind = FcTrackKind.Solid;
                            _selectedFcDetailsDirty = true;
                        }
                    }
                }

                var metaParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(fc.MasterName)) metaParts.Add($"Master: {Anonymizer.PlayerName(fc.MasterName)}");
                if (fc.MemberCount is > 0) metaParts.Add($"Roster: {fc.MemberCount.Value}");
                if (!string.IsNullOrWhiteSpace(fc.EstateName)) metaParts.Add($"Estate: {fc.EstateName}");
                if (fc.FirstSeenAt > 0) metaParts.Add($"First seen: {Tools.ToTimeSinceString(fc.FirstSeenAt)}");
                if (metaParts.Count > 0)
                    ImGui.TextDisabled(string.Join("  ·  ", metaParts));

                if (!string.IsNullOrWhiteSpace(fc.Slogan))
                    ImGui.TextWrapped($"\"{fc.Slogan}\"");

                ImGuiHelpers.ScaledDummy(2f);

                using var subTabs = ImRaii.TabBar("##FcDetailSubTabs");
                if (subTabs)
                {
                    string currTabLabel = d.Kind == FcTrackKind.Potential
                        ? $"Potential Current ({d.CurrentMembers.Count})###FcCurrMembers"
                        : $"Current Members ({d.CurrentMembers.Count})###FcCurrMembers";
                    using (var tCurr = ImRaii.TabItem(currTabLabel))
                    {
                        if (tCurr)
                            DrawFcMembersTable("##FcCurrTbl", d.CurrentMembers, showCurrentFc: false);
                    }

                    string pastTabLabel = d.Kind == FcTrackKind.Potential
                        ? $"Potential Past ({d.PastMembers.Count})###FcPastMembers"
                        : $"Past Members ({d.PastMembers.Count})###FcPastMembers";
                    using (var tPast = ImRaii.TabItem(pastTabLabel))
                    {
                        if (tPast)
                            DrawFcMembersTable("##FcPastTbl", d.PastMembers, showCurrentFc: true);
                    }

                    if (d.Kind == FcTrackKind.Solid && d.HasTagConflict)
                    {
                        using (var tPot = ImRaii.TabItem($"Potential Members ({d.PotentialMembers.Count})###FcPotMembers"))
                        {
                            if (tPot)
                                DrawFcMembersTable("##FcPotTbl", d.PotentialMembers, showCurrentFc: true);
                        }
                    }

                    if (d.Kind == FcTrackKind.Solid)
                    {
                        using (var tHist = ImRaii.TabItem($"Name & Tag History ({d.NameHistories.Count}/{d.TagHistories.Count})###FcHistTab"))
                        {
                            if (tHist)
                                DrawFcNameTagHistory(d);
                        }
                    }
                }
            }
        }

        private static void DrawFcMembersTable(string id, List<FreeCompanyMemberRow> members, bool showCurrentFc)
        {
            if (members.Count == 0)
            {
                ImGui.TextDisabled(showCurrentFc ? "No past members recorded." : "No current members recorded.");
                return;
            }

            float scale = ImGuiHelpers.GlobalScale;
            int cols = showCurrentFc ? 6 : 5;
            if (ImGui.BeginTable(id, cols,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                Vector2.Zero))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Match", ImGuiTableColumnFlags.WidthFixed, 68f * scale);
                ImGui.TableSetupColumn("Player", ImGuiTableColumnFlags.WidthStretch, 2.0f);
                ImGui.TableSetupColumn("World", ImGuiTableColumnFlags.WidthFixed, 95f * scale);
                ImGui.TableSetupColumn("First Seen in FC", ImGuiTableColumnFlags.WidthFixed, 108f * scale);
                ImGui.TableSetupColumn("Last Seen in FC", ImGuiTableColumnFlags.WidthFixed, 108f * scale);
                if (showCurrentFc)
                    ImGui.TableSetupColumn("Current FC", ImGuiTableColumnFlags.WidthFixed, 95f * scale);
                ImGui.TableHeadersRow();

                unsafe
                {
                    var clipper = new ImGuiListClipper();
                    clipper.Begin(members.Count);
                    try
                    {
                        while (clipper.Step())
                        {
                            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                            {
                                var m = members[i];
                                ImGui.TableNextRow();
                                ImGui.TableNextColumn();
                                var (mLabel, mCol) = m.MatchKind switch
                                {
                                    FcMemberMatchKind.Solid => ("Solid", ImGuiColors.HealerGreen),
                                    FcMemberMatchKind.Potential => ("Potential", ImGuiColors.DalamudYellow),
                                    _ => ("Soft", ImGuiColors.DalamudGrey),
                                };
                                using (ImRaii.PushColor(ImGuiCol.Text, mCol))
                                {
                                    if (ImGui.Selectable($"{mLabel}##FcMem_{id}_{m.ContentId}", false, ImGuiSelectableFlags.SpanAllColumns))
                                        Plugin.Instance.OpenDetailsWindow(m.ContentId);
                                }

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(Anonymizer.PlayerName(m.Name));

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(m.HomeWorldId.HasValue ? Utils.GetWorldName(m.HomeWorldId.Value) : "---");

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(m.FirstSeenInFc > 0 ? Tools.ToTimeSinceString(m.FirstSeenInFc) : "---");

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(m.LastSeenInFc > 0 ? Tools.ToTimeSinceString(m.LastSeenInFc) : "---");

                                if (showCurrentFc)
                                {
                                    ImGui.TableNextColumn();
                                    if (!string.IsNullOrEmpty(m.CurrentFcTag))
                                    {
                                        string dispCurrFc = Anonymizer.FcTagBracketed(m.CurrentFcTag);
                                        ImGui.TextColored(ImGuiColors.DalamudViolet, dispCurrFc);
                                        if (ImGui.IsItemHovered())
                                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                                        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                                            Plugin.Instance.OpenFreeCompanyWindowByTag(null, m.CurrentFcTag, m.HomeWorldId);
                                        Utils.SetHoverTooltip($"Click to open Free Company {dispCurrFc}");
                                    }
                                    else
                                    {
                                        ImGui.TextDisabled("(No FC)");
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        clipper.End();
                    }
                }

                ImGui.EndTable();
            }
        }

        private static void DrawFcNameTagHistory(FreeCompanyDetails details)
        {
            if (ImGui.BeginTable("##FcHistSplit", 2, ImGuiTableFlags.SizingStretchSame, Vector2.Zero))
            {
                ImGui.TableSetupColumn("##FcNamesCol");
                ImGui.TableSetupColumn("##FcTagsCol");
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.TextColored(ImGuiColors.DalamudViolet, $"Name History ({details.NameHistories.Count})");
                if (ImGui.BeginTable("##FcNameHistTbl", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, Vector2.Zero))
                {
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Recorded", ImGuiTableColumnFlags.WidthFixed, 100f * ImGuiHelpers.GlobalScale);
                    ImGui.TableHeadersRow();

                    foreach (var nh in details.NameHistories)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(Anonymizer.FcName(nh.Name));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(nh.CreatedAt > 0 ? Tools.ToTimeSinceString(nh.CreatedAt) : "---");
                    }
                    ImGui.EndTable();
                }

                ImGui.TableNextColumn();
                ImGui.TextColored(ImGuiColors.DalamudViolet, $"Tag History ({details.TagHistories.Count})");
                if (ImGui.BeginTable("##FcTagHistTbl", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, Vector2.Zero))
                {
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableSetupColumn("Tag", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Recorded", ImGuiTableColumnFlags.WidthFixed, 100f * ImGuiHelpers.GlobalScale);
                    ImGui.TableHeadersRow();

                    foreach (var th in details.TagHistories)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(Anonymizer.FcTagBracketed(th.Tag));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(th.CreatedAt > 0 ? Tools.ToTimeSinceString(th.CreatedAt) : "---");
                    }
                    ImGui.EndTable();
                }

                ImGui.EndTable();
            }
        }

        private void DrawAltFinderTab()
        {
            if (_altClustersDirty && !_altClustersLoading)
            {
                _altClustersDirty = false;
                _altClustersLoading = true;
                _ = Task.Run(() =>
                {
                    try
                    {
                        _altClusters = PersistenceContext.GetAllAltClusters();
                        _altFilterDirty = true;
                    }
                    finally
                    {
                        _altClustersLoading = false;
                    }
                });
            }

            ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
            if (ImGui.InputTextWithHint("##AltFinderSearch", "Filter name, FC, or Account ID...", ref _altFinderFilter, 64))
                _altFilterDirty = true;

            ImGui.SameLine();
            ImGui.Text("Sort:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(135 * ImGuiHelpers.GlobalScale);
            if (ImGui.Combo("##AltFinderSort", ref _altFinderSortMode, _altFinderSortItems, _altFinderSortItems.Length))
                _altFilterDirty = true;

            ImGui.SameLine();
            if (ImGui.Checkbox("Rotated IDs", ref _altFinderRotatedOnly))
                _altFilterDirty = true;
            Utils.SetHoverTooltip("Show only players whose characters span multiple rotated Account IDs.");

            ImGui.SameLine();
            if (ImGui.Checkbox("Manual", ref _altFinderManualOnly))
                _altFilterDirty = true;
            Utils.SetHoverTooltip("Show only players with manually linked alts.");

            ImGui.SameLine();
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Sync, "Refresh##AltFinderRefresh"))
            {
                UpdateRetainers();
                _altClustersDirty = true;
            }

            var clusterSnapshot = _altClusters;
            if (_altFilterDirty)
            {
                _altFilterDirty = false;
                string filterLower = _altFinderFilter.Trim().ToLowerInvariant();
                string cleanFcFilter = filterLower.Trim('<', '>');

                IEnumerable<AltClusterSummary> filtered = clusterSnapshot;
                if (_altFinderRotatedOnly)
                    filtered = filtered.Where(c => c.AccountIds.Count > 1);
                if (_altFinderManualOnly)
                    filtered = filtered.Where(c => c.HasManualLinks);
                if (!string.IsNullOrEmpty(filterLower))
                {
                    filtered = filtered.Where(c =>
                        c.Characters.Any(ch =>
                            ch.Name.ToLowerInvariant().Contains(filterLower)
                            || ch.ContentId.ToString().Contains(filterLower)
                            || (!string.IsNullOrEmpty(ch.FreeCompanyTag) && ch.FreeCompanyTag.ToLowerInvariant().Contains(cleanFcFilter))
                            || (!string.IsNullOrEmpty(ch.PSyncId) && ch.PSyncId.ToLowerInvariant().Contains(filterLower)))
                        || c.AccountIds.Any(acc => acc.ToString().Contains(filterLower)));
                }

                filtered = _altFinderSortMode switch
                {
                    1 => filtered.OrderByDescending(c => c.LatestSeenAt).ThenByDescending(c => c.Characters.Count),
                    2 => filtered.OrderByDescending(c => c.AccountIds.Count).ThenByDescending(c => c.Characters.Count),
                    _ => filtered.OrderByDescending(c => c.Characters.Count).ThenByDescending(c => c.LatestSeenAt),
                };

                _filteredAltClusters = filtered.ToList();
                _altFilteredCharCount = _filteredAltClusters.Sum(c => c.Characters.Count);
            }

            var displayList = _filteredAltClusters;
            if (_altClustersLoading && clusterSnapshot.Count == 0)
                ImGui.TextColored(ImGuiColors.DalamudViolet, "Loading alt clusters...");
            else
                ImGui.TextDisabled($"Showing {displayList.Count:N0} of {clusterSnapshot.Count:N0} players with confirmed alts ({_altFilteredCharCount:N0} characters).");

            ImGui.Separator();

            if (displayList.Count == 0)
            {
                ImGui.TextDisabled("No confirmed alt clusters match the current filter.");
                return;
            }

            if (ImGui.BeginTable("AltFinderTable", AltFinderTableColumns.Length, ImGuiTableFlags.BordersInner | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn(AltFinderTableColumns[0], ImGuiTableColumnFlags.WidthFixed, 60 * ImGuiHelpers.GlobalScale);
                ImGui.TableSetupColumn(AltFinderTableColumns[1], ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn(AltFinderTableColumns[2], ImGuiTableColumnFlags.WidthFixed, 130 * ImGuiHelpers.GlobalScale);
                ImGui.TableSetupColumn(AltFinderTableColumns[3], ImGuiTableColumnFlags.WidthFixed, 165 * ImGuiHelpers.GlobalScale);
                ImGui.TableSetupColumn(AltFinderTableColumns[4], ImGuiTableColumnFlags.WidthFixed, 70 * ImGuiHelpers.GlobalScale);
                ImGui.TableSetupColumn(AltFinderTableColumns[5], ImGuiTableColumnFlags.WidthFixed, 120 * ImGuiHelpers.GlobalScale);
                ImGui.TableHeadersRow();

                int rowIdx = 0;
                foreach (var cluster in displayList)
                {
                    if (rowIdx >= TablePlayerMaxLimit)
                        break;

                    ImGui.TableNextRow();

                    // Alts count column
                    ImGui.TableNextColumn();
                    ImGui.TextColored(ImGuiColors.HealerGreen, cluster.Characters.Count.ToString());
                    if (cluster.HasManualLinks)
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(ImGuiColors.ParsedGreen, "[M]");
                        Utils.SetHoverTooltip("Includes manually linked alts.");
                    }

                    // Characters column (clickable buttons to open each character's DetailsWindow)
                    ImGui.TableNextColumn();
                    for (int i = 0; i < cluster.Characters.Count; i++)
                    {
                        var ch = cluster.Characters[i];
                        if (i > 0)
                            ImGui.SameLine();

                        string dispCharName = Anonymizer.PlayerName(ch.Name);
                        string label = !string.IsNullOrEmpty(ch.FreeCompanyTag)
                            ? $"{dispCharName} {Anonymizer.FcTagBracketed(ch.FreeCompanyTag)}"
                            : dispCharName;

                        bool clicked;
                        if (ch.ColorId != 0)
                        {
                            var col = Utils.GetUiColor(ch.ColorId, ImGuiColors.DalamudWhite);
                            using (ImRaii.PushColor(ImGuiCol.Text, col))
                            using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(col.X * 0.30f, col.Y * 0.30f, col.Z * 0.30f, 0.85f)))
                            using (ImRaii.PushColor(ImGuiCol.ButtonHovered, new Vector4(col.X * 0.45f, col.Y * 0.45f, col.Z * 0.45f, 0.95f)))
                            using (ImRaii.PushColor(ImGuiCol.ButtonActive, new Vector4(col.X * 0.60f, col.Y * 0.60f, col.Z * 0.60f, 1.0f)))
                            {
                                clicked = ImGui.SmallButton($"{label}##AF_{rowIdx}_{i}");
                            }
                        }
                        else
                        {
                            clicked = ImGui.SmallButton($"{label}##AF_{rowIdx}_{i}");
                        }

                        if (clicked)
                        {
                            Plugin.Instance.OpenDetailsWindow(ch.ContentId);
                        }

                        string worldStr = ch.HomeWorldId.HasValue ? Utils.GetWorldName(ch.HomeWorldId.Value) : "Unknown";
                        string tip = $"Click to open Details for {dispCharName}@{worldStr}\nContentId: {ch.ContentId}";
                        if (!string.IsNullOrWhiteSpace(ch.PSyncId))
                            tip += $"\nPSync ID: {ch.PSyncId}";
                        Utils.SetHoverTooltip(tip);
                    }

                    // Worlds column
                    ImGui.TableNextColumn();
                    var worlds = cluster.Characters
                        .Where(ch => ch.HomeWorldId.HasValue)
                        .Select(ch => Utils.GetWorldName(ch.HomeWorldId!.Value))
                        .Distinct()
                        .ToList();
                    ImGui.Text(worlds.Count > 0 ? string.Join(", ", worlds) : "---");

                    // Account IDs column
                    ImGui.TableNextColumn();
                    if (cluster.AccountIds.Count > 0)
                    {
                        string primaryAcc = cluster.AccountIds[^1].ToString();
                        Utils.CopyButton(primaryAcc, $"##AFAcc_{rowIdx}");
                        ImGui.Text(primaryAcc);
                        if (cluster.AccountIds.Count > 1)
                        {
                            ImGui.SameLine();
                            ImGui.TextColored(ImGuiColors.DalamudYellow, $"(+{cluster.AccountIds.Count - 1})");
                            Utils.SetHoverTooltip($"Account IDs across cluster ({cluster.AccountIds.Count}):\n{string.Join("\n", cluster.AccountIds)}");
                        }
                    }
                    else
                    {
                        ImGui.TextDisabled("(Manual only)");
                    }

                    // Retainers column
                    ImGui.TableNextColumn();
                    ImGui.Text(cluster.TotalRetainers > 0 ? cluster.TotalRetainers.ToString() : string.Empty);

                    // Last Seen column
                    ImGui.TableNextColumn();
                    ImGui.Text(cluster.LatestSeenAt > 0 ? Tools.ToTimeSinceString(cluster.LatestSeenAt) : "---");

                    rowIdx++;
                }

                ImGui.EndTable();
            }
        }

        private void DrawLocalStatisticsTab()
        {
            using var tabBar = ImRaii.TabBar("LocalStatsTabs");
            if (!tabBar)
                return;

            using (var tabWorldStats = ImRaii.TabItem(Loc.MnRetainerStatistics))
            {
                if (tabWorldStats)
                {
                    if (Tools.UnixTime - _lastStatsRefreshUnix >= 3)
                    {
                        UpdateStatisticsValues();
                        RebuildWorldStats();
                        _lastStatsRefreshUnix = Tools.UnixTime;
                    }

                    ImGui.Text($"{Loc.MnTotalCharacters}: {_TotalPlayers_Value:N0}  -  {Loc.MnTotalRetainers}: {_TotalRetainers_Value:N0}");
                    ImGui.Separator();

                    if (ImGui.BeginTable("WorldStatsTable", WorldsTableColumns.Length, ImGuiTableFlags.BordersInner | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg))
                    {
                        Utils.SetupTableColumns(WorldsTableColumns);

                        foreach (var row in _worldStats)
                        {
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            ImGui.Text(row.WorldName);

                            ImGui.TableNextColumn();
                            ImGui.Text(row.DataCenterName);

                            ImGui.TableNextColumn();
                            ImGui.Text(row.PlayerCount.ToString("N0"));

                            ImGui.TableNextColumn();
                            ImGui.Text(row.RetainerCount.ToString("N0"));
                        }

                        ImGui.EndTable();
                    }
                }
            }

            using (var tabDbInfo = ImRaii.TabItem(Loc.MnDatabaseInformation))
            {
                if (tabDbInfo)
                {
                    ImGuiHelpers.ScaledDummy(10f);
                    ImGui.TextUnformatted(Loc.MnDatabaseDetails);

                    using (ImRaii.PushIndent(ImGui.GetStyle().IndentSpacing, false))
                    {
                        var dbPath = new FileInfo(Path.Combine(Plugin.Instance._pluginInterface.ConfigDirectory.FullName, Plugin.DatabaseFileName));
                        RefreshDatabaseStats(dbPath);

                        if (dbPath.Exists)
                        {
                            DisplayDatabaseInfo(dbPath, _databaseSize, _databaseLogSize, _isDatabasePendingDeletion);
                            DisplayDeleteDatabaseButton();
                            ImGui.SameLine();
                            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Broom, "Clean '(No FC)' History"))
                            {
                                _ = Task.Run(() =>
                                {
                                    var (removed, merged) = PersistenceContext.CleanupEmptyFcHistories();
                                    InvalidateSearchCache();
                                    Plugin.Instance.RefreshOpenDetailsWindows();
                                    Utils.AddNotification($"Cleaned {removed:N0} '(No FC)' entries and merged {merged:N0} split FC records.", NotificationType.Success);
                                });
                            }
                            Utils.SetHoverTooltip("Removes existing '(No FC)' entries from FC history, merges adjacent identical FC records, and restores current FC tags.");
                        }
                    }

                    ImGuiHelpers.ScaledDummy(5f);
                    ImGui.Separator();
                    ImGuiHelpers.ScaledDummy(5f);

                    DrawPlayerTrackImportSection();

                    ImGuiHelpers.ScaledDummy(5f);
                    ImGui.Separator();
                    ImGuiHelpers.ScaledDummy(5f);

                    DrawEchoImportSection();

                    ImGuiHelpers.ScaledDummy(5f);
                    ImGui.Separator();
                    ImGuiHelpers.ScaledDummy(5f);

                    DrawPSyncImportSection();

                    ImGuiHelpers.ScaledDummy(5f);
                    ImGui.Separator();
                    ImGuiHelpers.ScaledDummy(5f);

                    DisplayLegacyDatabaseInfo("RetainerTrackExpanded", "RetainerTrackExpanded.data.sqlite3", Loc.MnDatabaseLegacyDetails);
                    DisplayLegacyDatabaseInfo("RetainerTrack", "retainertrack.data.sqlite3", Loc.MnDatabaseLegacyDetails);
                }
            }
        }

        private void RebuildWorldStats()
        {
            var counts = new Dictionary<ushort, (int Players, int Retainers)>();

            foreach (var player in _playerCache.Values)
            {
                if (player.HomeWorldId is > 0 and < 65535)
                {
                    ushort w = player.HomeWorldId.Value;
                    counts.TryGetValue(w, out var current);
                    counts[w] = (current.Players + 1, current.Retainers);
                }
            }

            foreach (var retainer in _retainerCache.Values)
            {
                if (retainer.WorldId > 0)
                {
                    counts.TryGetValue(retainer.WorldId, out var current);
                    counts[retainer.WorldId] = (current.Players, current.Retainers + 1);
                }
            }

            _worldStats = counts.Select(kvp =>
            {
                var world = Utils.GetWorld(kvp.Key);
                return new WorldStatRow
                {
                    WorldId = kvp.Key,
                    WorldName = world?.Name.ExtractText() ?? $"World #{kvp.Key}",
                    DataCenterName = world?.DataCenter.ValueNullable?.Name.ExtractText() ?? "---",
                    PlayerCount = kvp.Value.Players,
                    RetainerCount = kvp.Value.Retainers,
                };
            })
            .OrderByDescending(r => r.PlayerCount + r.RetainerCount)
            .ToList();
        }

        private void RefreshDatabaseStats(FileInfo dbPath)
        {
            if (_databaseLastRefreshTicks + 5000 < Environment.TickCount64 && dbPath.Exists)
            {
                UpdateStatisticsValues();
                string logPath = $"{dbPath.FullName}-wal";
                _databaseSize = dbPath.Length;
                _databaseLogSize = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
                _databaseLastRefreshTicks = Environment.TickCount64;
            }
        }

        private void DisplayDatabaseInfo(FileInfo dbPath, long dbSize, long dbLogSize, bool isPendingDeletion)
        {
            DisplayPathInfo(dbPath.DirectoryName ?? string.Empty);

            ImGui.SameLine();
            ImGui.PushID($"OpenFolder_{dbPath.Name}");
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, Loc.MnDatabaseOpenFolder))
            {
                if (dbPath.DirectoryName != null)
                    Utils.OpenFolder(dbPath.DirectoryName);
            }
            ImGui.PopID();

            string sizeText = isPendingDeletion ? $"{Utils.BytesToString(dbSize)} - {Loc.MnDatabasePendingDeletion}" : Utils.BytesToString(dbSize);
            Utils.TextWrapped($"{Loc.MnDatabaseSize} {sizeText}");

            string logSizeText = isPendingDeletion ? $"{Utils.BytesToString(dbLogSize)} - {Loc.MnDatabasePendingDeletion}" : Utils.BytesToString(dbLogSize);
            Utils.TextWrapped($"{Loc.MnDatabaseLogSize} {logSizeText}");
        }

        private void DisplayLegacyDatabaseInfo(string folderName, string dbFileName, string headerText)
        {
            var parentDir = Plugin.Instance._pluginInterface.ConfigDirectory.Parent;
            if (parentDir == null) return;

            var legacyDbPath = new FileInfo(Path.Combine(parentDir.FullName, folderName, dbFileName));
            if (!legacyDbPath.Exists) return;

            ImGui.TextUnformatted(headerText);
            using (ImRaii.PushIndent(ImGui.GetStyle().IndentSpacing, false))
            {
                DisplayDatabaseInfo(legacyDbPath, legacyDbPath.Length, 0, _isDatabasePendingDeletion);

                ImGui.PushID($"Delete_{folderName}");
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Trash, Loc.MnDatabaseLegacyDeleteData))
                {
                    DeleteLegacyDatabase(folderName);
                }
                ImGui.PopID();
            }

            ImGuiHelpers.ScaledDummy(5f);
            ImGui.Separator();
            ImGuiHelpers.ScaledDummy(5f);
        }

        private static void DeleteLegacyDatabase(string folderName)
        {
            var parentDir = Plugin.Instance._pluginInterface.ConfigDirectory.Parent;
            if (parentDir == null) return;

            var fullPath = Path.Combine(parentDir.FullName, folderName);
            try
            {
                if (Directory.Exists(fullPath))
                {
                    foreach (var file in Directory.GetFiles(fullPath, "*", SearchOption.AllDirectories))
                    {
                        var fileInfo = new FileInfo(file);
                        if (fileInfo.IsReadOnly)
                            fileInfo.IsReadOnly = false;
                    }
                    Directory.Delete(fullPath, true);
                }

                var configPath = Path.ChangeExtension(fullPath, "json");
                if (File.Exists(configPath))
                    File.Delete(configPath);

                Utils.AddNotification(Loc.MnDatabaseSuccessfullyDeletedNotification, NotificationType.Info);
            }
            catch (Exception ex)
            {
                Utils.AddNotification($"Failed to delete database: {ex.Message}", NotificationType.Error);
            }
        }

        private static void DisplayPathInfo(string path)
        {
            Utils.TextWrapped(path);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            {
                ImGui.SetClipboardText(path);
                Utils.AddNotification(Loc.MnDatabaseFilePathCopied, NotificationType.Info);
            }
            Utils.SetHoverTooltip(Loc.MnDatabaseCopyFilePath);
        }

        private void DrawPlayerTrackImportSection()
        {
            if (string.IsNullOrEmpty(_playerTrackDbPath))
                _playerTrackDbPath = PlayerTrackImporter.GetDefaultDatabasePath();

            ImGui.TextUnformatted("Import from PlayerTrack");
            using (ImRaii.PushIndent(ImGui.GetStyle().IndentSpacing, false))
            {
                bool fileExists = !string.IsNullOrWhiteSpace(_playerTrackDbPath) && File.Exists(_playerTrackDbPath);

                ImGui.SetNextItemWidth(Math.Max(300f, ImGui.GetContentRegionAvail().X - 240f));
                ImGui.InputText("##PlayerTrackDbPath", ref _playerTrackDbPath, 512);

                ImGui.SameLine();
                using (ImRaii.Disabled(_isImportingPlayerTrack || !fileExists))
                {
                    string buttonLabel = _isImportingPlayerTrack ? "Importing..." : "Import from PlayerTrack";
                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FileImport, buttonLabel))
                    {
                        StartPlayerTrackImport(_playerTrackDbPath);
                    }
                }
                Utils.SetHoverTooltip("Reads PlayerTrack's SQLite database (data.db) in read-only mode and merges players, name/world histories, encounters, and customizations into local SQLite.");

                if (!fileExists)
                {
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "PlayerTrack data.db not found at this path.");
                }

                if (!string.IsNullOrWhiteSpace(_playerTrackImportStatus))
                {
                    var color = _playerTrackImportFailed ? ImGuiColors.DalamudRed : ImGuiColors.HealerGreen;
                    Utils.ColoredTextWrapped(color, _playerTrackImportStatus);
                }
            }
        }

        public void StartPlayerTrackImport(string dbPath)
        {
            if (_isImportingPlayerTrack)
                return;

            _isImportingPlayerTrack = true;
            _playerTrackImportFailed = false;
            _playerTrackImportStatus = "Starting import...";

            _ = Task.Run(async () =>
            {
                var importResult = await PlayerTrackImporter.ImportAsync(dbPath, status =>
                {
                    _playerTrackImportStatus = status;
                }).ConfigureAwait(false);

                _playerTrackImportFailed = !importResult.Success;
                _playerTrackImportStatus = importResult.Message;
                _isImportingPlayerTrack = false;

                if (importResult.Success)
                {
                    UpdateStatisticsValues();
                    RebuildWorldStats();
                    InvalidateSearchCache();
                    Plugin.Instance.RefreshOpenDetailsWindows();
                    _databaseLastRefreshTicks = 0;
                    Utils.AddNotification(importResult.Message, NotificationType.Success);
                }
                else
                {
                    Utils.AddNotification(importResult.Message, NotificationType.Error);
                }
            });
        }

        private void DrawEchoImportSection()
        {
            if (string.IsNullOrEmpty(_echoPath))
                _echoPath = EchoVaultImporter.GetDefaultEchoPath();

            if (!string.Equals(_lastCheckedEchoPath, _echoPath, StringComparison.OrdinalIgnoreCase))
            {
                _lastCheckedEchoPath = _echoPath;
                _echoPathHasFiles = EchoVaultImporter.HasImportableFiles(_echoPath);
            }

            ImGui.TextUnformatted("Import from Echo (EchoVault)");
            using (ImRaii.PushIndent(ImGui.GetStyle().IndentSpacing, false))
            {
                ImGui.SetNextItemWidth(Math.Max(300f, ImGui.GetContentRegionAvail().X - 240f));
                ImGui.InputText("##EchoDataPath", ref _echoPath, 512);

                ImGui.SameLine();
                using (ImRaii.Disabled(_isImportingEcho || !_echoPathHasFiles))
                {
                    string buttonLabel = _isImportingEcho ? "Importing..." : "Import from Echo";
                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FileImport, buttonLabel))
                    {
                        StartEchoImport(_echoPath);
                    }
                }
                Utils.SetHoverTooltip("Reads Echo/EchoVault JSONL outbox files (outbox.jsonl and outbox.jsonl.d\\*.jsonl) in read-only mode and merges players, account IDs, name/world histories, location sessions, and customizations into local SQLite.");

                if (!_echoPathHasFiles)
                {
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "No Echo .jsonl files found at this path.");
                }

                if (!string.IsNullOrWhiteSpace(_echoImportStatus))
                {
                    var color = _echoImportFailed ? ImGuiColors.DalamudRed : ImGuiColors.HealerGreen;
                    Utils.ColoredTextWrapped(color, _echoImportStatus);
                }
            }
        }

        public void StartEchoImport(string echoPath)
        {
            if (_isImportingEcho)
                return;

            _isImportingEcho = true;
            _echoImportFailed = false;
            _echoImportStatus = "Starting Echo import...";

            _ = Task.Run(async () =>
            {
                var importResult = await EchoVaultImporter.ImportAsync(echoPath, status =>
                {
                    _echoImportStatus = status;
                }).ConfigureAwait(false);

                _echoImportFailed = !importResult.Success;
                _echoImportStatus = importResult.Message;
                _isImportingEcho = false;

                if (importResult.Success)
                {
                    UpdateStatisticsValues();
                    RebuildWorldStats();
                    InvalidateSearchCache();
                    Plugin.Instance.RefreshOpenDetailsWindows();
                    _databaseLastRefreshTicks = 0;
                    Utils.AddNotification(importResult.Message, NotificationType.Success);
                }
                else
                {
                    Utils.AddNotification(importResult.Message, NotificationType.Error);
                }
            });
        }

        private void DrawPSyncImportSection()
        {
            if (string.IsNullOrEmpty(_psyncLogPath))
                _psyncLogPath = PSyncLogImporter.GetDefaultEventLogPath();

            if (!string.Equals(_lastCheckedPSyncPath, _psyncLogPath, StringComparison.OrdinalIgnoreCase))
            {
                _lastCheckedPSyncPath = _psyncLogPath;
                _psyncPathHasFiles = PSyncLogImporter.HasLogFiles(_psyncLogPath);
            }

            ImGui.TextUnformatted("Import PSync IDs (MareSempiterne / PlayerSync Event Logs)");
            using (ImRaii.PushIndent(ImGui.GetStyle().IndentSpacing, false))
            {
                ImGui.SetNextItemWidth(Math.Max(300f, ImGui.GetContentRegionAvail().X - 240f));
                ImGui.InputText("##PSyncLogPath", ref _psyncLogPath, 512);

                ImGui.SameLine();
                using (ImRaii.Disabled(_isImportingPSync || !_psyncPathHasFiles))
                {
                    string buttonLabel = _isImportingPSync ? "Importing..." : "Import PSync IDs";
                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FileImport, buttonLabel))
                    {
                        StartPSyncImport(_psyncLogPath);
                    }
                }
                Utils.SetHoverTooltip("Reads MareSempiterne/PlayerSync eventlog .log files in read-only mode and associates observed <UID\\Character> pairs with local SQLite players.");

                if (!_psyncPathHasFiles)
                {
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "No PSync .log files found at this path.");
                }

                if (!string.IsNullOrWhiteSpace(_psyncImportStatus))
                {
                    var color = _psyncImportFailed ? ImGuiColors.DalamudRed : ImGuiColors.HealerGreen;
                    Utils.ColoredTextWrapped(color, _psyncImportStatus);
                }
            }
        }

        public void StartPSyncImport(string logPath)
        {
            if (_isImportingPSync)
                return;

            _isImportingPSync = true;
            _psyncImportFailed = false;
            _psyncImportStatus = "Starting PSync log import...";

            _ = Task.Run(async () =>
            {
                var importResult = await PSyncLogImporter.ImportAllLogsAsync(logPath, status =>
                {
                    _psyncImportStatus = status;
                }).ConfigureAwait(false);

                _psyncImportFailed = !importResult.Success;
                _psyncImportStatus = importResult.Message;
                _isImportingPSync = false;

                if (importResult.Success)
                {
                    InvalidateSearchCache();
                    Plugin.Instance.RefreshOpenDetailsWindows();
                    Utils.AddNotification(importResult.Message, NotificationType.Success);
                }
                else
                {
                    Utils.AddNotification(importResult.Message, NotificationType.Error);
                }
            });
        }

        private void DisplayDeleteDatabaseButton()
        {
            if (Utils.CtrlShiftButton(FontAwesomeIcon.Trash, Loc.MnDatabaseDeleteData, Loc.MnDatabaseDeleteDataTooltip))
            {
                _ = Task.Run(() =>
                {
                    PersistenceContext.ClearDatabase();
                    _isDatabasePendingDeletion = true;
                    _databaseLastRefreshTicks = 0;
                    InvalidateSearchCache();
                    RebuildWorldStats();
                    Utils.AddNotification(Loc.MnDatabaseSuccessfullyDeletedNotification, NotificationType.Info);
                });
            }
        }

        private void DrawMyFavoritesTab()
        {
            var players = Config.FavoritedPlayer;
            if (players == null || players.IsEmpty)
            {
                ImGui.TextDisabled("No favorited characters yet.");
                return;
            }

            if (ImGui.BeginTable("FavoritedPlayersTable", FavoritedPlayersColumns.Length, ImGuiTableFlags.BordersInner | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg))
            {
                Utils.SetupTableColumns(FavoritedPlayersColumns);

                int index = 0;
                foreach (var (localContentId, player) in players)
                {
                    if (index > TablePlayerMaxLimit)
                        break;
                    if (player == null)
                        continue;

                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();

                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.LongArrowAltRight, $"{Loc.DtOpenRightArrow}##Fav{index}"))
                    {
                        Plugin.Instance.OpenDetailsWindow((ulong)localContentId);
                    }

                    ImGui.SameLine();
                    if (!string.IsNullOrWhiteSpace(player.Name))
                    {
                        string dispFavName = Anonymizer.PlayerName(player.Name);
                        Utils.CopyButton(dispFavName, $"FavCharacterName##{index}");
                        ImGui.Text(dispFavName);
                    }
                    else
                    {
                        ImGui.Text("---");
                    }

                    ImGui.TableNextColumn();
                    Utils.CopyButton(localContentId.ToString(), $"FavCharacterContentId##{index}");
                    ImGui.Text(localContentId.ToString());

                    ImGui.TableNextColumn();
                    Utils.CopyButton(player.AccountId?.ToString(), $"FavCharacterAccountId##{index}");
                    ImGui.Text(player.AccountId?.ToString() ?? "---");

                    ImGui.TableNextColumn();
                    bool showNoteInput = _favoritedCharacterNoteVisibility.TryGetValue(index, out var vis) && vis;
                    string note = player.Note ?? string.Empty;

                    if (showNoteInput)
                    {
                        ImGui.SetNextItemWidth(140 * ImGuiHelpers.GlobalScale);
                        if (ImGui.InputText($"##Note{index}", ref note, 100))
                        {
                            player.Note = note;
                            Config.Save();
                        }

                        ImGui.SameLine();
                        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.StickyNote, $"{Loc.MnSaveNote}##{index}"))
                        {
                            _favoritedCharacterNoteVisibility[index] = false;
                        }
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(note))
                        {
                            ImGui.TextWrapped(note);
                            ImGui.SameLine();
                        }

                        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.StickyNote, $"{Loc.MnAddNote}##{index}"))
                        {
                            _favoritedCharacterNoteVisibility[index] = true;
                        }
                    }

                    ImGui.TableNextColumn();
                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Trash, $"Remove##{index}"))
                    {
                        _selectedFavoriteIndex = index;
                        _playerIdToRemove = localContentId;
                        _showRemoveConfirmation = true;
                    }

                    if (_showRemoveConfirmation && _selectedFavoriteIndex == index)
                    {
                        ImGui.SameLine();
                        ImGui.Text(Loc.MnAreYouSure);
                        ImGui.SameLine();
                        if (ImGui.Button($"{Loc.MnYes}##FavYes{index}"))
                        {
                            if (_playerIdToRemove != -1)
                            {
                                Config.FavoritedPlayer.TryRemove(_playerIdToRemove, out _);
                                Config.Save();
                            }
                            _showRemoveConfirmation = false;
                            _playerIdToRemove = -1;
                        }

                        ImGui.SameLine();
                        if (ImGui.Button($"{Loc.MnNo}##FavNo{index}"))
                        {
                            _showRemoveConfirmation = false;
                        }
                    }

                    index++;
                }

                ImGui.EndTable();
            }
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }

        private sealed class LocalPlayerSearchResult
        {
            public ulong ContentId { get; init; }
            public required CachedPlayer Player { get; init; }
            public required List<Retainer> Retainers { get; init; }
            public int AccountCharacterCount { get; init; }
            public IReadOnlyCollection<ulong> AccountIds { get; init; } = Array.Empty<ulong>();
            public IReadOnlyList<Category> Categories { get; init; } = Array.Empty<Category>();
            public IReadOnlyList<Tag> Tags { get; init; } = Array.Empty<Tag>();
        }

        private sealed class LocalRetainerSearchResult
        {
            public required Retainer Retainer { get; init; }
            public required string OwnerName { get; init; }
        }

        private sealed class WorldStatRow
        {
            public ushort WorldId { get; init; }
            public required string WorldName { get; init; }
            public required string DataCenterName { get; init; }
            public int PlayerCount { get; init; }
            public int RetainerCount { get; init; }
        }
    }
}
