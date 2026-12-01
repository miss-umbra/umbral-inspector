using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UmbraInspector.Database;
using UmbraInspector.Models;

namespace UmbraInspector.Handlers;

internal sealed class PersistenceContext
{
    private const int ObservationThrottleSeconds = 60;
    private const int TerritorySessionGapSeconds = 1800; // 30 minutes

    public static ILogger<PersistenceContext> _logger = null!;
    public static IClientState _clientState = null!;
    public static IPlayerState _playerState = null!;
    public static IObjectTable _objectTable = null!;
    public static IServiceProvider _serviceProvider = null!;

    public static readonly ConcurrentDictionary<uint, ConcurrentDictionary<string, ulong>> _worldRetainerCache = new();
    public static readonly ConcurrentDictionary<ulong, CachedPlayer> _playerCache = new();
    public static readonly ConcurrentDictionary<ulong, ConcurrentDictionary<ulong, byte>> _contentIdToAccountIds = new();
    public static readonly ConcurrentDictionary<ulong, ConcurrentDictionary<ulong, byte>> _accountIdToContentIds = new();
    public static readonly ConcurrentDictionary<ulong, ConcurrentDictionary<ulong, byte>> _manualAltLinks = new();
    public static readonly ConcurrentDictionary<ulong, (CachedPlayer Player, List<Retainer> Retainers)> _playerWithRetainersCache = new();
    public static readonly ConcurrentDictionary<ulong, Retainer> _retainerCache = new();
    public static readonly ConcurrentDictionary<ulong, List<Category>> _playerCategoriesCache = new();
    public static readonly ConcurrentDictionary<ulong, List<Tag>> _playerTagsCache = new();
    public static List<Category> _allCategories = new();
    public static List<Tag> _allTags = new();

    private static readonly ConcurrentDictionary<ulong, PlayerObservationState> _lastObservationCache = new();

    public static bool AnamnesisFound;

    private static PersistenceContext _instance = null!;
    public static PersistenceContext Instance => _instance;

    internal static readonly SemaphoreSlim _dbWriteLock = new(1, 1);

    public PersistenceContext(
        ILogger<PersistenceContext> logger,
        IClientState clientState,
        IPlayerState playerState,
        IObjectTable objectTable,
        IServiceProvider serviceProvider)
    {
        _instance = this;
        _logger = logger;
        _clientState = clientState;
        _playerState = playerState;
        _objectTable = objectTable;
        _serviceProvider = serviceProvider;

        CleanupBogusFreeCompanyRows();
        ReloadCache();
    }

    public static void LinkContentAndAccountInMemory(ulong contentId, ulong accountId)
    {
        if (contentId == 0 || accountId == 0)
            return;

        _contentIdToAccountIds.GetOrAdd(contentId, _ => new())[accountId] = 0;
        _accountIdToContentIds.GetOrAdd(accountId, _ => new())[contentId] = 0;
    }

    public static void LinkManualAltInMemory(ulong contentIdA, ulong contentIdB)
    {
        if (contentIdA == 0 || contentIdB == 0 || contentIdA == contentIdB)
            return;

        _manualAltLinks.GetOrAdd(contentIdA, _ => new())[contentIdB] = 0;
        _manualAltLinks.GetOrAdd(contentIdB, _ => new())[contentIdA] = 0;
    }

    public static bool IsDirectlyManuallyLinked(ulong contentIdA, ulong contentIdB)
    {
        return _manualAltLinks.TryGetValue(contentIdA, out var peers) && peers.ContainsKey(contentIdB);
    }

    public static IReadOnlyCollection<ulong> GetAccountIdsForCharacter(ulong contentId)
    {
        if (_contentIdToAccountIds.TryGetValue(contentId, out var set) && !set.IsEmpty)
            return set.Keys.ToList();

        if (_playerCache.TryGetValue(contentId, out var cached) && cached.AccountId is > 0)
            return [cached.AccountId.Value];

        return Array.Empty<ulong>();
    }

    /// <summary>
    /// Computes the full transitive connected component of characters and Account IDs
    /// reachable from <paramref name="startContentId"/> across any Account ID rotations.
    /// </summary>
    public static (HashSet<ulong> ContentIds, HashSet<ulong> AccountIds) GetLinkedCluster(ulong startContentId)
    {
        var visitedContentIds = new HashSet<ulong> { startContentId };
        var visitedAccountIds = new HashSet<ulong>();
        var queue = new Queue<ulong>();
        queue.Enqueue(startContentId);

        while (queue.Count > 0)
        {
            ulong cid = queue.Dequeue();

            if (_contentIdToAccountIds.TryGetValue(cid, out var accountSet))
            {
                foreach (ulong accId in accountSet.Keys)
                {
                    if (!visitedAccountIds.Add(accId))
                        continue;

                    if (_accountIdToContentIds.TryGetValue(accId, out var linkedCids))
                    {
                        foreach (ulong otherCid in linkedCids.Keys)
                        {
                            if (visitedContentIds.Add(otherCid))
                            {
                                queue.Enqueue(otherCid);
                            }
                        }
                    }
                }
            }

            if (_manualAltLinks.TryGetValue(cid, out var manualPeers))
            {
                foreach (ulong otherCid in manualPeers.Keys)
                {
                    if (visitedContentIds.Add(otherCid))
                    {
                        queue.Enqueue(otherCid);
                    }
                }
            }
        }

        return (visitedContentIds, visitedAccountIds);
    }

    public static int GetLinkedCharacterCount(ulong contentId)
    {
        bool hasAccount = _contentIdToAccountIds.TryGetValue(contentId, out var accountSet) && !accountSet.IsEmpty;
        bool hasManual = _manualAltLinks.TryGetValue(contentId, out var manualSet) && !manualSet.IsEmpty;
        if (!hasAccount && !hasManual)
            return 0;

        return GetLinkedCluster(contentId).ContentIds.Count;
    }

    public static List<AltClusterSummary> GetAllAltClusters()
    {
        var visited = new HashSet<ulong>();
        var clusters = new List<AltClusterSummary>();

        var candidateIds = new HashSet<ulong>(_contentIdToAccountIds.Keys);
        foreach (ulong cid in _manualAltLinks.Keys)
            candidateIds.Add(cid);

        foreach (ulong startCid in candidateIds)
        {
            if (visited.Contains(startCid))
                continue;

            var (clusterCids, clusterAccIds) = GetLinkedCluster(startCid);
            foreach (ulong cid in clusterCids)
                visited.Add(cid);

            if (clusterCids.Count < 2)
                continue;

            var chars = new List<AltClusterCharacter>(clusterCids.Count);
            bool hasManual = false;
            int totalRetainers = 0;

            foreach (ulong cid in clusterCids)
            {
                if (_manualAltLinks.TryGetValue(cid, out var peers) && !peers.IsEmpty)
                    hasManual = true;

                uint colorId = 0;
                if (_playerCache.TryGetValue(cid, out var cForStyle) && cForStyle.CustomColor != 0)
                    colorId = cForStyle.CustomColor;
                else if (_playerCategoriesCache.TryGetValue(cid, out var catsForStyle))
                    colorId = catsForStyle.FirstOrDefault(c => c.Color != 0)?.Color ?? 0;

                if (_playerWithRetainersCache.TryGetValue(cid, out var entry))
                {
                    totalRetainers += entry.Retainers.Count;
                    chars.Add(new AltClusterCharacter
                    {
                        ContentId = cid,
                        Name = string.IsNullOrWhiteSpace(entry.Player.Name) ? $"({cid})" : entry.Player.Name,
                        HomeWorldId = entry.Player.HomeWorldId,
                        FreeCompanyTag = entry.Player.FreeCompanyTag,
                        PSyncId = entry.Player.PSyncId,
                        ColorId = colorId,
                        LastSeenAt = entry.Player.LastSeenAt,
                    });
                }
                else if (_playerCache.TryGetValue(cid, out var cached))
                {
                    chars.Add(new AltClusterCharacter
                    {
                        ContentId = cid,
                        Name = string.IsNullOrWhiteSpace(cached.Name) ? $"({cid})" : cached.Name,
                        HomeWorldId = cached.HomeWorldId,
                        FreeCompanyTag = cached.FreeCompanyTag,
                        PSyncId = cached.PSyncId,
                        ColorId = colorId,
                        LastSeenAt = cached.LastSeenAt,
                    });
                }
                else
                {
                    chars.Add(new AltClusterCharacter
                    {
                        ContentId = cid,
                        Name = $"({cid})",
                        HomeWorldId = null,
                        FreeCompanyTag = null,
                        PSyncId = null,
                        ColorId = colorId,
                        LastSeenAt = 0,
                    });
                }
            }

            chars.Sort((a, b) =>
            {
                int cmp = b.LastSeenAt.CompareTo(a.LastSeenAt);
                return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            clusters.Add(new AltClusterSummary
            {
                Characters = chars,
                AccountIds = clusterAccIds.OrderBy(x => x).ToList(),
                HasManualLinks = hasManual,
                TotalRetainers = totalRetainers,
                LatestSeenAt = chars.Count > 0 ? chars[0].LastSeenAt : 0,
            });
        }

        clusters.Sort((a, b) =>
        {
            int cmp = b.Characters.Count.CompareTo(a.Characters.Count);
            return cmp != 0 ? cmp : b.LatestSeenAt.CompareTo(a.LatestSeenAt);
        });

        return clusters;
    }

    public static void ReloadCache()
    {
        using IServiceScope scope = _serviceProvider.CreateScope();
        using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

        _worldRetainerCache.Clear();
        _retainerCache.Clear();
        _playerCache.Clear();
        _contentIdToAccountIds.Clear();
        _accountIdToContentIds.Clear();
        _manualAltLinks.Clear();
        _playerWithRetainersCache.Clear();
        _playerCategoriesCache.Clear();
        _playerTagsCache.Clear();

        foreach (var retainer in dbContext.Retainers.AsNoTracking())
        {
            if (retainer.Name != null)
            {
                var world = _worldRetainerCache.GetOrAdd(retainer.WorldId, _ => new());
                world[retainer.Name] = retainer.OwnerLocalContentId;
            }
            _retainerCache[retainer.LocalContentId] = retainer;
        }

        foreach (var player in dbContext.Players.AsNoTracking())
        {
            _playerCache[player.LocalContentId] = new CachedPlayer
            {
                AccountId = player.AccountId,
                Name = player.Name ?? string.Empty,
                HomeWorldId = player.HomeWorldId,
                FreeCompanyTag = player.FreeCompanyTag,
                FreeCompanyId = player.FreeCompanyId,
                Notes = player.Notes,
                CustomColor = player.CustomColor,
                CustomIcon = player.CustomIcon,
                ProximityAlertOverride = player.ProximityAlertOverride,
                PSyncId = player.PSyncId,
                LastSeenAt = player.LastSeenAt,
            };

            if (player.AccountId is > 0)
            {
                LinkContentAndAccountInMemory(player.LocalContentId, player.AccountId.Value);
            }
        }

        foreach (var accHist in dbContext.PlayerAccountHistories.AsNoTracking())
        {
            LinkContentAndAccountInMemory(accHist.PlayerLocalContentId, accHist.AccountId);
        }

        foreach (var manualLink in dbContext.ManualAltLinks.AsNoTracking())
        {
            LinkManualAltInMemory(manualLink.ContentIdA, manualLink.ContentIdB);
        }

        _allCategories = dbContext.Categories.AsNoTracking().OrderBy(c => c.Rank).ThenBy(c => c.Name).ToList();
        var catById = _allCategories.ToDictionary(c => c.Id);
        foreach (var group in dbContext.PlayerCategories.AsNoTracking().ToList().GroupBy(pc => pc.PlayerLocalContentId))
        {
            var cats = group.Where(pc => catById.ContainsKey(pc.CategoryId))
                .Select(pc => catById[pc.CategoryId])
                .DistinctBy(c => c.Id)
                .OrderBy(c => c.Rank)
                .ThenBy(c => c.Name)
                .ToList();
            if (cats.Count > 0)
                _playerCategoriesCache[group.Key] = cats;
        }

        _allTags = dbContext.Tags.AsNoTracking().OrderBy(t => t.Name).ToList();
        var tagById = _allTags.ToDictionary(t => t.Id);
        foreach (var group in dbContext.PlayerTags.AsNoTracking().ToList().GroupBy(pt => pt.PlayerLocalContentId))
        {
            var tags = group.Where(pt => tagById.ContainsKey(pt.TagId))
                .Select(pt => tagById[pt.TagId])
                .DistinctBy(t => t.Id)
                .OrderBy(t => t.Name)
                .ToList();
            if (tags.Count > 0)
                _playerTagsCache[group.Key] = tags;
        }

        UpdateRetainers();
    }

    public static void UpdateRetainers()
    {
        _playerWithRetainersCache.Clear();

        foreach (var player in _playerCache)
        {
            _playerWithRetainersCache[player.Key] = (player.Value, new List<Retainer>());

            if (player.Value.AccountId is > 0)
            {
                LinkContentAndAccountInMemory(player.Key, player.Value.AccountId.Value);
            }
        }

        foreach (var retainer in _retainerCache.Values)
        {
            if (_playerWithRetainersCache.TryGetValue(retainer.OwnerLocalContentId, out var entry))
            {
                if (!entry.Retainers.Any(r => r.LocalContentId == retainer.LocalContentId))
                {
                    entry.Retainers.Add(retainer);
                }
            }
            else
            {
                _playerWithRetainersCache[retainer.OwnerLocalContentId] = (
                    new CachedPlayer { Name = "-", AccountId = null, HomeWorldId = retainer.WorldId, LastSeenAt = retainer.LastSeenAt },
                    new List<Retainer> { retainer }
                );
            }
        }
    }

    public static void ClearCaches()
    {
        _retainerCache.Clear();
        _playerCache.Clear();
        _playerWithRetainersCache.Clear();
        _worldRetainerCache.Clear();
        _contentIdToAccountIds.Clear();
        _accountIdToContentIds.Clear();
        _manualAltLinks.Clear();
        _playerCategoriesCache.Clear();
        _playerTagsCache.Clear();
        _allCategories.Clear();
        _allTags.Clear();
        _lastObservationCache.Clear();
    }

    public static uint? GetCurrentWorld()
    {
        uint currentWorld = _playerState.CurrentWorld.RowId;
        if (currentWorld == 0)
            currentWorld = _objectTable.LocalPlayer?.CurrentWorld.RowId ?? 0;

        return currentWorld == 0 ? null : currentWorld;
    }

    public static string GetCharacterNameOnCurrentWorld(string retainerName)
    {
        uint currentWorld = GetCurrentWorld() ?? 0;
        if (currentWorld == 0)
            return string.Empty;

        var currentWorldCache = _worldRetainerCache.GetOrAdd(currentWorld, _ => new());
        if (!currentWorldCache.TryGetValue(retainerName, out ulong playerContentId))
            return string.Empty;

        return _playerCache.TryGetValue(playerContentId, out CachedPlayer? cachedPlayer)
            ? cachedPlayer.Name
            : string.Empty;
    }

    public async Task HandleMarketBoardPage(List<Retainer> retainers)
    {
        try
        {
            long now = Tools.UnixTime;
            var updates = retainers
                .DistinctBy(o => o.LocalContentId)
                .Where(l => l.LocalContentId != 0 && l.OwnerLocalContentId != 0)
                .ToList();

            if (updates.Count == 0)
                return;

            await _dbWriteLock.WaitAsync().ConfigureAwait(false);
            try
            {
                using var scope = _serviceProvider.CreateScope();
                using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

                var retainerIds = updates.Select(u => u.LocalContentId).ToList();
                var existingRetainers = await dbContext.Retainers
                    .Where(r => retainerIds.Contains(r.LocalContentId))
                    .ToDictionaryAsync(r => r.LocalContentId)
                    .ConfigureAwait(false);

                foreach (var retainer in updates)
                {
                    if (existingRetainers.TryGetValue(retainer.LocalContentId, out var dbRetainer))
                    {
                        bool nameChanged = !string.IsNullOrEmpty(retainer.Name) && dbRetainer.Name != retainer.Name;
                        bool worldChanged = dbRetainer.WorldId != retainer.WorldId;
                        bool ownerChanged = dbRetainer.OwnerLocalContentId != retainer.OwnerLocalContentId;
                        bool staleLastSeen = now - dbRetainer.LastSeenAt >= ObservationThrottleSeconds;

                        if (nameChanged || worldChanged || ownerChanged || staleLastSeen)
                        {
                            if (nameChanged)
                            {
                                dbRetainer.Name = retainer.Name;
                                dbContext.RetainerNameHistories.Add(new RetainerNameHistory
                                {
                                    RetainerLocalContentId = retainer.LocalContentId,
                                    Name = retainer.Name!,
                                    CreatedAt = now,
                                });
                            }

                            if (worldChanged)
                            {
                                dbRetainer.WorldId = retainer.WorldId;
                                dbContext.RetainerWorldHistories.Add(new RetainerWorldHistory
                                {
                                    RetainerLocalContentId = retainer.LocalContentId,
                                    WorldId = retainer.WorldId,
                                    CreatedAt = now,
                                });
                            }

                            dbRetainer.OwnerLocalContentId = retainer.OwnerLocalContentId;
                            if (dbRetainer.FirstSeenAt == 0)
                                dbRetainer.FirstSeenAt = now;
                            dbRetainer.LastSeenAt = now;
                            dbContext.Retainers.Update(dbRetainer);
                        }
                    }
                    else
                    {
                        retainer.FirstSeenAt = now;
                        retainer.LastSeenAt = now;
                        dbContext.Retainers.Add(retainer);

                        if (!string.IsNullOrEmpty(retainer.Name))
                        {
                            dbContext.RetainerNameHistories.Add(new RetainerNameHistory
                            {
                                RetainerLocalContentId = retainer.LocalContentId,
                                Name = retainer.Name,
                                CreatedAt = now,
                            });
                        }

                        if (retainer.WorldId != 0)
                        {
                            dbContext.RetainerWorldHistories.Add(new RetainerWorldHistory
                            {
                                RetainerLocalContentId = retainer.LocalContentId,
                                WorldId = retainer.WorldId,
                                CreatedAt = now,
                            });
                        }
                    }

                    if (!string.IsNullOrEmpty(retainer.Name))
                    {
                        var world = _worldRetainerCache.GetOrAdd(retainer.WorldId, _ => new());
                        world[retainer.Name] = retainer.OwnerLocalContentId;
                        _retainerCache[retainer.LocalContentId] = new Retainer
                        {
                            LocalContentId = retainer.LocalContentId,
                            Name = retainer.Name,
                            WorldId = retainer.WorldId,
                            OwnerLocalContentId = retainer.OwnerLocalContentId,
                            FirstSeenAt = existingRetainers.TryGetValue(retainer.LocalContentId, out var existing) && existing.FirstSeenAt > 0
                                ? existing.FirstSeenAt
                                : now,
                            LastSeenAt = now,
                        };
                    }
                }

                int changeCount = await dbContext.SaveChangesAsync().ConfigureAwait(false);
                if (changeCount > 0)
                    _logger.LogDebug("Saved {Count} retainer changes to local SQLite", changeCount);
            }
            finally
            {
                _dbWriteLock.Release();
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not persist retainer info from market board page");
        }
    }

    public async Task HandleContentIdMappingAsync(IReadOnlyList<PlayerMapping> mappings)
    {
        if (mappings.Count == 0)
            return;

        long now = Tools.UnixTime;
        var filtered = new List<PlayerMapping>();

        foreach (var mapping in mappings.DistinctBy(x => x.ContentId))
        {
            if (mapping.ContentId == 0 || string.IsNullOrEmpty(mapping.PlayerName))
                continue;

            bool needsPersist = false;
            if (!_playerCache.TryGetValue(mapping.ContentId, out var cachedPlayer))
            {
                needsPersist = true;
            }
            else
            {
                if (mapping.PlayerName != cachedPlayer.Name)
                    needsPersist = true;
                if (mapping.AccountId is > 0 && (mapping.AccountId != cachedPlayer.AccountId
                    || !_contentIdToAccountIds.TryGetValue(mapping.ContentId, out var accs)
                    || !accs.ContainsKey(mapping.AccountId.Value)))
                    needsPersist = true;
                if (mapping.HomeWorldId.HasValue && mapping.HomeWorldId != 0 && mapping.HomeWorldId != cachedPlayer.HomeWorldId)
                    needsPersist = true;
                if (mapping.FcTag != null && !string.Equals(mapping.FcTag, cachedPlayer.FreeCompanyTag ?? string.Empty, StringComparison.Ordinal))
                    needsPersist = true;
            }

            if (!needsPersist)
            {
                if (_lastObservationCache.TryGetValue(mapping.ContentId, out var lastObs))
                {
                    bool territoryChanged = mapping.TerritoryId.HasValue && mapping.TerritoryId != 0 && mapping.TerritoryId != lastObs.TerritoryId;
                    bool worldChanged = mapping.CurrentWorldId.HasValue && mapping.CurrentWorldId != 0 && mapping.CurrentWorldId != lastObs.CurrentWorldId;
                    bool customizationChanged = mapping.Customization != null && !CustomizationsEqual(mapping.Customization, lastObs.Customization);
                    bool throttleElapsed = (now - lastObs.LastPersistedAt) >= ObservationThrottleSeconds;

                    if (territoryChanged || worldChanged || customizationChanged || throttleElapsed)
                        needsPersist = true;
                }
                else
                {
                    needsPersist = true;
                }
            }

            if (needsPersist)
                filtered.Add(mapping);
        }

        if (filtered.Count == 0)
            return;

        await _dbWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var contentIds = filtered.Select(m => m.ContentId).ToList();
            var existingPlayers = await dbContext.Players
                .Where(p => contentIds.Contains(p.LocalContentId))
                .ToDictionaryAsync(p => p.LocalContentId)
                .ConfigureAwait(false);

            foreach (var update in filtered)
            {
                long ts = update.Timestamp > 0 ? update.Timestamp : now;
                ulong? validAccountId = update.AccountId is > 0 ? update.AccountId : null;
                ushort? validHomeWorld = update.HomeWorldId is > 0 and < 65535 ? update.HomeWorldId : null;
                ushort? validCurrentWorld = update.CurrentWorldId is > 0 and < 65535 ? update.CurrentWorldId : null;
                ushort? validTerritory = update.TerritoryId is > 0 ? update.TerritoryId : null;

                if (!existingPlayers.TryGetValue(update.ContentId, out var dbPlayer))
                {
                    dbPlayer = new Player
                    {
                        LocalContentId = update.ContentId,
                        Name = update.PlayerName,
                        AccountId = validAccountId,
                        HomeWorldId = validHomeWorld,
                        FreeCompanyTag = string.IsNullOrEmpty(update.FcTag) ? null : update.FcTag,
                        FirstSeenAt = ts,
                        LastSeenAt = ts,
                    };
                    dbContext.Players.Add(dbPlayer);

                    dbContext.PlayerNameHistories.Add(new PlayerNameHistory
                    {
                        PlayerLocalContentId = update.ContentId,
                        Name = update.PlayerName,
                        CreatedAt = ts,
                    });

                    if (validHomeWorld.HasValue)
                    {
                        dbContext.PlayerWorldHistories.Add(new PlayerWorldHistory
                        {
                            PlayerLocalContentId = update.ContentId,
                            WorldId = validHomeWorld.Value,
                            CreatedAt = ts,
                        });
                    }
                }
                else
                {
                    bool nameChanged = !string.Equals(dbPlayer.Name, update.PlayerName, StringComparison.Ordinal);
                    if (nameChanged)
                    {
                        _logger.LogInformation("Player name updated: {OldName} -> {NewName} [{ContentId}]", dbPlayer.Name, update.PlayerName, update.ContentId);
                        dbPlayer.Name = update.PlayerName;
                        dbContext.PlayerNameHistories.Add(new PlayerNameHistory
                        {
                            PlayerLocalContentId = update.ContentId,
                            Name = update.PlayerName,
                            CreatedAt = ts,
                        });
                    }
                    else
                    {
                        bool hasNameHistory = await dbContext.PlayerNameHistories
                            .AnyAsync(h => h.PlayerLocalContentId == update.ContentId)
                            .ConfigureAwait(false);
                        if (!hasNameHistory)
                        {
                            dbContext.PlayerNameHistories.Add(new PlayerNameHistory
                            {
                                PlayerLocalContentId = update.ContentId,
                                Name = update.PlayerName,
                                CreatedAt = dbPlayer.FirstSeenAt > 0 ? dbPlayer.FirstSeenAt : ts,
                            });
                        }
                    }

                    if (validAccountId.HasValue && dbPlayer.AccountId != validAccountId)
                    {
                        if (dbPlayer.AccountId is > 0)
                        {
                            _logger.LogInformation("Player AccountId rotated: {Name} [{ContentId}] {OldAcc} -> {NewAcc}",
                                update.PlayerName, update.ContentId, dbPlayer.AccountId, validAccountId);
                        }
                        dbPlayer.AccountId = validAccountId;
                    }

                    if (validHomeWorld.HasValue)
                    {
                        bool worldChanged = dbPlayer.HomeWorldId != validHomeWorld;
                        if (worldChanged)
                        {
                            dbPlayer.HomeWorldId = validHomeWorld;
                            dbContext.PlayerWorldHistories.Add(new PlayerWorldHistory
                            {
                                PlayerLocalContentId = update.ContentId,
                                WorldId = validHomeWorld.Value,
                                CreatedAt = ts,
                            });
                        }
                        else
                        {
                            bool hasWorldHistory = await dbContext.PlayerWorldHistories
                                .AnyAsync(h => h.PlayerLocalContentId == update.ContentId)
                                .ConfigureAwait(false);
                            if (!hasWorldHistory)
                            {
                                dbContext.PlayerWorldHistories.Add(new PlayerWorldHistory
                                {
                                    PlayerLocalContentId = update.ContentId,
                                    WorldId = validHomeWorld.Value,
                                    CreatedAt = dbPlayer.FirstSeenAt > 0 ? dbPlayer.FirstSeenAt : ts,
                                });
                            }
                        }
                    }

                    if (update.FcTag != null)
                    {
                        string normalizedFc = update.FcTag.Trim();
                        string? dbFc = string.IsNullOrEmpty(normalizedFc) ? null : normalizedFc;
                        if (!string.Equals(dbPlayer.FreeCompanyTag, dbFc, StringComparison.Ordinal))
                        {
                            _logger.LogInformation("Player FC changed: {Name} [{ContentId}] <{OldFc}> -> <{NewFc}>",
                                update.PlayerName, update.ContentId, dbPlayer.FreeCompanyTag ?? string.Empty, normalizedFc);
                            dbPlayer.FreeCompanyTag = dbFc;
                            dbPlayer.FreeCompanyId = null;
                        }
                    }

                    if (dbPlayer.FirstSeenAt == 0)
                        dbPlayer.FirstSeenAt = ts;
                    dbPlayer.LastSeenAt = ts;
                    dbContext.Entry(dbPlayer).State = EntityState.Modified;
                }

                // FC history (tracks joins, changes, and leaving FC)
                if (update.FcTag != null)
                {
                    string normalizedFc = update.FcTag.Trim();
                    var latestFc = await dbContext.PlayerFcHistories
                        .Where(h => h.PlayerLocalContentId == update.ContentId)
                        .OrderByDescending(h => h.LastSeenAt)
                        .ThenByDescending(h => h.Id)
                        .FirstOrDefaultAsync()
                        .ConfigureAwait(false);

                    if (latestFc == null)
                    {
                        // Only create an initial record if they actually have an FC tag
                        if (!string.IsNullOrEmpty(normalizedFc))
                        {
                            dbContext.PlayerFcHistories.Add(new PlayerFcHistory
                            {
                                PlayerLocalContentId = update.ContentId,
                                FcTag = normalizedFc,
                                FirstSeenAt = ts,
                                LastSeenAt = ts,
                            });
                        }
                    }
                    else if (string.Equals(latestFc.FcTag, normalizedFc, StringComparison.Ordinal))
                    {
                        if (ts > latestFc.LastSeenAt)
                            latestFc.LastSeenAt = ts;
                    }
                    else
                    {
                        dbContext.PlayerFcHistories.Add(new PlayerFcHistory
                        {
                            PlayerLocalContentId = update.ContentId,
                            FcTag = normalizedFc,
                            FirstSeenAt = ts,
                            LastSeenAt = ts,
                        });
                    }
                }

                // AccountId history (supports AccountId rotation while preserving all prior links)
                if (validAccountId.HasValue)
                {
                    var existingAccHist = await dbContext.PlayerAccountHistories
                        .FirstOrDefaultAsync(h => h.PlayerLocalContentId == update.ContentId && h.AccountId == validAccountId.Value)
                        .ConfigureAwait(false);

                    if (existingAccHist == null)
                    {
                        dbContext.PlayerAccountHistories.Add(new PlayerAccountHistory
                        {
                            PlayerLocalContentId = update.ContentId,
                            AccountId = validAccountId.Value,
                            FirstSeenAt = ts,
                            LastSeenAt = ts,
                        });
                    }
                    else
                    {
                        if (ts > existingAccHist.LastSeenAt)
                            existingAccHist.LastSeenAt = ts;
                        if (ts > 0 && (existingAccHist.FirstSeenAt == 0 || ts < existingAccHist.FirstSeenAt))
                            existingAccHist.FirstSeenAt = ts;
                    }
                }

                // Territory history
                if (validTerritory.HasValue)
                {
                    var latestTerritory = await dbContext.PlayerTerritoryHistories
                        .Where(t => t.PlayerLocalContentId == update.ContentId)
                        .OrderByDescending(t => t.LastSeenAt)
                        .FirstOrDefaultAsync()
                        .ConfigureAwait(false);

                    if (latestTerritory != null
                        && latestTerritory.TerritoryId == validTerritory.Value
                        && latestTerritory.WorldId == validCurrentWorld
                        && (ts - latestTerritory.LastSeenAt) <= TerritorySessionGapSeconds)
                    {
                        latestTerritory.LastSeenAt = ts;
                        if (!string.IsNullOrEmpty(update.PlayerPos))
                            latestTerritory.PlayerPos = update.PlayerPos;
                        if (update.JobId is > 0)
                            latestTerritory.JobId = update.JobId;
                        if (update.JobLevel is > 0)
                            latestTerritory.JobLevel = update.JobLevel;
                        if (update.InParty)
                            latestTerritory.InParty = true;
                    }
                    else
                    {
                        dbContext.PlayerTerritoryHistories.Add(new PlayerTerritoryHistory
                        {
                            PlayerLocalContentId = update.ContentId,
                            TerritoryId = validTerritory.Value,
                            WorldId = validCurrentWorld,
                            PlayerPos = update.PlayerPos,
                            JobId = update.JobId is > 0 ? update.JobId : null,
                            JobLevel = update.JobLevel is > 0 ? update.JobLevel : null,
                            InParty = update.InParty,
                            FirstSeenAt = ts,
                            LastSeenAt = ts,
                        });
                    }
                }

                // Customization history
                if (update.Customization != null)
                {
                    var latestCustomization = await dbContext.PlayerCustomizationHistories
                        .Where(c => c.PlayerLocalContentId == update.ContentId)
                        .OrderByDescending(c => c.CreatedAt)
                        .FirstOrDefaultAsync()
                        .ConfigureAwait(false);

                    if (latestCustomization == null || !CustomizationsEqual(update.Customization, latestCustomization))
                    {
                        dbContext.PlayerCustomizationHistories.Add(new PlayerCustomizationHistory
                        {
                            PlayerLocalContentId = update.ContentId,
                            BodyType = update.Customization.BodyType,
                            GenderRace = update.Customization.GenderRace,
                            Height = update.Customization.Height,
                            Face = update.Customization.Face,
                            SkinColor = update.Customization.SkinColor,
                            Nose = update.Customization.Nose,
                            Jaw = update.Customization.Jaw,
                            MuscleMass = update.Customization.MuscleMass,
                            BustSize = update.Customization.BustSize,
                            TailShape = update.Customization.TailShape,
                            Mouth = update.Customization.Mouth,
                            EyeShape = update.Customization.EyeShape,
                            SmallIris = update.Customization.SmallIris,
                            CreatedAt = ts,
                        });
                    }
                }
            }

            int changeCount = await dbContext.SaveChangesAsync().ConfigureAwait(false);
            if (changeCount > 0)
            {
                _logger.LogDebug("Saved {Count} local player changes to SQLite", changeCount);
            }

            foreach (var update in filtered)
            {
                long ts = update.Timestamp > 0 ? update.Timestamp : now;
                ulong? validAccountId = update.AccountId is > 0 ? update.AccountId : null;
                ushort? validHomeWorld = update.HomeWorldId is > 0 and < 65535 ? update.HomeWorldId : null;

                string? updatedFc = update.FcTag != null
                    ? (string.IsNullOrWhiteSpace(update.FcTag) ? null : update.FcTag.Trim())
                    : null;

                _playerCache.AddOrUpdate(
                    update.ContentId,
                    _ => new CachedPlayer
                    {
                        AccountId = validAccountId,
                        Name = update.PlayerName,
                        HomeWorldId = validHomeWorld,
                        FreeCompanyTag = updatedFc,
                        Notes = null,
                        LastSeenAt = ts,
                    },
                    (_, existing) => new CachedPlayer
                    {
                        AccountId = validAccountId ?? existing.AccountId,
                        Name = update.PlayerName,
                        HomeWorldId = validHomeWorld ?? existing.HomeWorldId,
                        FreeCompanyTag = update.FcTag != null ? updatedFc : existing.FreeCompanyTag,
                        FreeCompanyId = (update.FcTag != null && !string.Equals(existing.FreeCompanyTag, updatedFc, StringComparison.Ordinal))
                            ? null
                            : existing.FreeCompanyId,
                        Notes = existing.Notes,
                        CustomColor = existing.CustomColor,
                        CustomIcon = existing.CustomIcon,
                        ProximityAlertOverride = existing.ProximityAlertOverride,
                        PSyncId = existing.PSyncId,
                        LastSeenAt = ts,
                    });

                if (validAccountId.HasValue)
                {
                    LinkContentAndAccountInMemory(update.ContentId, validAccountId.Value);
                }

                _lastObservationCache[update.ContentId] = new PlayerObservationState
                {
                    LastPersistedAt = ts,
                    TerritoryId = update.TerritoryId,
                    CurrentWorldId = update.CurrentWorldId,
                    Customization = update.Customization,
                };
            }
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not persist local player mappings to SQLite");
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static LocalPlayerDetails? GetLocalPlayerDetails(ulong contentId)
    {
        using var scope = _serviceProvider.CreateScope();
        using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

        var player = dbContext.Players.AsNoTracking().FirstOrDefault(p => p.LocalContentId == contentId);
        if (player == null)
        {
            var orphanRetainers = dbContext.Retainers.AsNoTracking()
                .Where(r => r.OwnerLocalContentId == contentId)
                .ToList();
            if (orphanRetainers.Count == 0)
                return null;

            player = new Player
            {
                LocalContentId = contentId,
                Name = "(Unknown)",
                AccountId = null,
                HomeWorldId = orphanRetainers.First().WorldId,
            };
        }

        var nameHistories = dbContext.PlayerNameHistories.AsNoTracking()
            .Where(h => h.PlayerLocalContentId == contentId)
            .OrderBy(h => h.CreatedAt)
            .ToList();

        var worldHistories = dbContext.PlayerWorldHistories.AsNoTracking()
            .Where(h => h.PlayerLocalContentId == contentId)
            .OrderBy(h => h.CreatedAt)
            .ToList();

        var accountHistories = dbContext.PlayerAccountHistories.AsNoTracking()
            .Where(h => h.PlayerLocalContentId == contentId)
            .OrderBy(h => h.FirstSeenAt)
            .ToList();

        var fcHistories = dbContext.PlayerFcHistories.AsNoTracking()
            .Where(h => h.PlayerLocalContentId == contentId)
            .OrderBy(h => h.FirstSeenAt)
            .ThenBy(h => h.Id)
            .ToList();

        var playerCatIds = dbContext.PlayerCategories.AsNoTracking()
            .Where(pc => pc.PlayerLocalContentId == contentId)
            .Select(pc => pc.CategoryId)
            .ToList();
        var categories = playerCatIds.Count > 0
            ? dbContext.Categories.AsNoTracking()
                .Where(c => playerCatIds.Contains(c.Id))
                .OrderBy(c => c.Rank)
                .ThenBy(c => c.Name)
                .ToList()
            : new List<Category>();

        var playerTagIds = dbContext.PlayerTags.AsNoTracking()
            .Where(pt => pt.PlayerLocalContentId == contentId)
            .Select(pt => pt.TagId)
            .ToList();
        var tags = playerTagIds.Count > 0
            ? dbContext.Tags.AsNoTracking()
                .Where(t => playerTagIds.Contains(t.Id))
                .OrderBy(t => t.Name)
                .ToList()
            : new List<Tag>();

        var territoryHistories = dbContext.PlayerTerritoryHistories.AsNoTracking()
            .Where(h => h.PlayerLocalContentId == contentId)
            .OrderByDescending(h => h.LastSeenAt)
            .ToList();

        var customizationHistories = dbContext.PlayerCustomizationHistories.AsNoTracking()
            .Where(h => h.PlayerLocalContentId == contentId)
            .OrderByDescending(h => h.CreatedAt)
            .ToList();

        // Compute full transitive alt cluster across all overlapping/rotated Account IDs
        var (clusterContentIds, clusterAccountIds) = GetLinkedCluster(contentId);

        // Also check DB directly for any newly inserted account links not yet in cache
        var dbAccountIds = accountHistories.Select(a => a.AccountId).ToHashSet();
        if (player.AccountId is > 0)
            dbAccountIds.Add(player.AccountId.Value);
        foreach (var accId in dbAccountIds)
            clusterAccountIds.Add(accId);

        var altContentIds = clusterContentIds.Where(id => id != contentId).ToList();
        var altCharacters = altContentIds.Count > 0
            ? dbContext.Players.AsNoTracking()
                .Where(p => altContentIds.Contains(p.LocalContentId))
                .OrderByDescending(p => p.LastSeenAt)
                .ToList()
            : new List<Player>();

        var ownerIds = clusterContentIds.ToList();

        var retainers = dbContext.Retainers.AsNoTracking()
            .Where(r => ownerIds.Contains(r.OwnerLocalContentId))
            .OrderByDescending(r => r.LastSeenAt)
            .ToList();

        var retainerIds = retainers.Select(r => r.LocalContentId).ToList();
        var retainerNames = dbContext.RetainerNameHistories.AsNoTracking()
            .Where(h => retainerIds.Contains(h.RetainerLocalContentId))
            .OrderBy(h => h.CreatedAt)
            .ToList()
            .GroupBy(h => h.RetainerLocalContentId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var retainerWorlds = dbContext.RetainerWorldHistories.AsNoTracking()
            .Where(h => retainerIds.Contains(h.RetainerLocalContentId))
            .OrderBy(h => h.CreatedAt)
            .ToList()
            .GroupBy(h => h.RetainerLocalContentId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var detailedRetainers = retainers.Select(r => new LocalRetainerDetails
        {
            Retainer = r,
            OwnerName = r.OwnerLocalContentId == contentId
                ? (player.Name ?? "---")
                : (altCharacters.FirstOrDefault(a => a.LocalContentId == r.OwnerLocalContentId)?.Name ?? "---"),
            NameHistories = retainerNames.TryGetValue(r.LocalContentId, out var nh) ? nh : new List<RetainerNameHistory>(),
            WorldHistories = retainerWorlds.TryGetValue(r.LocalContentId, out var wh) ? wh : new List<RetainerWorldHistory>(),
        }).ToList();

        return new LocalPlayerDetails
        {
            Player = player,
            NameHistories = nameHistories,
            WorldHistories = worldHistories,
            AccountHistories = accountHistories,
            FcHistories = fcHistories,
            Categories = categories,
            Tags = tags,
            ClusterAccountIds = clusterAccountIds.OrderBy(x => x).ToList(),
            TerritoryHistories = territoryHistories,
            CustomizationHistories = customizationHistories,
            AltCharacters = altCharacters,
            Retainers = detailedRetainers,
        };
    }

    public static void UpdatePlayerNotes(ulong contentId, string notes)
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var dbPlayer = dbContext.Players.Find(contentId);
            if (dbPlayer == null)
                return;

            dbPlayer.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
            dbContext.SaveChanges();

            if (_playerCache.TryGetValue(contentId, out var cached))
            {
                _playerCache[contentId] = new CachedPlayer
                {
                    AccountId = cached.AccountId,
                    Name = cached.Name,
                    HomeWorldId = cached.HomeWorldId,
                    FreeCompanyTag = cached.FreeCompanyTag,
                    Notes = dbPlayer.Notes,
                    CustomColor = cached.CustomColor,
                    CustomIcon = cached.CustomIcon,
                    ProximityAlertOverride = cached.ProximityAlertOverride,
                    PSyncId = cached.PSyncId,
                    LastSeenAt = cached.LastSeenAt,
                };
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void UpdatePlayerPSyncId(ulong contentId, string psyncId)
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var dbPlayer = dbContext.Players.Find(contentId);
            if (dbPlayer == null)
                return;

            dbPlayer.PSyncId = string.IsNullOrWhiteSpace(psyncId) ? null : psyncId.Trim();
            dbContext.SaveChanges();

            if (_playerCache.TryGetValue(contentId, out var cached))
            {
                _playerCache[contentId] = new CachedPlayer
                {
                    AccountId = cached.AccountId,
                    Name = cached.Name,
                    HomeWorldId = cached.HomeWorldId,
                    FreeCompanyTag = cached.FreeCompanyTag,
                    Notes = cached.Notes,
                    CustomColor = cached.CustomColor,
                    CustomIcon = cached.CustomIcon,
                    ProximityAlertOverride = cached.ProximityAlertOverride,
                    PSyncId = dbPlayer.PSyncId,
                    LastSeenAt = cached.LastSeenAt,
                };
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static bool AddCategoryToPlayer(ulong contentId, long categoryId)
    {
        if (contentId == 0 || categoryId <= 0)
            return false;

        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var category = dbContext.Categories.AsNoTracking().FirstOrDefault(c => c.Id == categoryId);
            if (category == null)
                return false;

            if (!dbContext.PlayerCategories.Any(pc => pc.PlayerLocalContentId == contentId && pc.CategoryId == category.Id))
            {
                dbContext.PlayerCategories.Add(new PlayerCategory
                {
                    PlayerLocalContentId = contentId,
                    CategoryId = category.Id,
                });
                dbContext.SaveChanges();
            }

            var list = _playerCategoriesCache.GetOrAdd(contentId, _ => new List<Category>());
            if (!list.Any(c => c.Id == category.Id))
            {
                list.Add(category);
                list.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }

            return true;
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void RemoveCategoryFromPlayer(ulong contentId, long categoryId)
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var links = dbContext.PlayerCategories
                .Where(pc => pc.PlayerLocalContentId == contentId && pc.CategoryId == categoryId)
                .ToList();
            if (links.Count > 0)
            {
                dbContext.PlayerCategories.RemoveRange(links);
                dbContext.SaveChanges();
            }

            if (_playerCategoriesCache.TryGetValue(contentId, out var list))
            {
                list.RemoveAll(c => c.Id == categoryId);
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static bool AddTagToPlayer(ulong contentId, long tagId)
    {
        if (contentId == 0 || tagId <= 0)
            return false;

        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var tag = dbContext.Tags.AsNoTracking().FirstOrDefault(t => t.Id == tagId);
            if (tag == null)
                return false;

            if (!dbContext.PlayerTags.Any(pt => pt.PlayerLocalContentId == contentId && pt.TagId == tag.Id))
            {
                dbContext.PlayerTags.Add(new PlayerTag
                {
                    PlayerLocalContentId = contentId,
                    TagId = tag.Id,
                });
                dbContext.SaveChanges();
            }

            var list = _playerTagsCache.GetOrAdd(contentId, _ => new List<Tag>());
            if (!list.Any(t => t.Id == tag.Id))
            {
                list.Add(tag);
                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }

            return true;
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void RemoveTagFromPlayer(ulong contentId, long tagId)
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var links = dbContext.PlayerTags
                .Where(pt => pt.PlayerLocalContentId == contentId && pt.TagId == tagId)
                .ToList();
            if (links.Count > 0)
            {
                dbContext.PlayerTags.RemoveRange(links);
                dbContext.SaveChanges();
            }

            if (_playerTagsCache.TryGetValue(contentId, out var list))
            {
                list.RemoveAll(t => t.Id == tagId);
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static bool AddManualAltLink(ulong contentId1, ulong contentId2)
    {
        if (contentId1 == 0 || contentId2 == 0 || contentId1 == contentId2)
            return false;

        ulong a = Math.Min(contentId1, contentId2);
        ulong b = Math.Max(contentId1, contentId2);

        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            if (!dbContext.ManualAltLinks.Any(m => m.ContentIdA == a && m.ContentIdB == b))
            {
                dbContext.ManualAltLinks.Add(new ManualAltLink
                {
                    ContentIdA = a,
                    ContentIdB = b,
                    CreatedAt = Tools.UnixTime,
                });
                dbContext.SaveChanges();
            }

            LinkManualAltInMemory(a, b);
            return true;
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void RemoveManualAltLink(ulong contentId1, ulong contentId2)
    {
        if (contentId1 == 0 || contentId2 == 0 || contentId1 == contentId2)
            return;

        ulong a = Math.Min(contentId1, contentId2);
        ulong b = Math.Max(contentId1, contentId2);

        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var links = dbContext.ManualAltLinks
                .Where(m => m.ContentIdA == a && m.ContentIdB == b)
                .ToList();
            if (links.Count > 0)
            {
                dbContext.ManualAltLinks.RemoveRange(links);
                dbContext.SaveChanges();
            }

            if (_manualAltLinks.TryGetValue(a, out var peersA))
                peersA.TryRemove(b, out _);
            if (_manualAltLinks.TryGetValue(b, out var peersB))
                peersB.TryRemove(a, out _);
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static uint GetEffectiveColorId(ulong contentId)
    {
        if (contentId == 0)
            return 0;

        if (_playerCache.TryGetValue(contentId, out var cached) && cached.CustomColor != 0)
            return cached.CustomColor;

        if (_playerCategoriesCache.TryGetValue(contentId, out var cats))
        {
            for (int i = 0; i < cats.Count; i++)
            {
                if (cats[i].Color != 0)
                    return cats[i].Color;
            }
        }

        return 0;
    }

    public static void UpdatePlayerCustomColor(ulong contentId, uint colorId)
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var dbPlayer = dbContext.Players.Find(contentId);
            if (dbPlayer == null)
                return;

            dbPlayer.CustomColor = colorId;
            dbContext.SaveChanges();

            if (_playerCache.TryGetValue(contentId, out var cached))
            {
                _playerCache[contentId] = new CachedPlayer
                {
                    AccountId = cached.AccountId,
                    Name = cached.Name,
                    HomeWorldId = cached.HomeWorldId,
                    FreeCompanyTag = cached.FreeCompanyTag,
                    Notes = cached.Notes,
                    CustomColor = colorId,
                    CustomIcon = cached.CustomIcon,
                    ProximityAlertOverride = cached.ProximityAlertOverride,
                    PSyncId = cached.PSyncId,
                    LastSeenAt = cached.LastSeenAt,
                };
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void UpdatePlayerAlertOverride(ulong contentId, int alertOverride)
    {
        alertOverride = Math.Clamp(alertOverride, 0, 2);
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var dbPlayer = dbContext.Players.Find(contentId);
            if (dbPlayer == null)
                return;

            dbPlayer.ProximityAlertOverride = alertOverride;
            dbContext.SaveChanges();

            if (_playerCache.TryGetValue(contentId, out var cached))
            {
                _playerCache[contentId] = new CachedPlayer
                {
                    AccountId = cached.AccountId,
                    Name = cached.Name,
                    HomeWorldId = cached.HomeWorldId,
                    FreeCompanyTag = cached.FreeCompanyTag,
                    Notes = cached.Notes,
                    CustomColor = cached.CustomColor,
                    CustomIcon = cached.CustomIcon,
                    ProximityAlertOverride = alertOverride,
                    PSyncId = cached.PSyncId,
                    LastSeenAt = cached.LastSeenAt,
                };
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static bool SaveCategory(long? id, string name, uint color, string? icon, bool proximityAlert, bool sticky)
    {
        name = name.Trim();
        if (string.IsNullOrEmpty(name))
            return false;

        string? normalizedIcon = string.IsNullOrWhiteSpace(icon) ? null : icon.Trim();

        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            Category? cat;
            if (id.HasValue)
            {
                cat = dbContext.Categories.Find(id.Value);
                if (cat == null)
                    return false;

                if (!string.Equals(cat.Name, name, StringComparison.OrdinalIgnoreCase)
                    && dbContext.Categories.Any(c => c.Id != cat.Id && c.Name.ToLower() == name.ToLower()))
                    return false;

                cat.Name = name;
                cat.Color = color;
                cat.Icon = normalizedIcon;
                cat.ProximityAlert = proximityAlert;
                cat.Sticky = sticky;
            }
            else
            {
                if (dbContext.Categories.Any(c => c.Name.ToLower() == name.ToLower()))
                    return false;

                cat = new Category
                {
                    Name = name,
                    Rank = _allCategories.Count,
                    Color = color,
                    Icon = normalizedIcon,
                    ProximityAlert = proximityAlert,
                    Sticky = sticky,
                };
                dbContext.Categories.Add(cat);
            }

            dbContext.SaveChanges();
            RefreshCategoriesCache(dbContext);
            return true;
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void DeleteCategory(long categoryId)
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            dbContext.PlayerCategories.Where(pc => pc.CategoryId == categoryId).ExecuteDelete();
            dbContext.Categories.Where(c => c.Id == categoryId).ExecuteDelete();
            RefreshCategoriesCache(dbContext);
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void MoveCategoryRank(long categoryId, int delta)
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var list = dbContext.Categories.OrderBy(c => c.Rank).ThenBy(c => c.Name).ToList();
            int idx = list.FindIndex(c => c.Id == categoryId);
            int targetIdx = idx + delta;
            if (idx < 0 || targetIdx < 0 || targetIdx >= list.Count)
                return;

            var item = list[idx];
            list.RemoveAt(idx);
            list.Insert(targetIdx, item);

            for (int i = 0; i < list.Count; i++)
                list[i].Rank = i;

            dbContext.SaveChanges();
            RefreshCategoriesCache(dbContext);
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static bool SaveTag(long? id, string name, uint color, string? icon)
    {
        name = name.Trim();
        if (string.IsNullOrEmpty(name))
            return false;

        string? normalizedIcon = string.IsNullOrWhiteSpace(icon) ? null : icon.Trim();

        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            if (id.HasValue)
            {
                var tag = dbContext.Tags.Find(id.Value);
                if (tag == null)
                    return false;

                if (!string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase)
                    && dbContext.Tags.Any(t => t.Id != tag.Id && t.Name.ToLower() == name.ToLower()))
                    return false;

                tag.Name = name;
                tag.Color = color;
                tag.Icon = normalizedIcon;
            }
            else
            {
                if (dbContext.Tags.Any(t => t.Name.ToLower() == name.ToLower()))
                    return false;

                dbContext.Tags.Add(new Tag
                {
                    Name = name,
                    Color = color,
                    Icon = normalizedIcon,
                });
            }

            dbContext.SaveChanges();
            RefreshTagsCache(dbContext);
            return true;
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void DeleteTag(long tagId)
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            dbContext.PlayerTags.Where(pt => pt.TagId == tagId).ExecuteDelete();
            dbContext.Tags.Where(t => t.Id == tagId).ExecuteDelete();
            RefreshTagsCache(dbContext);
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    private static void RefreshCategoriesCache(RetainerTrackContext dbContext)
    {
        _allCategories = dbContext.Categories.AsNoTracking().OrderBy(c => c.Rank).ThenBy(c => c.Name).ToList();
        var catById = _allCategories.ToDictionary(c => c.Id);
        _playerCategoriesCache.Clear();
        foreach (var group in dbContext.PlayerCategories.AsNoTracking().ToList().GroupBy(pc => pc.PlayerLocalContentId))
        {
            var cats = group.Where(pc => catById.ContainsKey(pc.CategoryId))
                .Select(pc => catById[pc.CategoryId])
                .DistinctBy(c => c.Id)
                .OrderBy(c => c.Rank)
                .ThenBy(c => c.Name)
                .ToList();
            if (cats.Count > 0)
                _playerCategoriesCache[group.Key] = cats;
        }
    }

    private static void RefreshTagsCache(RetainerTrackContext dbContext)
    {
        _allTags = dbContext.Tags.AsNoTracking().OrderBy(t => t.Name).ToList();
        var tagById = _allTags.ToDictionary(t => t.Id);
        _playerTagsCache.Clear();
        foreach (var group in dbContext.PlayerTags.AsNoTracking().ToList().GroupBy(pt => pt.PlayerLocalContentId))
        {
            var tags = group.Where(pt => tagById.ContainsKey(pt.TagId))
                .Select(pt => tagById[pt.TagId])
                .DistinctBy(t => t.Id)
                .OrderBy(t => t.Name)
                .ToList();
            if (tags.Count > 0)
                _playerTagsCache[group.Key] = tags;
        }
    }

    /// <summary>
    /// Removes empty or invalid encounter rows (missing territory ID, zero timestamps, or orphaned player ID).
    /// </summary>
    public static int PurgeEmptyEncounters()
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            int removedInvalid = dbContext.PlayerTerritoryHistories
                .Where(h => h.TerritoryId == 0
                    || h.PlayerLocalContentId == 0
                    || (h.FirstSeenAt <= 0 && h.LastSeenAt <= 0))
                .ExecuteDelete();

            int removedOrphans = dbContext.Database.ExecuteSqlRaw("""
                DELETE FROM "PlayerTerritoryHistories"
                WHERE NOT EXISTS (
                    SELECT 1 FROM "Players" p WHERE p."LocalContentId" = "PlayerTerritoryHistories"."PlayerLocalContentId"
                );
                """);

            int total = removedInvalid + Math.Max(0, removedOrphans);
            if (total > 0)
                _logger.LogInformation("Purged {Count} empty/orphaned encounter rows.", total);
            return total;
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static (int RemovedEmpty, int MergedDuplicates) CleanupEmptyFcHistories()
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();
            using var tx = dbContext.Database.BeginTransaction();

            int removedEmpty = dbContext.PlayerFcHistories
                .Where(h => h.FcTag == "")
                .ExecuteDelete();

            // Merge consecutive identical FC history entries that were previously split by a bogus "(No FC)" row
            var allRemaining = dbContext.PlayerFcHistories
                .OrderBy(h => h.FirstSeenAt)
                .ThenBy(h => h.Id)
                .ToList();

            var toDelete = new List<PlayerFcHistory>();
            var latestFcByPlayer = new Dictionary<ulong, string>();

            foreach (var group in allRemaining.GroupBy(h => h.PlayerLocalContentId))
            {
                PlayerFcHistory? prev = null;
                foreach (var item in group)
                {
                    if (prev != null
                        && string.Equals(prev.FcTag, item.FcTag, StringComparison.Ordinal)
                        && (!prev.FreeCompanyId.HasValue || !item.FreeCompanyId.HasValue || prev.FreeCompanyId == item.FreeCompanyId))
                    {
                        if (item.LastSeenAt > prev.LastSeenAt)
                            prev.LastSeenAt = item.LastSeenAt;
                        if (item.FirstSeenAt > 0 && (prev.FirstSeenAt == 0 || item.FirstSeenAt < prev.FirstSeenAt))
                            prev.FirstSeenAt = item.FirstSeenAt;
                        if (!prev.FreeCompanyId.HasValue && item.FreeCompanyId.HasValue)
                            prev.FreeCompanyId = item.FreeCompanyId;
                        if (string.IsNullOrEmpty(prev.FcName) && !string.IsNullOrEmpty(item.FcName))
                            prev.FcName = item.FcName;
                        toDelete.Add(item);
                    }
                    else
                    {
                        prev = item;
                    }
                }

                if (prev != null)
                    latestFcByPlayer[group.Key] = prev.FcTag;
            }

            if (toDelete.Count > 0)
                dbContext.PlayerFcHistories.RemoveRange(toDelete);

            // Restore Players.FreeCompanyTag if it was previously wiped to null by an instanced sighting
            if (latestFcByPlayer.Count > 0)
            {
                var playersMissingFc = dbContext.Players
                    .Where(p => p.FreeCompanyTag == null || p.FreeCompanyTag == "")
                    .ToList();
                foreach (var p in playersMissingFc)
                {
                    if (latestFcByPlayer.TryGetValue(p.LocalContentId, out var fc))
                    {
                        p.FreeCompanyTag = fc;
                    }
                }
            }

            dbContext.SaveChanges();
            tx.Commit();

            ReloadCache();
            return (removedEmpty, toDelete.Count);
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static void ClearDatabase()
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            dbContext.Players.ExecuteDelete();
            dbContext.Retainers.ExecuteDelete();
            dbContext.PlayerNameHistories.ExecuteDelete();
            dbContext.PlayerWorldHistories.ExecuteDelete();
            dbContext.PlayerAccountHistories.ExecuteDelete();
            dbContext.PlayerFcHistories.ExecuteDelete();
            dbContext.FreeCompanies.ExecuteDelete();
            dbContext.FreeCompanyNameHistories.ExecuteDelete();
            dbContext.FreeCompanyTagHistories.ExecuteDelete();
            dbContext.PlayerCategories.ExecuteDelete();
            dbContext.Categories.ExecuteDelete();
            dbContext.PlayerTags.ExecuteDelete();
            dbContext.Tags.ExecuteDelete();
            dbContext.ManualAltLinks.ExecuteDelete();
            dbContext.PlayerTerritoryHistories.ExecuteDelete();
            dbContext.PlayerCustomizationHistories.ExecuteDelete();
            dbContext.RetainerNameHistories.ExecuteDelete();
            dbContext.RetainerWorldHistories.ExecuteDelete();
            dbContext.Database.ExecuteSqlRaw("VACUUM; ANALYZE;");

            ClearCaches();
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    private static bool CustomizationsEqual(PlayerCustomization a, PlayerCustomization? b)
    {
        if (b == null) return false;
        return a.BodyType == b.BodyType
            && a.GenderRace == b.GenderRace
            && a.Height == b.Height
            && a.Face == b.Face
            && a.SkinColor == b.SkinColor
            && a.Nose == b.Nose
            && a.Jaw == b.Jaw
            && a.MuscleMass == b.MuscleMass
            && a.BustSize == b.BustSize
            && a.TailShape == b.TailShape
            && a.Mouth == b.Mouth
            && a.EyeShape == b.EyeShape
            && a.SmallIris == b.SmallIris;
    }

    private static bool CustomizationsEqual(PlayerCustomization a, PlayerCustomizationHistory b)
    {
        return a.BodyType == b.BodyType
            && a.GenderRace == b.GenderRace
            && a.Height == b.Height
            && a.Face == b.Face
            && a.SkinColor == b.SkinColor
            && a.Nose == b.Nose
            && a.Jaw == b.Jaw
            && a.MuscleMass == b.MuscleMass
            && a.BustSize == b.BustSize
            && a.TailShape == b.TailShape
            && a.Mouth == b.Mouth
            && a.EyeShape == b.EyeShape
            && a.SmallIris == b.SmallIris;
    }

    private sealed class PlayerObservationState
    {
        public long LastPersistedAt { get; init; }
        public ushort? TerritoryId { get; init; }
        public ushort? CurrentWorldId { get; init; }
        public PlayerCustomization? Customization { get; init; }
    }

    public class CachedPlayer
    {
        public required ulong? AccountId { get; init; }
        public required string Name { get; init; }
        public ushort? HomeWorldId { get; init; }
        public string? FreeCompanyTag { get; init; }
        public ulong? FreeCompanyId { get; init; }
        public string? Notes { get; init; }
        public uint CustomColor { get; init; }
        public string? CustomIcon { get; init; }
        public int ProximityAlertOverride { get; init; }
        public string? PSyncId { get; init; }
        public long LastSeenAt { get; init; }
    }

    public class LocalPlayerDetails
    {
        public required Player Player { get; init; }
        public required List<PlayerNameHistory> NameHistories { get; init; }
        public required List<PlayerWorldHistory> WorldHistories { get; init; }
        public required List<PlayerAccountHistory> AccountHistories { get; init; }
        public required List<PlayerFcHistory> FcHistories { get; init; }
        public required List<Category> Categories { get; init; }
        public required List<Tag> Tags { get; init; }
        public required List<ulong> ClusterAccountIds { get; init; }
        public required List<PlayerTerritoryHistory> TerritoryHistories { get; init; }
        public required List<PlayerCustomizationHistory> CustomizationHistories { get; init; }
        public required List<Player> AltCharacters { get; init; }
        public required List<LocalRetainerDetails> Retainers { get; init; }
    }

    public class LocalRetainerDetails
    {
        public required Retainer Retainer { get; init; }
        public required string OwnerName { get; init; }
        public required List<RetainerNameHistory> NameHistories { get; init; }
        public required List<RetainerWorldHistory> WorldHistories { get; init; }
    }

    public class AltClusterSummary
    {
        public required List<AltClusterCharacter> Characters { get; init; }
        public required List<ulong> AccountIds { get; init; }
        public bool HasManualLinks { get; init; }
        public int TotalRetainers { get; init; }
        public long LatestSeenAt { get; init; }
    }

    public class AltClusterCharacter
    {
        public ulong ContentId { get; init; }
        public required string Name { get; init; }
        public ushort? HomeWorldId { get; init; }
        public string? FreeCompanyTag { get; init; }
        public string? PSyncId { get; init; }
        public uint ColorId { get; init; }
        public long LastSeenAt { get; init; }
    }

    public sealed class FreeCompanyObservation
    {
        public required ulong FreeCompanyId { get; init; }
        public string? Name { get; init; }
        public string? Tag { get; init; }
        public ushort? WorldId { get; init; }
        public string? MasterName { get; init; }
        public int? MemberCount { get; init; }
        public string? Slogan { get; init; }
        public string? EstateName { get; init; }
        public List<FreeCompanyMemberObservation>? Members { get; init; }
    }

    public sealed class FreeCompanyMemberObservation
    {
        public required ulong ContentId { get; init; }
        public string? PlayerName { get; init; }
        public ushort? HomeWorldId { get; init; }
        public string? FcTag { get; init; }
    }

    public enum FcTrackKind
    {
        Solid = 0,     // Confirmed via FreeCompanyId
        SoftTag = 1,   // Tag-only FC (no confirmed FreeCompanyId for this tag yet)
        Potential = 2, // Non-ID'd players for a tag shared by 2+ distinct FreeCompanyIds
    }

    public enum FcMemberMatchKind
    {
        Solid = 0,     // Confirmed via FreeCompanyId
        Soft = 1,      // Soft-matched via FcTag (unique tag)
        Potential = 2, // Non-ID'd player on an ambiguous tag (2+ distinct FreeCompanyIds)
    }

    public sealed class FreeCompanySummary
    {
        public required FreeCompany FreeCompany { get; init; }
        public FcTrackKind Kind { get; init; }
        public bool HasTagConflict { get; init; }
        public int CurrentMemberCount { get; init; }
        public int SolidCurrentCount { get; init; }
        public int SoftCurrentCount { get; init; }
        public int PastMemberCount { get; init; }
        public int PotentialMemberCount { get; init; }
        public int NameChangeCount { get; init; }
        public int TagChangeCount { get; init; }
        public required List<string> MemberNames { get; init; }
    }

    public sealed class FreeCompanyDetails
    {
        public required FreeCompany FreeCompany { get; init; }
        public FcTrackKind Kind { get; init; }
        public bool HasTagConflict { get; init; }
        public required List<FreeCompany> ConflictingFreeCompanies { get; init; }
        public required List<FreeCompanyNameHistory> NameHistories { get; init; }
        public required List<FreeCompanyTagHistory> TagHistories { get; init; }
        public required List<FreeCompanyMemberRow> CurrentMembers { get; init; }
        public required List<FreeCompanyMemberRow> PastMembers { get; init; }
        public required List<FreeCompanyMemberRow> PotentialMembers { get; init; }
    }

    public sealed class FreeCompanyMemberRow
    {
        public required ulong ContentId { get; init; }
        public required string Name { get; init; }
        public ushort? HomeWorldId { get; init; }
        public long FirstSeenInFc { get; init; }
        public long LastSeenInFc { get; init; }
        public string? CurrentFcTag { get; init; }
        public ulong? CurrentFcId { get; init; }
        public FcMemberMatchKind MatchKind { get; init; }
    }

    public static async Task RecordFreeCompanyObservationAsync(FreeCompanyObservation obs)
    {
        if (obs.FreeCompanyId == 0)
            return;

        long now = Tools.UnixTime;
        string cleanName = obs.Name?.Trim() ?? string.Empty;
        string cleanTag = obs.Tag?.Trim() ?? string.Empty;
        string? cleanMaster = string.IsNullOrWhiteSpace(obs.MasterName) ? null : obs.MasterName.Trim();
        string? cleanSlogan = string.IsNullOrWhiteSpace(obs.Slogan) ? null : obs.Slogan.Trim();
        string? cleanEstate = string.IsNullOrWhiteSpace(obs.EstateName) ? null : obs.EstateName.Trim();
        ushort? validWorld = obs.WorldId is > 0 and < 65535 ? obs.WorldId : null;

        await _dbWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var fc = await dbContext.FreeCompanies
                .FirstOrDefaultAsync(f => f.FreeCompanyId == obs.FreeCompanyId)
                .ConfigureAwait(false);

            if (fc == null)
            {
                fc = new FreeCompany
                {
                    FreeCompanyId = obs.FreeCompanyId,
                    Name = cleanName,
                    Tag = cleanTag,
                    WorldId = validWorld,
                    MasterName = cleanMaster,
                    MemberCount = obs.MemberCount is > 0 ? obs.MemberCount : null,
                    Slogan = cleanSlogan,
                    EstateName = cleanEstate,
                    FirstSeenAt = now,
                    LastSeenAt = now,
                };
                dbContext.FreeCompanies.Add(fc);
            }
            else
            {
                if (!string.IsNullOrEmpty(cleanName) && !string.Equals(fc.Name, cleanName, StringComparison.Ordinal))
                    fc.Name = cleanName;
                if (!string.IsNullOrEmpty(cleanTag) && !string.Equals(fc.Tag, cleanTag, StringComparison.Ordinal))
                    fc.Tag = cleanTag;
                if (validWorld.HasValue)
                    fc.WorldId = validWorld;
                if (cleanMaster != null)
                    fc.MasterName = cleanMaster;
                if (obs.MemberCount is > 0)
                    fc.MemberCount = obs.MemberCount;
                if (cleanSlogan != null)
                    fc.Slogan = cleanSlogan;
                if (cleanEstate != null)
                    fc.EstateName = cleanEstate;
                if (fc.FirstSeenAt == 0)
                    fc.FirstSeenAt = now;
                fc.LastSeenAt = now;
            }

            if (!string.IsNullOrEmpty(cleanName))
            {
                var latestName = await dbContext.FreeCompanyNameHistories
                    .Where(h => h.FreeCompanyId == obs.FreeCompanyId)
                    .OrderByDescending(h => h.CreatedAt)
                    .ThenByDescending(h => h.Id)
                    .FirstOrDefaultAsync()
                    .ConfigureAwait(false);

                if (latestName == null || !string.Equals(latestName.Name, cleanName, StringComparison.Ordinal))
                {
                    dbContext.FreeCompanyNameHistories.Add(new FreeCompanyNameHistory
                    {
                        FreeCompanyId = obs.FreeCompanyId,
                        Name = cleanName,
                        CreatedAt = now,
                    });
                }
            }

            if (!string.IsNullOrEmpty(cleanTag))
            {
                var latestTag = await dbContext.FreeCompanyTagHistories
                    .Where(h => h.FreeCompanyId == obs.FreeCompanyId)
                    .OrderByDescending(h => h.CreatedAt)
                    .ThenByDescending(h => h.Id)
                    .FirstOrDefaultAsync()
                    .ConfigureAwait(false);

                if (latestTag == null || !string.Equals(latestTag.Tag, cleanTag, StringComparison.Ordinal))
                {
                    dbContext.FreeCompanyTagHistories.Add(new FreeCompanyTagHistory
                    {
                        FreeCompanyId = obs.FreeCompanyId,
                        Tag = cleanTag,
                        CreatedAt = now,
                    });
                }
            }

            string effectiveFcName = !string.IsNullOrEmpty(fc.Name) ? fc.Name : cleanName;
            string effectiveFcTag = !string.IsNullOrEmpty(fc.Tag) ? fc.Tag : cleanTag;

            if (obs.Members is { Count: > 0 })
            {
                foreach (var member in obs.Members)
                {
                    if (member.ContentId == 0)
                        continue;

                    string memberTag = !string.IsNullOrWhiteSpace(member.FcTag) ? member.FcTag.Trim() : effectiveFcTag;

                    // If we learned the FC tag from a member and the FC didn't have one yet, update FC + tag history
                    if (string.IsNullOrEmpty(fc.Tag) && !string.IsNullOrEmpty(memberTag))
                    {
                        fc.Tag = memberTag;
                        effectiveFcTag = memberTag;
                        bool hasTagRow = await dbContext.FreeCompanyTagHistories
                            .AnyAsync(h => h.FreeCompanyId == obs.FreeCompanyId && h.Tag == memberTag)
                            .ConfigureAwait(false);
                        if (!hasTagRow)
                        {
                            dbContext.FreeCompanyTagHistories.Add(new FreeCompanyTagHistory
                            {
                                FreeCompanyId = obs.FreeCompanyId,
                                Tag = memberTag,
                                CreatedAt = now,
                            });
                        }
                    }

                    var dbPlayer = await dbContext.Players
                        .FirstOrDefaultAsync(p => p.LocalContentId == member.ContentId)
                        .ConfigureAwait(false);

                    if (dbPlayer == null && !string.IsNullOrWhiteSpace(member.PlayerName))
                    {
                        dbPlayer = new Player
                        {
                            LocalContentId = member.ContentId,
                            Name = member.PlayerName.Trim(),
                            HomeWorldId = member.HomeWorldId is > 0 and < 65535 ? member.HomeWorldId : fc.WorldId,
                            FreeCompanyTag = string.IsNullOrEmpty(memberTag) ? null : memberTag,
                            FreeCompanyId = obs.FreeCompanyId,
                            FirstSeenAt = now,
                            LastSeenAt = now,
                        };
                        dbContext.Players.Add(dbPlayer);
                    }
                    else if (dbPlayer != null)
                    {
                        dbPlayer.FreeCompanyId = obs.FreeCompanyId;
                        if (!string.IsNullOrEmpty(memberTag))
                            dbPlayer.FreeCompanyTag = memberTag;
                    }

                    // Update PlayerFcHistory using FreeCompanyId as primary identity (distinguishes same-tag FCs)
                    var latestFc = await dbContext.PlayerFcHistories
                        .Where(h => h.PlayerLocalContentId == member.ContentId)
                        .OrderByDescending(h => h.LastSeenAt)
                        .ThenByDescending(h => h.Id)
                        .FirstOrDefaultAsync()
                        .ConfigureAwait(false);

                    if (latestFc == null)
                    {
                        dbContext.PlayerFcHistories.Add(new PlayerFcHistory
                        {
                            PlayerLocalContentId = member.ContentId,
                            FcTag = memberTag,
                            FreeCompanyId = obs.FreeCompanyId,
                            FcName = string.IsNullOrEmpty(effectiveFcName) ? null : effectiveFcName,
                            FirstSeenAt = now,
                            LastSeenAt = now,
                        });
                    }
                    else if (latestFc.FreeCompanyId.HasValue)
                    {
                        if (latestFc.FreeCompanyId.Value == obs.FreeCompanyId)
                        {
                            // Same FC (even if tag/name changed) -> update in place
                            if (now > latestFc.LastSeenAt)
                                latestFc.LastSeenAt = now;
                            if (!string.IsNullOrEmpty(memberTag))
                                latestFc.FcTag = memberTag;
                            if (!string.IsNullOrEmpty(effectiveFcName))
                                latestFc.FcName = effectiveFcName;
                        }
                        else
                        {
                            // Different FC ID (even if tag is identical!) -> record as a new FC change
                            _logger.LogInformation("Player FC ID changed: [{ContentId}] {OldId} (<{OldTag}>) -> {NewId} (<{NewTag}>)",
                                member.ContentId, latestFc.FreeCompanyId.Value, latestFc.FcTag, obs.FreeCompanyId, memberTag);
                            dbContext.PlayerFcHistories.Add(new PlayerFcHistory
                            {
                                PlayerLocalContentId = member.ContentId,
                                FcTag = memberTag,
                                FreeCompanyId = obs.FreeCompanyId,
                                FcName = string.IsNullOrEmpty(effectiveFcName) ? null : effectiveFcName,
                                FirstSeenAt = now,
                                LastSeenAt = now,
                            });
                        }
                    }
                    else
                    {
                        // Previous row had no FreeCompanyId (passive sighting)
                        if (string.IsNullOrEmpty(memberTag) || string.Equals(latestFc.FcTag, memberTag, StringComparison.Ordinal))
                        {
                            latestFc.FreeCompanyId = obs.FreeCompanyId;
                            if (!string.IsNullOrEmpty(memberTag))
                                latestFc.FcTag = memberTag;
                            if (!string.IsNullOrEmpty(effectiveFcName))
                                latestFc.FcName = effectiveFcName;
                            if (now > latestFc.LastSeenAt)
                                latestFc.LastSeenAt = now;
                        }
                        else
                        {
                            dbContext.PlayerFcHistories.Add(new PlayerFcHistory
                            {
                                PlayerLocalContentId = member.ContentId,
                                FcTag = memberTag,
                                FreeCompanyId = obs.FreeCompanyId,
                                FcName = string.IsNullOrEmpty(effectiveFcName) ? null : effectiveFcName,
                                FirstSeenAt = now,
                                LastSeenAt = now,
                            });
                        }
                    }

                    // Update in-memory player cache
                    if (_playerCache.TryGetValue(member.ContentId, out var cached))
                    {
                        _playerCache[member.ContentId] = new CachedPlayer
                        {
                            AccountId = cached.AccountId,
                            Name = cached.Name,
                            HomeWorldId = cached.HomeWorldId,
                            FreeCompanyTag = !string.IsNullOrEmpty(memberTag) ? memberTag : cached.FreeCompanyTag,
                            FreeCompanyId = obs.FreeCompanyId,
                            Notes = cached.Notes,
                            CustomColor = cached.CustomColor,
                            CustomIcon = cached.CustomIcon,
                            ProximityAlertOverride = cached.ProximityAlertOverride,
                            PSyncId = cached.PSyncId,
                            LastSeenAt = cached.LastSeenAt,
                        };
                    }
                    else if (dbPlayer != null)
                    {
                        _playerCache[member.ContentId] = new CachedPlayer
                        {
                            AccountId = dbPlayer.AccountId,
                            Name = dbPlayer.Name ?? string.Empty,
                            HomeWorldId = dbPlayer.HomeWorldId,
                            FreeCompanyTag = dbPlayer.FreeCompanyTag,
                            FreeCompanyId = dbPlayer.FreeCompanyId,
                            Notes = dbPlayer.Notes,
                            CustomColor = dbPlayer.CustomColor,
                            CustomIcon = dbPlayer.CustomIcon,
                            ProximityAlertOverride = dbPlayer.ProximityAlertOverride,
                            PSyncId = dbPlayer.PSyncId,
                            LastSeenAt = dbPlayer.LastSeenAt,
                        };
                    }
                }
            }

            await dbContext.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to record Free Company observation for {FcId}", obs.FreeCompanyId);
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static async Task EnrichFreeCompanyMetadataAsync(
        string? name,
        string? tag,
        ushort? worldId,
        string? masterName,
        int? memberCount,
        string? slogan,
        string? estateName)
    {
        string cleanName = name?.Trim() ?? string.Empty;
        string cleanTag = tag?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(cleanName) && string.IsNullOrEmpty(cleanTag))
            return;

        await _dbWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var candidates = await dbContext.FreeCompanies
                .Where(f => (!worldId.HasValue || f.WorldId == null || f.WorldId == worldId)
                    && ((!string.IsNullOrEmpty(cleanName) && f.Name == cleanName)
                        || (!string.IsNullOrEmpty(cleanTag) && f.Tag == cleanTag)))
                .ToListAsync()
                .ConfigureAwait(false);

            // Only enrich if there is a single unambiguous existing FC match (never invent a fake FC ID)
            FreeCompany? target = candidates.Count == 1
                ? candidates[0]
                : candidates.Where(f => !string.IsNullOrEmpty(cleanName) && f.Name == cleanName
                    && (!string.IsNullOrEmpty(cleanTag) ? f.Tag == cleanTag : true)).ToList() is { Count: 1 } exact
                    ? exact[0]
                    : null;

            if (target == null)
                return;

            long now = Tools.UnixTime;
            if (!string.IsNullOrEmpty(cleanName) && string.IsNullOrEmpty(target.Name))
                target.Name = cleanName;
            if (!string.IsNullOrEmpty(cleanTag) && string.IsNullOrEmpty(target.Tag))
                target.Tag = cleanTag;
            if (worldId.HasValue && !target.WorldId.HasValue)
                target.WorldId = worldId;
            if (!string.IsNullOrWhiteSpace(masterName))
                target.MasterName = masterName.Trim();
            if (memberCount is > 0)
                target.MemberCount = memberCount;
            if (!string.IsNullOrWhiteSpace(slogan))
                target.Slogan = slogan.Trim();
            if (!string.IsNullOrWhiteSpace(estateName))
                target.EstateName = estateName.Trim();
            target.LastSeenAt = now;

            await dbContext.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to enrich Free Company metadata for {Name} <{Tag}>", cleanName, cleanTag);
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    private static void CleanupBogusFreeCompanyRows()
    {
        _dbWriteLock.Wait();
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            var allFcs = dbContext.FreeCompanies.ToList();
            if (allFcs.Count == 0)
                return;

            var referencedFcIds = new HashSet<ulong>(
                dbContext.PlayerFcHistories.AsNoTracking()
                    .Where(h => h.FreeCompanyId != null)
                    .Select(h => h.FreeCompanyId!.Value));
            foreach (var cid in dbContext.Players.AsNoTracking().Where(p => p.FreeCompanyId != null).Select(p => p.FreeCompanyId!.Value))
                referencedFcIds.Add(cid);

            var validFcs = allFcs
                .Where(f => (f.FreeCompanyId >> 56) == 0x80)
                .ToList();
            var toRemove = new List<FreeCompany>();

            foreach (var fc in allFcs)
            {
                bool invalidId = (fc.FreeCompanyId >> 56) != 0x80;
                // Also remove any 0-member duplicate of an already-referenced valid FC
                bool duplicateZeroMember = !referencedFcIds.Contains(fc.FreeCompanyId)
                    && validFcs.Any(v => v.FreeCompanyId != fc.FreeCompanyId
                        && referencedFcIds.Contains(v.FreeCompanyId)
                        && string.Equals(v.Name, fc.Name, StringComparison.Ordinal)
                        && string.Equals(v.Tag, fc.Tag, StringComparison.Ordinal)
                        && (v.WorldId ?? 0) == (fc.WorldId ?? 0));

                if (!invalidId && !duplicateZeroMember)
                    continue;

                // Merge useful profile metadata into matching valid FC before deleting the bogus row
                var target = validFcs.FirstOrDefault(v => v.FreeCompanyId != fc.FreeCompanyId
                    && string.Equals(v.Name, fc.Name, StringComparison.Ordinal)
                    && (v.WorldId ?? 0) == (fc.WorldId ?? 0));
                if (target != null)
                {
                    if (string.IsNullOrEmpty(target.MasterName) && !string.IsNullOrEmpty(fc.MasterName))
                        target.MasterName = fc.MasterName;
                    if (!target.MemberCount.HasValue && fc.MemberCount.HasValue)
                        target.MemberCount = fc.MemberCount;
                    if (string.IsNullOrEmpty(target.Slogan) && !string.IsNullOrEmpty(fc.Slogan))
                        target.Slogan = fc.Slogan;
                    if (string.IsNullOrEmpty(target.EstateName) && !string.IsNullOrEmpty(fc.EstateName))
                        target.EstateName = fc.EstateName;
                }

                toRemove.Add(fc);
            }

            if (toRemove.Count > 0)
            {
                var removeIds = toRemove.Select(f => f.FreeCompanyId).ToHashSet();
                dbContext.FreeCompanyNameHistories.Where(h => removeIds.Contains(h.FreeCompanyId)).ExecuteDelete();
                dbContext.FreeCompanyTagHistories.Where(h => removeIds.Contains(h.FreeCompanyId)).ExecuteDelete();
                dbContext.FreeCompanies.RemoveRange(toRemove);
                dbContext.SaveChanges();
                _logger.LogInformation("Cleaned up {Count} invalid/duplicate Free Company rows.", toRemove.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed during bogus Free Company cleanup");
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public static List<FreeCompanySummary> GetTrackedFreeCompanies()
    {
        using var scope = _serviceProvider.CreateScope();
        using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

        var fcs = dbContext.FreeCompanies.AsNoTracking().ToList();
        var nameCounts = dbContext.FreeCompanyNameHistories.AsNoTracking()
            .GroupBy(h => h.FreeCompanyId)
            .ToDictionary(g => g.Key, g => g.Count());
        var tagCounts = dbContext.FreeCompanyTagHistories.AsNoTracking()
            .GroupBy(h => h.FreeCompanyId)
            .ToDictionary(g => g.Key, g => g.Count());

        var allHistories = dbContext.PlayerFcHistories.AsNoTracking().ToList();

        // FCs are strictly world-bound: group ID'd FCs by (Tag, WorldId) to detect same-world tag collisions
        var fcsByTagWorld = fcs
            .Where(f => !string.IsNullOrEmpty(f.Tag))
            .GroupBy(f => (Tag: f.Tag, WorldId: f.WorldId ?? (ushort)0))
            .ToDictionary(g => g.Key, g => g.ToList());

        var ambiguousKeys = new HashSet<(string Tag, ushort WorldId)>(
            fcsByTagWorld.Where(kvp => kvp.Value.Count >= 2).Select(kvp => kvp.Key));

        var uniqueFcByTagWorld = fcsByTagWorld
            .Where(kvp => kvp.Value.Count == 1)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value[0]);

        // Latest FC history row per player (including empty FcTag rows so left-FC transitions are accurate)
        var latestHistoryByPlayer = allHistories
            .GroupBy(h => h.PlayerLocalContentId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(x => x.LastSeenAt).ThenByDescending(x => x.Id).First());

        // Solid memberships per FreeCompanyId
        var solidMembersByFc = new Dictionary<ulong, HashSet<ulong>>();
        foreach (var h in allHistories)
        {
            if (h.FreeCompanyId.HasValue)
            {
                if (!solidMembersByFc.TryGetValue(h.FreeCompanyId.Value, out var set))
                {
                    set = new HashSet<ulong>();
                    solidMembersByFc[h.FreeCompanyId.Value] = set;
                }
                set.Add(h.PlayerLocalContentId);
            }
        }
        foreach (var kvp in _playerCache)
        {
            if (kvp.Value.FreeCompanyId.HasValue)
            {
                if (!solidMembersByFc.TryGetValue(kvp.Value.FreeCompanyId.Value, out var set))
                {
                    set = new HashSet<ulong>();
                    solidMembersByFc[kvp.Value.FreeCompanyId.Value] = set;
                }
                set.Add(kvp.Key);
            }
        }

        // Collect all non-ID'd tag associations scoped by (Tag, HomeWorldId)
        var unIdMembersByTagWorld = new Dictionary<(string Tag, ushort WorldId), Dictionary<ulong, (long First, long Last)>>();
        void AddUnIdTagMember(string tag, ushort worldId, ulong cid, long first, long last)
        {
            if (string.IsNullOrEmpty(tag))
                return;
            var key = (tag, worldId);
            if (!unIdMembersByTagWorld.TryGetValue(key, out var map))
            {
                map = new Dictionary<ulong, (long First, long Last)>();
                unIdMembersByTagWorld[key] = map;
            }
            if (map.TryGetValue(cid, out var cur))
            {
                long f = first > 0 && (cur.First == 0 || first < cur.First) ? first : cur.First;
                long l = Math.Max(cur.Last, last);
                map[cid] = (f, l);
            }
            else
            {
                map[cid] = (first, last);
            }
        }

        foreach (var h in allHistories)
        {
            if (!h.FreeCompanyId.HasValue && !string.IsNullOrEmpty(h.FcTag))
            {
                ushort pWorld = _playerCache.TryGetValue(h.PlayerLocalContentId, out var cp) ? (cp.HomeWorldId ?? 0) : (ushort)0;
                AddUnIdTagMember(h.FcTag, pWorld, h.PlayerLocalContentId, h.FirstSeenAt, h.LastSeenAt);
            }
        }
        foreach (var kvp in _playerCache)
        {
            if (!kvp.Value.FreeCompanyId.HasValue && !string.IsNullOrEmpty(kvp.Value.FreeCompanyTag))
                AddUnIdTagMember(kvp.Value.FreeCompanyTag, kvp.Value.HomeWorldId ?? 0, kvp.Key, kvp.Value.LastSeenAt, kvp.Value.LastSeenAt);
        }

        // For ambiguous (Tag, WorldId) keys, exclude players already solid-confirmed in any FC of that (Tag, WorldId)
        var solidMembersOnAmbiguousKey = new Dictionary<(string Tag, ushort WorldId), HashSet<ulong>>();
        foreach (var ambKey in ambiguousKeys)
        {
            var set = new HashSet<ulong>();
            foreach (var fc in fcsByTagWorld[ambKey])
            {
                if (solidMembersByFc.TryGetValue(fc.FreeCompanyId, out var s))
                    set.UnionWith(s);
            }
            solidMembersOnAmbiguousKey[ambKey] = set;
        }

        var results = new List<FreeCompanySummary>(fcs.Count + unIdMembersByTagWorld.Count);

        // 1. Solid (ID'd) Free Companies
        foreach (var fc in fcs)
        {
            var fcKey = (Tag: fc.Tag, WorldId: fc.WorldId ?? (ushort)0);
            bool hasConflict = !string.IsNullOrEmpty(fc.Tag) && ambiguousKeys.Contains(fcKey);
            int solidCurrent = 0;
            int softCurrent = 0;
            int pastCount = 0;
            int potentialCount = 0;
            var memberNames = new List<string>();
            var countedCids = new HashSet<ulong>();

            if (solidMembersByFc.TryGetValue(fc.FreeCompanyId, out var solidSet))
            {
                foreach (var cid in solidSet)
                {
                    countedCids.Add(cid);
                    _playerCache.TryGetValue(cid, out var cached);
                    if (cached != null && !string.IsNullOrEmpty(cached.Name))
                        memberNames.Add(cached.Name);

                    if (IsPlayerCurrentlyInFc(cid, fc.FreeCompanyId, cached, latestHistoryByPlayer))
                        solidCurrent++;
                    else
                        pastCount++;
                }
            }

            // Soft-match non-ID'd players ONLY on the same world and ONLY if this (Tag, WorldId) is not ambiguous
            if (!string.IsNullOrEmpty(fc.Tag) && !hasConflict && unIdMembersByTagWorld.TryGetValue(fcKey, out var softMap))
            {
                foreach (var cid in softMap.Keys)
                {
                    if (!countedCids.Add(cid))
                        continue;

                    _playerCache.TryGetValue(cid, out var cached);
                    if (cached != null && !string.IsNullOrEmpty(cached.Name))
                        memberNames.Add(cached.Name);

                    if (IsPlayerCurrentlyInTagSoft(cid, fc.Tag, cached, latestHistoryByPlayer))
                        softCurrent++;
                    else
                        pastCount++;
                }
            }
            else if (hasConflict && unIdMembersByTagWorld.TryGetValue(fcKey, out var potMap))
            {
                var solidOnKey = solidMembersOnAmbiguousKey[fcKey];
                foreach (var cid in potMap.Keys)
                {
                    if (!solidOnKey.Contains(cid))
                        potentialCount++;
                }
            }

            nameCounts.TryGetValue(fc.FreeCompanyId, out int nc);
            tagCounts.TryGetValue(fc.FreeCompanyId, out int tc);

            results.Add(new FreeCompanySummary
            {
                FreeCompany = fc,
                Kind = FcTrackKind.Solid,
                HasTagConflict = hasConflict,
                CurrentMemberCount = solidCurrent + softCurrent,
                SolidCurrentCount = solidCurrent,
                SoftCurrentCount = softCurrent,
                PastMemberCount = pastCount,
                PotentialMemberCount = potentialCount,
                NameChangeCount = Math.Max(0, nc - 1),
                TagChangeCount = Math.Max(0, tc - 1),
                MemberNames = memberNames,
            });
        }

        // 2. Tag-only (Soft) FCs (0 ID'd FCs on that world) AND Potential Member buckets (2+ ID'd FCs on that world)
        foreach (var (key, memberMap) in unIdMembersByTagWorld)
        {
            if (uniqueFcByTagWorld.ContainsKey(key))
                continue; // Already soft-matched into the unique ID'd FC on this world

            bool isAmbiguous = ambiguousKeys.Contains(key);
            var excludeSolid = isAmbiguous ? solidMembersOnAmbiguousKey[key] : null;

            int currentCount = 0;
            int pastCount = 0;
            long firstSeen = 0;
            long lastSeen = 0;
            var memberNames = new List<string>();

            foreach (var (cid, span) in memberMap)
            {
                if (excludeSolid != null && excludeSolid.Contains(cid))
                    continue;

                if (span.First > 0 && (firstSeen == 0 || span.First < firstSeen))
                    firstSeen = span.First;
                if (span.Last > lastSeen)
                    lastSeen = span.Last;

                _playerCache.TryGetValue(cid, out var cached);
                if (cached != null && !string.IsNullOrEmpty(cached.Name))
                    memberNames.Add(cached.Name);

                if (IsPlayerCurrentlyInTagSoft(cid, key.Tag, cached, latestHistoryByPlayer))
                    currentCount++;
                else
                    pastCount++;
            }

            if (currentCount == 0 && pastCount == 0)
                continue;

            results.Add(new FreeCompanySummary
            {
                FreeCompany = new FreeCompany
                {
                    FreeCompanyId = 0,
                    Name = isAmbiguous ? $"<{key.Tag}> — Potential Members" : $"<{key.Tag}>",
                    Tag = key.Tag,
                    WorldId = key.WorldId != 0 ? key.WorldId : null,
                    FirstSeenAt = firstSeen,
                    LastSeenAt = lastSeen,
                },
                Kind = isAmbiguous ? FcTrackKind.Potential : FcTrackKind.SoftTag,
                HasTagConflict = isAmbiguous,
                CurrentMemberCount = currentCount,
                SolidCurrentCount = 0,
                SoftCurrentCount = isAmbiguous ? 0 : currentCount,
                PastMemberCount = pastCount,
                PotentialMemberCount = isAmbiguous ? (currentCount + pastCount) : 0,
                NameChangeCount = 0,
                TagChangeCount = 0,
                MemberNames = memberNames,
            });
        }

        return results;
    }

    /// <summary>
    /// Resolves an FC click (by optional FreeCompanyId, Tag, and HomeWorldId) to the exact
    /// Solid / SoftTag / Potential lookup key matching FC Tracker directives.
    /// </summary>
    public static (ulong FcId, string Tag, ushort? WorldId, FcTrackKind Kind) ResolveFreeCompanyLookup(
        ulong? fcId,
        string? tag,
        ushort? worldId)
    {
        string cleanTag = (tag ?? string.Empty).Trim();
        if (fcId is > 0)
            return (fcId.Value, cleanTag, worldId, FcTrackKind.Solid);

        if (string.IsNullOrEmpty(cleanTag))
            return (0, string.Empty, worldId, FcTrackKind.SoftTag);

        using var scope = _serviceProvider.CreateScope();
        using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

        var matching = dbContext.FreeCompanies.AsNoTracking()
            .Where(f => f.Tag == cleanTag)
            .ToList();

        if (worldId.HasValue)
        {
            var sameWorld = matching.Where(f => f.WorldId == worldId.Value).ToList();
            if (sameWorld.Count == 1)
                return (sameWorld[0].FreeCompanyId, cleanTag, worldId, FcTrackKind.Solid);
            if (sameWorld.Count >= 2)
                return (0, cleanTag, worldId, FcTrackKind.Potential);
        }
        else if (matching.Count == 1)
        {
            return (matching[0].FreeCompanyId, cleanTag, matching[0].WorldId, FcTrackKind.Solid);
        }

        return (0, cleanTag, worldId, FcTrackKind.SoftTag);
    }

    public static FreeCompanyDetails? GetFreeCompanyDetails(ulong fcId, string? tag = null, ushort? worldId = null, FcTrackKind kind = FcTrackKind.Solid)
    {
        using var scope = _serviceProvider.CreateScope();
        using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

        var allFcs = dbContext.FreeCompanies.AsNoTracking().ToList();

        if (kind == FcTrackKind.Solid && fcId != 0)
        {
            var fc = allFcs.FirstOrDefault(f => f.FreeCompanyId == fcId);
            if (fc == null)
                return null;

            ushort fcWorld = fc.WorldId ?? 0;
            var sameTagWorldFcs = !string.IsNullOrEmpty(fc.Tag)
                ? allFcs.Where(f => string.Equals(f.Tag, fc.Tag, StringComparison.Ordinal) && (f.WorldId ?? 0) == fcWorld).ToList()
                : new List<FreeCompany>();
            bool hasConflict = sameTagWorldFcs.Count >= 2;
            var conflicting = hasConflict
                ? sameTagWorldFcs.Where(f => f.FreeCompanyId != fcId).ToList()
                : new List<FreeCompany>();

            var sameTagFcIds = sameTagWorldFcs.Select(f => f.FreeCompanyId).ToHashSet();
            sameTagFcIds.Add(fcId);

            // Query only relevant PlayerFcHistories rows in SQLite (never load the entire table)
            string fcTagFilter = fc.Tag ?? string.Empty;
            var relevantHistories = dbContext.PlayerFcHistories.AsNoTracking()
                .Where(h => (h.FreeCompanyId != null && sameTagFcIds.Contains(h.FreeCompanyId.Value))
                    || (!string.IsNullOrEmpty(fcTagFilter) && h.FreeCompanyId == null && h.FcTag == fcTagFilter))
                .ToList();

            var nameHistories = dbContext.FreeCompanyNameHistories.AsNoTracking()
                .Where(h => h.FreeCompanyId == fcId)
                .OrderByDescending(h => h.CreatedAt)
                .ThenByDescending(h => h.Id)
                .ToList();

            var tagHistories = dbContext.FreeCompanyTagHistories.AsNoTracking()
                .Where(h => h.FreeCompanyId == fcId)
                .OrderByDescending(h => h.CreatedAt)
                .ThenByDescending(h => h.Id)
                .ToList();

            // Solid members
            var solidSpans = relevantHistories
                .Where(h => h.FreeCompanyId == fcId)
                .GroupBy(h => h.PlayerLocalContentId)
                .ToDictionary(
                    g => g.Key,
                    g => (First: g.Min(x => x.FirstSeenAt), Last: g.Max(x => x.LastSeenAt)));

            foreach (var kvp in _playerCache)
            {
                if (kvp.Value.FreeCompanyId == fcId && !solidSpans.ContainsKey(kvp.Key))
                    solidSpans[kvp.Key] = (kvp.Value.LastSeenAt, kvp.Value.LastSeenAt);
            }

            var unIdSpans = !string.IsNullOrEmpty(fc.Tag)
                ? CollectUnIdSpansForTagWorld(fc.Tag, fcWorld, relevantHistories)
                : new Dictionary<ulong, (long First, long Last)>();

            var involvedIds = new HashSet<ulong>(solidSpans.Keys);
            involvedIds.UnionWith(unIdSpans.Keys);
            var latestHistoryByPlayer = LoadLatestFcHistoriesForPlayers(dbContext, involvedIds);

            var currentMembers = new List<FreeCompanyMemberRow>();
            var pastMembers = new List<FreeCompanyMemberRow>();
            var potentialMembers = new List<FreeCompanyMemberRow>();

            foreach (var (cid, span) in solidSpans)
            {
                _playerCache.TryGetValue(cid, out var cached);
                var row = new FreeCompanyMemberRow
                {
                    ContentId = cid,
                    Name = cached?.Name ?? $"({cid})",
                    HomeWorldId = cached?.HomeWorldId,
                    FirstSeenInFc = span.First,
                    LastSeenInFc = span.Last,
                    CurrentFcTag = cached?.FreeCompanyTag,
                    CurrentFcId = cached?.FreeCompanyId,
                    MatchKind = FcMemberMatchKind.Solid,
                };

                if (IsPlayerCurrentlyInFc(cid, fcId, cached, latestHistoryByPlayer))
                    currentMembers.Add(row);
                else
                    pastMembers.Add(row);
            }

            if (!string.IsNullOrEmpty(fc.Tag))
            {
                if (!hasConflict)
                {
                    foreach (var (cid, span) in unIdSpans)
                    {
                        if (solidSpans.ContainsKey(cid))
                            continue;

                        _playerCache.TryGetValue(cid, out var cached);
                        var row = new FreeCompanyMemberRow
                        {
                            ContentId = cid,
                            Name = cached?.Name ?? $"({cid})",
                            HomeWorldId = cached?.HomeWorldId,
                            FirstSeenInFc = span.First,
                            LastSeenInFc = span.Last,
                            CurrentFcTag = cached?.FreeCompanyTag,
                            CurrentFcId = cached?.FreeCompanyId,
                            MatchKind = FcMemberMatchKind.Soft,
                        };

                        if (IsPlayerCurrentlyInTagSoft(cid, fc.Tag, cached, latestHistoryByPlayer))
                            currentMembers.Add(row);
                        else
                            pastMembers.Add(row);
                    }
                }
                else
                {
                    var allSolidOnKey = new HashSet<ulong>();
                    foreach (var h in relevantHistories)
                    {
                        if (h.FreeCompanyId.HasValue && sameTagFcIds.Contains(h.FreeCompanyId.Value))
                            allSolidOnKey.Add(h.PlayerLocalContentId);
                    }
                    foreach (var kvp in _playerCache)
                    {
                        if (kvp.Value.FreeCompanyId.HasValue && sameTagFcIds.Contains(kvp.Value.FreeCompanyId.Value))
                            allSolidOnKey.Add(kvp.Key);
                    }

                    foreach (var (cid, span) in unIdSpans)
                    {
                        if (allSolidOnKey.Contains(cid))
                            continue;

                        _playerCache.TryGetValue(cid, out var cached);
                        potentialMembers.Add(new FreeCompanyMemberRow
                        {
                            ContentId = cid,
                            Name = cached?.Name ?? $"({cid})",
                            HomeWorldId = cached?.HomeWorldId,
                            FirstSeenInFc = span.First,
                            LastSeenInFc = span.Last,
                            CurrentFcTag = cached?.FreeCompanyTag,
                            CurrentFcId = cached?.FreeCompanyId,
                            MatchKind = FcMemberMatchKind.Potential,
                        });
                    }
                }
            }

            currentMembers.Sort((a, b) =>
            {
                int mk = a.MatchKind.CompareTo(b.MatchKind);
                return mk != 0 ? mk : b.LastSeenInFc.CompareTo(a.LastSeenInFc);
            });
            pastMembers.Sort((a, b) =>
            {
                int mk = a.MatchKind.CompareTo(b.MatchKind);
                return mk != 0 ? mk : b.LastSeenInFc.CompareTo(a.LastSeenInFc);
            });
            potentialMembers.Sort((a, b) => b.LastSeenInFc.CompareTo(a.LastSeenInFc));

            return new FreeCompanyDetails
            {
                FreeCompany = fc,
                Kind = FcTrackKind.Solid,
                HasTagConflict = hasConflict,
                ConflictingFreeCompanies = conflicting,
                NameHistories = nameHistories,
                TagHistories = tagHistories,
                CurrentMembers = currentMembers,
                PastMembers = pastMembers,
                PotentialMembers = potentialMembers,
            };
        }

        // Tag-only (SoftTag) or Ambiguous Potential bucket scoped to (tag, targetWorld)
        if (string.IsNullOrEmpty(tag))
            return null;

        ushort targetWorld = worldId ?? 0;
        var matchingFcs = allFcs
            .Where(f => string.Equals(f.Tag, tag, StringComparison.Ordinal) && (f.WorldId ?? 0) == targetWorld)
            .ToList();
        var matchingFcIds = matchingFcs.Select(f => f.FreeCompanyId).ToHashSet();
        bool isPotential = kind == FcTrackKind.Potential || matchingFcs.Count >= 2;

        var tagHistoriesRows = dbContext.PlayerFcHistories.AsNoTracking()
            .Where(h => (h.FreeCompanyId == null && h.FcTag == tag)
                || (h.FreeCompanyId != null && matchingFcIds.Contains(h.FreeCompanyId.Value)))
            .ToList();

        var spans = CollectUnIdSpansForTagWorld(tag, targetWorld, tagHistoriesRows);
        var latestByPlayer = LoadLatestFcHistoriesForPlayers(dbContext, spans.Keys.ToHashSet());

        HashSet<ulong>? excludeSolidIds = null;
        if (isPotential)
        {
            excludeSolidIds = new HashSet<ulong>();
            foreach (var h in tagHistoriesRows)
            {
                if (h.FreeCompanyId.HasValue && matchingFcIds.Contains(h.FreeCompanyId.Value))
                    excludeSolidIds.Add(h.PlayerLocalContentId);
            }
            foreach (var kvp in _playerCache)
            {
                if (kvp.Value.FreeCompanyId.HasValue && matchingFcIds.Contains(kvp.Value.FreeCompanyId.Value))
                    excludeSolidIds.Add(kvp.Key);
            }
        }

        var curr = new List<FreeCompanyMemberRow>();
        var past = new List<FreeCompanyMemberRow>();
        long firstSeenAll = 0;
        long lastSeenAll = 0;

        foreach (var (cid, span) in spans)
        {
            if (excludeSolidIds != null && excludeSolidIds.Contains(cid))
                continue;

            if (span.First > 0 && (firstSeenAll == 0 || span.First < firstSeenAll))
                firstSeenAll = span.First;
            if (span.Last > lastSeenAll)
                lastSeenAll = span.Last;

            _playerCache.TryGetValue(cid, out var cached);
            var row = new FreeCompanyMemberRow
            {
                ContentId = cid,
                Name = cached?.Name ?? $"({cid})",
                HomeWorldId = cached?.HomeWorldId,
                FirstSeenInFc = span.First,
                LastSeenInFc = span.Last,
                CurrentFcTag = cached?.FreeCompanyTag,
                CurrentFcId = cached?.FreeCompanyId,
                MatchKind = isPotential ? FcMemberMatchKind.Potential : FcMemberMatchKind.Soft,
            };

            if (IsPlayerCurrentlyInTagSoft(cid, tag, cached, latestByPlayer))
                curr.Add(row);
            else
                past.Add(row);
        }

        curr.Sort((a, b) => b.LastSeenInFc.CompareTo(a.LastSeenInFc));
        past.Sort((a, b) => b.LastSeenInFc.CompareTo(a.LastSeenInFc));

        return new FreeCompanyDetails
        {
            FreeCompany = new FreeCompany
            {
                FreeCompanyId = 0,
                Name = isPotential ? $"<{tag}> — Potential Members" : $"<{tag}>",
                Tag = tag,
                WorldId = targetWorld != 0 ? targetWorld : null,
                FirstSeenAt = firstSeenAll,
                LastSeenAt = lastSeenAll,
            },
            Kind = isPotential ? FcTrackKind.Potential : FcTrackKind.SoftTag,
            HasTagConflict = isPotential,
            ConflictingFreeCompanies = matchingFcs,
            NameHistories = new List<FreeCompanyNameHistory>(),
            TagHistories = new List<FreeCompanyTagHistory>(),
            CurrentMembers = curr,
            PastMembers = past,
            PotentialMembers = new List<FreeCompanyMemberRow>(),
        };
    }

    private static Dictionary<ulong, PlayerFcHistory> LoadLatestFcHistoriesForPlayers(RetainerTrackContext dbContext, HashSet<ulong> playerIds)
    {
        if (playerIds.Count == 0)
            return new Dictionary<ulong, PlayerFcHistory>();

        var result = new Dictionary<ulong, PlayerFcHistory>(playerIds.Count);
        var idList = playerIds.ToList();
        const int batchSize = 500;
        for (int i = 0; i < idList.Count; i += batchSize)
        {
            var batch = idList.GetRange(i, Math.Min(batchSize, idList.Count - i));
            var rows = dbContext.PlayerFcHistories.AsNoTracking()
                .Where(h => batch.Contains(h.PlayerLocalContentId))
                .ToList();
            foreach (var h in rows)
            {
                if (!result.TryGetValue(h.PlayerLocalContentId, out var cur)
                    || h.LastSeenAt > cur.LastSeenAt
                    || (h.LastSeenAt == cur.LastSeenAt && h.Id > cur.Id))
                {
                    result[h.PlayerLocalContentId] = h;
                }
            }
        }
        return result;
    }

    private static Dictionary<ulong, (long First, long Last)> CollectUnIdSpansForTagWorld(string tag, ushort worldId, List<PlayerFcHistory> allHistories)
    {
        var map = new Dictionary<ulong, (long First, long Last)>();
        void Add(ulong cid, long first, long last)
        {
            if (map.TryGetValue(cid, out var cur))
            {
                long f = first > 0 && (cur.First == 0 || first < cur.First) ? first : cur.First;
                long l = Math.Max(cur.Last, last);
                map[cid] = (f, l);
            }
            else
            {
                map[cid] = (first, last);
            }
        }

        foreach (var h in allHistories)
        {
            if (!h.FreeCompanyId.HasValue && string.Equals(h.FcTag, tag, StringComparison.Ordinal))
            {
                ushort pWorld = _playerCache.TryGetValue(h.PlayerLocalContentId, out var cp) ? (cp.HomeWorldId ?? 0) : (ushort)0;
                if (pWorld == worldId)
                    Add(h.PlayerLocalContentId, h.FirstSeenAt, h.LastSeenAt);
            }
        }
        foreach (var kvp in _playerCache)
        {
            if (!kvp.Value.FreeCompanyId.HasValue
                && string.Equals(kvp.Value.FreeCompanyTag, tag, StringComparison.Ordinal)
                && (kvp.Value.HomeWorldId ?? 0) == worldId)
            {
                Add(kvp.Key, kvp.Value.LastSeenAt, kvp.Value.LastSeenAt);
            }
        }

        return map;
    }

    private static bool IsPlayerCurrentlyInTagSoft(
        ulong contentId,
        string tag,
        CachedPlayer? cached,
        Dictionary<ulong, PlayerFcHistory> latestHistoryByPlayer)
    {
        if (cached != null)
        {
            if (cached.FreeCompanyId.HasValue)
                return false;
            return string.Equals(cached.FreeCompanyTag ?? string.Empty, tag, StringComparison.Ordinal);
        }

        return latestHistoryByPlayer.TryGetValue(contentId, out var latest)
            && !latest.FreeCompanyId.HasValue
            && string.Equals(latest.FcTag, tag, StringComparison.Ordinal);
    }

    private static bool IsPlayerCurrentlyInFc(
        ulong contentId,
        ulong fcId,
        CachedPlayer? cached,
        Dictionary<ulong, PlayerFcHistory> latestHistoryByPlayer)
    {
        if (cached?.FreeCompanyId.HasValue == true)
            return cached.FreeCompanyId.Value == fcId;

        if (latestHistoryByPlayer.TryGetValue(contentId, out var latest) && latest.FreeCompanyId == fcId)
        {
            if (cached == null)
                return true;
            return string.Equals(cached.FreeCompanyTag ?? string.Empty, latest.FcTag, StringComparison.Ordinal);
        }

        return false;
    }
}
