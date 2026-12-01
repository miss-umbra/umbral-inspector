using System;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Game.Network.Structures;
using Dalamud.Plugin.Services;
using Microsoft.Extensions.Logging;
using UmbraInspector.Database;

namespace UmbraInspector.Handlers;

internal sealed class MarketBoardOfferingsHandler : IDisposable
{
    private readonly IMarketBoard _marketBoard;
    private readonly ILogger<MarketBoardOfferingsHandler> _logger;
    private readonly IPlayerState _playerState;
    private readonly PersistenceContext _persistenceContext;

    public MarketBoardOfferingsHandler(
        IMarketBoard marketBoard,
        ILogger<MarketBoardOfferingsHandler> logger,
        IPlayerState playerState,
        PersistenceContext persistenceContext)
    {
        _marketBoard = marketBoard;
        _logger = logger;
        _playerState = playerState;
        _persistenceContext = persistenceContext;

        _marketBoard.OfferingsReceived += HandleOfferings;
    }

    public void Dispose()
    {
        _marketBoard.OfferingsReceived -= HandleOfferings;
    }

    private void HandleOfferings(IMarketBoardCurrentOfferings currentOfferings)
    {
        ushort worldId = (ushort)(_playerState.CurrentWorld.RowId);
        if (worldId == 0)
        {
            _logger.LogInformation("Skipping market board handler, current world unknown");
            return;
        }

        var updates = currentOfferings.ItemListings
            .Cast<MarketBoardCurrentOfferings.MarketBoardItemListing>()
            .DistinctBy(o => o.RetainerId)
            .Where(l => l.RetainerId != 0 && l.RetainerOwnerId != 0)
            .Select(l => new Retainer
            {
                LocalContentId = l.RetainerId,
                Name = l.RetainerName,
                WorldId = worldId,
                OwnerLocalContentId = l.RetainerOwnerId,
            })
            .ToList();

        if (updates.Count > 0)
            _ = Task.Run(() => _persistenceContext.HandleMarketBoardPage(updates));
    }
}
