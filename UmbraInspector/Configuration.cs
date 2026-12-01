using Dalamud.Configuration;
using System;
using System.Collections.Concurrent;

namespace UmbraInspector
{
    [Serializable]
    public class Configuration : IPluginConfiguration
    {
        public int Version { get; set; } = 2;
        public ConcurrentDictionary<long, CachedFavoritedPlayer> FavoritedPlayer = new();
        public bool bShowDetailedDate { get; set; } = false;
        public bool ShowNearbyWindow { get; set; } = false;
        public bool NearbyOpenOnLogin { get; set; } = false;
        public bool NearbyShowInCombat { get; set; } = true;
        public bool NearbyShowInInstance { get; set; } = true;
        public bool NearbyShowInCutscene { get; set; } = false;
        public int NearbySortMode { get; set; } = 0; // 0=Distance (default), 1=Name
        public bool NearbyTrackedOnly { get; set; } = false;
        public bool NearbyAlwaysOnTop { get; set; } = true;
        public long NearbyCategoryFilterId { get; set; } = -1; // -1=All, 0=Uncategorized, >0=CategoryId

        // PeepingTom (Targeter Tracker) settings
        public bool PeepingTomDetached { get; set; } = false;
        public bool PeepingTomExpanded { get; set; } = false;
        public bool ShowPeepingTomWindow { get; set; } = false;
        public bool PeepingTomOpenOnLogin { get; set; } = false;
        public bool PeepingTomAlwaysOnTop { get; set; } = true;
        public bool PeepingTomShowInCombat { get; set; } = true;
        public bool PeepingTomShowInInstance { get; set; } = true;
        public bool PeepingTomShowInCutscene { get; set; } = false;
        public int PeepingTomMaxHistory { get; set; } = 10;
        public bool PeepingTomFilterPartyMembers { get; set; } = false;
        public bool PeepingTomFilterInCombat { get; set; } = false;
        public bool PeepingTomFilterAllianceMembers { get; set; } = false;
        public bool PeepingTomFilterBlacklisted { get; set; } = false;
        public bool PeepingTomSoundEnabled { get; set; } = true;
        public float PeepingTomSoundVolume { get; set; } = 0.5f;
        public bool FetchLodestonePortraits { get; set; } = true;
        public bool EnableNameplateColoring { get; set; } = true;
        public bool NameplateColorInDuties { get; set; } = true;
        public bool EnableProximityAlerts { get; set; } = true;
        public bool ProximityAlertChat { get; set; } = true;
        public bool ProximityAlertToast { get; set; } = true;
        public int ProximityAlertCooldownSeconds { get; set; } = 300;
        public bool AlertOnNameChange { get; set; } = true;
        public bool AlertOnWorldTransfer { get; set; } = true;
        public bool AutoPurgeEmptyEncounters { get; set; } = true;
        public LanguageEnum Language { get; set; }
        public int ObjectTableRefreshInterval { get; set; } = 5_000;

        public class CachedFavoritedPlayer
        {
            public required ulong? AccountId { get; init; }
            public required string Name { get; init; }
            public string? Note { get; set; }
        }

        public enum LanguageEnum
        {
            en,
            tr
        }

        public void Save()
        {
            Plugin.Instance._pluginInterface.SavePluginConfig(this);
        }
    }
}
