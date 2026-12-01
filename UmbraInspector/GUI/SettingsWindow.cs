using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using UmbraInspector.GUI.MainWindowTab;
using UmbraInspector.Handlers;
using UmbraInspector.Properties;
using System;
using System.Globalization;
using System.Numerics;
using static UmbraInspector.Configuration;

namespace UmbraInspector.GUI
{
    public class SettingsWindow : Window, IDisposable
    {
        private const string WindowId = "###UmbraInspectorSettings";
        private static SettingsWindow _instance = null!;
        public static SettingsWindow Instance => _instance;

        public Configuration Config => Plugin.Instance.Configuration;

        private int _optionObjRefreshInterval;
        private long _lastPtCheckTicks;
        private string _cachedPtPath = string.Empty;
        private bool _cachedPtExists;
        private bool _showDetailedDate;
        private int _selectedLanguageComboItem;
        private readonly string[] _languageComboItems = ["en", "tr"];
        private bool _hasDefaultEchoFiles;

        public SettingsWindow() : base(WindowId, ImGuiWindowFlags.None)
        {
            _instance = this;
            LanguageChanged();

            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(450, 260),
                MaximumSize = new Vector2(900, 700)
            };

            TitleBarButtons.Add(new()
            {
                Click = (m) => { if (m == ImGuiMouseButton.Left) MainWindow.Instance.IsOpen = true; },
                Icon = FontAwesomeIcon.Database,
                IconOffset = new(2, 2),
                ShowTooltip = () => ImGui.SetTooltip(Loc.MnOpenMainMenu),
            });
        }

        public void LanguageChanged()
        {
            WindowName = $"{Loc.TitleSettingsMenu}{WindowId}";
        }

        public override void OnOpen()
        {
            base.OnOpen();
            _optionObjRefreshInterval = Config.ObjectTableRefreshInterval;
            _showDetailedDate = Config.bShowDetailedDate;
            _selectedLanguageComboItem = Config.Language == LanguageEnum.tr ? 1 : 0;
            _hasDefaultEchoFiles = EchoVaultImporter.HasImportableFiles(EchoVaultImporter.GetDefaultEchoPath());
        }

        public override void Draw()
        {
            ImGui.Text(Loc.StLanguage);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(70 * ImGuiHelpers.GlobalScale);

            _selectedLanguageComboItem = Config.Language == LanguageEnum.tr ? 1 : 0;
            if (ImGui.Combo("##lang", ref _selectedLanguageComboItem, _languageComboItems, _languageComboItems.Length))
            {
                SetLanguage(_selectedLanguageComboItem == 1 ? LanguageEnum.tr : LanguageEnum.en);
                OnLanguageChange();
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            if (ImGui.Checkbox(Loc.DtShowTheDateDetail, ref _showDetailedDate))
            {
                Config.bShowDetailedDate = _showDetailedDate;
                Config.Save();
            }

            bool fetchPortraits = Config.FetchLodestonePortraits;
            if (ImGui.Checkbox("Fetch Lodestone character portraits", ref fetchPortraits))
            {
                Config.FetchLodestonePortraits = fetchPortraits;
                Config.Save();
            }
            Utils.SetHoverTooltip("Asynchronously fetches 96x96 character mugshots from Lodestone by Name + HomeWorld and caches them locally for 7 days.");

            ImGui.SameLine();
            if (ImGui.SmallButton("Clear Portrait Cache##ClearPortraits"))
            {
                LodestonePortraitService.ClearCache();
            }
            Utils.SetHoverTooltip($"Remove cached Lodestone portraits ({LodestonePortraitService.GetCachedDiskCount()} cached on disk).");

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Nearby Players Window settings
            ImGui.TextColored(ImGuiColors.DalamudViolet, "Nearby Players Window");
            bool showNearby = NearbyPlayersWindow.Instance.IsOpen;
            if (ImGui.Checkbox("Open Now (/ps nearby)##NearbyOpenNow", ref showNearby))
            {
                NearbyPlayersWindow.Instance.IsOpen = showNearby;
                Config.ShowNearbyWindow = showNearby;
                Config.Save();
            }

            ImGui.SameLine();
            bool nearbyOpenOnLogin = Config.NearbyOpenOnLogin;
            if (ImGui.Checkbox("Open on Login##NearbyOpenLogin", ref nearbyOpenOnLogin))
            {
                Config.NearbyOpenOnLogin = nearbyOpenOnLogin;
                Config.Save();
            }

            ImGui.TextUnformatted("Show in:");
            ImGui.SameLine();
            bool nearbyCombat = Config.NearbyShowInCombat;
            if (ImGui.Checkbox("Combat##NearbyCombat", ref nearbyCombat))
            {
                Config.NearbyShowInCombat = nearbyCombat;
                Config.Save();
            }
            ImGui.SameLine();
            bool nearbyInstance = Config.NearbyShowInInstance;
            if (ImGui.Checkbox("Instance##NearbyInstance", ref nearbyInstance))
            {
                Config.NearbyShowInInstance = nearbyInstance;
                Config.Save();
            }
            ImGui.SameLine();
            bool nearbyCutscene = Config.NearbyShowInCutscene;
            if (ImGui.Checkbox("Cutscene##NearbyCutscene", ref nearbyCutscene))
            {
                Config.NearbyShowInCutscene = nearbyCutscene;
                Config.Save();
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Targeters (PeepingTom) settings
            ImGui.TextColored(ImGuiColors.DalamudViolet, "Targeters (PeepingTom)");
            bool ptDetached = Config.PeepingTomDetached;
            if (ImGui.Checkbox("Detach as Standalone Window##PTDetached", ref ptDetached))
            {
                if (ptDetached)
                    PeepingTomWindow.Instance.OpenStandalone();
                else
                    PeepingTomWindow.Instance.AttachToNearby();
            }
            Utils.SetHoverTooltip("When unchecked, anchored to the bottom of the Nearby Players window. When checked, opens in its own independent window (/ps peeping).");

            if (Config.PeepingTomDetached)
            {
                ImGui.SameLine();
                bool ptOpenNow = PeepingTomWindow.Instance.IsOpen;
                if (ImGui.Checkbox("Open Now (/ps peeping)##PTOpenNow", ref ptOpenNow))
                {
                    PeepingTomWindow.Instance.IsOpen = ptOpenNow;
                }
            }

            bool ptOpenOnLogin = Config.PeepingTomOpenOnLogin;
            if (ImGui.Checkbox("Open on Login (independent of Nearby)##PTOpenLogin", ref ptOpenOnLogin))
            {
                Config.PeepingTomOpenOnLogin = ptOpenOnLogin;
                Config.Save();
            }

            ImGui.TextUnformatted("Show in:");
            ImGui.SameLine();
            bool ptCombat = Config.PeepingTomShowInCombat;
            if (ImGui.Checkbox("Combat##PTCombat", ref ptCombat))
            {
                Config.PeepingTomShowInCombat = ptCombat;
                Config.Save();
            }
            ImGui.SameLine();
            bool ptInstance = Config.PeepingTomShowInInstance;
            if (ImGui.Checkbox("Instance##PTInstance", ref ptInstance))
            {
                Config.PeepingTomShowInInstance = ptInstance;
                Config.Save();
            }
            ImGui.SameLine();
            bool ptCutscene = Config.PeepingTomShowInCutscene;
            if (ImGui.Checkbox("Cutscene##PTCutscene", ref ptCutscene))
            {
                Config.PeepingTomShowInCutscene = ptCutscene;
                Config.Save();
            }

            int maxHistory = Config.PeepingTomMaxHistory;
            ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
            if (ImGui.SliderInt("Max Targeters Shown##PTMaxHist", ref maxHistory, 1, 50))
            {
                Config.PeepingTomMaxHistory = maxHistory;
                Config.Save();
            }
            Utils.SetHoverTooltip("Session-only history; cleared automatically on logout.");

            ImGui.TextUnformatted("Exclude:");
            ImGui.SameLine();
            bool fParty = Config.PeepingTomFilterPartyMembers;
            if (ImGui.Checkbox("Party##PTSetParty", ref fParty))
            {
                Config.PeepingTomFilterPartyMembers = fParty;
                Config.Save();
            }
            ImGui.SameLine();
            bool fAlli = Config.PeepingTomFilterAllianceMembers;
            if (ImGui.Checkbox("Alliance##PTSetAlli", ref fAlli))
            {
                Config.PeepingTomFilterAllianceMembers = fAlli;
                Config.Save();
            }
            ImGui.SameLine();
            bool fCombat = Config.PeepingTomFilterInCombat;
            if (ImGui.Checkbox("In Combat##PTSetCombat", ref fCombat))
            {
                Config.PeepingTomFilterInCombat = fCombat;
                Config.Save();
            }
            ImGui.SameLine();
            bool fBlack = Config.PeepingTomFilterBlacklisted;
            if (ImGui.Checkbox("Blacklisted##PTSetBlack", ref fBlack))
            {
                Config.PeepingTomFilterBlacklisted = fBlack;
                Config.Save();
            }

            bool ptSound = Config.PeepingTomSoundEnabled;
            if (ImGui.Checkbox("Play Sound on Target##PTSound", ref ptSound))
            {
                Config.PeepingTomSoundEnabled = ptSound;
                Config.Save();
            }
            ImGui.SameLine();
            float ptVolPct = MathF.Round(Config.PeepingTomSoundVolume * 100f);
            ImGui.SetNextItemWidth(140 * ImGuiHelpers.GlobalScale);
            if (ImGui.SliderFloat("##PTVol", ref ptVolPct, 0f, 100f, "%.0f%%"))
            {
                Config.PeepingTomSoundVolume = Math.Clamp(ptVolPct / 100f, 0f, 1f);
                Config.Save();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Test##PTTestSound"))
            {
                PeepingTomHandler.Instance?.TestSound();
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Nameplate Coloring
            ImGui.TextColored(ImGuiColors.DalamudViolet, "In-World Nameplates");
            bool enableNameplates = Config.EnableNameplateColoring;
            if (ImGui.Checkbox("Color player names from Categories / Overrides", ref enableNameplates))
            {
                Config.EnableNameplateColoring = enableNameplates;
                Config.Save();
                NameplateHandler.RequestRedraw();
            }
            Utils.SetHoverTooltip("Recolors ONLY the player's name on in-world nameplates (FC tags and titles are untouched).");

            if (Config.EnableNameplateColoring)
            {
                ImGui.SameLine();
                bool colorInDuties = Config.NameplateColorInDuties;
                if (ImGui.Checkbox("Include Duties##NameplateDuties", ref colorInDuties))
                {
                    Config.NameplateColorInDuties = colorInDuties;
                    Config.Save();
                    NameplateHandler.RequestRedraw();
                }
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Proximity & Identity Alerts
            ImGui.TextColored(ImGuiColors.DalamudViolet, "Proximity & Identity Alerts");
            bool enableAlerts = Config.EnableProximityAlerts;
            if (ImGui.Checkbox("Enable Proximity Alerts", ref enableAlerts))
            {
                Config.EnableProximityAlerts = enableAlerts;
                Config.Save();
            }

            ImGui.SameLine();
            bool alertChat = Config.ProximityAlertChat;
            if (ImGui.Checkbox("Chat##AlertChat", ref alertChat))
            {
                Config.ProximityAlertChat = alertChat;
                Config.Save();
            }

            ImGui.SameLine();
            bool alertToast = Config.ProximityAlertToast;
            if (ImGui.Checkbox("Toast##AlertToast", ref alertToast))
            {
                Config.ProximityAlertToast = alertToast;
                Config.Save();
            }

            bool alertName = Config.AlertOnNameChange;
            if (ImGui.Checkbox("Alert on Name Change", ref alertName))
            {
                Config.AlertOnNameChange = alertName;
                Config.Save();
            }

            ImGui.SameLine();
            bool alertWorld = Config.AlertOnWorldTransfer;
            if (ImGui.Checkbox("Alert on World Transfer", ref alertWorld))
            {
                Config.AlertOnWorldTransfer = alertWorld;
                Config.Save();
            }

            int cooldownSec = Config.ProximityAlertCooldownSeconds;
            ImGui.SetNextItemWidth(180 * ImGuiHelpers.GlobalScale);
            if (ImGui.SliderInt("Alert Cooldown (sec)", ref cooldownSec, 15, 1800))
            {
                Config.ProximityAlertCooldownSeconds = cooldownSec;
                Config.Save();
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Categories & Tags + Auto-Purge
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Tags, "Manage Categories & Tags"))
            {
                CategoryTagManagerWindow.Instance.IsOpen = true;
            }

            ImGui.Spacing();
            bool autoPurge = Config.AutoPurgeEmptyEncounters;
            if (ImGui.Checkbox("Auto-purge empty encounters on startup", ref autoPurge))
            {
                Config.AutoPurgeEmptyEncounters = autoPurge;
                Config.Save();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Purge Empty Now##PurgeEmptyEnc"))
            {
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    int purged = PersistenceContext.PurgeEmptyEncounters();
                    Utils.AddNotification($"Purged {purged} empty encounter(s).", Dalamud.Interface.ImGuiNotification.NotificationType.Info);
                });
            }

            ImGui.Spacing();

            ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
            if (ImGui.SliderInt("Object Refresh Interval (ms)", ref _optionObjRefreshInterval, 100, 10_000))
            {
                Config.ObjectTableRefreshInterval = _optionObjRefreshInterval;
                Config.Save();
            }
            Utils.SetHoverTooltip("How often nearby players in the object table are scanned and recorded to local SQLite.");

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            ImGui.TextDisabled($"Local SQLite Cache: {PersistenceContext._playerCache.Count:N0} characters | {PersistenceContext._retainerCache.Count:N0} retainers");

            ImGui.Spacing();
            if (_lastPtCheckTicks == 0 || (Environment.TickCount64 - _lastPtCheckTicks) >= 5_000)
            {
                _lastPtCheckTicks = Environment.TickCount64;
                _cachedPtPath = PlayerTrackImporter.GetDefaultDatabasePath();
                _cachedPtExists = !string.IsNullOrWhiteSpace(_cachedPtPath) && System.IO.File.Exists(_cachedPtPath);
            }
            using (ImRaii.Disabled(!_cachedPtExists))
            {
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FileImport, "Import from PlayerTrack"))
                {
                    MainWindow.Instance.StartPlayerTrackImport(_cachedPtPath);
                }
            }
            Utils.SetHoverTooltip(_cachedPtExists
                ? $"Import players, histories, encounters, and customizations from:\n{_cachedPtPath}"
                : $"PlayerTrack database not found at default path:\n{_cachedPtPath}\nYou can specify a custom path in Main Window -> Database Stats -> Database Information.");

            ImGui.SameLine();

            string defaultEchoPath = EchoVaultImporter.GetDefaultEchoPath();
            using (ImRaii.Disabled(!_hasDefaultEchoFiles))
            {
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FileImport, "Import from Echo"))
                {
                    MainWindow.Instance.StartEchoImport(defaultEchoPath);
                }
            }
            Utils.SetHoverTooltip(_hasDefaultEchoFiles
                ? $"Import players, account IDs, histories, locations, and customizations from:\n{defaultEchoPath}"
                : $"No Echo .jsonl files found at default path:\n{defaultEchoPath}\nYou can specify a custom path in Main Window -> Database Stats -> Database Information.");
        }

        private void OnLanguageChange()
        {
            WindowName = $"{Loc.TitleSettingsMenu}{WindowId}";
            LanguageChanged();
            Plugin.Instance.NotifyDetailsWindowsLanguageChanged();
            MainWindow.Instance.LanguageChanged();
            Models.EnumExtensions.RefreshResources();
            WorldSelectorWindow.Instance?.UpdateWindowTitle();
        }

        public void SetLanguage(LanguageEnum lang)
        {
            string cultureName = lang == LanguageEnum.tr ? "tr" : "en";
            var culture = new CultureInfo(cultureName);
            Loc.Culture = culture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            Config.Language = lang;
            Config.Save();
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
        }
    }
}
