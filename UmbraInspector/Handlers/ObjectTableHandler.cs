using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Microsoft.Extensions.Logging;
using UmbraInspector.Models;

namespace UmbraInspector.Handlers;

internal sealed class ObjectTableHandler : IDisposable
{
    private readonly IObjectTable _objectTable;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly IPlayerState _playerState;
    private readonly IPartyList _partyList;
    private readonly ILogger<ObjectTableHandler> _logger;
    private readonly PersistenceContext _persistenceContext;
    private readonly ProximityAlertHandler _proximityAlertHandler;

    private long _lastUpdate;
    private long _lastAnamnesisCheck;
    private const long AnamnesisCheckIntervalMs = 30_000;

    public ObjectTableHandler(
        IObjectTable objectTable,
        IFramework framework,
        IClientState clientState,
        IPlayerState playerState,
        IPartyList partyList,
        ILogger<ObjectTableHandler> logger,
        PersistenceContext persistenceContext,
        ProximityAlertHandler proximityAlertHandler)
    {
        _objectTable = objectTable;
        _framework = framework;
        _clientState = clientState;
        _playerState = playerState;
        _partyList = partyList;
        _logger = logger;
        _persistenceContext = persistenceContext;
        _proximityAlertHandler = proximityAlertHandler;

        _framework.Update += FrameworkUpdate;
    }

    private unsafe void FrameworkUpdate(IFramework framework)
    {
        long now = Environment.TickCount64;
        if (!_clientState.IsLoggedIn || now - _lastUpdate < Plugin.Instance.Configuration.ObjectTableRefreshInterval)
            return;

        _lastUpdate = now;

        if (!PersistenceContext.AnamnesisFound && (now - _lastAnamnesisCheck) >= AnamnesisCheckIntervalMs)
        {
            _lastAnamnesisCheck = now;
            _ = Task.Run(() =>
            {
                try
                {
                    var procs = Process.GetProcessesByName("Anamnesis");
                    if (procs.Length != 0)
                        PersistenceContext.AnamnesisFound = true;
                    for (int i = 0; i < procs.Length; i++)
                        procs[i].Dispose();
                }
                catch { }
            });
        }

        long unixNow = Tools.UnixTime;
        ushort territoryId = (ushort)_clientState.TerritoryType;
        ulong localContentId = _playerState.ContentId;

        HashSet<ulong>? partyContentIds = null;
        if (_partyList.Length > 0)
        {
            partyContentIds = new HashSet<ulong>();
            for (int i = 0; i < _partyList.Length; i++)
            {
                var member = _partyList[i];
                if (member != null && member.ContentId != 0)
                    partyContentIds.Add((ulong)member.ContentId);
            }
        }

        List<PlayerMapping> playerMappings = new();

        foreach (var obj in _objectTable)
        {
            if (obj is IPlayerCharacter playerChar)
            {
                var bc = (Character*)obj.Address;
                if (bc == null || bc->ContentId == 0)
                    continue;

                var customization = bc->DrawData.CustomizeData;
                string rawFcTag = playerChar.CompanyTag.TextValue.Trim();
                string? fcTag = !string.IsNullOrEmpty(rawFcTag)
                    ? rawFcTag
                    : (Utils.ShouldTrustEmptyFcTag(territoryId, bc->HomeWorld, bc->CurrentWorld) ? string.Empty : null);

                byte jobId = (byte)playerChar.ClassJob.RowId;
                byte jobLevel = playerChar.Level;
                bool inParty = partyContentIds != null && partyContentIds.Contains(bc->ContentId) && bc->ContentId != localContentId;

                playerMappings.Add(new PlayerMapping
                {
                    ContentId = bc->ContentId,
                    AccountId = bc->AccountId != 0 ? bc->AccountId : null,
                    PlayerName = bc->NameString,
                    HomeWorldId = bc->HomeWorld,
                    CurrentWorldId = bc->CurrentWorld,
                    FcTag = fcTag,
                    TerritoryId = territoryId,
                    PlayerPos = Utils.Vector3ToString(obj.Position),
                    JobId = jobId,
                    JobLevel = jobLevel,
                    InParty = inParty,
                    Customization = PersistenceContext.AnamnesisFound ? null : new PlayerCustomization
                    {
                        BodyType = customization.BodyType,
                        BustSize = customization.BustSize,
                        EyeShape = customization.EyeShape,
                        Face = customization.Face,
                        Height = customization.Height,
                        Jaw = customization.Jaw,
                        Mouth = customization.Mouth,
                        MuscleMass = customization.MuscleMass,
                        Nose = customization.Nose,
                        SkinColor = customization.SkinColor,
                        SmallIris = customization.SmallIris,
                        TailShape = customization.TailShape,
                        GenderRace = (byte)RaceEnumExtensions.CombinedRace((Gender)customization.Sex, (SubRace)customization.Tribe)
                    },
                    Timestamp = unixNow,
                });
            }
        }

        if (playerMappings.Count > 0)
        {
            _proximityAlertHandler.ProcessNearbyPlayers(playerMappings, localContentId);
            _ = Task.Run(() => _persistenceContext.HandleContentIdMappingAsync(playerMappings));
        }

        PSyncLogImporter.PollLiveEventLogIfNeeded();

#if DEBUG
        _logger.LogTrace("ObjectTable handling for {Count} players took {TimeMs}", playerMappings.Count, TimeSpan.FromMilliseconds(Environment.TickCount64 - now));
#endif
    }

    public void Dispose()
    {
        _framework.Update -= FrameworkUpdate;
    }
}
