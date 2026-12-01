using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace UmbraInspector.Handlers;

internal sealed unsafe class CWLSHandler : IDisposable
{
    private const string AddonName = "CrossWorldLinkshell";

    private readonly ILogger<CWLSHandler> _logger;
    private readonly PersistenceContext _persistenceContext;
    private readonly IAddonLifecycle _addonLifecycle;

    public CWLSHandler(
        ILogger<CWLSHandler> logger,
        PersistenceContext persistenceContext,
        IAddonLifecycle addonLifecycle)
    {
        _logger = logger;
        _persistenceContext = persistenceContext;
        _addonLifecycle = addonLifecycle;

        _addonLifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, AddonName, PostRequestedUpdate);
    }

    private void PostRequestedUpdate(AddonEvent type, AddonArgs args)
    {
        CWLSOnUpdate((AgentCrossWorldLinkshell*)args.Addon.Address);
    }

    private void CWLSOnUpdate(AgentCrossWorldLinkshell* addon)
    {
        try
        {
            if (addon == null)
                return;

            List<PlayerMapping> mappings = new();
            long unixNow = Tools.UnixTime;

            if (InfoProxyCrossWorldLinkshellMember.Instance() != null
                && AgentCrossWorldLinkshell.Instance() != null
                && InfoProxyCrossWorldLinkshell.Instance() != null)
            {
                foreach (var characterData in InfoProxyCrossWorldLinkshellMember.Instance()->CharDataSpan)
                {
                    if (characterData.ContentId == 0)
                        continue;

                    mappings.Add(new PlayerMapping
                    {
                        ContentId = characterData.ContentId,
                        AccountId = null,
                        PlayerName = characterData.NameString,
                        HomeWorldId = characterData.HomeWorld,
                        Timestamp = unixNow,
                    });
                }
            }

            if (mappings.Count > 0)
                _ = Task.Run(() => _persistenceContext.HandleContentIdMappingAsync(mappings));
        }
        catch (Exception e)
        {
            _logger.LogInformation(e, "CWLS update handling failed");
        }
    }

    public void Dispose()
    {
        _addonLifecycle.UnregisterListener(AddonEvent.PostRequestedUpdate, AddonName, PostRequestedUpdate);
    }
}
