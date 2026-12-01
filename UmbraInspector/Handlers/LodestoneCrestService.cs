using Dalamud.Interface.Textures.TextureWraps;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace UmbraInspector.Handlers
{
    /// <summary>
    /// Fetches and caches Lodestone Free Company crest PNG layers asynchronously.
    /// Never performs I/O on the ImGui render thread; Draw() only reads from the in-memory texture map.
    /// </summary>
    internal static class LodestoneCrestService
    {
        private enum CrestState
        {
            Loading,
            Loaded,
            NotFound,
            Failed,
        }

        private sealed class CrestEntry
        {
            public CrestState State;
            public IDalamudTextureWrap[]? Layers;
            public string? LodestoneId;
            public DateTime LastAttemptUtc;
        }

        private static readonly TimeSpan DiskCacheTtl = TimeSpan.FromDays(7);
        private static readonly TimeSpan RetryCooldown = TimeSpan.FromMinutes(10);

        private static readonly ConcurrentDictionary<string, CrestEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim HttpGate = new(2, 2);
        private static readonly SemaphoreSlim RateLimitGate = new(1, 1);
        private static DateTime _lastRequestUtc = DateTime.MinValue;

        private static HttpClient? _httpClient;
        private static string _cacheDir = string.Empty;
        private static ILogger? _logger;
        private static bool _initialized;

        // Matches the crest image container on both FC profile pages and FC search results
        private static readonly Regex CrestContainerRegex = new(
            @"<div[^>]*class=""[^""]*freecompany__crest__image[^""]*""[^>]*>(.*?)</div>",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex ImgSrcRegex = new(
            @"<img[^>]*src=""([^""]+)""",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        // Matches each FC search result anchor block
        private static readonly Regex SearchEntryRegex = new(
            @"<a[^>]*href=""/lodestone/freecompany/(\d+)/""[^>]*class=""entry__link""[^>]*>(.*?)</a>",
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
            _cacheDir = Path.Combine(pluginConfigDirectory, "crests");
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

        public static string BuildCacheKey(ulong fcId, string? name, ushort? worldId)
        {
            if (fcId != 0)
                return $"id_{fcId}";

            string safeName = SanitizeKey(name ?? string.Empty);
            return $"name_{safeName}_{worldId ?? 0}";
        }

        public static IDalamudTextureWrap[]? TryGetCrestLayers(string cacheKey)
        {
            if (!_initialized || string.IsNullOrEmpty(cacheKey))
                return null;

            return Cache.TryGetValue(cacheKey, out var entry) && entry.State == CrestState.Loaded
                ? entry.Layers
                : null;
        }

        public static string GetLodestoneUrl(ulong fcId, string? cacheKey, string? fcName, string? worldName)
        {
            if (fcId != 0)
                return $"https://na.finalfantasyxiv.com/lodestone/freecompany/{fcId}/";

            if (!string.IsNullOrEmpty(cacheKey) && Cache.TryGetValue(cacheKey, out var entry) && !string.IsNullOrEmpty(entry.LodestoneId))
                return $"https://na.finalfantasyxiv.com/lodestone/freecompany/{entry.LodestoneId}/";

            if (!string.IsNullOrWhiteSpace(fcName) && !fcName.StartsWith('<'))
            {
                string q = Uri.EscapeDataString(fcName.Trim());
                if (!string.IsNullOrWhiteSpace(worldName) && worldName != "---")
                    return $"https://na.finalfantasyxiv.com/lodestone/freecompany/?q={q}&worldname={Uri.EscapeDataString(worldName.Trim())}";
                return $"https://na.finalfantasyxiv.com/lodestone/freecompany/?q={q}";
            }

            return "https://na.finalfantasyxiv.com/lodestone/freecompany/";
        }

        public static void RequestCrest(ulong fcId, string? fcName, ushort? worldId, string? worldName, bool forceRefresh = false)
        {
            if (!_initialized)
                return;

            if (!Plugin.Instance.Configuration.FetchLodestonePortraits)
                return;

            bool hasDirectId = fcId != 0;
            bool hasSearchInfo = !string.IsNullOrWhiteSpace(fcName) && !fcName.StartsWith('<')
                && !string.IsNullOrWhiteSpace(worldName) && worldName != "---";

            if (!hasDirectId && !hasSearchInfo)
                return;

            string cacheKey = BuildCacheKey(fcId, fcName, worldId);

            if (!forceRefresh && Cache.TryGetValue(cacheKey, out var existing))
            {
                if (existing.State is CrestState.Loaded or CrestState.Loading)
                    return;

                if (DateTime.UtcNow - existing.LastAttemptUtc < RetryCooldown)
                    return;
            }

            var entry = new CrestEntry
            {
                State = CrestState.Loading,
                LastAttemptUtc = DateTime.UtcNow,
            };

            if (forceRefresh)
            {
                if (Cache.TryGetValue(cacheKey, out var old) && old.Layers != null)
                {
                    entry.Layers = old.Layers;
                    entry.LodestoneId = old.LodestoneId;
                    entry.State = CrestState.Loaded;
                }
                Cache[cacheKey] = entry;
            }
            else
            {
                Cache[cacheKey] = entry;
            }

            _ = Task.Run(() => FetchCrestAsync(cacheKey, fcId, fcName?.Trim(), worldName?.Trim(), forceRefresh));
        }

        public static void Dispose()
        {
            _initialized = false;
            foreach (var kvp in Cache)
            {
                DisposeLayers(kvp.Value.Layers);
            }
            Cache.Clear();

            _httpClient?.Dispose();
            _httpClient = null;
        }

        private static async Task FetchCrestAsync(string cacheKey, ulong fcId, string? fcName, string? worldName, bool forceRefresh)
        {
            try
            {
                // 1. Check disk cache (layer files: {cacheKey}_0.png .. _2.png)
                if (!forceRefresh)
                {
                    var diskLayers = await TryReadDiskLayersAsync(cacheKey).ConfigureAwait(false);
                    if (diskLayers is { Count: > 0 })
                    {
                        await UploadLayersAsync(cacheKey, diskLayers, fcId != 0 ? fcId.ToString() : null).ConfigureAwait(false);
                        return;
                    }
                }

                if (_httpClient == null)
                    return;

                await HttpGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    await ThrottleAsync().ConfigureAwait(false);

                    string? resolvedId = fcId != 0 ? fcId.ToString() : null;
                    List<string>? layerUrls;

                    if (fcId != 0)
                    {
                        string profileUrl = $"https://na.finalfantasyxiv.com/lodestone/freecompany/{fcId}/";
                        using var resp = await _httpClient.GetAsync(profileUrl).ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode)
                        {
                            MarkState(cacheKey, resp.StatusCode == HttpStatusCode.NotFound ? CrestState.NotFound : CrestState.Failed, resolvedId);
                            return;
                        }

                        string html = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        layerUrls = ExtractCrestUrlsFromBlock(html);
                    }
                    else
                    {
                        string searchUrl = $"https://na.finalfantasyxiv.com/lodestone/freecompany/?q={Uri.EscapeDataString(fcName!)}&worldname={Uri.EscapeDataString(worldName!)}";
                        using var resp = await _httpClient.GetAsync(searchUrl).ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode)
                        {
                            MarkState(cacheKey, CrestState.Failed);
                            return;
                        }

                        string html = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        (resolvedId, layerUrls) = ExtractSearchCrest(html, fcName!, worldName!);
                    }

                    if (layerUrls == null || layerUrls.Count == 0)
                    {
                        MarkState(cacheKey, CrestState.NotFound, resolvedId);
                        return;
                    }

                    var layerBytes = new List<byte[]>(layerUrls.Count);
                    for (int i = 0; i < layerUrls.Count; i++)
                    {
                        using var imgResp = await _httpClient.GetAsync(layerUrls[i]).ConfigureAwait(false);
                        if (!imgResp.IsSuccessStatusCode)
                            continue;

                        byte[] bytes = await imgResp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (bytes.Length > 0)
                            layerBytes.Add(bytes);
                    }

                    if (layerBytes.Count == 0)
                    {
                        MarkState(cacheKey, CrestState.Failed, resolvedId);
                        return;
                    }

                    // Persist to disk cache
                    try
                    {
                        Directory.CreateDirectory(_cacheDir);
                        for (int i = 0; i < 3; i++)
                        {
                            string path = Path.Combine(_cacheDir, $"{cacheKey}_{i}.png");
                            if (i < layerBytes.Count)
                                await File.WriteAllBytesAsync(path, layerBytes[i]).ConfigureAwait(false);
                            else if (File.Exists(path))
                                File.Delete(path);
                        }
                    }
                    catch { }

                    await UploadLayersAsync(cacheKey, layerBytes, resolvedId).ConfigureAwait(false);
                }
                finally
                {
                    HttpGate.Release();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Failed to fetch Lodestone FC crest for {Key}", cacheKey);
                MarkState(cacheKey, CrestState.Failed);
            }
        }

        private static async Task<List<byte[]>?> TryReadDiskLayersAsync(string cacheKey)
        {
            string firstFile = Path.Combine(_cacheDir, $"{cacheKey}_0.png");
            if (!File.Exists(firstFile))
                return null;

            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(firstFile);
            if (age >= DiskCacheTtl)
                return null;

            var layers = new List<byte[]>(3);
            for (int i = 0; i < 3; i++)
            {
                string path = Path.Combine(_cacheDir, $"{cacheKey}_{i}.png");
                if (!File.Exists(path))
                    break;
                byte[] bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                if (bytes.Length > 0)
                    layers.Add(bytes);
            }

            return layers.Count > 0 ? layers : null;
        }

        private static async Task UploadLayersAsync(string cacheKey, List<byte[]> layerBytes, string? lodestoneId)
        {
            if (!_initialized)
                return;

            var wraps = new List<IDalamudTextureWrap>(layerBytes.Count);
            foreach (var bytes in layerBytes)
            {
                var wrap = await Plugin.TextureProvider.CreateFromImageAsync(bytes).ConfigureAwait(false);
                if (!_initialized)
                {
                    wrap.Dispose();
                    DisposeLayers(wraps.ToArray());
                    return;
                }
                wraps.Add(wrap);
            }

            var wrapArray = wraps.ToArray();
            string? preservedId = lodestoneId;
            if (Cache.TryGetValue(cacheKey, out var prev))
            {
                preservedId ??= prev.LodestoneId;
                if (prev.Layers != null && !ReferenceEquals(prev.Layers, wrapArray))
                    DisposeLayers(prev.Layers);
            }

            Cache[cacheKey] = new CrestEntry
            {
                State = CrestState.Loaded,
                Layers = wrapArray,
                LodestoneId = preservedId,
                LastAttemptUtc = DateTime.UtcNow,
            };
        }

        private static void MarkState(string cacheKey, CrestState state, string? lodestoneId = null)
        {
            if (Cache.TryGetValue(cacheKey, out var existing) && existing.Layers != null)
            {
                if (!string.IsNullOrEmpty(lodestoneId))
                    existing.LodestoneId = lodestoneId;
                existing.LastAttemptUtc = DateTime.UtcNow;
                return;
            }

            Cache[cacheKey] = new CrestEntry
            {
                State = state,
                Layers = null,
                LodestoneId = lodestoneId,
                LastAttemptUtc = DateTime.UtcNow,
            };
        }

        private static List<string> ExtractCrestUrlsFromBlock(string html)
        {
            var urls = new List<string>(3);
            var containerMatch = CrestContainerRegex.Match(html);
            if (!containerMatch.Success)
                return urls;

            string inner = containerMatch.Groups[1].Value;
            foreach (Match img in ImgSrcRegex.Matches(inner))
            {
                string url = WebUtility.HtmlDecode(img.Groups[1].Value).Trim();
                if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    urls.Add(url);
            }
            return urls;
        }

        private static (string? LodestoneId, List<string>? Urls) ExtractSearchCrest(string html, string expectedName, string expectedWorld)
        {
            foreach (Match match in SearchEntryRegex.Matches(html))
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

                var urls = ExtractCrestUrlsFromBlock(block);
                return (lodestoneId, urls);
            }

            return (null, null);
        }

        private static async Task ThrottleAsync()
        {
            await RateLimitGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var elapsed = DateTime.UtcNow - _lastRequestUtc;
                var minGap = TimeSpan.FromMilliseconds(350);
                if (elapsed < minGap)
                    await Task.Delay(minGap - elapsed).ConfigureAwait(false);
                _lastRequestUtc = DateTime.UtcNow;
            }
            finally
            {
                RateLimitGate.Release();
            }
        }

        private static void DisposeLayers(IDalamudTextureWrap[]? layers)
        {
            if (layers == null)
                return;
            for (int i = 0; i < layers.Length; i++)
            {
                try { layers[i]?.Dispose(); } catch { }
            }
        }

        private static string StripTags(string input) => Regex.Replace(input, "<.*?>", string.Empty);

        private static string SanitizeKey(string input)
        {
            var chars = input.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '_' && chars[i] != '-')
                    chars[i] = '_';
            }
            return new string(chars);
        }
    }
}
