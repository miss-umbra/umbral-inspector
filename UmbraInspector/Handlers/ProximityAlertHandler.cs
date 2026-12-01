using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using System.Numerics;
using UmbraInspector.GUI;

namespace UmbraInspector.Handlers;

/// <summary>
/// Evaluates nearby players for proximity alerts (category-based + per-player overrides)
/// as well as live name change and homeworld transfer alerts.
/// </summary>
internal sealed class ProximityAlertHandler : IDisposable
{
    private const uint OpenProfileLinkCommandId = 1;

    private readonly IChatGui _chatGui;
    private readonly DalamudLinkPayload _openProfileLinkPayload;
    private readonly ConcurrentDictionary<ulong, long> _lastAlertUnix = new();
    private readonly ConcurrentDictionary<ulong, long> _lastIdentityAlertUnix = new();
    private readonly ConcurrentDictionary<string, ulong> _recentLinkTargets = new(StringComparer.OrdinalIgnoreCase);

    public ProximityAlertHandler(IChatGui chatGui)
    {
        _chatGui = chatGui;
        _openProfileLinkPayload = _chatGui.AddChatLinkHandler(OpenProfileLinkCommandId, OnChatLinkClicked);
    }

    public void ProcessNearbyPlayers(IReadOnlyList<PlayerMapping> mappings, ulong localContentId)
    {
        var config = Plugin.Instance.Configuration;
        if (!config.EnableProximityAlerts && !config.AlertOnNameChange && !config.AlertOnWorldTransfer)
            return;

        long now = Tools.UnixTime;
        int cooldown = Math.Max(15, config.ProximityAlertCooldownSeconds);

        for (int i = 0; i < mappings.Count; i++)
        {
            var m = mappings[i];
            if (m.ContentId == 0 || m.ContentId == localContentId || string.IsNullOrEmpty(m.PlayerName))
                continue;

            if (!PersistenceContext._playerCache.TryGetValue(m.ContentId, out var cached))
                continue;

            // 1. Live Name Change / Homeworld Transfer alerts
            if (config.AlertOnNameChange && !string.IsNullOrEmpty(cached.Name)
                && !string.Equals(cached.Name, m.PlayerName, StringComparison.Ordinal))
            {
                if (TryClaimCooldown(_lastIdentityAlertUnix, m.ContentId, now, 120))
                {
                    string worldName = m.HomeWorldId.HasValue ? Utils.GetWorldName(m.HomeWorldId.Value) : "Unknown";
                    EmitLinkedAlert(
                        m.ContentId,
                        m.PlayerName,
                        worldName,
                        prefix: $"Name Change: {Anonymizer.PlayerName(cached.Name)} -> ",
                        suffix: string.Empty);
                }
            }

            if (config.AlertOnWorldTransfer && cached.HomeWorldId is > 0 && m.HomeWorldId is > 0 and < 65535
                && cached.HomeWorldId.Value != m.HomeWorldId.Value)
            {
                if (TryClaimCooldown(_lastIdentityAlertUnix, m.ContentId, now, 120))
                {
                    string oldWorld = Utils.GetWorldName(cached.HomeWorldId.Value);
                    string newWorld = Utils.GetWorldName(m.HomeWorldId.Value);
                    EmitLinkedAlert(
                        m.ContentId,
                        m.PlayerName,
                        newWorld,
                        prefix: "World Transfer: ",
                        suffix: $" moved {oldWorld} -> {newWorld}");
                }
            }

            // 2. Proximity alert (with per-player override: 0 = Inherit, 1 = Force On, 2 = Force Off)
            if (!config.EnableProximityAlerts)
                continue;

            if (cached.ProximityAlertOverride == 2)
                continue;

            string? matchedCategory = null;
            ushort alertColor = 0;

            if (PersistenceContext._playerCategoriesCache.TryGetValue(m.ContentId, out var cats))
            {
                for (int c = 0; c < cats.Count; c++)
                {
                    if (cats[c].ProximityAlert)
                    {
                        matchedCategory = cats[c].Name;
                        if (cats[c].Color is > 0 and <= ushort.MaxValue)
                            alertColor = (ushort)cats[c].Color;
                        break;
                    }
                }
            }

            bool shouldAlert = cached.ProximityAlertOverride == 1 || matchedCategory != null;
            if (!shouldAlert)
                continue;

            if (!TryClaimCooldown(_lastAlertUnix, m.ContentId, now, cooldown))
                continue;

            if (cached.CustomColor is > 0 and <= ushort.MaxValue)
                alertColor = (ushort)cached.CustomColor;

            string homeWorld = m.HomeWorldId.HasValue ? Utils.GetWorldName(m.HomeWorldId.Value) : "Unknown";
            string partyTag = m.InParty ? " [Party]" : string.Empty;
            string reason = matchedCategory != null ? $"[{matchedCategory}] " : string.Empty;

            EmitLinkedAlert(
                m.ContentId,
                m.PlayerName,
                homeWorld,
                prefix: reason,
                suffix: $"{partyTag} is nearby.",
                alertColor);
        }
    }

    private void EmitLinkedAlert(
        ulong contentId,
        string playerName,
        string homeWorld,
        string prefix,
        string suffix,
        ushort highlightColor = 0)
    {
        string dispName = Anonymizer.PlayerName(playerName);
        _recentLinkTargets[MakeLinkKey(dispName, homeWorld)] = contentId;

        var config = Plugin.Instance.Configuration;
        if (config.ProximityAlertToast)
        {
            char worldIcon = SeIconChar.CrossWorld.ToIconChar();
            string toastMsg = $"{prefix}{dispName}{worldIcon}{homeWorld}{suffix}";
            Vector4? accentColor = highlightColor > 0
                ? Utils.GetUiColor(highlightColor, new Vector4(0.545f, 0.445f, 0.700f, 1f))
                : null;
            ToastPill.Show(
                toastMsg,
                onClick: () => Plugin.Instance.OpenDetailsWindow(contentId),
                accentColor: accentColor);
        }

        if (config.ProximityAlertChat)
        {
            var sb = new SeStringBuilder();
            sb.AddUiForeground(541).AddText("[Umbral Inspector] ").AddUiForegroundOff();

            if (!string.IsNullOrEmpty(prefix))
            {
                if (highlightColor > 0)
                    sb.AddUiForeground(highlightColor).AddText(prefix).AddUiForegroundOff();
                else
                    sb.AddText(prefix);
            }

            sb.Add(_openProfileLinkPayload);
            if (highlightColor > 0)
                sb.AddUiForeground(highlightColor);
            sb.AddText(dispName);
            sb.AddIcon(BitmapFontIcon.CrossWorld);
            sb.AddText(homeWorld);
            if (highlightColor > 0)
                sb.AddUiForegroundOff();
            sb.Add(RawPayload.LinkTerminator);

            if (!string.IsNullOrEmpty(suffix))
            {
                if (highlightColor > 0)
                    sb.AddUiForeground(highlightColor).AddText(suffix).AddUiForegroundOff();
                else
                    sb.AddText(suffix);
            }

            _chatGui.Print(sb.Build());
        }
    }

    private void OnChatLinkClicked(uint commandId, SeString linkText)
    {
        if (commandId != OpenProfileLinkCommandId || linkText == null)
            return;

        string playerName = string.Empty;
        string homeWorld = string.Empty;
        bool seenWorldIcon = false;

        foreach (var payload in linkText.Payloads)
        {
            if (payload is IconPayload icon && icon.Icon == BitmapFontIcon.CrossWorld)
            {
                seenWorldIcon = true;
            }
            else if (payload is TextPayload text && !string.IsNullOrEmpty(text.Text))
            {
                if (!seenWorldIcon)
                    playerName += text.Text;
                else
                    homeWorld += text.Text;
            }
        }

        playerName = playerName.Trim();
        homeWorld = homeWorld.Trim();

        if (!seenWorldIcon)
        {
            char worldIcon = SeIconChar.CrossWorld.ToIconChar();
            int idx = playerName.IndexOf(worldIcon);
            if (idx >= 0)
            {
                homeWorld = playerName[(idx + 1)..].Trim();
                playerName = playerName[..idx].Trim();
            }
        }

        if (string.IsNullOrEmpty(playerName))
            return;

        if (_recentLinkTargets.TryGetValue(MakeLinkKey(playerName, homeWorld), out ulong cid) && cid != 0)
        {
            Plugin.Instance.OpenDetailsWindow(cid);
            return;
        }

        // Fallback lookup in local player cache (e.g. clicking an older chat link)
        ulong fallbackCid = 0;
        long fallbackLastSeen = -1;
        foreach (var (cachedCid, cached) in PersistenceContext._playerCache)
        {
            if (!string.Equals(cached.Name, playerName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrEmpty(homeWorld) && cached.HomeWorldId.HasValue)
            {
                string cachedWorld = Utils.GetWorldName(cached.HomeWorldId.Value);
                if (string.Equals(cachedWorld, homeWorld, StringComparison.OrdinalIgnoreCase))
                {
                    Plugin.Instance.OpenDetailsWindow(cachedCid);
                    return;
                }
            }

            if (cached.LastSeenAt > fallbackLastSeen)
            {
                fallbackLastSeen = cached.LastSeenAt;
                fallbackCid = cachedCid;
            }
        }

        if (fallbackCid != 0)
            Plugin.Instance.OpenDetailsWindow(fallbackCid);
    }

    private static string MakeLinkKey(string playerName, string homeWorld) => $"{playerName}|{homeWorld}";

    private static bool TryClaimCooldown(ConcurrentDictionary<ulong, long> map, ulong contentId, long now, int cooldownSeconds)
    {
        if (map.TryGetValue(contentId, out long last) && (now - last) < cooldownSeconds)
            return false;

        map[contentId] = now;
        return true;
    }

    public void Dispose()
    {
        _chatGui.RemoveChatLinkHandler(OpenProfileLinkCommandId);
        _lastAlertUnix.Clear();
        _lastIdentityAlertUnix.Clear();
        _recentLinkTargets.Clear();
    }
}
