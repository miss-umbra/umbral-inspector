using Dalamud.Interface.Textures.TextureWraps;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace UmbraInspector.Handlers
{
    /// <summary>
    /// Fetches and caches Lodestone 96x96 character face portraits asynchronously.
    /// Never performs I/O on the ImGui render thread; Draw() only reads from the in-memory texture map.
    /// </summary>
    internal static class LodestonePortraitService
    {
        private enum PortraitState
        {
            Loading,
            Loaded,
            NotFound,
            Failed,
        }

        private sealed class PortraitEntry
        {
            public PortraitState State;
            public IDalamudTextureWrap? Texture;
            public string? LodestoneId;
            public DateTime LastAttemptUtc;
        }

        private static readonly TimeSpan DiskCacheTtl = TimeSpan.FromDays(7);
        private static readonly TimeSpan RetryCooldown = TimeSpan.FromMinutes(10);

        private static readonly ConcurrentDictionary<ulong, PortraitEntry> Cache = new();
        private static readonly SemaphoreSlim HttpGate = new(2, 2);
        private static readonly SemaphoreSlim RateLimitGate = new(1, 1);
        private static DateTime _lastLodestoneRequestUtc = DateTime.MinValue;

        private static HttpClient? _httpClient;
        private static string _cacheDir = string.Empty;
        private static ILogger? _logger;
        private static bool _initialized;

        // Matches each character result anchor block on Lodestone search results (Group 1 = Lodestone ID, Group 2 = inner HTML)
        private static readonly Regex EntryRegex = new(
            @"<a[^>]*href=""/lodestone/character/(\d+)/""[^>]*class=""entry__link""[^>]*>(.*?)</a>",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex FaceImgRegex = new(
            @"<div[^>]*class=""entry__chara__face""[^>]*>.*?<img[^>]*src=""([^""]+)""",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex NameRegex = new(
            @"<p[^>]*class=""entry__name""[^>]*>(.*?)</p>",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex WorldRegex = new(
            @"<p[^>]*class=""entry__world""[^>]*>(.*?)</p>",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        public static void Initialize(string pluginConfigDirectory, ILogger? logger = null)
        {
            _logger = logger;
            _cacheDir = Path.Combine(pluginConfigDirectory, "portraits");
            Directory.CreateDirectory(_cacheDir);

            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };

            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(12),
            };
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) UmbraInspector/2.0");
            _httpClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
            _initialized = true;
        }

        /// <summary>
        /// Cheap O(1) lookup safe to call every ImGui frame.
        /// </summary>
        public static IDalamudTextureWrap? TryGetTexture(ulong contentId)
        {
            if (!_initialized || contentId == 0)
                return null;

            return Cache.TryGetValue(contentId, out var entry) && entry.State == PortraitState.Loaded
                ? entry.Texture
                : null;
        }

        /// <summary>
        /// Returns the direct Lodestone character profile URL if resolved, otherwise a pre-filled Lodestone search URL.
        /// </summary>
        public static string GetLodestoneUrl(ulong contentId, string? name, string? worldName)
        {
            if (contentId != 0 && Cache.TryGetValue(contentId, out var entry) && !string.IsNullOrEmpty(entry.LodestoneId))
                return $"https://na.finalfantasyxiv.com/lodestone/character/{entry.LodestoneId}/";

            if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('('))
            {
                string q = Uri.EscapeDataString(name.Trim());
                if (!string.IsNullOrWhiteSpace(worldName) && worldName != "---")
                    return $"https://na.finalfantasyxiv.com/lodestone/character/?q={q}&worldname={Uri.EscapeDataString(worldName.Trim())}";
                return $"https://na.finalfantasyxiv.com/lodestone/character/?q={q}";
            }

            return "https://na.finalfantasyxiv.com/lodestone/character/";
        }

        /// <summary>
        /// Triggers an asynchronous disk/Lodestone fetch if not already loaded or recently attempted.
        /// Safe to call from background threads when loading a character record.
        /// </summary>
        public static void RequestPortrait(ulong contentId, string? name, string? worldName, bool forceRefresh = false)
        {
            if (!_initialized || contentId == 0)
                return;

            if (!Plugin.Instance.Configuration.FetchLodestonePortraits)
                return;

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(worldName) || worldName == "---" || name.StartsWith('('))
                return;

            if (!forceRefresh && Cache.TryGetValue(contentId, out var existing))
            {
                if (existing.State is PortraitState.Loaded or PortraitState.Loading)
                    return;

                if (DateTime.UtcNow - existing.LastAttemptUtc < RetryCooldown)
                    return;
            }

            var entry = new PortraitEntry
            {
                State = PortraitState.Loading,
                LastAttemptUtc = DateTime.UtcNow,
            };

            if (forceRefresh)
            {
                if (Cache.TryGetValue(contentId, out var old) && old.Texture != null)
                {
                    // Keep old texture visible until new one finishes loading
                    entry.Texture = old.Texture;
                    entry.State = PortraitState.Loaded;
                }
                Cache[contentId] = entry;
            }
            else
            {
                if (!Cache.TryAdd(contentId, entry))
                {
                    Cache[contentId] = entry;
                }
            }

            _ = Task.Run(() => FetchPortraitAsync(contentId, name.Trim(), worldName.Trim(), forceRefresh));
        }

        public static void ClearCache()
        {
            foreach (var kvp in Cache)
            {
                try { kvp.Value.Texture?.Dispose(); } catch { }
            }
            Cache.Clear();

            try
            {
                if (!string.IsNullOrEmpty(_cacheDir) && Directory.Exists(_cacheDir))
                {
                    foreach (var file in Directory.GetFiles(_cacheDir, "*.jpg"))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch { }
        }

        public static int GetCachedDiskCount()
        {
            try
            {
                if (!string.IsNullOrEmpty(_cacheDir) && Directory.Exists(_cacheDir))
                    return Directory.GetFiles(_cacheDir, "*.jpg").Length;
            }
            catch { }
            return 0;
        }

        public static void Dispose()
        {
            _initialized = false;
            foreach (var kvp in Cache)
            {
                try { kvp.Value.Texture?.Dispose(); } catch { }
            }
            Cache.Clear();

            _httpClient?.Dispose();
            _httpClient = null;
        }

        private static async Task FetchPortraitAsync(ulong contentId, string name, string worldName, bool forceRefresh)
        {
            try
            {
                string cacheFile = Path.Combine(_cacheDir, $"{contentId}.jpg");

                // 1. Check fresh disk cache first
                if (!forceRefresh && File.Exists(cacheFile))
                {
                    var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile);
                    if (age < DiskCacheTtl)
                    {
                        byte[] diskBytes = await File.ReadAllBytesAsync(cacheFile).ConfigureAwait(false);
                        if (diskBytes.Length > 0)
                        {
                            await UploadTextureAsync(contentId, diskBytes).ConfigureAwait(false);
                            return;
                        }
                    }
                }

                // 2. Fetch from Lodestone with rate limiting
                if (_httpClient == null)
                    return;

                await HttpGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    await ThrottleAsync().ConfigureAwait(false);

                    string searchUrl = $"https://na.finalfantasyxiv.com/lodestone/character/?q={Uri.EscapeDataString(name)}&worldname={Uri.EscapeDataString(worldName)}";
                    using var searchResp = await _httpClient.GetAsync(searchUrl).ConfigureAwait(false);
                    if (!searchResp.IsSuccessStatusCode)
                    {
                        MarkState(contentId, PortraitState.Failed);
                        return;
                    }

                    string html = await searchResp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var (lodestoneId, portraitUrl) = ExtractCharacterInfo(html, name, worldName);
                    if (string.IsNullOrEmpty(portraitUrl))
                    {
                        MarkState(contentId, PortraitState.NotFound, lodestoneId);
                        return;
                    }

                    using var imgResp = await _httpClient.GetAsync(portraitUrl).ConfigureAwait(false);
                    if (!imgResp.IsSuccessStatusCode)
                    {
                        MarkState(contentId, PortraitState.Failed, lodestoneId);
                        return;
                    }

                    byte[] imgBytes = await imgResp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (imgBytes.Length == 0)
                    {
                        MarkState(contentId, PortraitState.Failed, lodestoneId);
                        return;
                    }

                    // Persist to disk cache
                    try
                    {
                        Directory.CreateDirectory(_cacheDir);
                        await File.WriteAllBytesAsync(cacheFile, imgBytes).ConfigureAwait(false);
                    }
                    catch { }

                    await UploadTextureAsync(contentId, imgBytes, lodestoneId).ConfigureAwait(false);
                }
                finally
                {
                    HttpGate.Release();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Failed to fetch Lodestone portrait for {Name}@{World}", name, worldName);
                MarkState(contentId, PortraitState.Failed);
            }
        }

        private static async Task ThrottleAsync()
        {
            await RateLimitGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var elapsed = DateTime.UtcNow - _lastLodestoneRequestUtc;
                var minGap = TimeSpan.FromMilliseconds(350);
                if (elapsed < minGap)
                {
                    await Task.Delay(minGap - elapsed).ConfigureAwait(false);
                }
                _lastLodestoneRequestUtc = DateTime.UtcNow;
            }
            finally
            {
                RateLimitGate.Release();
            }
        }

        private static async Task UploadTextureAsync(ulong contentId, byte[] imageBytes, string? lodestoneId = null)
        {
            if (!_initialized)
                return;

            var wrap = await Plugin.TextureProvider.CreateFromImageAsync(imageBytes).ConfigureAwait(false);
            if (!_initialized)
            {
                wrap.Dispose();
                return;
            }

            string? preservedId = lodestoneId;
            if (Cache.TryGetValue(contentId, out var prev))
            {
                preservedId ??= prev.LodestoneId;
                if (prev.Texture != null && !ReferenceEquals(prev.Texture, wrap))
                    prev.Texture.Dispose();
            }

            Cache[contentId] = new PortraitEntry
            {
                State = PortraitState.Loaded,
                Texture = wrap,
                LodestoneId = preservedId,
                LastAttemptUtc = DateTime.UtcNow,
            };
        }

        private static void MarkState(ulong contentId, PortraitState state, string? lodestoneId = null)
        {
            if (Cache.TryGetValue(contentId, out var existing) && existing.Texture != null)
            {
                if (!string.IsNullOrEmpty(lodestoneId))
                    existing.LodestoneId = lodestoneId;
                existing.LastAttemptUtc = DateTime.UtcNow;
                return;
            }

            Cache[contentId] = new PortraitEntry
            {
                State = state,
                Texture = null,
                LodestoneId = lodestoneId,
                LastAttemptUtc = DateTime.UtcNow,
            };
        }

        private static (string? LodestoneId, string? PortraitUrl) ExtractCharacterInfo(string html, string expectedName, string expectedWorld)
        {
            foreach (Match match in EntryRegex.Matches(html))
            {
                string lodestoneId = match.Groups[1].Value;
                string block = match.Groups[2].Value;

                var nameMatch = NameRegex.Match(block);
                if (!nameMatch.Success)
                    continue;

                string foundName = WebUtility.HtmlDecode(StripTags(nameMatch.Groups[1].Value)).Trim();
                if (!string.Equals(foundName, expectedName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var worldMatch = WorldRegex.Match(block);
                if (worldMatch.Success)
                {
                    string foundWorld = WebUtility.HtmlDecode(StripTags(worldMatch.Groups[1].Value)).Trim();
                    if (!foundWorld.StartsWith(expectedWorld, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                var imgMatch = FaceImgRegex.Match(block);
                if (imgMatch.Success)
                {
                    string url = WebUtility.HtmlDecode(imgMatch.Groups[1].Value).Trim();
                    if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        return (lodestoneId, url);
                }

                return (lodestoneId, null);
            }

            return (null, null);
        }

        private static string StripTags(string input)
        {
            return Regex.Replace(input, "<.*?>", string.Empty);
        }
    }
}
