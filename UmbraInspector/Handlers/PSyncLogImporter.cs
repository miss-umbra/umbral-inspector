using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UmbraInspector.Database;

namespace UmbraInspector.Handlers;

internal static class PSyncLogImporter
{
    // Matches lines like: <6W6S510EN5\Akiko Yosano> Applying Character Data
    private static readonly Regex UidNameRegex = new(
        @"<([A-Za-z0-9_-]{4,32})\\([A-Za-z'-]+\s+[A-Za-z'-]+)>",
        RegexOptions.Compiled);

    public sealed class ImportResult
    {
        public bool Success { get; init; }
        public string Message { get; init; } = string.Empty;
        public int FilesProcessed { get; set; }
        public int PairsFound { get; set; }
        public int PlayersUpdated { get; set; }
    }

    public static string GetDefaultEventLogPath()
    {
        var parentDir = Plugin.Instance._pluginInterface.ConfigDirectory.Parent;
        if (parentDir == null)
            return string.Empty;

        return Path.Combine(parentDir.FullName, "MareSempiterne", "eventlog");
    }

    public static bool HasLogFiles(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (File.Exists(path))
            return path.EndsWith(".log", StringComparison.OrdinalIgnoreCase);

        if (Directory.Exists(path))
            return Directory.EnumerateFiles(path, "*.log", SearchOption.TopDirectoryOnly).Any();

        return false;
    }

    public static async Task<ImportResult> ImportAllLogsAsync(string eventLogPath, Action<string>? onProgress = null)
    {
        if (string.IsNullOrWhiteSpace(eventLogPath))
            return new ImportResult { Success = false, Message = "PSync eventlog path is empty." };

        List<string> logFiles;
        if (File.Exists(eventLogPath))
        {
            logFiles = [eventLogPath];
        }
        else if (Directory.Exists(eventLogPath))
        {
            logFiles = Directory.EnumerateFiles(eventLogPath, "*.log", SearchOption.TopDirectoryOnly)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        else
        {
            return new ImportResult { Success = false, Message = $"PSync eventlog directory not found: {eventLogPath}" };
        }

        if (logFiles.Count == 0)
            return new ImportResult { Success = false, Message = $"No .log files found in: {eventLogPath}" };

        var result = new ImportResult { Success = true };

        try
        {
            // Map CharacterName (case-insensitive) -> latest observed UID
            var nameToUid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < logFiles.Count; i++)
            {
                string file = logFiles[i];
                onProgress?.Invoke($"Reading PSync log {i + 1}/{logFiles.Count} ({Path.GetFileName(file)})...");

                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);

                string? line;
                while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    var match = UidNameRegex.Match(line);
                    if (!match.Success)
                        continue;

                    string uid = match.Groups[1].Value.Trim();
                    string charName = match.Groups[2].Value.Trim();
                    if (!string.IsNullOrEmpty(uid) && !string.IsNullOrEmpty(charName))
                    {
                        nameToUid[charName] = uid;
                    }
                }

                result.FilesProcessed++;
            }

            result.PairsFound = nameToUid.Count;
            if (nameToUid.Count == 0)
            {
                return new ImportResult
                {
                    Success = true,
                    FilesProcessed = result.FilesProcessed,
                    Message = $"Scanned {result.FilesProcessed:N0} PSync log files; no UID/character pairs found."
                };
            }

            onProgress?.Invoke($"Matching {nameToUid.Count:N0} PSync UIDs to local players...");

            int updated = await ApplyNameToUidMappingsAsync(nameToUid, nearbyNameToCid: null).ConfigureAwait(false);
            result.PlayersUpdated = updated;

            if (updated > 0)
                PersistenceContext.ReloadCache();

            return new ImportResult
            {
                Success = true,
                FilesProcessed = result.FilesProcessed,
                PairsFound = result.PairsFound,
                PlayersUpdated = result.PlayersUpdated,
                Message = $"PSync import complete ({result.FilesProcessed:N0} log files, {result.PairsFound:N0} unique UID/name pairs): updated {result.PlayersUpdated:N0} players."
            };
        }
        catch (Exception ex)
        {
            PersistenceContext._logger.LogError(ex, "Failed to import PSync IDs from eventlog");
            return new ImportResult
            {
                Success = false,
                Message = $"PSync import failed: {ex.Message}"
            };
        }
    }

    internal static async Task<int> ApplyNameToUidMappingsAsync(
        Dictionary<string, string> nameToUid,
        Dictionary<string, ulong>? nearbyNameToCid)
    {
        if (nameToUid.Count == 0)
            return 0;

        await PersistenceContext._dbWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            using var scope = PersistenceContext._serviceProvider.CreateScope();
            using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();

            // Build name -> matching players (prefer exact nearby ContentId if provided, else most recently seen)
            var allPlayers = await dbContext.Players.ToListAsync().ConfigureAwait(false);
            var playersByCid = allPlayers.ToDictionary(p => p.LocalContentId);
            var playersByName = allPlayers
                .Where(p => !string.IsNullOrWhiteSpace(p.Name))
                .GroupBy(p => p.Name!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderByDescending(p => p.LastSeenAt).First(),
                    StringComparer.OrdinalIgnoreCase);

            int updated = 0;
            foreach (var (name, uid) in nameToUid)
            {
                Player? target = null;

                if (nearbyNameToCid != null
                    && nearbyNameToCid.TryGetValue(name, out ulong nearbyCid)
                    && playersByCid.TryGetValue(nearbyCid, out var nearbyPlayer))
                {
                    target = nearbyPlayer;
                }
                else if (playersByName.TryGetValue(name, out var bestMatch))
                {
                    target = bestMatch;
                }

                if (target != null && !string.Equals(target.PSyncId, uid, StringComparison.Ordinal))
                {
                    target.PSyncId = uid;
                    dbContext.Players.Update(target);
                    updated++;

                    if (PersistenceContext._playerCache.TryGetValue(target.LocalContentId, out var cached))
                    {
                        PersistenceContext._playerCache[target.LocalContentId] = new PersistenceContext.CachedPlayer
                        {
                            AccountId = cached.AccountId,
                            Name = cached.Name,
                            HomeWorldId = cached.HomeWorldId,
                            FreeCompanyTag = cached.FreeCompanyTag,
                            Notes = cached.Notes,
                            CustomColor = cached.CustomColor,
                            CustomIcon = cached.CustomIcon,
                            PSyncId = uid,
                            LastSeenAt = cached.LastSeenAt,
                        };
                    }
                }
            }

            if (updated > 0)
                await dbContext.SaveChangesAsync().ConfigureAwait(false);

            return updated;
        }
        finally
        {
            PersistenceContext._dbWriteLock.Release();
        }
    }

    // Live tailing state for today's MareSempiterne eventlog
    private static string _lastTailedFile = string.Empty;
    private static long _lastTailedPosition;
    private static long _lastLivePollTicks;
    private static bool _livePollRunning;

    public static void PollLiveEventLogIfNeeded()
    {
        long now = Environment.TickCount64;
        if (_livePollRunning || now - _lastLivePollTicks < 10_000)
            return;

        _lastLivePollTicks = now;

        string dir = GetDefaultEventLogPath();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return;

        string todayFile = Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd}-events.log");
        if (!File.Exists(todayFile))
            return;

        // Snapshot nearby player names -> ContentIds on the framework thread for exact disambiguation
        var nearbyNameToCid = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        unsafe
        {
            foreach (var obj in PersistenceContext._objectTable)
            {
                if (obj is IPlayerCharacter)
                {
                    var bc = (Character*)obj.Address;
                    if (bc != null && bc->ContentId != 0 && !string.IsNullOrWhiteSpace(bc->NameString))
                    {
                        nearbyNameToCid[bc->NameString] = bc->ContentId;
                    }
                }
            }
        }

        _livePollRunning = true;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!string.Equals(_lastTailedFile, todayFile, StringComparison.OrdinalIgnoreCase))
                {
                    _lastTailedFile = todayFile;
                    _lastTailedPosition = 0;
                }

                var newMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using (var fs = new FileStream(todayFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < _lastTailedPosition)
                        _lastTailedPosition = 0;
                    if (fs.Length == _lastTailedPosition)
                        return;

                    fs.Seek(_lastTailedPosition, SeekOrigin.Begin);
                    using var sr = new StreamReader(fs);
                    string? line;
                    while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        var match = UidNameRegex.Match(line);
                        if (!match.Success)
                            continue;

                        string uid = match.Groups[1].Value.Trim();
                        string charName = match.Groups[2].Value.Trim();
                        if (!string.IsNullOrEmpty(uid) && !string.IsNullOrEmpty(charName))
                            newMappings[charName] = uid;
                    }

                    _lastTailedPosition = fs.Position;
                }

                if (newMappings.Count > 0)
                {
                    int updated = await ApplyNameToUidMappingsAsync(newMappings, nearbyNameToCid).ConfigureAwait(false);
                    if (updated > 0)
                    {
                        PersistenceContext._logger.LogDebug("Live PSync eventlog updated {Count} player UIDs", updated);
                    }
                }
            }
            catch (Exception ex)
            {
                PersistenceContext._logger.LogTrace(ex, "Live PSync eventlog poll skipped");
            }
            finally
            {
                _livePollRunning = false;
            }
        });
    }
}
