using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Microsoft.Extensions.Logging;
using UmbraInspector.GUI;
using static UmbraInspector.Handlers.PersistenceContext;

namespace UmbraInspector.Handlers;

/// <summary>
/// Passively captures Free Company IDs, names, tags, metadata, and member associations
/// from in-game sources that expose FreeCompanyId:
/// 1. AgentInspect (when examining any player)
/// 2. AgentFreeCompanyProfile (when viewing any Free Company profile)
/// 3. InfoProxyFreeCompany + InfoProxyFreeCompanyMember (the local player's own FC and roster)
/// </summary>
internal sealed class FreeCompanyHandler : IDisposable
{
    private const long PollIntervalMs = 500;
    private const long LocalFcPollIntervalMs = 15_000;
    private const long DedupeWindowMs = 600_000; // 10 minutes

    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly IPlayerState _playerState;
    private readonly IObjectTable _objectTable;
    private readonly ILogger<FreeCompanyHandler> _logger;

    private long _lastPollTicks;
    private long _lastLocalFcPollTicks;
    private readonly ConcurrentDictionary<string, long> _recentObservations = new();

    public FreeCompanyHandler(
        IFramework framework,
        IClientState clientState,
        IPlayerState playerState,
        IObjectTable objectTable,
        ILogger<FreeCompanyHandler> logger)
    {
        _framework = framework;
        _clientState = clientState;
        _playerState = playerState;
        _objectTable = objectTable;
        _logger = logger;

        _framework.Update += OnFrameworkUpdate;
    }

    private unsafe void OnFrameworkUpdate(IFramework framework)
    {
        long now = Environment.TickCount64;
        if (!_clientState.IsLoggedIn || now - _lastPollTicks < PollIntervalMs)
            return;

        _lastPollTicks = now;

        try
        {
            PollAgentInspect(now);
            PollAgentFreeCompanyProfile(now);
            if (now - _lastLocalFcPollTicks >= LocalFcPollIntervalMs)
            {
                _lastLocalFcPollTicks = now;
                PollLocalFreeCompany(now);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error polling Free Company state");
        }
    }

    private static bool IsValidFreeCompanyId(ulong fcId) => (fcId >> 56) == 0x80;

    private unsafe void PollAgentInspect(long now)
    {
        var inspect = AgentInspect.Instance();
        if (inspect == null || !inspect->IsAgentActive())
            return;

        uint entityId = inspect->CurrentEntityId;
        long rawFcId = inspect->FreeCompany.Id;
        if (entityId == 0 || rawFcId == 0)
            return;

        // FFXIV Free Company IDs have top byte 0x80 (922.../923... on Lodestone, negative as Int64)
        ulong fcId = unchecked((ulong)rawFcId);
        if (!IsValidFreeCompanyId(fcId))
            return;
        string fcName = inspect->FreeCompany.GuildName.ToString().Trim();
        if (string.IsNullOrEmpty(fcName))
            return;

        int memberCount = inspect->FreeCompany.MemberCount;

        var obj = _objectTable.SearchByEntityId(entityId);
        if (obj is not IPlayerCharacter playerChar)
            return;

        var bc = (Character*)obj.Address;
        if (bc == null || bc->ContentId == 0)
            return;

        ulong contentId = bc->ContentId;
        string playerName = bc->NameString;
        ushort homeWorld = bc->HomeWorld;
        string fcTag = playerChar.CompanyTag.TextValue.Trim();

        string key = $"inspect:{contentId}:{fcId}:{fcName}:{fcTag}:{memberCount}";
        if (!ShouldRecord(key, now))
            return;

        var obs = new FreeCompanyObservation
        {
            FreeCompanyId = fcId,
            Name = fcName,
            Tag = fcTag,
            WorldId = homeWorld != 0 ? homeWorld : null,
            MemberCount = memberCount > 0 ? memberCount : null,
            Members =
            [
                new FreeCompanyMemberObservation
                {
                    ContentId = contentId,
                    PlayerName = playerName,
                    HomeWorldId = homeWorld,
                    FcTag = fcTag,
                }
            ],
        };

        DispatchObservation(obs);
    }

    private unsafe void PollAgentFreeCompanyProfile(long now)
    {
        var profile = AgentFreeCompanyProfile.Instance();
        if (profile == null || !profile->IsAgentActive())
            return;

        string fcName = profile->Name.ToString().Trim();
        string fcTag = profile->Tag.ToString().Trim();
        if (string.IsNullOrEmpty(fcName) && string.IsNullOrEmpty(fcTag))
            return;

        ushort worldId = profile->World;
        string master = profile->Master.ToString().Trim();
        int memberCount = profile->MemberCount;
        string slogan = profile->Slogan.ToString().Trim();
        string estateName = profile->EstateName.ToString().Trim();

        // Resolve real FreeCompanyId:
        // 1. Prefer AgentInspect.FreeCompany.Id when Examine is open for the same FC.
        // 2. Otherwise inspect AgentFreeCompanyProfile's 64-bit ID slots (0x30 UnkId2, 0x38 UnkId3, 0x40 UnkId4)
        //    for a genuine FFXIV FreeCompanyId (top byte 0x80, skipping 0x28 RequestId which is a transient handle).
        ulong knownFcId = 0;
        var inspect = AgentInspect.Instance();
        if (inspect != null && inspect->FreeCompany.Id != 0)
        {
            ulong candidateId = unchecked((ulong)inspect->FreeCompany.Id);
            string inspectFcName = inspect->FreeCompany.GuildName.ToString().Trim();
            if (IsValidFreeCompanyId(candidateId)
                && !string.IsNullOrEmpty(inspectFcName)
                && string.Equals(inspectFcName, fcName, StringComparison.Ordinal))
            {
                knownFcId = candidateId;
            }
        }

        if (knownFcId == 0)
        {
            byte* basePtr = (byte*)profile;
            ulong unk2 = *(ulong*)(basePtr + 0x30);
            ulong unk3 = *(ulong*)(basePtr + 0x38);
            ulong unk4 = *(ulong*)(basePtr + 0x40);

            if (IsValidFreeCompanyId(unk2))
                knownFcId = unk2;
            else if (IsValidFreeCompanyId(unk3))
                knownFcId = unk3;
            else if (IsValidFreeCompanyId(unk4))
                knownFcId = unk4;

            _logger.LogDebug(
                "CompanyProfile '{Name}' <{Tag}> ID slots: 0x28={Id0:X16} 0x30={Id1:X16} 0x38={Id2:X16} 0x40={Id3:X16} -> resolved={Resolved}",
                fcName, fcTag, *(ulong*)(basePtr + 0x28), unk2, unk3, unk4, knownFcId);
        }

        string key = $"profile:{knownFcId}:{fcName}:{fcTag}:{worldId}:{master}:{memberCount}:{estateName}:{slogan}";
        if (!ShouldRecord(key, now))
            return;

        if (knownFcId != 0)
        {
            var obs = new FreeCompanyObservation
            {
                FreeCompanyId = knownFcId,
                Name = fcName,
                Tag = fcTag,
                WorldId = worldId != 0 ? worldId : null,
                MasterName = master,
                MemberCount = memberCount > 0 ? memberCount : null,
                Slogan = slogan,
                EstateName = estateName,
            };
            DispatchObservation(obs);
        }
        else
        {
            DispatchMetadataEnrichment(
                fcName,
                fcTag,
                worldId != 0 ? worldId : null,
                master,
                memberCount > 0 ? memberCount : null,
                slogan,
                estateName);
        }
    }

    private unsafe void PollLocalFreeCompany(long now)
    {
        var fcProxy = InfoProxyFreeCompany.Instance();
        if (fcProxy == null || fcProxy->Id == 0)
            return;

        ulong fcId = fcProxy->Id;
        string fcName = fcProxy->NameString.Trim();
        ushort worldId = fcProxy->HomeWorldId;
        string master = fcProxy->MasterString.Trim();
        int totalMembers = fcProxy->TotalMembers;

        var localPlayer = _objectTable.LocalPlayer;
        string localFcTag = localPlayer?.CompanyTag.TextValue.Trim() ?? string.Empty;
        ulong localCid = _playerState.ContentId;

        var memberProxy = InfoProxyFreeCompanyMember.Instance();
        int rosterLen = (memberProxy != null && memberProxy->FreeCompanyId == fcId)
            ? memberProxy->CharDataSpan.Length
            : 0;

        string key = $"localfc:{fcId}:{fcName}:{localFcTag}:{master}:{totalMembers}:{rosterLen}";
        if (!ShouldRecord(key, now))
            return;

        var members = new List<FreeCompanyMemberObservation>(rosterLen + 1);
        if (localCid != 0 && localPlayer != null)
        {
            members.Add(new FreeCompanyMemberObservation
            {
                ContentId = localCid,
                PlayerName = localPlayer.Name.TextValue,
                HomeWorldId = (ushort)localPlayer.HomeWorld.RowId,
                FcTag = localFcTag,
            });
        }

        if (memberProxy != null && memberProxy->FreeCompanyId == fcId)
        {
            var span = memberProxy->CharDataSpan;
            for (int i = 0; i < span.Length; i++)
            {
                var entry = span[i];
                if (entry.ContentId == 0 || entry.ContentId == localCid)
                    continue;

                string memberTag = entry.FCTagString.Trim();
                if (string.IsNullOrEmpty(memberTag))
                    memberTag = localFcTag;

                members.Add(new FreeCompanyMemberObservation
                {
                    ContentId = entry.ContentId,
                    PlayerName = entry.NameString.Trim(),
                    HomeWorldId = entry.HomeWorld != 0 ? entry.HomeWorld : worldId,
                    FcTag = memberTag,
                });
            }
        }

        var obs = new FreeCompanyObservation
        {
            FreeCompanyId = fcId,
            Name = fcName,
            Tag = localFcTag,
            WorldId = worldId != 0 ? worldId : null,
            MasterName = master,
            MemberCount = totalMembers > 0 ? totalMembers : null,
            Members = members,
        };

        DispatchObservation(obs);
    }

    private bool ShouldRecord(string key, long now)
    {
        if (_recentObservations.TryGetValue(key, out long lastTicks) && (now - lastTicks) < DedupeWindowMs)
            return false;

        _recentObservations[key] = now;
        if (_recentObservations.Count > 500)
            _recentObservations.Clear();
        return true;
    }

    private static void DispatchObservation(FreeCompanyObservation obs)
    {
        _ = Task.Run(async () =>
        {
            await PersistenceContext.RecordFreeCompanyObservationAsync(obs).ConfigureAwait(false);
            MainWindow.Instance?.InvalidateFcTrackerCache();
        });
    }

    private static void DispatchMetadataEnrichment(
        string fcName,
        string fcTag,
        ushort? worldId,
        string master,
        int? memberCount,
        string slogan,
        string estateName)
    {
        _ = Task.Run(async () =>
        {
            await PersistenceContext.EnrichFreeCompanyMetadataAsync(
                fcName, fcTag, worldId, master, memberCount, slogan, estateName).ConfigureAwait(false);
            MainWindow.Instance?.InvalidateFcTrackerCache();
        });
    }

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
    }
}
