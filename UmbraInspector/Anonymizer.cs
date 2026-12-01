using System;
using System.Collections.Concurrent;
using System.Threading;

namespace UmbraInspector;

/// <summary>
/// Display-only anonymizer for screenshot privacy.
/// Deterministically maps real player names, retainer names, FC names, and FC tags
/// to realistic fantasy placeholders within a session without mutating stored data.
/// </summary>
internal static class Anonymizer
{
    private static readonly string[] FirstNames =
    [
        "Aelric", "Alara", "Arden", "Astrid", "Baelen", "Bryn", "Caelum", "Celine",
        "Corvus", "Dahlia", "Darian", "Elara", "Elowen", "Eamon", "Faelan", "Freya",
        "Gideon", "Gwen", "Halcyon", "Helena", "Icarus", "Isolde", "Jareth", "Juno",
        "Kaelen", "Kira", "Leander", "Linnea", "Lucian", "Lyra", "Maren", "Milo",
        "Nadia", "Nolan", "Nyx", "Orin", "Ophelia", "Perseus", "Petra", "Quinn",
        "Ronan", "Rowan", "Sable", "Selene", "Soren", "Sylvi", "Talia", "Theron",
        "Torin", "Umber", "Valen", "Vesper", "Wren", "Xander", "Yara", "Zephyr",
        "Aurelia", "Cassian", "Evander", "Fiora", "Kestrel", "Liora", "Mireille", "Varian"
    ];

    private static readonly string[] LastNames =
    [
        "Ashford", "Blackwood", "Brightvale", "Cinderfall", "Coldwater", "Crestwind", "Dawnbreaker", "Deepbrook",
        "Duskweaver", "Emberheart", "Fairwind", "Frostbane", "Galeborn", "Goldleaf", "Greymane", "Hawthorne",
        "Highwater", "Holloway", "Ironwood", "Kestrel", "Larkspur", "Lightfoot", "Longstride", "Mistwalker",
        "Moonshadow", "Nightbreeze", "Northstar", "Oakhaven", "Ravenscroft", "Redbrook", "Riverstone", "Runeblade",
        "Shadowmere", "Silverthorn", "Skywatcher", "Snowdrift", "Solstice", "Starfall", "Stillwater", "Stonebridge",
        "Stormcaller", "Sunstrider", "Swiftarrow", "Thornfield", "Tidecaller", "Trueblood", "Valehart", "Vanguard",
        "Westfall", "Whisperwind", "Whitecrest", "Wilder", "Windrunner", "Winterborn", "Wraithwood", "Wyvern",
        "Aetheris", "Bellamy", "Caledon", "Drakemoor", "Everhart", "Fallowfield", "Hearthstone", "Sterling"
    ];

    private static readonly string[] FcAdjectives =
    [
        "Astral", "Azure", "Celestial", "Cobalt", "Crimson", "Dusk", "Ebon", "Emerald",
        "Eternal", "Gilded", "Golden", "Hollow", "Iron", "Ivory", "Jade", "Lunar",
        "Misty", "Nocturne", "Obsidian", "Opal", "Radiant", "Sable", "Sapphire", "Scarlet",
        "Shadow", "Silent", "Silver", "Solar", "Starlit", "Storm", "Twilight", "Umbral",
        "Velvet", "Verdant", "Violet", "Wandering", "Whispering", "Wild", "Winter", "Woven"
    ];

    private static readonly string[] FcNouns =
    [
        "Aegis", "Arcana", "Bastion", "Choir", "Citadel", "Compass", "Covenant", "Crest",
        "Crown", "Dawn", "Drifters", "Echoes", "Embers", "Fable", "Fellowship", "Garden",
        "Grove", "Guild", "Harbor", "Hearth", "Horizon", "Keep", "Lantern", "Legion",
        "Loom", "Mirage", "Nebula", "Oath", "Order", "Pavilion", "Sanctum", "Sentinels",
        "Sovereigns", "Spire", "Syndicate", "Tavern", "Tempest", "Vanguard", "Vigil", "Watch"
    ];

    private static readonly string[] FcTags =
    [
        "AETH", "APEX", "AURA", "BAST", "CIND", "CRST", "DAWN", "DRFT",
        "DUSK", "ECHO", "ELM", "EMBR", "FATE", "FERN", "FLAR", "FRST",
        "GALE", "GLD", "GROV", "HALO", "HAWK", "HRTH", "IRIS", "IVY",
        "JADE", "KEEP", "KEST", "LARK", "LORE", "LUMN", "LYNX", "LYRA",
        "MIST", "MOON", "MOSS", "MYTH", "NEB", "NOCT", "NOVA", "NYX",
        "OAK", "OATH", "OPAL", "ORIN", "OWL", "PINE", "REED", "RIFT",
        "RUNE", "SABL", "SAGE", "SHAD", "SILV", "SKY", "SOL", "SOUL",
        "SPRK", "STAR", "TIDE", "VALE", "VEIL", "VEX", "WARD", "WISP",
        "WOLF", "WREN", "ZEN", "ZEPH"
    ];

    private static readonly ConcurrentDictionary<string, string> PlayerMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> RetainerMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> FcNameMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> FcTagMap = new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, byte> UsedPlayerNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> UsedRetainerNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> UsedFcNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> UsedFcTags = new(StringComparer.OrdinalIgnoreCase);

    private static int _seed = Random.Shared.Next();

    public static bool Enabled => Plugin.Instance?.Configuration?.AnonymousMode == true;

    public static void Reroll()
    {
        Interlocked.Exchange(ref _seed, Random.Shared.Next());
        PlayerMap.Clear();
        RetainerMap.Clear();
        FcNameMap.Clear();
        FcTagMap.Clear();
        UsedPlayerNames.Clear();
        UsedRetainerNames.Clear();
        UsedFcNames.Clear();
        UsedFcTags.Clear();
    }

    public static string PlayerName(string? realName)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(realName))
            return realName ?? string.Empty;

        string key = realName.Trim();
        return PlayerMap.GetOrAdd(key, static k => GenerateUniquePlayerName(k));
    }

    public static string RetainerName(string? realName)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(realName))
            return realName ?? string.Empty;

        string key = realName.Trim();
        return RetainerMap.GetOrAdd(key, static k => GenerateUniqueRetainerName(k));
    }

    public static string FcName(string? realName)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(realName))
            return realName ?? string.Empty;

        string key = realName.Trim();
        return FcNameMap.GetOrAdd(key, static k => GenerateUniqueFcName(k));
    }

    public static string FcTag(string? realTag)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(realTag))
            return realTag ?? string.Empty;

        string key = realTag.Trim().Trim('<', '>');
        if (string.IsNullOrEmpty(key))
            return string.Empty;

        return FcTagMap.GetOrAdd(key, static k => GenerateUniqueFcTag(k));
    }

    public static string FcTagBracketed(string? realTag)
    {
        if (string.IsNullOrWhiteSpace(realTag))
            return string.Empty;

        string tag = Enabled ? FcTag(realTag) : realTag.Trim().Trim('<', '>');
        return string.IsNullOrEmpty(tag) ? string.Empty : $"<{tag}>";
    }

    private static uint HashKey(string key, uint salt)
    {
        unchecked
        {
            uint hash = 2166136261u ^ (uint)Volatile.Read(ref _seed) ^ salt;
            for (int i = 0; i < key.Length; i++)
            {
                hash ^= char.ToLowerInvariant(key[i]);
                hash *= 16777619u;
            }
            return hash;
        }
    }

    private static string GenerateUniquePlayerName(string key)
    {
        uint h = HashKey(key, 0x13579BDFu);
        for (int attempt = 0; attempt < 64; attempt++)
        {
            uint step = h + (uint)(attempt * 2654435761u);
            string first = FirstNames[(int)(step % (uint)FirstNames.Length)];
            string last = LastNames[(int)((step >> 10) % (uint)LastNames.Length)];
            string candidate = $"{first} {last}";
            if (UsedPlayerNames.TryAdd(candidate, 0))
                return candidate;
        }

        string fallback = $"{FirstNames[(int)(h % (uint)FirstNames.Length)]} {LastNames[(int)((h >> 8) % (uint)LastNames.Length)]}";
        return fallback;
    }

    private static string GenerateUniqueRetainerName(string key)
    {
        uint h = HashKey(key, 0x2468ACE0u);
        for (int attempt = 0; attempt < 32; attempt++)
        {
            uint step = h + (uint)(attempt * 2654435761u);
            string candidate = FirstNames[(int)(step % (uint)FirstNames.Length)];
            if (UsedRetainerNames.TryAdd(candidate, 0))
                return candidate;
        }

        string suffix = ((h % 89) + 10).ToString();
        return $"{FirstNames[(int)(h % (uint)FirstNames.Length)]}{suffix}";
    }

    private static string GenerateUniqueFcName(string key)
    {
        uint h = HashKey(key, 0x369CF258u);
        for (int attempt = 0; attempt < 64; attempt++)
        {
            uint step = h + (uint)(attempt * 2654435761u);
            string adj = FcAdjectives[(int)(step % (uint)FcAdjectives.Length)];
            string noun = FcNouns[(int)((step >> 10) % (uint)FcNouns.Length)];
            string candidate = $"{adj} {noun}";
            if (UsedFcNames.TryAdd(candidate, 0))
                return candidate;
        }

        return $"{FcAdjectives[(int)(h % (uint)FcAdjectives.Length)]} {FcNouns[(int)((h >> 8) % (uint)FcNouns.Length)]}";
    }

    private static string GenerateUniqueFcTag(string key)
    {
        uint h = HashKey(key, 0x48AD1E7Bu);
        for (int attempt = 0; attempt < FcTags.Length; attempt++)
        {
            string candidate = FcTags[(int)((h + (uint)(attempt * 7)) % (uint)FcTags.Length)];
            if (UsedFcTags.TryAdd(candidate, 0))
                return candidate;
        }

        // Generate a random 4-letter uppercase tag if pool is exhausted
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        Span<char> buf = stackalloc char[4];
        uint v = h;
        for (int i = 0; i < 4; i++)
        {
            buf[i] = letters[(int)(v % (uint)letters.Length)];
            v /= (uint)letters.Length;
        }
        return new string(buf);
    }
}
