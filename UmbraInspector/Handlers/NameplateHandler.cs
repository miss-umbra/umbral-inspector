using System;
using System.Collections.Generic;
using Dalamud.Game.Gui.NamePlate;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace UmbraInspector.Handlers;

/// <summary>
/// Customizes in-world player nameplates using Dalamud's INamePlateGui.
/// Explicitly colors ONLY the player's name via NameParts.TextWrap, leaving FC tags and titles untouched.
/// </summary>
internal sealed class NameplateHandler : IDisposable
{
    private static NameplateHandler? _instance;
    private readonly INamePlateGui _namePlateGui;
    private readonly IClientState _clientState;

    public NameplateHandler(INamePlateGui namePlateGui, IClientState clientState)
    {
        _instance = this;
        _namePlateGui = namePlateGui;
        _clientState = clientState;

        _namePlateGui.OnNamePlateUpdate += OnNamePlateUpdate;
        _namePlateGui.RequestRedraw();
    }

    public static void RequestRedraw()
    {
        _instance?._namePlateGui.RequestRedraw();
    }

    private unsafe void OnNamePlateUpdate(INamePlateUpdateContext context, IReadOnlyList<INamePlateUpdateHandler> handlers)
    {
        var config = Plugin.Instance.Configuration;
        bool anonymize = config.AnonymousMode;
        bool colorNames = config.EnableNameplateColoring
            && (config.NameplateColorInDuties || Utils.IsOpenWorldTerritory((ushort)_clientState.TerritoryType));

        if ((!colorNames && !anonymize) || !_clientState.IsLoggedIn)
            return;

        for (int i = 0; i < handlers.Count; i++)
        {
            var handler = handlers[i];
            if (handler.NamePlateKind != NamePlateKind.PlayerCharacter)
                continue;

            var player = handler.PlayerCharacter;
            if (player == null)
                continue;

            var bc = (Character*)player.Address;
            if (bc == null || bc->ContentId == 0)
                continue;

            if (anonymize)
            {
                string realName = bc->NameString;
                if (!string.IsNullOrWhiteSpace(realName))
                    handler.NameParts.Text = Anonymizer.PlayerName(realName);

                string realFc = player.CompanyTag.TextValue.Trim();
                if (!string.IsNullOrEmpty(realFc))
                    handler.FreeCompanyTagParts.Text = Anonymizer.FcTag(realFc);
            }

            if (!colorNames)
                continue;

            uint colorId = PersistenceContext.GetEffectiveColorId(bc->ContentId);
            if (colorId == 0 || colorId > ushort.MaxValue)
                continue;

            // Wrap ONLY NameParts.TextWrap so FC tags and titles remain completely untouched
            handler.NameParts.TextWrap = (
                new SeStringBuilder().AddUiForeground((ushort)colorId).Build(),
                new SeStringBuilder().AddUiForegroundOff().Build()
            );
        }
    }

    public void Dispose()
    {
        _namePlateGui.OnNamePlateUpdate -= OnNamePlateUpdate;
        _namePlateGui.RequestRedraw();
        if (ReferenceEquals(_instance, this))
            _instance = null;
    }
}
