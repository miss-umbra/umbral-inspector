using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UmbraInspector.Database;
using UmbraInspector.Models;

namespace UmbraInspector.Handlers;

internal static class EchoVaultImporter
{
    private const long TerritorySessionGapSeconds = 1800; // 30 minutes

    public sealed class ImportResult
    {
        public bool Success { get; init; }
        public string Message { get; init; } = string.Empty;
        public int FilesProcessed { get; set; }
        public long LinesProcessed { get; set; }
        public int PlayersAdded { get; set; }
        public int PlayersUpdated { get; set; }
        public int NameHistoriesAdded { get; set; }
        public int WorldHistoriesAdded { get; set; }
        public int AccountHistoriesAdded { get; set; }
        public int ConfirmedAltClusters { get; set; }
        public int ConfirmedAltCharacters { get; set; }
        public int FcHistoriesAdded { get; set; }
        public int TerritoryHistoriesAdded { get; set; }
        public int TerritoryJobsUpdated { get; set; }
        public int CustomizationHistoriesAdded { get; set; }
    }

    public static string GetDefaultEchoPath()
    {
        var parentDir = Plugin.Instance._pluginInterface.ConfigDirectory.Parent;
        if (parentDir == null)
            return string.Empty;

        return Path.Combine(parentDir.FullName, "Echo");
    }

    public static bool HasImportableFiles(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (File.Exists(path))
            return path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase);

        if (Directory.Exists(path))
            return Directory.EnumerateFiles(path, "*.jsonl", SearchOption.AllDirectories).Any();

        return false;
    }

    public static async Task<ImportResult> ImportAsync(string echoPath, Action<string>? onProgress = null)
    {
        if (string.IsNullOrWhiteSpace(echoPath))
        {
            return new ImportResult { Success = false, Message = "Echo path is empty." };
        }

        List<string> jsonlFiles;
        if (File.Exists(echoPath))
        {
            jsonlFiles = [echoPath];
        }
        else if (Directory.Exists(echoPath))
        {
            jsonlFiles = Directory.EnumerateFiles(echoPath, "*.jsonl", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        else
        {
            return new ImportResult
            {
                Success = false,
                Message = $"Echo directory or file not found at: {echoPath}"
            };
        }

        if (jsonlFiles.Count == 0)
        {
            return new ImportResult
            {
                Success = false,
                Message = $"No .jsonl files found in: {echoPath}"
            };
        }

        var result = new ImportResult { Success = true };

        try
        {
            var aggregatedPlayers = new Dictionary<ulong, AggregatedPlayer>();
            var aggregatedNames = new Dictionary<(ulong ContentId, string Name), long>();
            var aggregatedWorlds = new Dictionary<(ulong ContentId, ushort WorldId), long>();
            var aggregatedAccounts = new Dictionary<(ulong ContentId, ulong AccountId), (long FirstSeenAt, long LastSeenAt)>();
            var aggregatedCustomizations = new Dictionary<string, (ulong ContentId, PlayerCustomization Customization, long CreatedAt)>();
            var rawTerritories = new Dictionary<ulong, List<TerritoryObservation>>();
            var rawFcs = new Dictionary<ulong, List<(string FcTag, long Timestamp)>>();

            for (int fileIdx = 0; fileIdx < jsonlFiles.Count; fileIdx++)
            {
                string file = jsonlFiles[fileIdx];
                onProgress?.Invoke($"Reading Echo file {fileIdx + 1}/{jsonlFiles.Count} ({Path.GetFileName(file)})...");

                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);

                string? line;
                while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    result.LinesProcessed++;

                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        if (root.ValueKind != JsonValueKind.Object)
                            continue;

                        if (!TryGetUInt64(root, "contentId", out ulong contentId) || contentId == 0)
                            continue;

                        ulong? accountId = TryGetUInt64(root, "accountId", out ulong acc) && acc != 0 ? acc : null;
                        string name = TryGetString(root, "name") ?? string.Empty;
                        long ts = ParseTimestampUnixSeconds(root);

                        // Aggregate all AccountIds ever seen for this character (even if name is missing on this line)
                        if (accountId.HasValue)
                        {
                            var accKey = (contentId, accountId.Value);
                            if (!aggregatedAccounts.TryGetValue(accKey, out var accRange))
                            {
                                aggregatedAccounts[accKey] = (ts, ts);
                            }
                            else
                            {
                                long first = ts > 0 && (accRange.FirstSeenAt == 0 || ts < accRange.FirstSeenAt) ? ts : accRange.FirstSeenAt;
                                long last = ts > accRange.LastSeenAt ? ts : accRange.LastSeenAt;
                                aggregatedAccounts[accKey] = (first, last);
                            }
                        }

                        if (string.IsNullOrWhiteSpace(name))
                            continue;

                        ushort? homeWorldId = TryGetUInt16(root, "homeWorldId", out ushort hw) && hw is > 0 and < 65535 ? hw : null;
                        ushort? currentWorldId = TryGetUInt16(root, "currentWorldId", out ushort cw) && cw is > 0 and < 65535 ? cw : null;
                        ushort? territoryId = TryGetUInt16(root, "territoryId", out ushort tid) && tid is > 0 and < 65535 ? tid : null;
                        byte? jobId = TryGetByte(root, "jobId", out byte jid) && jid > 0 ? jid : null;
                        byte? jobLevel = TryGetByte(root, "level", out byte jlvl) && jlvl > 0 ? jlvl : null;
                        string rawFcTag = (TryGetString(root, "fcTag") ?? string.Empty).Trim();
                        string? trustedFcTag = !string.IsNullOrEmpty(rawFcTag)
                            ? rawFcTag
                            : (Utils.ShouldTrustEmptyFcTag(territoryId, homeWorldId, currentWorldId) ? string.Empty : null);

                        string? posStr = null;
                        if (TryGetFloat(root, "x", out float x)
                            && TryGetFloat(root, "y", out float y)
                            && TryGetFloat(root, "z", out float z))
                        {
                            posStr = Utils.Vector3ToString(new Vector3(x, y, z));
                        }

                        // Aggregate player
                        if (!aggregatedPlayers.TryGetValue(contentId, out var agg))
                        {
                            agg = new AggregatedPlayer
                            {
                                ContentId = contentId,
                                Name = name,
                                AccountId = accountId,
                                LastAccountSeenAt = accountId.HasValue ? ts : 0,
                                HomeWorldId = homeWorldId,
                                FreeCompanyTag = string.IsNullOrEmpty(trustedFcTag) ? null : trustedFcTag,
                                LastFcSeenAt = trustedFcTag != null ? ts : 0,
                                FirstSeenAt = ts,
                                LastSeenAt = ts,
                            };
                            aggregatedPlayers[contentId] = agg;
                        }
                        else
                        {
                            if (accountId.HasValue && (ts >= agg.LastAccountSeenAt || !agg.AccountId.HasValue))
                            {
                                agg.AccountId = accountId;
                                agg.LastAccountSeenAt = ts;
                            }

                            if (trustedFcTag != null && (ts >= agg.LastFcSeenAt || agg.LastFcSeenAt == 0))
                            {
                                agg.FreeCompanyTag = string.IsNullOrEmpty(trustedFcTag) ? null : trustedFcTag;
                                agg.LastFcSeenAt = ts;
                            }

                            if (ts > 0 && (agg.FirstSeenAt == 0 || ts < agg.FirstSeenAt))
                                agg.FirstSeenAt = ts;

                            if (ts >= agg.LastSeenAt)
                            {
                                agg.Name = name;
                                if (homeWorldId.HasValue)
                                    agg.HomeWorldId = homeWorldId;
                                agg.LastSeenAt = ts;
                            }
                            else if (!agg.HomeWorldId.HasValue && homeWorldId.HasValue)
                            {
                                agg.HomeWorldId = homeWorldId;
                            }
                        }

                        // Record FC observation only when FC tag is non-empty or observed on an open home-world map
                        if (ts > 0 && trustedFcTag != null)
                        {
                            if (!rawFcs.TryGetValue(contentId, out var fcList))
                            {
                                fcList = new List<(string, long)>();
                                rawFcs[contentId] = fcList;
                            }
                            fcList.Add((trustedFcTag, ts));
                        }

                        // Aggregate name history (earliest timestamp)
                        var nameKey = (contentId, name);
                        if (!aggregatedNames.TryGetValue(nameKey, out long existingNameTs) || (ts > 0 && (existingNameTs == 0 || ts < existingNameTs)))
                        {
                            aggregatedNames[nameKey] = ts;
                        }

                        // Aggregate homeworld history (earliest timestamp)
                        if (homeWorldId.HasValue)
                        {
                            var worldKey = (contentId, homeWorldId.Value);
                            if (!aggregatedWorlds.TryGetValue(worldKey, out long existingWorldTs) || (ts > 0 && (existingWorldTs == 0 || ts < existingWorldTs)))
                            {
                                aggregatedWorlds[worldKey] = ts;
                            }
                        }

                        // Aggregate territory observations
                        if (territoryId.HasValue && ts > 0)
                        {
                            if (!rawTerritories.TryGetValue(contentId, out var list))
                            {
                                list = new List<TerritoryObservation>();
                                rawTerritories[contentId] = list;
                            }
                            list.Add(new TerritoryObservation
                            {
                                TerritoryId = territoryId.Value,
                                WorldId = currentWorldId,
                                PlayerPos = posStr,
                                JobId = jobId,
                                JobLevel = jobLevel,
                                Timestamp = ts,
                            });
                        }

                        // Aggregate customization
                        string? custBase64 = TryGetString(root, "customizeBase64");
                        if (!string.IsNullOrWhiteSpace(custBase64) && TryParseCustomizationBase64(custBase64, out var cust))
                        {
                            string custKey = BuildCustomizationKey(contentId, cust);
                            if (!aggregatedCustomizations.TryGetValue(custKey, out var existingCust) || (ts > 0 && (existingCust.CreatedAt == 0 || ts < existingCust.CreatedAt)))
                            {
                                aggregatedCustomizations[custKey] = (contentId, cust, ts);
                            }
                        }
                    }
                    catch (JsonException)
                    {
                        // Skip malformed/partial lines (e.g. if file is actively being written)
                    }
                }

                result.FilesProcessed++;
            }

            onProgress?.Invoke($"Merging {aggregatedPlayers.Count:N0} unique players into local SQLite...");

            await PersistenceContext._dbWriteLock.WaitAsync().ConfigureAwait(false);
            try
            {
                using var scope = PersistenceContext._serviceProvider.CreateScope();
                using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();
                dbContext.ChangeTracker.AutoDetectChangesEnabled = false;

                using var tx = await dbContext.Database.BeginTransactionAsync().ConfigureAwait(false);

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

                var existingAccountList = await dbContext.PlayerAccountHistories
                    .ToListAsync()
                    .ConfigureAwait(false);
                var existingAccounts = new Dictionary<(ulong ContentId, ulong AccountId), PlayerAccountHistory>(existingAccountList.Count);
                foreach (var h in existingAccountList)
                {
                    existingAccounts.TryAdd((h.PlayerLocalContentId, h.AccountId), h);
                }

                var existingFcs = (await dbContext.PlayerFcHistories
                    .AsNoTracking()
                    .Select(h => new { h.PlayerLocalContentId, h.FcTag, h.FirstSeenAt })
                    .ToListAsync()
                    .ConfigureAwait(false))
                    .Select(x => (x.PlayerLocalContentId, x.FcTag, x.FirstSeenAt))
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

                // 1. Players
                foreach (var agg in aggregatedPlayers.Values)
                {
                    if (!existingPlayers.TryGetValue(agg.ContentId, out var dbPlayer))
                    {
                        dbPlayer = new Player
                        {
                            LocalContentId = agg.ContentId,
                            Name = agg.Name,
                            AccountId = agg.AccountId,
                            HomeWorldId = agg.HomeWorldId,
                            FreeCompanyTag = agg.FreeCompanyTag,
                            FirstSeenAt = agg.FirstSeenAt,
                            LastSeenAt = agg.LastSeenAt,
                        };
                        dbContext.Players.Add(dbPlayer);
                        existingPlayers[agg.ContentId] = dbPlayer;
                        result.PlayersAdded++;
                    }
                    else
                    {
                        bool changed = false;

                        if (agg.AccountId.HasValue
                            && (!dbPlayer.AccountId.HasValue
                                || dbPlayer.AccountId.Value == 0
                                || (agg.LastAccountSeenAt >= dbPlayer.LastSeenAt && dbPlayer.AccountId != agg.AccountId)))
                        {
                            dbPlayer.AccountId = agg.AccountId;
                            changed = true;
                        }

                        if (agg.LastSeenAt > dbPlayer.LastSeenAt)
                        {
                            if (!string.IsNullOrWhiteSpace(agg.Name) && dbPlayer.Name != agg.Name)
                            {
                                dbPlayer.Name = agg.Name;
                                changed = true;
                            }
                            if (agg.HomeWorldId.HasValue && dbPlayer.HomeWorldId != agg.HomeWorldId)
                            {
                                dbPlayer.HomeWorldId = agg.HomeWorldId;
                                changed = true;
                            }
                            if (agg.LastFcSeenAt > 0 && !string.Equals(dbPlayer.FreeCompanyTag, agg.FreeCompanyTag, StringComparison.Ordinal))
                            {
                                dbPlayer.FreeCompanyTag = agg.FreeCompanyTag;
                                changed = true;
                            }
                            dbPlayer.LastSeenAt = agg.LastSeenAt;
                            changed = true;
                        }
                        else
                        {
                            if (!dbPlayer.HomeWorldId.HasValue && agg.HomeWorldId.HasValue)
                            {
                                dbPlayer.HomeWorldId = agg.HomeWorldId;
                                changed = true;
                            }
                            if (string.IsNullOrEmpty(dbPlayer.FreeCompanyTag) && !string.IsNullOrEmpty(agg.FreeCompanyTag))
                            {
                                dbPlayer.FreeCompanyTag = agg.FreeCompanyTag;
                                changed = true;
                            }
                        }

                        if (agg.FirstSeenAt > 0 && (dbPlayer.FirstSeenAt == 0 || agg.FirstSeenAt < dbPlayer.FirstSeenAt))
                        {
                            dbPlayer.FirstSeenAt = agg.FirstSeenAt;
                            changed = true;
                        }

                        if (changed)
                        {
                            dbContext.Players.Update(dbPlayer);
                            result.PlayersUpdated++;
                        }
                    }
                }

                // 2. Name histories
                foreach (var ((contentId, name), ts) in aggregatedNames)
                {
                    if (existingNames.Add((contentId, name)))
                    {
                        dbContext.PlayerNameHistories.Add(new PlayerNameHistory
                        {
                            PlayerLocalContentId = contentId,
                            Name = name,
                            CreatedAt = ts,
                        });
                        result.NameHistoriesAdded++;
                    }
                }

                // 3. World histories
                foreach (var ((contentId, worldId), ts) in aggregatedWorlds)
                {
                    if (existingWorlds.Add((contentId, worldId)))
                    {
                        dbContext.PlayerWorldHistories.Add(new PlayerWorldHistory
                        {
                            PlayerLocalContentId = contentId,
                            WorldId = worldId,
                            CreatedAt = ts,
                        });
                        result.WorldHistoriesAdded++;
                    }
                }

                // 3b. AccountId histories
                foreach (var ((contentId, accId), (firstSeen, lastSeen)) in aggregatedAccounts)
                {
                    if (!existingAccounts.TryGetValue((contentId, accId), out var existingAcc))
                    {
                        var entity = new PlayerAccountHistory
                        {
                            PlayerLocalContentId = contentId,
                            AccountId = accId,
                            FirstSeenAt = firstSeen,
                            LastSeenAt = lastSeen,
                        };
                        dbContext.PlayerAccountHistories.Add(entity);
                        existingAccounts[(contentId, accId)] = entity;
                        result.AccountHistoriesAdded++;
                    }
                    else
                    {
                        bool accChanged = false;
                        if (firstSeen > 0 && (existingAcc.FirstSeenAt == 0 || firstSeen < existingAcc.FirstSeenAt))
                        {
                            existingAcc.FirstSeenAt = firstSeen;
                            accChanged = true;
                        }
                        if (lastSeen > existingAcc.LastSeenAt)
                        {
                            existingAcc.LastSeenAt = lastSeen;
                            accChanged = true;
                        }
                        if (accChanged)
                        {
                            dbContext.PlayerAccountHistories.Update(existingAcc);
                        }
                    }

                    // Ensure existing player row has AccountId populated if it was missing/0
                    if (existingPlayers.TryGetValue(contentId, out var playerForAcc)
                        && (!playerForAcc.AccountId.HasValue || playerForAcc.AccountId.Value == 0))
                    {
                        playerForAcc.AccountId = accId;
                        dbContext.Players.Update(playerForAcc);
                        result.PlayersUpdated++;
                    }
                }

                // 3c. FC histories (chronological runs of FC tags per player)
                foreach (var (contentId, fcObsList) in rawFcs)
                {
                    fcObsList.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));

                    PlayerFcHistory? currentFcRun = null;
                    foreach (var (fcTag, ts) in fcObsList)
                    {
                        if (currentFcRun == null)
                        {
                            if (string.IsNullOrEmpty(fcTag))
                                continue;

                            currentFcRun = new PlayerFcHistory
                            {
                                PlayerLocalContentId = contentId,
                                FcTag = fcTag,
                                FirstSeenAt = ts,
                                LastSeenAt = ts,
                            };
                        }
                        else if (string.Equals(currentFcRun.FcTag, fcTag, StringComparison.Ordinal))
                        {
                            if (ts > currentFcRun.LastSeenAt)
                                currentFcRun.LastSeenAt = ts;
                        }
                        else
                        {
                            if (existingFcs.Add((contentId, currentFcRun.FcTag, currentFcRun.FirstSeenAt)))
                            {
                                dbContext.PlayerFcHistories.Add(currentFcRun);
                                result.FcHistoriesAdded++;
                            }

                            currentFcRun = new PlayerFcHistory
                            {
                                PlayerLocalContentId = contentId,
                                FcTag = fcTag,
                                FirstSeenAt = ts,
                                LastSeenAt = ts,
                            };
                        }
                    }

                    if (currentFcRun != null && existingFcs.Add((contentId, currentFcRun.FcTag, currentFcRun.FirstSeenAt)))
                    {
                        dbContext.PlayerFcHistories.Add(currentFcRun);
                        result.FcHistoriesAdded++;
                    }
                }

                // 4. Collapse territory observations into sessions per player
                foreach (var (contentId, observations) in rawTerritories)
                {
                    observations.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));

                    PlayerTerritoryHistory? currentSession = null;
                    foreach (var obs in observations)
                    {
                        if (currentSession != null
                            && currentSession.TerritoryId == obs.TerritoryId
                            && currentSession.WorldId == obs.WorldId
                            && (obs.Timestamp - currentSession.LastSeenAt) <= TerritorySessionGapSeconds)
                        {
                            currentSession.LastSeenAt = obs.Timestamp;
                            if (!string.IsNullOrEmpty(obs.PlayerPos))
                                currentSession.PlayerPos = obs.PlayerPos;
                            if (obs.JobId is > 0)
                                currentSession.JobId = obs.JobId;
                            if (obs.JobLevel is > 0)
                                currentSession.JobLevel = obs.JobLevel;
                        }
                        else
                        {
                            if (currentSession != null)
                            {
                                var sessKey = (contentId, currentSession.TerritoryId, currentSession.FirstSeenAt);
                                if (!existingTerritories.TryGetValue(sessKey, out var existing))
                                {
                                    dbContext.PlayerTerritoryHistories.Add(currentSession);
                                    existingTerritories[sessKey] = (0, currentSession.JobId, currentSession.JobLevel);
                                    result.TerritoryHistoriesAdded++;
                                }
                                else if (existing.Id > 0)
                                {
                                    byte? mergedJobId = existing.JobId is > 0 ? existing.JobId : currentSession.JobId;
                                    byte? mergedJobLevel = existing.JobLevel is > 0 ? existing.JobLevel : currentSession.JobLevel;
                                    if (mergedJobId != existing.JobId || mergedJobLevel != existing.JobLevel)
                                    {
                                        existingTerritories[sessKey] = (existing.Id, mergedJobId, mergedJobLevel);
                                        territoriesToBackfillJob[existing.Id] = (mergedJobId, mergedJobLevel);
                                    }
                                }
                            }

                            currentSession = new PlayerTerritoryHistory
                            {
                                PlayerLocalContentId = contentId,
                                TerritoryId = obs.TerritoryId,
                                WorldId = obs.WorldId,
                                PlayerPos = obs.PlayerPos,
                                JobId = obs.JobId,
                                JobLevel = obs.JobLevel,
                                FirstSeenAt = obs.Timestamp,
                                LastSeenAt = obs.Timestamp,
                            };
                        }
                    }

                    if (currentSession != null)
                    {
                        var sessKey = (contentId, currentSession.TerritoryId, currentSession.FirstSeenAt);
                        if (!existingTerritories.TryGetValue(sessKey, out var existing))
                        {
                            dbContext.PlayerTerritoryHistories.Add(currentSession);
                            existingTerritories[sessKey] = (0, currentSession.JobId, currentSession.JobLevel);
                            result.TerritoryHistoriesAdded++;
                        }
                        else if (existing.Id > 0)
                        {
                            byte? mergedJobId = existing.JobId is > 0 ? existing.JobId : currentSession.JobId;
                            byte? mergedJobLevel = existing.JobLevel is > 0 ? existing.JobLevel : currentSession.JobLevel;
                            if (mergedJobId != existing.JobId || mergedJobLevel != existing.JobLevel)
                            {
                                existingTerritories[sessKey] = (existing.Id, mergedJobId, mergedJobLevel);
                                territoriesToBackfillJob[existing.Id] = (mergedJobId, mergedJobLevel);
                            }
                        }
                    }
                }

                // Backfill JobId / JobLevel on previously imported territory sessions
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
                            var (jId, jLvl) = territoriesToBackfillJob[row.Id];
                            row.JobId = jId;
                            row.JobLevel = jLvl;
                            dbContext.PlayerTerritoryHistories.Update(row);
                            result.TerritoryJobsUpdated++;
                        }
                    }
                }

                // 5. Customization histories
                foreach (var (custKey, (contentId, cust, createdAt)) in aggregatedCustomizations)
                {
                    if (existingCustomizations.Add(custKey))
                    {
                        dbContext.PlayerCustomizationHistories.Add(new PlayerCustomizationHistory
                        {
                            PlayerLocalContentId = contentId,
                            BodyType = cust.BodyType,
                            GenderRace = cust.GenderRace,
                            Height = cust.Height,
                            Face = cust.Face,
                            SkinColor = cust.SkinColor,
                            Nose = cust.Nose,
                            Jaw = cust.Jaw,
                            MuscleMass = cust.MuscleMass,
                            BustSize = cust.BustSize,
                            TailShape = cust.TailShape,
                            Mouth = cust.Mouth,
                            EyeShape = cust.EyeShape,
                            SmallIris = cust.SmallIris,
                            CreatedAt = createdAt,
                        });
                        result.CustomizationHistoriesAdded++;
                    }
                }

                onProgress?.Invoke("Writing imported Echo records to SQLite...");
                await dbContext.SaveChangesAsync().ConfigureAwait(false);
                await tx.CommitAsync().ConfigureAwait(false);
            }
            finally
            {
                PersistenceContext._dbWriteLock.Release();
            }

            onProgress?.Invoke("Reloading local caches...");
            PersistenceContext.ReloadCache();

            var (altClusterCount, altCharCount) = CountConfirmedAltClusters(aggregatedAccounts.Keys);
            result.ConfirmedAltClusters = altClusterCount;
            result.ConfirmedAltCharacters = altCharCount;

            string locSummary = result.TerritoryJobsUpdated > 0
                ? $"{result.TerritoryHistoriesAdded:N0} location sessions ({result.TerritoryJobsUpdated:N0} jobs updated)"
                : $"{result.TerritoryHistoriesAdded:N0} location sessions";

            string altSummary = result.ConfirmedAltClusters > 0
                ? $", {result.ConfirmedAltClusters:N0} confirmed alt clusters ({result.ConfirmedAltCharacters:N0} characters)"
                : string.Empty;

            return new ImportResult
            {
                Success = true,
                FilesProcessed = result.FilesProcessed,
                LinesProcessed = result.LinesProcessed,
                PlayersAdded = result.PlayersAdded,
                PlayersUpdated = result.PlayersUpdated,
                NameHistoriesAdded = result.NameHistoriesAdded,
                WorldHistoriesAdded = result.WorldHistoriesAdded,
                AccountHistoriesAdded = result.AccountHistoriesAdded,
                ConfirmedAltClusters = result.ConfirmedAltClusters,
                ConfirmedAltCharacters = result.ConfirmedAltCharacters,
                FcHistoriesAdded = result.FcHistoriesAdded,
                TerritoryHistoriesAdded = result.TerritoryHistoriesAdded,
                TerritoryJobsUpdated = result.TerritoryJobsUpdated,
                CustomizationHistoriesAdded = result.CustomizationHistoriesAdded,
                Message = $"Echo import complete ({result.FilesProcessed:N0} files, {result.LinesProcessed:N0} sightings): " +
                          $"{result.PlayersAdded:N0} new players ({result.PlayersUpdated:N0} updated), " +
                          $"{result.AccountHistoriesAdded:N0} account IDs{altSummary}, {result.FcHistoriesAdded:N0} FC records, " +
                          $"{result.NameHistoriesAdded:N0} names, {result.WorldHistoriesAdded:N0} worlds, " +
                          $"{locSummary}, {result.CustomizationHistoriesAdded:N0} customizations."
            };
        }
        catch (Exception ex)
        {
            PersistenceContext._logger.LogError(ex, "Failed to import data from Echo (EchoVault)");
            return new ImportResult
            {
                Success = false,
                Message = $"Echo import failed: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Scans local EchoVault (.jsonl) files if present and auto-links confirmed alts
    /// (via shared AccountId / PlayerAccountHistories) into local SQLite without duplicating existing links.
    /// </summary>
    public static async Task SyncConfirmedAltsIfAvailableAsync()
    {
        try
        {
            string echoPath = GetDefaultEchoPath();
            if (!HasImportableFiles(echoPath))
                return;

            var jsonlFiles = Directory.EnumerateFiles(echoPath, "*.jsonl", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (jsonlFiles.Count == 0)
                return;

            var accToCids = new Dictionary<ulong, HashSet<ulong>>();
            var cidToAccs = new Dictionary<ulong, HashSet<ulong>>();
            var accountRanges = new Dictionary<(ulong ContentId, ulong AccountId), (long FirstSeenAt, long LastSeenAt)>();
            var playersByCid = new Dictionary<ulong, AggregatedPlayer>();

            foreach (string file in jsonlFiles)
            {
                try
                {
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);

                    string? line;
                    while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line))
                            continue;

                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            var root = doc.RootElement;
                            if (root.ValueKind != JsonValueKind.Object)
                                continue;

                            if (!TryGetUInt64(root, "contentId", out ulong contentId) || contentId == 0)
                                continue;

                            if (!TryGetUInt64(root, "accountId", out ulong accountId) || accountId == 0)
                                continue;

                            long ts = ParseTimestampUnixSeconds(root);
                            string name = TryGetString(root, "name") ?? string.Empty;
                            ushort? homeWorldId = TryGetUInt16(root, "homeWorldId", out ushort hw) && hw is > 0 and < 65535 ? hw : null;
                            string fcTag = (TryGetString(root, "fcTag") ?? string.Empty).Trim();

                            if (!accToCids.TryGetValue(accountId, out var cids))
                            {
                                cids = new HashSet<ulong>();
                                accToCids[accountId] = cids;
                            }
                            cids.Add(contentId);

                            if (!cidToAccs.TryGetValue(contentId, out var accs))
                            {
                                accs = new HashSet<ulong>();
                                cidToAccs[contentId] = accs;
                            }
                            accs.Add(accountId);

                            var accKey = (contentId, accountId);
                            if (!accountRanges.TryGetValue(accKey, out var range))
                            {
                                accountRanges[accKey] = (ts, ts);
                            }
                            else
                            {
                                long first = ts > 0 && (range.FirstSeenAt == 0 || ts < range.FirstSeenAt) ? ts : range.FirstSeenAt;
                                long last = ts > range.LastSeenAt ? ts : range.LastSeenAt;
                                accountRanges[accKey] = (first, last);
                            }

                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                if (!playersByCid.TryGetValue(contentId, out var agg))
                                {
                                    playersByCid[contentId] = new AggregatedPlayer
                                    {
                                        ContentId = contentId,
                                        Name = name,
                                        AccountId = accountId,
                                        LastAccountSeenAt = ts,
                                        HomeWorldId = homeWorldId,
                                        FreeCompanyTag = string.IsNullOrEmpty(fcTag) ? null : fcTag,
                                        FirstSeenAt = ts,
                                        LastSeenAt = ts,
                                    };
                                }
                                else
                                {
                                    if (ts >= agg.LastAccountSeenAt || !agg.AccountId.HasValue)
                                    {
                                        agg.AccountId = accountId;
                                        agg.LastAccountSeenAt = ts;
                                    }
                                    if (ts > 0 && (agg.FirstSeenAt == 0 || ts < agg.FirstSeenAt))
                                        agg.FirstSeenAt = ts;
                                    if (ts >= agg.LastSeenAt)
                                    {
                                        agg.Name = name;
                                        if (homeWorldId.HasValue)
                                            agg.HomeWorldId = homeWorldId;
                                        if (!string.IsNullOrEmpty(fcTag))
                                            agg.FreeCompanyTag = fcTag;
                                        agg.LastSeenAt = ts;
                                    }
                                    else
                                    {
                                        if (!agg.HomeWorldId.HasValue && homeWorldId.HasValue)
                                            agg.HomeWorldId = homeWorldId;
                                        if (string.IsNullOrEmpty(agg.FreeCompanyTag) && !string.IsNullOrEmpty(fcTag))
                                            agg.FreeCompanyTag = fcTag;
                                    }
                                }
                            }
                        }
                        catch (JsonException)
                        {
                        }
                    }
                }
                catch (IOException)
                {
                }
            }

            if (accountRanges.Count == 0)
                return;

            // Identify all contentIds belonging to confirmed alt clusters (union of Echo + local DB accounts)
            // plus any local player whose AccountId can be populated from Echo.
            var relevantCids = new HashSet<ulong>();
            foreach (var (accId, echoCids) in accToCids)
            {
                bool hasMultiple = echoCids.Count >= 2;
                if (!hasMultiple && PersistenceContext._accountIdToContentIds.TryGetValue(accId, out var localCids) && !localCids.IsEmpty)
                {
                    foreach (ulong cid in echoCids)
                    {
                        if (!localCids.ContainsKey(cid))
                        {
                            hasMultiple = true;
                            break;
                        }
                    }
                }

                if (hasMultiple)
                {
                    foreach (ulong cid in echoCids)
                        relevantCids.Add(cid);
                }
            }

            foreach (ulong cid in cidToAccs.Keys)
            {
                if (PersistenceContext._playerCache.ContainsKey(cid))
                    relevantCids.Add(cid);
            }

            if (relevantCids.Count == 0)
                return;

            // Fast check against in-memory cache: skip DB write if every relevant link & player is already populated
            bool needsWrite = false;
            foreach (ulong cid in relevantCids)
            {
                bool inLocalCache = PersistenceContext._playerCache.TryGetValue(cid, out var cached);
                if (!inLocalCache)
                {
                    if (playersByCid.ContainsKey(cid))
                    {
                        needsWrite = true;
                        break;
                    }
                }
                else if (!(cached!.AccountId is > 0))
                {
                    needsWrite = true;
                    break;
                }

                if (cidToAccs.TryGetValue(cid, out var accs))
                {
                    PersistenceContext._contentIdToAccountIds.TryGetValue(cid, out var localAccs);
                    foreach (ulong accId in accs)
                    {
                        if (localAccs == null || !localAccs.ContainsKey(accId))
                        {
                            needsWrite = true;
                            break;
                        }
                    }
                    if (needsWrite)
                        break;
                }
            }

            if (!needsWrite)
                return;

            int playersAdded = 0;
            int accountsAdded = 0;

            await PersistenceContext._dbWriteLock.WaitAsync().ConfigureAwait(false);
            try
            {
                using var scope = PersistenceContext._serviceProvider.CreateScope();
                using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();
                dbContext.ChangeTracker.AutoDetectChangesEnabled = false;

                using var tx = await dbContext.Database.BeginTransactionAsync().ConfigureAwait(false);

                var relevantCidList = relevantCids.ToList();
                var existingPlayers = new Dictionary<ulong, Player>();
                const int batchSize = 500;
                for (int i = 0; i < relevantCidList.Count; i += batchSize)
                {
                    var chunk = relevantCidList.GetRange(i, Math.Min(batchSize, relevantCidList.Count - i));
                    var rows = await dbContext.Players
                        .Where(p => chunk.Contains(p.LocalContentId))
                        .ToListAsync()
                        .ConfigureAwait(false);
                    foreach (var p in rows)
                        existingPlayers[p.LocalContentId] = p;
                }

                var existingAccounts = new Dictionary<(ulong ContentId, ulong AccountId), PlayerAccountHistory>();
                for (int i = 0; i < relevantCidList.Count; i += batchSize)
                {
                    var chunk = relevantCidList.GetRange(i, Math.Min(batchSize, relevantCidList.Count - i));
                    var rows = await dbContext.PlayerAccountHistories
                        .Where(h => chunk.Contains(h.PlayerLocalContentId))
                        .ToListAsync()
                        .ConfigureAwait(false);
                    foreach (var h in rows)
                        existingAccounts.TryAdd((h.PlayerLocalContentId, h.AccountId), h);
                }

                bool anyChanged = false;

                foreach (ulong cid in relevantCids)
                {
                    playersByCid.TryGetValue(cid, out var agg);
                    ulong? fallbackAccId = cidToAccs.TryGetValue(cid, out var accs) ? accs.FirstOrDefault() : null;
                    ulong? bestAccId = agg?.AccountId ?? (fallbackAccId is > 0 ? fallbackAccId : null);

                    if (!existingPlayers.TryGetValue(cid, out var dbPlayer))
                    {
                        if (agg == null || string.IsNullOrWhiteSpace(agg.Name))
                            continue;

                        dbPlayer = new Player
                        {
                            LocalContentId = cid,
                            Name = agg.Name,
                            AccountId = bestAccId,
                            HomeWorldId = agg.HomeWorldId,
                            FreeCompanyTag = agg.FreeCompanyTag,
                            FirstSeenAt = agg.FirstSeenAt,
                            LastSeenAt = agg.LastSeenAt,
                        };
                        dbContext.Players.Add(dbPlayer);
                        existingPlayers[cid] = dbPlayer;
                        playersAdded++;
                        anyChanged = true;

                        dbContext.PlayerNameHistories.Add(new PlayerNameHistory
                        {
                            PlayerLocalContentId = cid,
                            Name = agg.Name,
                            CreatedAt = agg.FirstSeenAt,
                        });
                        if (agg.HomeWorldId.HasValue)
                        {
                            dbContext.PlayerWorldHistories.Add(new PlayerWorldHistory
                            {
                                PlayerLocalContentId = cid,
                                WorldId = agg.HomeWorldId.Value,
                                CreatedAt = agg.FirstSeenAt,
                            });
                        }
                    }
                    else if (bestAccId.HasValue && (!dbPlayer.AccountId.HasValue || dbPlayer.AccountId.Value == 0))
                    {
                        dbPlayer.AccountId = bestAccId;
                        dbContext.Players.Update(dbPlayer);
                        anyChanged = true;
                    }

                    if (cidToAccs.TryGetValue(cid, out var cidAccSet))
                    {
                        foreach (ulong accId in cidAccSet)
                        {
                            accountRanges.TryGetValue((cid, accId), out var range);
                            if (!existingAccounts.TryGetValue((cid, accId), out var existingAcc))
                            {
                                var entity = new PlayerAccountHistory
                                {
                                    PlayerLocalContentId = cid,
                                    AccountId = accId,
                                    FirstSeenAt = range.FirstSeenAt,
                                    LastSeenAt = range.LastSeenAt,
                                };
                                dbContext.PlayerAccountHistories.Add(entity);
                                existingAccounts[(cid, accId)] = entity;
                                accountsAdded++;
                                anyChanged = true;
                            }
                            else
                            {
                                bool accChanged = false;
                                if (range.FirstSeenAt > 0 && (existingAcc.FirstSeenAt == 0 || range.FirstSeenAt < existingAcc.FirstSeenAt))
                                {
                                    existingAcc.FirstSeenAt = range.FirstSeenAt;
                                    accChanged = true;
                                }
                                if (range.LastSeenAt > existingAcc.LastSeenAt)
                                {
                                    existingAcc.LastSeenAt = range.LastSeenAt;
                                    accChanged = true;
                                }
                                if (accChanged)
                                {
                                    dbContext.PlayerAccountHistories.Update(existingAcc);
                                    anyChanged = true;
                                }
                            }
                        }
                    }
                }

                if (anyChanged)
                {
                    await dbContext.SaveChangesAsync().ConfigureAwait(false);
                    await tx.CommitAsync().ConfigureAwait(false);
                }
                else
                {
                    await tx.RollbackAsync().ConfigureAwait(false);
                    return;
                }
            }
            finally
            {
                PersistenceContext._dbWriteLock.Release();
            }

            PersistenceContext.ReloadCache();
            GUI.MainWindow.Instance?.InvalidateSearchCache();
            Plugin.Instance?.RefreshOpenDetailsWindows();
            PersistenceContext._logger.LogInformation(
                "Auto-synced confirmed alts from EchoVault: {PlayersAdded} new characters, {AccountsAdded} account links added.",
                playersAdded,
                accountsAdded);
        }
        catch (Exception ex)
        {
            PersistenceContext._logger.LogWarning(ex, "Auto-sync of confirmed alts from EchoVault failed");
        }
    }

    private static (int Clusters, int Characters) CountConfirmedAltClusters(IEnumerable<(ulong ContentId, ulong AccountId)> pairs)
    {
        var cidToAccs = new Dictionary<ulong, List<ulong>>();
        var accToCids = new Dictionary<ulong, List<ulong>>();

        foreach (var (cid, accId) in pairs)
        {
            if (cid == 0 || accId == 0)
                continue;

            if (!cidToAccs.TryGetValue(cid, out var aList))
            {
                aList = new List<ulong>();
                cidToAccs[cid] = aList;
            }
            aList.Add(accId);

            if (!accToCids.TryGetValue(accId, out var cList))
            {
                cList = new List<ulong>();
                accToCids[accId] = cList;
            }
            cList.Add(cid);
        }

        var visitedCids = new HashSet<ulong>();
        var visitedAccs = new HashSet<ulong>();
        int clusters = 0;
        int characters = 0;

        foreach (ulong startCid in cidToAccs.Keys)
        {
            if (!visitedCids.Add(startCid))
                continue;

            int count = 0;
            var queue = new Queue<ulong>();
            queue.Enqueue(startCid);

            while (queue.Count > 0)
            {
                ulong cid = queue.Dequeue();
                count++;

                if (cidToAccs.TryGetValue(cid, out var accs))
                {
                    foreach (ulong accId in accs)
                    {
                        if (!visitedAccs.Add(accId))
                            continue;

                        if (accToCids.TryGetValue(accId, out var peers))
                        {
                            foreach (ulong peer in peers)
                            {
                                if (visitedCids.Add(peer))
                                    queue.Enqueue(peer);
                            }
                        }
                    }
                }
            }

            if (count >= 2)
            {
                clusters++;
                characters += count;
            }
        }

        return (clusters, characters);
    }

    private static long ParseTimestampUnixSeconds(JsonElement root)
    {
        string? seenAt = TryGetString(root, "seenAtUtc");
        if (!string.IsNullOrWhiteSpace(seenAt)
            && DateTimeOffset.TryParse(seenAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
        {
            return dto.ToUnixTimeSeconds();
        }
        return 0;
    }

    private static string? TryGetString(JsonElement root, string prop)
    {
        if (root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString();
        return null;
    }

    private static bool TryGetUInt64(JsonElement root, string prop, out ulong value)
    {
        value = 0;
        if (!root.TryGetProperty(prop, out var el))
            return false;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt64(out value))
            return true;

        if (el.ValueKind == JsonValueKind.String && ulong.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;

        return false;
    }

    private static bool TryGetUInt16(JsonElement root, string prop, out ushort value)
    {
        value = 0;
        if (!root.TryGetProperty(prop, out var el))
            return false;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt16(out value))
            return true;

        if (el.ValueKind == JsonValueKind.String && ushort.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;

        return false;
    }

    private static bool TryGetByte(JsonElement root, string prop, out byte value)
    {
        value = 0;
        if (!root.TryGetProperty(prop, out var el))
            return false;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetByte(out value))
            return true;

        if (el.ValueKind == JsonValueKind.String && byte.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;

        return false;
    }

    private static bool TryGetFloat(JsonElement root, string prop, out float value)
    {
        value = 0;
        if (!root.TryGetProperty(prop, out var el))
            return false;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetSingle(out value))
            return true;

        return false;
    }

    private static unsafe bool TryParseCustomizationBase64(string base64, out PlayerCustomization customization)
    {
        customization = null!;
        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(base64);
        }
        catch
        {
            return false;
        }

        if (blob.Length < sizeof(CustomizeData))
            return false;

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

    private static string BuildCustomizationKey(ulong contentId, PlayerCustomization c)
    {
        return $"{contentId}|{c.BodyType}|{c.GenderRace}|{c.Height}|{c.Face}|{c.SkinColor}|{c.Nose}|{c.Jaw}|{c.MuscleMass}|{c.BustSize}|{c.TailShape}|{c.Mouth}|{c.EyeShape}|{c.SmallIris}";
    }

    private static string BuildCustomizationKey(PlayerCustomizationHistory h)
    {
        return $"{h.PlayerLocalContentId}|{h.BodyType}|{h.GenderRace}|{h.Height}|{h.Face}|{h.SkinColor}|{h.Nose}|{h.Jaw}|{h.MuscleMass}|{h.BustSize}|{h.TailShape}|{h.Mouth}|{h.EyeShape}|{h.SmallIris}";
    }

    private sealed class AggregatedPlayer
    {
        public ulong ContentId { get; init; }
        public string Name { get; set; } = string.Empty;
        public ulong? AccountId { get; set; }
        public long LastAccountSeenAt { get; set; }
        public ushort? HomeWorldId { get; set; }
        public string? FreeCompanyTag { get; set; }
        public long LastFcSeenAt { get; set; }
        public long FirstSeenAt { get; set; }
        public long LastSeenAt { get; set; }
    }

    private sealed class TerritoryObservation
    {
        public ushort TerritoryId { get; init; }
        public ushort? WorldId { get; init; }
        public string? PlayerPos { get; init; }
        public byte? JobId { get; init; }
        public byte? JobLevel { get; init; }
        public long Timestamp { get; init; }
    }
}
