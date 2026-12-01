using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UmbraInspector.Database;
using UmbraInspector.Models;

namespace UmbraInspector.Handlers;

internal static class PlayerTrackImporter
{
    public sealed class ImportResult
    {
        public bool Success { get; init; }
        public string Message { get; init; } = string.Empty;
        public int PlayersAdded { get; set; }
        public int PlayersUpdated { get; set; }
        public int PlayersSkippedNoContentId { get; set; }
        public int NameHistoriesAdded { get; set; }
        public int WorldHistoriesAdded { get; set; }
        public int FcHistoriesAdded { get; set; }
        public int NotesImported { get; set; }
        public int CategoriesImported { get; set; }
        public int TagsImported { get; set; }
        public int TerritoryHistoriesAdded { get; set; }
        public int TerritoryJobsUpdated { get; set; }
        public int CustomizationHistoriesAdded { get; set; }
    }

    public static string GetDefaultDatabasePath()
    {
        var parentDir = Plugin.Instance._pluginInterface.ConfigDirectory.Parent;
        if (parentDir == null)
            return string.Empty;

        return Path.Combine(parentDir.FullName, "PlayerTrack", "data.db");
    }

    public static async Task<ImportResult> ImportAsync(string playerTrackDbPath, Action<string>? onProgress = null)
    {
        if (string.IsNullOrWhiteSpace(playerTrackDbPath) || !File.Exists(playerTrackDbPath))
        {
            return new ImportResult
            {
                Success = false,
                Message = $"PlayerTrack database not found at: {playerTrackDbPath}"
            };
        }

        var result = new ImportResult { Success = true };

        try
        {
            onProgress?.Invoke("Reading PlayerTrack database...");

            var ptPlayers = new Dictionary<long, PtPlayerRow>();
            var ptNameWorldHistories = new List<PtNameWorldRow>();
            var ptCustomizeHistories = new List<PtCustomizeRow>();
            var ptEncounters = new List<PtEncounterRow>();
            var ptCategories = new Dictionary<long, (string Name, int Rank, uint Color, string? Icon)>();
            var ptPlayerCategories = new List<(long PtPlayerId, long PtCategoryId)>();
            var ptTags = new Dictionary<long, (string Name, uint Color)>();
            var ptPlayerTags = new List<(long PtPlayerId, long PtTagId)>();
            var ptPlayerStyles = new Dictionary<long, (uint Color, string? Icon)>();

            var srcConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = playerTrackDbPath,
                Mode = SqliteOpenMode.ReadOnly,
            }.ToString();

            using (var srcConn = new SqliteConnection(srcConnStr))
            {
                await srcConn.OpenAsync().ConfigureAwait(false);

                var tables = GetTableNames(srcConn);
                if (!tables.Contains("players"))
                {
                    return new ImportResult
                    {
                        Success = false,
                        Message = "Selected SQLite file does not contain a 'players' table."
                    };
                }

                // 1. Read players
                var playerCols = GetColumnNames(srcConn, "players");
                if (!playerCols.Contains("content_id") || !playerCols.Contains("name"))
                {
                    return new ImportResult
                    {
                        Success = false,
                        Message = "PlayerTrack 'players' table is missing required columns (content_id, name)."
                    };
                }

                string selectPlayers = $"""
                    SELECT
                        id,
                        content_id,
                        name,
                        {(playerCols.Contains("world_id") ? "world_id" : "0 AS world_id")},
                        {(playerCols.Contains("first_seen") ? "first_seen" : "0 AS first_seen")},
                        {(playerCols.Contains("last_seen") ? "last_seen" : "0 AS last_seen")},
                        {(playerCols.Contains("created") ? "created" : "0 AS created")},
                        {(playerCols.Contains("updated") ? "updated" : "0 AS updated")},
                        {(playerCols.Contains("last_territory_type") ? "last_territory_type" : "0 AS last_territory_type")},
                        {(playerCols.Contains("customize") ? "customize" : "NULL AS customize")},
                        {(playerCols.Contains("notes") ? "notes" : "'' AS notes")},
                        {(playerCols.Contains("free_company_tag") ? "free_company_tag" : "'' AS free_company_tag")}
                    FROM players
                    """;

                using (var cmd = srcConn.CreateCommand())
                {
                    cmd.CommandText = selectPlayers;
                    using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                    while (await reader.ReadAsync().ConfigureAwait(false))
                    {
                        long ptId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                        ulong contentId = reader.IsDBNull(1) ? 0UL : unchecked((ulong)reader.GetInt64(1));
                        string name = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);

                        if (contentId == 0 || string.IsNullOrWhiteSpace(name))
                        {
                            result.PlayersSkippedNoContentId++;
                            continue;
                        }

                        uint rawWorld = reader.IsDBNull(3) ? 0U : unchecked((uint)reader.GetInt64(3));
                        ushort? worldId = rawWorld is > 0 and < 65535 ? (ushort)rawWorld : null;

                        long firstSeen = NormalizeUnixSeconds(reader.IsDBNull(4) ? 0 : reader.GetInt64(4));
                        long lastSeen = NormalizeUnixSeconds(reader.IsDBNull(5) ? 0 : reader.GetInt64(5));
                        long created = NormalizeUnixSeconds(reader.IsDBNull(6) ? 0 : reader.GetInt64(6));
                        long updated = NormalizeUnixSeconds(reader.IsDBNull(7) ? 0 : reader.GetInt64(7));

                        if (firstSeen == 0) firstSeen = created > 0 ? created : lastSeen;
                        if (lastSeen == 0) lastSeen = updated > 0 ? updated : firstSeen;

                        uint rawTerritory = reader.IsDBNull(8) ? 0U : unchecked((uint)reader.GetInt64(8));
                        ushort? lastTerritory = rawTerritory is > 0 and < 65535 ? (ushort)rawTerritory : null;

                        byte[]? customize = reader.IsDBNull(9) ? null : (byte[])reader.GetValue(9);
                        string notes = reader.IsDBNull(10) ? string.Empty : reader.GetString(10).Trim();
                        string fcTag = reader.IsDBNull(11) ? string.Empty : reader.GetString(11).Trim();

                        ptPlayers[ptId] = new PtPlayerRow
                        {
                            PtId = ptId,
                            ContentId = contentId,
                            Name = name,
                            WorldId = worldId,
                            FirstSeenAt = firstSeen,
                            LastSeenAt = lastSeen,
                            LastTerritoryId = lastTerritory,
                            Customize = customize,
                            Notes = notes,
                            FcTag = fcTag,
                        };
                    }
                }

                // 2. Read player_name_world_histories
                if (tables.Contains("player_name_world_histories"))
                {
                    var cols = GetColumnNames(srcConn, "player_name_world_histories");
                    if (cols.Contains("player_id"))
                    {
                        string nameCol = cols.Contains("player_name") ? "player_name" : (cols.Contains("name") ? "name" : "''");
                        string worldCol = cols.Contains("world_id") ? "world_id" : "0";
                        string createdCol = cols.Contains("created") ? "created" : "0";

                        using var cmd = srcConn.CreateCommand();
                        cmd.CommandText = $"SELECT player_id, {nameCol}, {worldCol}, {createdCol} FROM player_name_world_histories";
                        using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                        while (await reader.ReadAsync().ConfigureAwait(false))
                        {
                            long ptPlayerId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                            if (!ptPlayers.ContainsKey(ptPlayerId))
                                continue;

                            string histName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                            uint rawWorld = reader.IsDBNull(2) ? 0U : unchecked((uint)reader.GetInt64(2));
                            long ts = NormalizeUnixSeconds(reader.IsDBNull(3) ? 0 : reader.GetInt64(3));

                            ptNameWorldHistories.Add(new PtNameWorldRow
                            {
                                PtPlayerId = ptPlayerId,
                                Name = histName,
                                WorldId = rawWorld is > 0 and < 65535 ? (ushort)rawWorld : null,
                                CreatedAt = ts,
                            });
                        }
                    }
                }

                // 3. Read player_customize_histories
                if (tables.Contains("player_customize_histories"))
                {
                    var cols = GetColumnNames(srcConn, "player_customize_histories");
                    if (cols.Contains("player_id") && cols.Contains("customize"))
                    {
                        string createdCol = cols.Contains("created") ? "created" : "0";

                        using var cmd = srcConn.CreateCommand();
                        cmd.CommandText = $"SELECT player_id, customize, {createdCol} FROM player_customize_histories";
                        using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                        while (await reader.ReadAsync().ConfigureAwait(false))
                        {
                            long ptPlayerId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                            if (!ptPlayers.ContainsKey(ptPlayerId) || reader.IsDBNull(1))
                                continue;

                            byte[] blob = (byte[])reader.GetValue(1);
                            long ts = NormalizeUnixSeconds(reader.IsDBNull(2) ? 0 : reader.GetInt64(2));

                            ptCustomizeHistories.Add(new PtCustomizeRow
                            {
                                PtPlayerId = ptPlayerId,
                                Customize = blob,
                                CreatedAt = ts,
                            });
                        }
                    }
                }

                // 4. Read player_encounters + encounters
                if (tables.Contains("player_encounters") && tables.Contains("encounters"))
                {
                    var peCols = GetColumnNames(srcConn, "player_encounters");
                    var eCols = GetColumnNames(srcConn, "encounters");

                    if (peCols.Contains("player_id") && peCols.Contains("encounter_id") && eCols.Contains("territory_type_id"))
                    {
                        string createdCol = peCols.Contains("created") ? "pe.created" : (eCols.Contains("created") ? "e.created" : "0");
                        string endedCol = peCols.Contains("ended") ? "pe.ended" : (eCols.Contains("ended") ? "e.ended" : "0");
                        string updatedCol = peCols.Contains("updated") ? "pe.updated" : (eCols.Contains("updated") ? "e.updated" : "0");
                        string jobIdCol = peCols.Contains("job_id") ? "pe.job_id" : "0";
                        string jobLvlCol = peCols.Contains("job_lvl") ? "pe.job_lvl" : (peCols.Contains("job_level") ? "pe.job_level" : "0");

                        using var cmd = srcConn.CreateCommand();
                        cmd.CommandText = $"""
                            SELECT pe.player_id, e.territory_type_id, {createdCol}, {endedCol}, {updatedCol}, {jobIdCol}, {jobLvlCol}
                            FROM player_encounters pe
                            INNER JOIN encounters e ON e.id = pe.encounter_id
                            """;
                        using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                        while (await reader.ReadAsync().ConfigureAwait(false))
                        {
                            long ptPlayerId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                            if (!ptPlayers.ContainsKey(ptPlayerId))
                                continue;

                            uint rawTerritory = reader.IsDBNull(1) ? 0U : unchecked((uint)reader.GetInt64(1));
                            if (rawTerritory is 0 or >= 65535)
                                continue;

                            long created = NormalizeUnixSeconds(reader.IsDBNull(2) ? 0 : reader.GetInt64(2));
                            long ended = NormalizeUnixSeconds(reader.IsDBNull(3) ? 0 : reader.GetInt64(3));
                            long updated = NormalizeUnixSeconds(reader.IsDBNull(4) ? 0 : reader.GetInt64(4));

                            long rawJobId = reader.IsDBNull(5) ? 0 : reader.GetInt64(5);
                            byte? jobId = rawJobId is > 0 and <= byte.MaxValue ? (byte)rawJobId : null;

                            long rawJobLvl = reader.IsDBNull(6) ? 0 : reader.GetInt64(6);
                            byte? jobLevel = rawJobLvl is > 0 and <= byte.MaxValue ? (byte)rawJobLvl : null;

                            long lastSeen = ended > 0 ? ended : (updated > 0 ? updated : created);
                            long firstSeen = created > 0 ? created : lastSeen;
                            if (lastSeen < firstSeen)
                                lastSeen = firstSeen;

                            ptEncounters.Add(new PtEncounterRow
                            {
                                PtPlayerId = ptPlayerId,
                                TerritoryId = (ushort)rawTerritory,
                                JobId = jobId,
                                JobLevel = jobLevel,
                                FirstSeenAt = firstSeen,
                                LastSeenAt = lastSeen,
                            });
                        }
                    }
                }

                // 5. Read categories & player_categories
                if (tables.Contains("categories") && tables.Contains("player_categories"))
                {
                    var catCols = GetColumnNames(srcConn, "categories");
                    var pcCols = GetColumnNames(srcConn, "player_categories");
                    if (catCols.Contains("id") && catCols.Contains("name") && pcCols.Contains("player_id") && pcCols.Contains("category_id"))
                    {
                        var catStyles = new Dictionary<long, (uint Color, string? Icon)>();
                        if (tables.Contains("player_config"))
                        {
                            var cfgCols = GetColumnNames(srcConn, "player_config");
                            if (cfgCols.Contains("category_id") && cfgCols.Contains("player_list_name_color") && cfgCols.Contains("player_list_icon"))
                            {
                                using var cfgCmd = srcConn.CreateCommand();
                                cfgCmd.CommandText = "SELECT category_id, player_list_name_color, player_list_icon FROM player_config WHERE category_id IS NOT NULL";
                                using var cfgReader = await cfgCmd.ExecuteReaderAsync().ConfigureAwait(false);
                                while (await cfgReader.ReadAsync().ConfigureAwait(false))
                                {
                                    long cfgCatId = cfgReader.IsDBNull(0) ? 0 : cfgReader.GetInt64(0);
                                    if (cfgCatId <= 0)
                                        continue;

                                    string colorJson = cfgReader.IsDBNull(1) ? string.Empty : cfgReader.GetString(1);
                                    string iconJson = cfgReader.IsDBNull(2) ? string.Empty : cfgReader.GetString(2);

                                    uint parsedColor = ParsePlayerConfigUInt(colorJson, requireOverride: true);
                                    string? parsedIcon = ParsePlayerConfigString(iconJson, requireOverride: true);
                                    catStyles[cfgCatId] = (parsedColor, parsedIcon);
                                }
                            }

                            if (cfgCols.Contains("player_id") && cfgCols.Contains("player_list_name_color") && cfgCols.Contains("player_list_icon"))
                            {
                                using var pCfgCmd = srcConn.CreateCommand();
                                pCfgCmd.CommandText = "SELECT player_id, player_list_name_color, player_list_icon FROM player_config WHERE player_id IS NOT NULL";
                                using var pCfgReader = await pCfgCmd.ExecuteReaderAsync().ConfigureAwait(false);
                                while (await pCfgReader.ReadAsync().ConfigureAwait(false))
                                {
                                    long cfgPlayerId = pCfgReader.IsDBNull(0) ? 0 : pCfgReader.GetInt64(0);
                                    if (cfgPlayerId <= 0 || !ptPlayers.ContainsKey(cfgPlayerId))
                                        continue;

                                    string colorJson = pCfgReader.IsDBNull(1) ? string.Empty : pCfgReader.GetString(1);
                                    string iconJson = pCfgReader.IsDBNull(2) ? string.Empty : pCfgReader.GetString(2);

                                    uint parsedColor = ParsePlayerConfigUInt(colorJson, requireOverride: true);
                                    string? parsedIcon = ParsePlayerConfigString(iconJson, requireOverride: true);
                                    if (parsedColor != 0 || !string.IsNullOrEmpty(parsedIcon))
                                        ptPlayerStyles[cfgPlayerId] = (parsedColor, parsedIcon);
                                }
                            }
                        }

                        string rankCol = catCols.Contains("rank") ? "rank" : "0";
                        using (var cmd = srcConn.CreateCommand())
                        {
                            cmd.CommandText = $"SELECT id, name, {rankCol} FROM categories";
                            using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                            while (await reader.ReadAsync().ConfigureAwait(false))
                            {
                                long catId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                                string catName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                                int rank = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
                                if (catId > 0 && !string.IsNullOrEmpty(catName))
                                {
                                    catStyles.TryGetValue(catId, out var style);
                                    ptCategories[catId] = (catName, rank, style.Color, style.Icon);
                                }
                            }
                        }

                        using (var cmd = srcConn.CreateCommand())
                        {
                            cmd.CommandText = "SELECT player_id, category_id FROM player_categories";
                            using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                            while (await reader.ReadAsync().ConfigureAwait(false))
                            {
                                long pId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                                long cId = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
                                if (ptPlayers.ContainsKey(pId) && ptCategories.ContainsKey(cId))
                                    ptPlayerCategories.Add((pId, cId));
                            }
                        }
                    }
                }

                // 6. Read tags & player_tags
                if (tables.Contains("tags") && tables.Contains("player_tags"))
                {
                    var tagCols = GetColumnNames(srcConn, "tags");
                    var ptCols = GetColumnNames(srcConn, "player_tags");
                    if (tagCols.Contains("id") && tagCols.Contains("name") && ptCols.Contains("player_id") && ptCols.Contains("tag_id"))
                    {
                        string colorCol = tagCols.Contains("color") ? "color" : "5";
                        using (var cmd = srcConn.CreateCommand())
                        {
                            cmd.CommandText = $"SELECT id, name, {colorCol} FROM tags";
                            using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                            while (await reader.ReadAsync().ConfigureAwait(false))
                            {
                                long tagId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                                string tagName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                                uint color = reader.IsDBNull(2) ? 5U : unchecked((uint)reader.GetInt64(2));
                                if (tagId > 0 && !string.IsNullOrEmpty(tagName))
                                    ptTags[tagId] = (tagName, color);
                            }
                        }

                        using (var cmd = srcConn.CreateCommand())
                        {
                            cmd.CommandText = "SELECT player_id, tag_id FROM player_tags";
                            using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                            while (await reader.ReadAsync().ConfigureAwait(false))
                            {
                                long pId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                                long tId = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
                                if (ptPlayers.ContainsKey(pId) && ptTags.ContainsKey(tId))
                                    ptPlayerTags.Add((pId, tId));
                            }
                        }
                    }
                }
            }

            onProgress?.Invoke($"Importing {ptPlayers.Count:N0} players into local SQLite...");

            await PersistenceContext._dbWriteLock.WaitAsync().ConfigureAwait(false);
            try
            {
                using var scope = PersistenceContext._serviceProvider.CreateScope();
                using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();
                using var tx = await dbContext.Database.BeginTransactionAsync().ConfigureAwait(false);

                // Load existing records into memory sets for fast deduplication
                var existingPlayers = await dbContext.Players
                    .ToDictionaryAsync(p => p.LocalContentId)
                    .ConfigureAwait(false);

                var existingNames = (await dbContext.PlayerNameHistories
                    .AsNoTracking()
                    .Select(h => new { h.PlayerLocalContentId, h.Name })
                    .ToListAsync()
                    .ConfigureAwait(false))
                    .Select(x => (x.PlayerLocalContentId, x.Name))
                    .ToHashSet();

                var existingWorlds = (await dbContext.PlayerWorldHistories
                    .AsNoTracking()
                    .Select(h => new { h.PlayerLocalContentId, h.WorldId })
                    .ToListAsync()
                    .ConfigureAwait(false))
                    .Select(x => (x.PlayerLocalContentId, x.WorldId))
                    .ToHashSet();

                var existingFcs = (await dbContext.PlayerFcHistories
                    .AsNoTracking()
                    .Select(h => new { h.PlayerLocalContentId, h.FcTag })
                    .ToListAsync()
                    .ConfigureAwait(false))
                    .Select(x => (x.PlayerLocalContentId, x.FcTag))
                    .ToHashSet();

                var existingTerritoryRows = await dbContext.PlayerTerritoryHistories
                    .AsNoTracking()
                    .Select(h => new { h.Id, h.PlayerLocalContentId, h.TerritoryId, h.FirstSeenAt, h.JobId, h.JobLevel })
                    .ToListAsync()
                    .ConfigureAwait(false);

                var existingTerritories = new Dictionary<(ulong ContentId, ushort TerritoryId, long FirstSeenAt), (long Id, byte? JobId, byte? JobLevel)>(existingTerritoryRows.Count);
                foreach (var row in existingTerritoryRows)
                {
                    var key = (row.PlayerLocalContentId, row.TerritoryId, row.FirstSeenAt);
                    if (!existingTerritories.TryGetValue(key, out var cur) || (!(row.JobId is > 0) && cur.JobId is > 0))
                    {
                        existingTerritories[key] = (row.Id, row.JobId, row.JobLevel);
                    }
                }

                var territoriesToBackfillJob = new Dictionary<long, (byte? JobId, byte? JobLevel)>();

                var existingCustomizations = (await dbContext.PlayerCustomizationHistories
                    .AsNoTracking()
                    .ToListAsync()
                    .ConfigureAwait(false))
                    .Select(BuildCustomizationKey)
                    .ToHashSet();

                var playersWithEncounters = new HashSet<ulong>();

                // Merge players
                foreach (var pt in ptPlayers.Values)
                {
                    ptPlayerStyles.TryGetValue(pt.PtId, out var pStyle);

                    if (!existingPlayers.TryGetValue(pt.ContentId, out var dbPlayer))
                    {
                        dbPlayer = new Player
                        {
                            LocalContentId = pt.ContentId,
                            Name = pt.Name,
                            AccountId = null,
                            HomeWorldId = pt.WorldId,
                            FreeCompanyTag = string.IsNullOrEmpty(pt.FcTag) ? null : pt.FcTag,
                            Notes = string.IsNullOrEmpty(pt.Notes) ? null : pt.Notes,
                            CustomColor = pStyle.Color,
                            CustomIcon = pStyle.Icon,
                            FirstSeenAt = pt.FirstSeenAt,
                            LastSeenAt = pt.LastSeenAt,
                        };
                        dbContext.Players.Add(dbPlayer);
                        existingPlayers[pt.ContentId] = dbPlayer;
                        result.PlayersAdded++;
                        if (!string.IsNullOrEmpty(pt.Notes))
                            result.NotesImported++;
                    }
                    else
                    {
                        bool changed = false;

                        if (pStyle.Color != 0 && dbPlayer.CustomColor != pStyle.Color)
                        {
                            dbPlayer.CustomColor = pStyle.Color;
                            changed = true;
                        }
                        if (!string.IsNullOrEmpty(pStyle.Icon) && dbPlayer.CustomIcon != pStyle.Icon)
                        {
                            dbPlayer.CustomIcon = pStyle.Icon;
                            changed = true;
                        }

                        if (pt.LastSeenAt > dbPlayer.LastSeenAt)
                        {
                            if (!string.IsNullOrWhiteSpace(pt.Name) && dbPlayer.Name != pt.Name)
                            {
                                dbPlayer.Name = pt.Name;
                                changed = true;
                            }
                            if (pt.WorldId.HasValue && dbPlayer.HomeWorldId != pt.WorldId)
                            {
                                dbPlayer.HomeWorldId = pt.WorldId;
                                changed = true;
                            }
                            if (!string.IsNullOrEmpty(pt.FcTag) && dbPlayer.FreeCompanyTag != pt.FcTag)
                            {
                                dbPlayer.FreeCompanyTag = pt.FcTag;
                                changed = true;
                            }
                            dbPlayer.LastSeenAt = pt.LastSeenAt;
                            changed = true;
                        }
                        else
                        {
                            if (!dbPlayer.HomeWorldId.HasValue && pt.WorldId.HasValue)
                            {
                                dbPlayer.HomeWorldId = pt.WorldId;
                                changed = true;
                            }
                            if (string.IsNullOrEmpty(dbPlayer.FreeCompanyTag) && !string.IsNullOrEmpty(pt.FcTag))
                            {
                                dbPlayer.FreeCompanyTag = pt.FcTag;
                                changed = true;
                            }
                        }

                        if (!string.IsNullOrEmpty(pt.Notes))
                        {
                            if (string.IsNullOrWhiteSpace(dbPlayer.Notes))
                            {
                                dbPlayer.Notes = pt.Notes;
                                changed = true;
                                result.NotesImported++;
                            }
                            else if (!dbPlayer.Notes.Contains(pt.Notes, StringComparison.Ordinal))
                            {
                                dbPlayer.Notes = $"{dbPlayer.Notes}\n{pt.Notes}";
                                changed = true;
                                result.NotesImported++;
                            }
                        }

                        if (pt.FirstSeenAt > 0 && (dbPlayer.FirstSeenAt == 0 || pt.FirstSeenAt < dbPlayer.FirstSeenAt))
                        {
                            dbPlayer.FirstSeenAt = pt.FirstSeenAt;
                            changed = true;
                        }

                        if (changed)
                        {
                            dbContext.Players.Update(dbPlayer);
                            result.PlayersUpdated++;
                        }
                    }

                    // Record FC history if PlayerTrack has a non-empty FC tag
                    if (!string.IsNullOrEmpty(pt.FcTag) && existingFcs.Add((pt.ContentId, pt.FcTag)))
                    {
                        long fcTs = pt.LastSeenAt > 0 ? pt.LastSeenAt : pt.FirstSeenAt;
                        dbContext.PlayerFcHistories.Add(new PlayerFcHistory
                        {
                            PlayerLocalContentId = pt.ContentId,
                            FcTag = pt.FcTag,
                            FirstSeenAt = fcTs,
                            LastSeenAt = fcTs,
                        });
                        result.FcHistoriesAdded++;
                    }

                    // Ensure current name & world are in history
                    if (!string.IsNullOrWhiteSpace(pt.Name) && existingNames.Add((pt.ContentId, pt.Name)))
                    {
                        dbContext.PlayerNameHistories.Add(new PlayerNameHistory
                        {
                            PlayerLocalContentId = pt.ContentId,
                            Name = pt.Name,
                            CreatedAt = pt.LastSeenAt > 0 ? pt.LastSeenAt : pt.FirstSeenAt,
                        });
                        result.NameHistoriesAdded++;
                    }

                    if (pt.WorldId.HasValue && existingWorlds.Add((pt.ContentId, pt.WorldId.Value)))
                    {
                        dbContext.PlayerWorldHistories.Add(new PlayerWorldHistory
                        {
                            PlayerLocalContentId = pt.ContentId,
                            WorldId = pt.WorldId.Value,
                            CreatedAt = pt.LastSeenAt > 0 ? pt.LastSeenAt : pt.FirstSeenAt,
                        });
                        result.WorldHistoriesAdded++;
                    }

                    // Current customize blob on player row
                    if (TryParseCustomization(pt.Customize, out var cust))
                    {
                        var entry = CreateCustomizationEntity(pt.ContentId, cust, pt.LastSeenAt > 0 ? pt.LastSeenAt : pt.FirstSeenAt);
                        if (existingCustomizations.Add(BuildCustomizationKey(entry)))
                        {
                            dbContext.PlayerCustomizationHistories.Add(entry);
                            result.CustomizationHistoriesAdded++;
                        }
                    }
                }

                // Merge name & world histories
                foreach (var hist in ptNameWorldHistories)
                {
                    var pt = ptPlayers[hist.PtPlayerId];
                    long ts = hist.CreatedAt > 0 ? hist.CreatedAt : pt.FirstSeenAt;

                    if (!string.IsNullOrWhiteSpace(hist.Name) && existingNames.Add((pt.ContentId, hist.Name)))
                    {
                        dbContext.PlayerNameHistories.Add(new PlayerNameHistory
                        {
                            PlayerLocalContentId = pt.ContentId,
                            Name = hist.Name,
                            CreatedAt = ts,
                        });
                        result.NameHistoriesAdded++;
                    }

                    if (hist.WorldId.HasValue && existingWorlds.Add((pt.ContentId, hist.WorldId.Value)))
                    {
                        dbContext.PlayerWorldHistories.Add(new PlayerWorldHistory
                        {
                            PlayerLocalContentId = pt.ContentId,
                            WorldId = hist.WorldId.Value,
                            CreatedAt = ts,
                        });
                        result.WorldHistoriesAdded++;
                    }
                }

                // Merge customization histories
                foreach (var custRow in ptCustomizeHistories)
                {
                    var pt = ptPlayers[custRow.PtPlayerId];
                    if (TryParseCustomization(custRow.Customize, out var cust))
                    {
                        long ts = custRow.CreatedAt > 0 ? custRow.CreatedAt : pt.FirstSeenAt;
                        var entry = CreateCustomizationEntity(pt.ContentId, cust, ts);
                        if (existingCustomizations.Add(BuildCustomizationKey(entry)))
                        {
                            dbContext.PlayerCustomizationHistories.Add(entry);
                            result.CustomizationHistoriesAdded++;
                        }
                    }
                }

                // Merge encounter / territory histories
                foreach (var enc in ptEncounters)
                {
                    var pt = ptPlayers[enc.PtPlayerId];
                    playersWithEncounters.Add(pt.ContentId);

                    var key = (pt.ContentId, enc.TerritoryId, enc.FirstSeenAt);
                    if (!existingTerritories.TryGetValue(key, out var existing))
                    {
                        dbContext.PlayerTerritoryHistories.Add(new PlayerTerritoryHistory
                        {
                            PlayerLocalContentId = pt.ContentId,
                            TerritoryId = enc.TerritoryId,
                            WorldId = pt.WorldId,
                            PlayerPos = null,
                            JobId = enc.JobId,
                            JobLevel = enc.JobLevel,
                            FirstSeenAt = enc.FirstSeenAt,
                            LastSeenAt = enc.LastSeenAt,
                        });
                        existingTerritories[key] = (0, enc.JobId, enc.JobLevel);
                        result.TerritoryHistoriesAdded++;
                    }
                    else if (existing.Id > 0)
                    {
                        byte? mergedJobId = existing.JobId is > 0 ? existing.JobId : enc.JobId;
                        byte? mergedJobLevel = existing.JobLevel is > 0 ? existing.JobLevel : enc.JobLevel;
                        if (mergedJobId != existing.JobId || mergedJobLevel != existing.JobLevel)
                        {
                            existingTerritories[key] = (existing.Id, mergedJobId, mergedJobLevel);
                            territoriesToBackfillJob[existing.Id] = (mergedJobId, mergedJobLevel);
                        }
                    }
                }

                // Backfill JobId / JobLevel on previously imported territory rows
                if (territoriesToBackfillJob.Count > 0)
                {
                    const int batchSize = 500;
                    var backfillIds = territoriesToBackfillJob.Keys.ToList();
                    for (int i = 0; i < backfillIds.Count; i += batchSize)
                    {
                        var chunkIds = backfillIds.GetRange(i, Math.Min(batchSize, backfillIds.Count - i));
                        var rowsToUpdate = await dbContext.PlayerTerritoryHistories
                            .Where(h => chunkIds.Contains(h.Id))
                            .ToListAsync()
                            .ConfigureAwait(false);

                        foreach (var row in rowsToUpdate)
                        {
                            var (jobId, jobLevel) = territoriesToBackfillJob[row.Id];
                            row.JobId = jobId;
                            row.JobLevel = jobLevel;
                            result.TerritoryJobsUpdated++;
                        }
                    }
                }

                // Fallback: if a player had last_territory_type but no encounter rows, record it
                foreach (var pt in ptPlayers.Values)
                {
                    if (pt.LastTerritoryId.HasValue && !playersWithEncounters.Contains(pt.ContentId))
                    {
                        long ts = pt.LastSeenAt > 0 ? pt.LastSeenAt : pt.FirstSeenAt;
                        var key = (pt.ContentId, pt.LastTerritoryId.Value, ts);
                        if (!existingTerritories.ContainsKey(key))
                        {
                            existingTerritories[key] = (0, null, null);
                            dbContext.PlayerTerritoryHistories.Add(new PlayerTerritoryHistory
                            {
                                PlayerLocalContentId = pt.ContentId,
                                TerritoryId = pt.LastTerritoryId.Value,
                                WorldId = pt.WorldId,
                                PlayerPos = null,
                                FirstSeenAt = ts,
                                LastSeenAt = ts,
                            });
                            result.TerritoryHistoriesAdded++;
                        }
                    }
                }

                // Merge categories & player_categories
                if (ptCategories.Count > 0)
                {
                    var existingCategories = await dbContext.Categories
                        .ToDictionaryAsync(c => c.Name, StringComparer.OrdinalIgnoreCase)
                        .ConfigureAwait(false);

                    var ptCatIdToLocalCat = new Dictionary<long, Category>();
                    bool modifiedCategories = false;
                    foreach (var (ptCatId, (catName, rank, color, icon)) in ptCategories)
                    {
                        if (!existingCategories.TryGetValue(catName, out var localCat))
                        {
                            localCat = new Category { Name = catName, Rank = rank, Color = color, Icon = icon };
                            dbContext.Categories.Add(localCat);
                            existingCategories[catName] = localCat;
                            modifiedCategories = true;
                        }
                        else
                        {
                            bool catUpdated = false;
                            if (localCat.Rank != rank) { localCat.Rank = rank; catUpdated = true; }
                            if (color != 0 && localCat.Color != color) { localCat.Color = color; catUpdated = true; }
                            if (!string.IsNullOrEmpty(icon) && localCat.Icon != icon) { localCat.Icon = icon; catUpdated = true; }
                            if (catUpdated)
                            {
                                dbContext.Categories.Update(localCat);
                                modifiedCategories = true;
                            }
                        }
                        ptCatIdToLocalCat[ptCatId] = localCat;
                    }

                    if (modifiedCategories)
                        await dbContext.SaveChangesAsync().ConfigureAwait(false);

                    var existingPlayerCats = (await dbContext.PlayerCategories
                        .AsNoTracking()
                        .Select(pc => new { pc.PlayerLocalContentId, pc.CategoryId })
                        .ToListAsync()
                        .ConfigureAwait(false))
                        .Select(x => (x.PlayerLocalContentId, x.CategoryId))
                        .ToHashSet();

                    foreach (var (ptPlayerId, ptCatId) in ptPlayerCategories)
                    {
                        ulong cid = ptPlayers[ptPlayerId].ContentId;
                        long localCatId = ptCatIdToLocalCat[ptCatId].Id;
                        if (existingPlayerCats.Add((cid, localCatId)))
                        {
                            dbContext.PlayerCategories.Add(new PlayerCategory
                            {
                                PlayerLocalContentId = cid,
                                CategoryId = localCatId,
                            });
                            result.CategoriesImported++;
                        }
                    }
                }

                // Merge tags & player_tags
                if (ptTags.Count > 0)
                {
                    var existingTags = await dbContext.Tags
                        .ToDictionaryAsync(t => t.Name, StringComparer.OrdinalIgnoreCase)
                        .ConfigureAwait(false);

                    var ptTagIdToLocalTag = new Dictionary<long, Tag>();
                    bool modifiedTags = false;
                    foreach (var (ptTagId, (tagName, color)) in ptTags)
                    {
                        if (!existingTags.TryGetValue(tagName, out var localTag))
                        {
                            localTag = new Tag { Name = tagName, Color = color };
                            dbContext.Tags.Add(localTag);
                            existingTags[tagName] = localTag;
                            modifiedTags = true;
                        }
                        else if (color != 0 && localTag.Color != color)
                        {
                            localTag.Color = color;
                            dbContext.Tags.Update(localTag);
                            modifiedTags = true;
                        }
                        ptTagIdToLocalTag[ptTagId] = localTag;
                    }

                    if (modifiedTags)
                        await dbContext.SaveChangesAsync().ConfigureAwait(false);

                    var existingPlayerTags = (await dbContext.PlayerTags
                        .AsNoTracking()
                        .Select(pt => new { pt.PlayerLocalContentId, pt.TagId })
                        .ToListAsync()
                        .ConfigureAwait(false))
                        .Select(x => (x.PlayerLocalContentId, x.TagId))
                        .ToHashSet();

                    foreach (var (ptPlayerId, ptTagId) in ptPlayerTags)
                    {
                        ulong cid = ptPlayers[ptPlayerId].ContentId;
                        long localTagId = ptTagIdToLocalTag[ptTagId].Id;
                        if (existingPlayerTags.Add((cid, localTagId)))
                        {
                            dbContext.PlayerTags.Add(new PlayerTag
                            {
                                PlayerLocalContentId = cid,
                                TagId = localTagId,
                            });
                            result.TagsImported++;
                        }
                    }
                }

                onProgress?.Invoke("Saving imported records to SQLite...");
                await dbContext.SaveChangesAsync().ConfigureAwait(false);
                await tx.CommitAsync().ConfigureAwait(false);
            }
            finally
            {
                PersistenceContext._dbWriteLock.Release();
            }

            onProgress?.Invoke("Reloading local caches...");
            PersistenceContext.ReloadCache();

            string locationSummary = result.TerritoryJobsUpdated > 0
                ? $"{result.TerritoryHistoriesAdded:N0} locations ({result.TerritoryJobsUpdated:N0} jobs updated)"
                : $"{result.TerritoryHistoriesAdded:N0} locations";

            return new ImportResult
            {
                Success = true,
                PlayersAdded = result.PlayersAdded,
                PlayersUpdated = result.PlayersUpdated,
                PlayersSkippedNoContentId = result.PlayersSkippedNoContentId,
                NameHistoriesAdded = result.NameHistoriesAdded,
                WorldHistoriesAdded = result.WorldHistoriesAdded,
                FcHistoriesAdded = result.FcHistoriesAdded,
                NotesImported = result.NotesImported,
                CategoriesImported = result.CategoriesImported,
                TagsImported = result.TagsImported,
                TerritoryHistoriesAdded = result.TerritoryHistoriesAdded,
                TerritoryJobsUpdated = result.TerritoryJobsUpdated,
                CustomizationHistoriesAdded = result.CustomizationHistoriesAdded,
                Message = $"Imported {result.PlayersAdded:N0} new players ({result.PlayersUpdated:N0} updated, {result.PlayersSkippedNoContentId:N0} skipped without ContentId), " +
                          $"{result.NotesImported:N0} notes, {result.CategoriesImported:N0} categories, {result.TagsImported:N0} tags, " +
                          $"{result.FcHistoriesAdded:N0} FC tags, {result.NameHistoriesAdded:N0} names, {result.WorldHistoriesAdded:N0} worlds, " +
                          $"{locationSummary}, {result.CustomizationHistoriesAdded:N0} customizations."
            };
        }
        catch (Exception ex)
        {
            PersistenceContext._logger.LogError(ex, "Failed to import data from PlayerTrack");
            return new ImportResult
            {
                Success = false,
                Message = $"PlayerTrack import failed: {ex.Message}"
            };
        }
    }

    private static HashSet<string> GetTableNames(SqliteConnection conn)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
                tables.Add(reader.GetString(0));
        }
        return tables;
    }

    private static HashSet<string> GetColumnNames(SqliteConnection conn, string tableName)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(1))
                cols.Add(reader.GetString(1));
        }
        return cols;
    }

    public static async Task SyncStylesIfMissingAsync()
    {
        try
        {
            string ptPath = GetDefaultDatabasePath();
            if (string.IsNullOrWhiteSpace(ptPath) || !File.Exists(ptPath))
                return;

            bool needsSync;
            using (var scope = PersistenceContext._serviceProvider.CreateScope())
            using (var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>())
            {
                needsSync = await dbContext.Categories.AnyAsync(c => c.Color == 0 && c.Icon == null).ConfigureAwait(false);
            }

            if (!needsSync)
                return;

            var srcConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = ptPath,
                Mode = SqliteOpenMode.ReadOnly,
            }.ToString();

            var ptCatStylesByName = new Dictionary<string, (int Rank, uint Color, string? Icon)>(StringComparer.OrdinalIgnoreCase);
            var ptTagColorByName = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            var ptPlayerStyleByCid = new Dictionary<ulong, (uint Color, string? Icon)>();

            using (var srcConn = new SqliteConnection(srcConnStr))
            {
                await srcConn.OpenAsync().ConfigureAwait(false);
                var tables = GetTableNames(srcConn);

                if (tables.Contains("categories") && tables.Contains("player_config"))
                {
                    using var cmd = srcConn.CreateCommand();
                    cmd.CommandText = """
                        SELECT c.name, c.rank, pc.player_list_name_color, pc.player_list_icon
                        FROM categories c
                        LEFT JOIN player_config pc ON pc.category_id = c.id
                        """;
                    using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                    while (await reader.ReadAsync().ConfigureAwait(false))
                    {
                        string name = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
                        int rank = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                        string colJson = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                        string iconJson = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                        if (!string.IsNullOrEmpty(name))
                        {
                            ptCatStylesByName[name] = (
                                rank,
                                ParsePlayerConfigUInt(colJson, requireOverride: true),
                                ParsePlayerConfigString(iconJson, requireOverride: true));
                        }
                    }
                }

                if (tables.Contains("tags"))
                {
                    using var cmd = srcConn.CreateCommand();
                    cmd.CommandText = "SELECT name, color FROM tags";
                    using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                    while (await reader.ReadAsync().ConfigureAwait(false))
                    {
                        string name = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
                        uint color = reader.IsDBNull(1) ? 0U : unchecked((uint)reader.GetInt64(1));
                        if (!string.IsNullOrEmpty(name) && color != 0)
                            ptTagColorByName[name] = color;
                    }
                }

                if (tables.Contains("players") && tables.Contains("player_config"))
                {
                    using var cmd = srcConn.CreateCommand();
                    cmd.CommandText = """
                        SELECT p.content_id, pc.player_list_name_color, pc.player_list_icon
                        FROM player_config pc
                        INNER JOIN players p ON p.id = pc.player_id
                        WHERE pc.player_id IS NOT NULL AND p.content_id IS NOT NULL AND p.content_id != 0
                        """;
                    using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                    while (await reader.ReadAsync().ConfigureAwait(false))
                    {
                        ulong cid = unchecked((ulong)reader.GetInt64(0));
                        string colJson = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                        string iconJson = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                        uint color = ParsePlayerConfigUInt(colJson, requireOverride: true);
                        string? icon = ParsePlayerConfigString(iconJson, requireOverride: true);
                        if (color != 0 || !string.IsNullOrEmpty(icon))
                            ptPlayerStyleByCid[cid] = (color, icon);
                    }
                }
            }

            await PersistenceContext._dbWriteLock.WaitAsync().ConfigureAwait(false);
            try
            {
                using var scope = PersistenceContext._serviceProvider.CreateScope();
                using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

                bool anyChanged = false;
                foreach (var cat in await dbContext.Categories.ToListAsync().ConfigureAwait(false))
                {
                    if (ptCatStylesByName.TryGetValue(cat.Name, out var s))
                    {
                        if (cat.Rank != s.Rank) { cat.Rank = s.Rank; anyChanged = true; }
                        if (s.Color != 0 && cat.Color != s.Color) { cat.Color = s.Color; anyChanged = true; }
                        if (!string.IsNullOrEmpty(s.Icon) && cat.Icon != s.Icon) { cat.Icon = s.Icon; anyChanged = true; }
                    }
                }

                foreach (var tag in await dbContext.Tags.ToListAsync().ConfigureAwait(false))
                {
                    if (ptTagColorByName.TryGetValue(tag.Name, out uint col) && tag.Color != col)
                    {
                        tag.Color = col;
                        anyChanged = true;
                    }
                }

                if (ptPlayerStyleByCid.Count > 0)
                {
                    var cids = ptPlayerStyleByCid.Keys.ToList();
                    var players = await dbContext.Players.Where(p => cids.Contains(p.LocalContentId)).ToListAsync().ConfigureAwait(false);
                    foreach (var p in players)
                    {
                        var s = ptPlayerStyleByCid[p.LocalContentId];
                        if (s.Color != 0 && p.CustomColor != s.Color) { p.CustomColor = s.Color; anyChanged = true; }
                        if (!string.IsNullOrEmpty(s.Icon) && p.CustomIcon != s.Icon) { p.CustomIcon = s.Icon; anyChanged = true; }
                    }
                }

                if (anyChanged)
                {
                    await dbContext.SaveChangesAsync().ConfigureAwait(false);
                    PersistenceContext.ReloadCache();
                }
            }
            finally
            {
                PersistenceContext._dbWriteLock.Release();
            }
        }
        catch (Exception ex)
        {
            PersistenceContext._logger.LogWarning(ex, "Auto-sync of PlayerTrack colors/icons failed");
        }
    }

    private static uint ParsePlayerConfigUInt(string json, bool requireOverride = false)
    {
        if (string.IsNullOrWhiteSpace(json))
            return 0;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (requireOverride
                && root.TryGetProperty("InheritOverride", out var ioEl)
                && ioEl.ValueKind == JsonValueKind.Number
                && ioEl.TryGetInt32(out int io)
                && io != 2)
            {
                return 0;
            }

            if (root.TryGetProperty("Value", out var valEl))
            {
                if (valEl.ValueKind == JsonValueKind.Number && valEl.TryGetUInt32(out uint val))
                    return val;
            }
        }
        catch { }

        return 0;
    }

    private static string? ParsePlayerConfigString(string json, bool requireOverride = false)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (requireOverride
                && root.TryGetProperty("InheritOverride", out var ioEl)
                && ioEl.ValueKind == JsonValueKind.Number
                && ioEl.TryGetInt32(out int io)
                && io != 2)
            {
                return null;
            }

            if (root.TryGetProperty("Value", out var valEl) && valEl.ValueKind == JsonValueKind.String)
            {
                string? s = valEl.GetString();
                return string.IsNullOrWhiteSpace(s) ? null : s;
            }
        }
        catch { }

        return null;
    }

    private static long NormalizeUnixSeconds(long timestamp)
    {
        if (timestamp <= 0)
            return 0;

        // PlayerTrack stores Unix milliseconds (13 digits); convert to seconds.
        if (timestamp > 10_000_000_000L)
            return timestamp / 1000L;

        return timestamp;
    }

    private static unsafe bool TryParseCustomization(byte[]? blob, out PlayerCustomization customization)
    {
        customization = null!;
        if (blob == null || blob.Length < sizeof(CustomizeData))
            return false;

        // Ignore all-zero customize blobs
        bool anyNonZero = false;
        for (int i = 0; i < sizeof(CustomizeData); i++)
        {
            if (blob[i] != 0)
            {
                anyNonZero = true;
                break;
            }
        }
        if (!anyNonZero)
            return false;

        var data = MemoryMarshal.Read<CustomizeData>(blob);
        customization = new PlayerCustomization
        {
            BodyType = data.BodyType,
            BustSize = data.BustSize,
            EyeShape = data.EyeShape,
            Face = data.Face,
            Height = data.Height,
            Jaw = data.Jaw,
            Mouth = data.Mouth,
            MuscleMass = data.MuscleMass,
            Nose = data.Nose,
            SkinColor = data.SkinColor,
            SmallIris = data.SmallIris,
            TailShape = data.TailShape,
            GenderRace = (byte)RaceEnumExtensions.CombinedRace((Gender)data.Sex, (SubRace)data.Tribe),
        };
        return true;
    }

    private static PlayerCustomizationHistory CreateCustomizationEntity(ulong contentId, PlayerCustomization c, long createdAt)
    {
        return new PlayerCustomizationHistory
        {
            PlayerLocalContentId = contentId,
            BodyType = c.BodyType,
            GenderRace = c.GenderRace,
            Height = c.Height,
            Face = c.Face,
            SkinColor = c.SkinColor,
            Nose = c.Nose,
            Jaw = c.Jaw,
            MuscleMass = c.MuscleMass,
            BustSize = c.BustSize,
            TailShape = c.TailShape,
            Mouth = c.Mouth,
            EyeShape = c.EyeShape,
            SmallIris = c.SmallIris,
            CreatedAt = createdAt,
        };
    }

    private static string BuildCustomizationKey(PlayerCustomizationHistory h)
    {
        return $"{h.PlayerLocalContentId}|{h.BodyType}|{h.GenderRace}|{h.Height}|{h.Face}|{h.SkinColor}|{h.Nose}|{h.Jaw}|{h.MuscleMass}|{h.BustSize}|{h.TailShape}|{h.Mouth}|{h.EyeShape}|{h.SmallIris}";
    }

    private sealed class PtPlayerRow
    {
        public long PtId { get; init; }
        public ulong ContentId { get; init; }
        public string Name { get; init; } = string.Empty;
        public ushort? WorldId { get; init; }
        public long FirstSeenAt { get; init; }
        public long LastSeenAt { get; init; }
        public ushort? LastTerritoryId { get; init; }
        public byte[]? Customize { get; init; }
        public string Notes { get; init; } = string.Empty;
        public string FcTag { get; init; } = string.Empty;
    }

    private sealed class PtNameWorldRow
    {
        public long PtPlayerId { get; init; }
        public string Name { get; init; } = string.Empty;
        public ushort? WorldId { get; init; }
        public long CreatedAt { get; init; }
    }

    private sealed class PtCustomizeRow
    {
        public long PtPlayerId { get; init; }
        public byte[] Customize { get; init; } = Array.Empty<byte>();
        public long CreatedAt { get; init; }
    }

    private sealed class PtEncounterRow
    {
        public long PtPlayerId { get; init; }
        public ushort TerritoryId { get; init; }
        public byte? JobId { get; init; }
        public byte? JobLevel { get; init; }
        public long FirstSeenAt { get; init; }
        public long LastSeenAt { get; init; }
    }
}
