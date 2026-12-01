using Lumina.Excel.Sheets;
using UmbraInspector.Database;
using UmbraInspector.Handlers;
using UmbraInspector.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using static UmbraInspector.Handlers.PersistenceContext;

namespace UmbraInspector.GUI
{
    /// <summary>
    /// Prepared view model built off the render thread when a player record is loaded,
    /// avoiding repeated Lumina lookups, DB/cache scans, and allocations during ImGui Draw().
    /// </summary>
    internal sealed class PlayerPassportViewModel
    {
        public required LocalPlayerDetails Details { get; init; }
        public required string DisplayName { get; init; }
        public required string HomeWorldName { get; init; }
        public required string HomeWorldTooltip { get; init; }
        public required string FcTagDisplay { get; init; }
        public required string? RaceSummary { get; init; }
        public required int SeenCount { get; init; }

        public required LocationHistoryRow? LatestLocation { get; init; }
        public required IReadOnlyList<AltCharacterRow> AltCharacters { get; init; }
        public required IReadOnlyList<LocationHistoryRow> Locations { get; init; }
        public required IReadOnlyList<WorldHistoryRow> HomeworldHistory { get; init; }

        public static PlayerPassportViewModel Build(LocalPlayerDetails details)
        {
            var player = details.Player;
            string displayName = string.IsNullOrWhiteSpace(player.Name) ? "(Unknown)" : player.Name;

            var (homeWorldName, homeWorldTooltip) = ResolveWorld(player.HomeWorldId);
            string fcDisplay = !string.IsNullOrWhiteSpace(player.FreeCompanyTag) ? $"<{player.FreeCompanyTag}>" : string.Empty;

            string? raceSummary = null;
            var latestCustom = details.CustomizationHistories.FirstOrDefault(IsCustomizationValid);
            if (latestCustom != null)
            {
                var race = (GenderSubRace)(latestCustom.GenderRace ?? (int)GenderSubRace.Unknown);
                var gender = race.SplitRace().Gender;
                if (race != GenderSubRace.Unknown)
                {
                    raceSummary = $"{gender.ToName()} {race.ToRaceName()} ({race.ToSubRaceName()})";
                }
            }

            var altRows = new List<AltCharacterRow>(details.AltCharacters.Count);
            foreach (var alt in details.AltCharacters)
            {
                var (wName, wTip) = ResolveWorld(alt.HomeWorldId);
                var accIds = PersistenceContext.GetAccountIdsForCharacter(alt.LocalContentId);
                bool isManual = PersistenceContext.IsDirectlyManuallyLinked(player.LocalContentId, alt.LocalContentId);
                altRows.Add(new AltCharacterRow
                {
                    Player = alt,
                    DisplayName = string.IsNullOrWhiteSpace(alt.Name) ? $"({alt.LocalContentId})" : alt.Name,
                    WorldName = wName,
                    WorldTooltip = wTip,
                    FcTagDisplay = !string.IsNullOrWhiteSpace(alt.FreeCompanyTag) ? $"<{alt.FreeCompanyTag}>" : string.Empty,
                    IsManualLink = isManual,
                    AccountIds = accIds,
                });
            }

            var locationRows = new List<LocationHistoryRow>(details.TerritoryHistories.Count);
            foreach (var entry in details.TerritoryHistories)
            {
                var territoryOpt = Tools.GetTerritory(entry.TerritoryId);
                if (!territoryOpt.HasValue)
                    continue;

                var territory = territoryOpt.Value;
                string? dutyName = territory.ContentFinderCondition.ValueNullable?.Name.ExtractText();
                string? placeName = territory.PlaceName.ValueNullable?.Name.ExtractText();
                string? regionName = territory.PlaceNameRegion.ValueNullable?.Name.ExtractText();
                string intendedUse = ((TerritoryIntendedUseEnum)territory.TerritoryIntendedUse.RowId).GetDescription();

                bool isDuty = !string.IsNullOrEmpty(dutyName);
                string zoneName = isDuty
                    ? dutyName!
                    : (!string.IsNullOrEmpty(placeName) ? placeName! : "---");

                string zoneTooltip = !string.IsNullOrEmpty(placeName)
                    ? $"[{intendedUse}] {placeName} | {regionName}"
                    : string.Empty;

                var (wName, wTip) = ResolveWorld(entry.WorldId);
                string jobDisplay = ResolveJobDisplay(entry.JobId, entry.JobLevel);

                locationRows.Add(new LocationHistoryRow
                {
                    Entry = entry,
                    TerritoryRowId = territory.RowId,
                    MapRowId = territory.Map.Value.RowId,
                    ZoneName = zoneName,
                    ZoneTooltip = zoneTooltip,
                    IsDuty = isDuty,
                    WorldName = wName,
                    WorldTooltip = wTip,
                    JobDisplay = jobDisplay,
                    InParty = entry.InParty,
                    HasPosition = !string.IsNullOrEmpty(entry.PlayerPos),
                });
            }

            var worldRows = new List<WorldHistoryRow>(details.WorldHistories.Count);
            foreach (var wh in details.WorldHistories)
            {
                var (wName, wTip) = ResolveWorld(wh.WorldId);
                worldRows.Add(new WorldHistoryRow
                {
                    Entry = wh,
                    WorldName = wName,
                    WorldTooltip = wTip,
                });
            }

            return new PlayerPassportViewModel
            {
                Details = details,
                DisplayName = displayName,
                HomeWorldName = homeWorldName,
                HomeWorldTooltip = homeWorldTooltip,
                FcTagDisplay = fcDisplay,
                RaceSummary = raceSummary,
                SeenCount = details.TerritoryHistories.Count,
                LatestLocation = locationRows.Count > 0 ? locationRows[0] : null,
                AltCharacters = altRows,
                Locations = locationRows,
                HomeworldHistory = worldRows,
            };
        }

        private static string ResolveJobDisplay(byte? jobId, byte? jobLevel)
        {
            if (!jobId.HasValue || jobId.Value == 0)
                return string.Empty;

            var job = Plugin.DataManager.GetExcelSheet<ClassJob>()?.GetRowOrDefault(jobId.Value);
            string abbr = job?.Abbreviation.ExtractText() ?? $"Job {jobId.Value}";
            if (string.IsNullOrWhiteSpace(abbr))
                abbr = $"Job {jobId.Value}";

            return jobLevel is > 0 ? $"{abbr} Lv.{jobLevel.Value}" : abbr;
        }

        private static (string Name, string Tooltip) ResolveWorld(uint? worldId)
        {
            if (!worldId.HasValue || worldId.Value == 0)
                return ("---", string.Empty);

            var world = Utils.GetWorld(worldId.Value);
            if (world == null)
                return ("---", string.Empty);

            string name = world.Value.Name.ExtractText();
            string dc = world.Value.DataCenter.ValueNullable?.Name.ExtractText() ?? string.Empty;
            string region = Utils.GetRegionCode(world);
            string tooltip = $"Region: {region}\nData Center: {dc}\nWorld: {name}";
            return (name, tooltip);
        }

        public static bool IsCustomizationValid(PlayerCustomizationHistory customization)
        {
            return customization.GenderRace.HasValue
                && customization.TailShape.HasValue
                && customization.SmallIris.HasValue
                && customization.Nose.HasValue
                && customization.MuscleMass.HasValue
                && customization.Mouth.HasValue
                && customization.Jaw.HasValue
                && customization.Height.HasValue
                && customization.Face.HasValue
                && customization.EyeShape.HasValue
                && customization.BustSize.HasValue
                && customization.BodyType.HasValue;
        }
    }

    internal sealed class AltCharacterRow
    {
        public required Player Player { get; init; }
        public required string DisplayName { get; init; }
        public required string WorldName { get; init; }
        public required string WorldTooltip { get; init; }
        public required string FcTagDisplay { get; init; }
        public required bool IsManualLink { get; init; }
        public required IReadOnlyCollection<ulong> AccountIds { get; init; }
    }

    internal sealed class LocationHistoryRow
    {
        public required PlayerTerritoryHistory Entry { get; init; }
        public required uint TerritoryRowId { get; init; }
        public required uint MapRowId { get; init; }
        public required string ZoneName { get; init; }
        public required string ZoneTooltip { get; init; }
        public required bool IsDuty { get; init; }
        public required string WorldName { get; init; }
        public required string WorldTooltip { get; init; }
        public required string JobDisplay { get; init; }
        public required bool InParty { get; init; }
        public required bool HasPosition { get; init; }
    }

    internal sealed class WorldHistoryRow
    {
        public required PlayerWorldHistory Entry { get; init; }
        public required string WorldName { get; init; }
        public required string WorldTooltip { get; init; }
    }
}
