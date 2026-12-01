using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace UmbraInspector.Handlers;

internal sealed class PeepingTomHandler : IDisposable
{
    private const long PollIntervalMs = 200;
    private const long PerPlayerSoundDebounceMs = 2000;
    private const int RecentWindowMinutes = 10;
    private const int InternalHistoryCap = 200;

    private static PeepingTomHandler? _instance;
    public static PeepingTomHandler? Instance => _instance;

    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly IPlayerState _playerState;
    private readonly IObjectTable _objectTable;
    private readonly ICondition _condition;
    private readonly SoundPlayerService _soundPlayer;

    private readonly object _lock = new();
    private readonly List<TargeterEntry> _history = new();
    private readonly Queue<DateTime> _recentTargetEvents = new();
    private readonly HashSet<ulong> _activeTargeterIds = new();
    private readonly Dictionary<ulong, long> _lastSoundTickByCid = new();

    private long _lastPollTick;

    public PeepingTomHandler(
        IFramework framework,
        IClientState clientState,
        IPlayerState playerState,
        IObjectTable objectTable,
        ICondition condition,
        SoundPlayerService soundPlayer)
    {
        _instance = this;
        _framework = framework;
        _clientState = clientState;
        _playerState = playerState;
        _objectTable = objectTable;
        _condition = condition;
        _soundPlayer = soundPlayer;

        _framework.Update += OnFrameworkUpdate;
        _clientState.Logout += OnLogout;
    }

    public bool IsInCombat => _condition[ConditionFlag.InCombat];

    public bool IsInInstance =>
        _condition[ConditionFlag.BoundByDuty] ||
        _condition[ConditionFlag.BoundByDuty56] ||
        _condition[ConditionFlag.BoundByDuty95];

    public bool IsInCutscene =>
        _condition[ConditionFlag.WatchingCutscene] ||
        _condition[ConditionFlag.WatchingCutscene78] ||
        _condition[ConditionFlag.OccupiedInCutSceneEvent];

    public bool ShouldDrawWindow(bool showInCombat, bool showInInstance, bool showInCutscene)
    {
        if (IsInCutscene && !showInCutscene)
            return false;
        if (IsInInstance && !showInInstance)
            return false;
        if (IsInCombat && !showInCombat)
            return false;
        return true;
    }

    public void TestSound()
    {
        _soundPlayer.PlayTargetSound(Plugin.Instance.Configuration.PeepingTomSoundVolume);
    }

    public void ClearSessionHistory()
    {
        lock (_lock)
        {
            _history.Clear();
            _recentTargetEvents.Clear();
            _activeTargeterIds.Clear();
            _lastSoundTickByCid.Clear();
        }
    }

    public (int ActiveCount, int Recent10MinCount, List<TargeterEntry> Entries) GetSnapshot(int maxEntries)
    {
        DateTime cutoff = DateTime.Now.AddMinutes(-RecentWindowMinutes);
        var config = Plugin.Instance.Configuration;

        lock (_lock)
        {
            while (_recentTargetEvents.Count > 0 && _recentTargetEvents.Peek() < cutoff)
                _recentTargetEvents.Dequeue();

            int active = 0;
            var result = new List<TargeterEntry>(Math.Min(maxEntries, _history.Count));

            for (int i = 0; i < _history.Count; i++)
            {
                var entry = _history[i];
                if (IsEntryFiltered(entry, config))
                    continue;

                if (entry.IsCurrentlyTargeting)
                    active++;

                if (result.Count < maxEntries)
                    result.Add(entry);
            }

            return (active, _recentTargetEvents.Count, result);
        }
    }

    private void OnLogout(int type, int code)
    {
        ClearSessionHistory();
    }

    private unsafe void OnFrameworkUpdate(IFramework framework)
    {
        long nowTick = Environment.TickCount64;
        if (nowTick - _lastPollTick < PollIntervalMs)
            return;
        _lastPollTick = nowTick;

        if (!_clientState.IsLoggedIn)
        {
            if (_activeTargeterIds.Count > 0)
            {
                lock (_lock)
                {
                    _activeTargeterIds.Clear();
                    for (int i = 0; i < _history.Count; i++)
                        _history[i].IsCurrentlyTargeting = false;
                }
            }
            return;
        }

        var localPlayer = _objectTable.LocalPlayer;
        if (localPlayer == null)
            return;

        ulong localGameObjId = localPlayer.GameObjectId;
        ulong localCid = _playerState.ContentId;
        var config = Plugin.Instance.Configuration;

        GroupManager* groupManager = GroupManager.Instance();
        InfoProxyBlacklist* blacklist = InfoProxyBlacklist.Instance();

        var currentTargeting = new HashSet<ulong>();
        bool shouldPlaySound = false;
        DateTime nowLocal = DateTime.Now;
        DateTime cutoff = nowLocal.AddMinutes(-RecentWindowMinutes);

        lock (_lock)
        {
            foreach (var obj in _objectTable)
            {
                if (obj is not IPlayerCharacter pc)
                    continue;

                if (pc.GameObjectId == localGameObjId)
                    continue;

                if (pc.TargetObjectId != localGameObjId)
                    continue;

                var bc = (Character*)pc.Address;
                if (bc == null || bc->ContentId == 0 || bc->ContentId == localCid)
                    continue;

                ulong cid = bc->ContentId;
                ulong accId = bc->AccountId;
                uint entityId = pc.EntityId;

                bool isParty = (pc.StatusFlags & StatusFlags.PartyMember) != 0
                    || (groupManager != null && groupManager->MainGroup.IsEntityIdInParty(entityId));
                bool isAlliance = (pc.StatusFlags & StatusFlags.AllianceMember) != 0
                    || (groupManager != null && groupManager->MainGroup.IsEntityIdInAlliance(entityId));
                bool isInCombat = (pc.StatusFlags & StatusFlags.InCombat) != 0;
                bool isBlacklisted = blacklist != null
                    && blacklist->GetBlockResultType(accId, cid) != InfoProxyBlacklist.BlockResultType.NotBlocked;

                if ((config.PeepingTomFilterPartyMembers && isParty) ||
                    (config.PeepingTomFilterAllianceMembers && isAlliance) ||
                    (config.PeepingTomFilterInCombat && isInCombat) ||
                    (config.PeepingTomFilterBlacklisted && isBlacklisted))
                {
                    continue;
                }

                currentTargeting.Add(cid);

                bool isNewTargetEvent = !_activeTargeterIds.Contains(cid);
                string name = bc->NameString;
                ushort homeWorld = bc->HomeWorld;
                string worldName = Utils.GetWorldName(homeWorld);
                string fcTag = pc.CompanyTag.TextValue.Trim();

                PersistenceContext._playerCache.TryGetValue(cid, out var cachedPlayer);
                PersistenceContext._playerCategoriesCache.TryGetValue(cid, out var categories);
                if (string.IsNullOrEmpty(fcTag) && cachedPlayer != null && !string.IsNullOrEmpty(cachedPlayer.FreeCompanyTag))
                    fcTag = cachedPlayer.FreeCompanyTag;

                uint customColor = cachedPlayer?.CustomColor ?? 0;
                uint effectiveColorId = customColor != 0
                    ? customColor
                    : (categories?.FirstOrDefault(c => c.Color != 0)?.Color ?? 0);
                Vector4 defaultColor = new(0.950f, 0.942f, 0.980f, 1.0f);
                Vector4 nameColor = effectiveColorId != 0
                    ? Utils.GetUiColor(effectiveColorId, defaultColor)
                    : defaultColor;

                string? effectiveIcon = !string.IsNullOrEmpty(cachedPlayer?.CustomIcon)
                    ? cachedPlayer!.CustomIcon
                    : categories?.FirstOrDefault(c => !string.IsNullOrEmpty(c.Icon))?.Icon;

                int existingIdx = -1;
                for (int i = 0; i < _history.Count; i++)
                {
                    if (_history[i].ContentId == cid)
                    {
                        existingIdx = i;
                        break;
                    }
                }

                if (isNewTargetEvent)
                {
                    _recentTargetEvents.Enqueue(nowLocal);

                    var entry = new TargeterEntry
                    {
                        ContentId = cid,
                        EntityId = entityId,
                        Name = name,
                        HomeWorldId = homeWorld,
                        WorldName = worldName,
                        FcTag = fcTag,
                        TargetedAt = nowLocal,
                        IsCurrentlyTargeting = true,
                        IsPartyMember = isParty,
                        IsAllianceMember = isAlliance,
                        IsInCombat = isInCombat,
                        IsBlacklisted = isBlacklisted,
                        NameColor = nameColor,
                        EffectiveIcon = effectiveIcon,
                    };

                    if (existingIdx >= 0)
                        _history.RemoveAt(existingIdx);

                    _history.Insert(0, entry);

                    int cap = Math.Max(InternalHistoryCap, config.PeepingTomMaxHistory);
                    if (_history.Count > cap)
                        _history.RemoveRange(cap, _history.Count - cap);

                    if (config.PeepingTomSoundEnabled)
                    {
                        if (!_lastSoundTickByCid.TryGetValue(cid, out long lastSoundTick) ||
                            (nowTick - lastSoundTick) >= PerPlayerSoundDebounceMs)
                        {
                            _lastSoundTickByCid[cid] = nowTick;
                            shouldPlaySound = true;
                        }
                    }
                }
                else if (existingIdx >= 0)
                {
                    var existing = _history[existingIdx];
                    existing.EntityId = entityId;
                    existing.IsCurrentlyTargeting = true;
                    existing.IsPartyMember = isParty;
                    existing.IsAllianceMember = isAlliance;
                    existing.IsInCombat = isInCombat;
                    existing.IsBlacklisted = isBlacklisted;
                    existing.NameColor = nameColor;
                    existing.EffectiveIcon = effectiveIcon;
                    if (!string.IsNullOrEmpty(fcTag))
                        existing.FcTag = fcTag;
                }
            }

            for (int i = 0; i < _history.Count; i++)
            {
                if (!currentTargeting.Contains(_history[i].ContentId))
                    _history[i].IsCurrentlyTargeting = false;
            }

            _activeTargeterIds.Clear();
            foreach (ulong cid in currentTargeting)
                _activeTargeterIds.Add(cid);

            while (_recentTargetEvents.Count > 0 && _recentTargetEvents.Peek() < cutoff)
                _recentTargetEvents.Dequeue();
        }

        if (shouldPlaySound)
            _soundPlayer.PlayTargetSound(config.PeepingTomSoundVolume);
    }

    private static bool IsEntryFiltered(TargeterEntry entry, Configuration config)
    {
        if (config.PeepingTomFilterPartyMembers && entry.IsPartyMember)
            return true;
        if (config.PeepingTomFilterAllianceMembers && entry.IsAllianceMember)
            return true;
        if (config.PeepingTomFilterInCombat && entry.IsInCombat)
            return true;
        if (config.PeepingTomFilterBlacklisted && entry.IsBlacklisted)
            return true;
        return false;
    }

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
        _clientState.Logout -= OnLogout;
        ClearSessionHistory();
        if (ReferenceEquals(_instance, this))
            _instance = null;
    }

    internal sealed class TargeterEntry
    {
        public ulong ContentId { get; init; }
        public uint EntityId { get; set; }
        public required string Name { get; init; }
        public ushort HomeWorldId { get; init; }
        public required string WorldName { get; init; }
        public string FcTag { get; set; } = string.Empty;
        public DateTime TargetedAt { get; set; }
        public bool IsCurrentlyTargeting { get; set; }
        public bool IsPartyMember { get; set; }
        public bool IsAllianceMember { get; set; }
        public bool IsInCombat { get; set; }
        public bool IsBlacklisted { get; set; }
        public Vector4 NameColor { get; set; }
        public string? EffectiveIcon { get; set; }
    }
}
