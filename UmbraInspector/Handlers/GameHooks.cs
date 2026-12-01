using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Dalamud.Hooking;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Dalamud.Utility.Signatures;
using Microsoft.Extensions.Logging;
using static FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList.CharacterData;

namespace UmbraInspector.Handlers;

internal sealed unsafe class GameHooks : IDisposable
{
    private readonly ILogger<GameHooks> _logger;
    private readonly PersistenceContext _persistenceContext;

    /// <summary>
    /// Processes the content id to character name packet, seen e.g. when you hover an item to retrieve the
    /// crafter's signature.
    /// </summary>
    private delegate int CharacterNameResultDelegate(nint a1, ulong contentId, char* playerName);

    private delegate nint SocialListResultDelegate(nint a1, nint dataPtr);

#pragma warning disable CS0649
    [Signature("40 53 48 83 EC 20 48 8B  D9 33 C9 45 33 C9", DetourName = nameof(ProcessCharacterNameResult), Fallibility = Fallibility.Fallible)]
    private Hook<CharacterNameResultDelegate>? CharacterNameResultHook { get; init; }

    // Signature adapted from https://github.com/LittleNightmare/UsedName
    [Signature("48 89 5C 24 10 56 48 83 EC 20 48 ?? ?? ?? ?? ?? ?? 48 8B F2 E8 ?? ?? ?? ?? 48 8B D8",
        DetourName = nameof(ProcessSocialListResult), Fallibility = Fallibility.Fallible)]
    private Hook<SocialListResultDelegate>? SocialListResultHook { get; init; }
#pragma warning restore CS0649

    public GameHooks(
        ILogger<GameHooks> logger,
        PersistenceContext persistenceContext,
        IGameInteropProvider gameInteropProvider)
    {
        _logger = logger;
        _persistenceContext = persistenceContext;

        _logger.LogDebug("Initializing game hooks");
        try
        {
            gameInteropProvider.InitializeFromAttributes(this);
            if (CharacterNameResultHook != null)
                CharacterNameResultHook.Enable();
            else
                _logger.LogWarning("CharacterNameResultHook signature could not be resolved for this game version.");

            if (SocialListResultHook != null)
                SocialListResultHook.Enable();
            else
                _logger.LogWarning("SocialListResultHook signature could not be resolved for this game version.");
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Failed to initialize one or more optional game hooks");
        }

        _logger.LogDebug("Game hooks initialization complete");
    }

    private int ProcessCharacterNameResult(nint a1, ulong contentId, char* playerName)
    {
        try
        {
            var mapping = new PlayerMapping
            {
                ContentId = contentId,
                AccountId = null,
                PlayerName = MemoryHelper.ReadString(new nint(playerName), Encoding.ASCII, 32),
                CurrentWorldId = (ushort?)PersistenceContext.GetCurrentWorld(),
                Timestamp = Tools.UnixTime,
            };

            if (!string.IsNullOrEmpty(mapping.PlayerName) && mapping.PlayerName.IsValidCharacterName(true))
            {
                _logger.LogTrace("Content id {ContentId} belongs to '{Name}'", mapping.ContentId, mapping.PlayerName);
                _ = Task.Run(() => _persistenceContext.HandleContentIdMappingAsync(new List<PlayerMapping> { mapping }));
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not process character name result");
        }

        return CharacterNameResultHook!.Original(a1, contentId, playerName);
    }

    private nint ProcessSocialListResult(nint a1, nint dataPtr)
    {
        try
        {
            var result = Marshal.PtrToStructure<SocialListResultPage>(dataPtr);
            List<PlayerMapping> mappings = new();
            ushort? currentWorldId = (ushort?)PersistenceContext.GetCurrentWorld();
            long unixNow = Tools.UnixTime;

            foreach (SocialListPlayer player in result.PlayerSpan)
            {
                if (player.ContentId == 0)
                    continue;

                ushort? homeWorldId = player.HomeWorldID != 0 && player.HomeWorldID != 65535 ? player.HomeWorldID : null;

                ushort? territoryId = player.TerritoryId != 0 ? player.TerritoryId : null;
                string rawFcTag = MemoryHelper.ReadString(new nint(player.FcTagBytes), Encoding.ASCII, 7).Trim();
                string? fcTag = !string.IsNullOrEmpty(rawFcTag)
                    ? rawFcTag
                    : (Utils.ShouldTrustEmptyFcTag(territoryId, homeWorldId, currentWorldId) ? string.Empty : null);

                var mapping = new PlayerMapping
                {
                    ContentId = player.ContentId,
                    AccountId = player.AccountId != 0 ? player.AccountId : null,
                    PlayerName = MemoryHelper.ReadString(new nint(player.CharacterName), Encoding.ASCII, 32),
                    HomeWorldId = homeWorldId,
                    CurrentWorldId = currentWorldId,
                    FcTag = fcTag,
                    TerritoryId = territoryId,
                    Timestamp = unixNow,
                };

                if (!string.IsNullOrEmpty(mapping.PlayerName))
                {
                    mappings.Add(mapping);
                }
            }

            if (mappings.Count > 0)
                _ = Task.Run(() => _persistenceContext.HandleContentIdMappingAsync(mappings));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not process social list result");
        }

        return SocialListResultHook!.Original(a1, dataPtr);
    }

    public void Dispose()
    {
        CharacterNameResultHook?.Dispose();
        SocialListResultHook?.Dispose();
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x420)]
    internal struct SocialListResultPage
    {
        [FieldOffset(0x10)] private fixed byte Players[10 * 0x70];

        public Span<SocialListPlayer> PlayerSpan => new(Unsafe.AsPointer(ref Players[0]), 10);
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x70, Pack = 1)]
    internal struct SocialListPlayer
    {
        [FieldOffset(0x00)] public readonly ulong ContentId;
        [FieldOffset(0x18)] public readonly ulong AccountId;
        [FieldOffset(0x24)] public ushort TerritoryId;
        [FieldOffset(0x28)] public byte GrandCompanyId;
        [FieldOffset(0x29)] public Language ClientLanguage;
        [FieldOffset(0x2A)] public LanguageMask Languages;
        [FieldOffset(0x2B)] public byte HasSearchComment;
        [FieldOffset(0x30)] public ulong OnlineStatusBytes;
        [FieldOffset(0x38)] public byte CurrentJobId;
        [FieldOffset(0x3A)] public ushort CurrentJobLevel;
        [FieldOffset(0x42)] public ushort HomeWorldID;
        [FieldOffset(0x44)] public fixed byte CharacterName[32];
        [FieldOffset(0x64)] public fixed byte FcTagBytes[7];
    }
}
