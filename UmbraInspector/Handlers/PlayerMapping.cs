using UmbraInspector.Models;

namespace UmbraInspector.Handlers;

internal sealed class PlayerMapping
{
    public required ulong? AccountId { get; init; }
    public required ulong ContentId { get; init; }
    public required string PlayerName { get; init; } = string.Empty;
    public ushort? HomeWorldId { get; init; }
    public ushort? CurrentWorldId { get; init; }
    public string? FcTag { get; init; }
    public ushort? TerritoryId { get; init; }
    public string? PlayerPos { get; init; }
    public byte? JobId { get; init; }
    public byte? JobLevel { get; init; }
    public bool InParty { get; init; }
    public PlayerCustomization? Customization { get; init; }
    public long Timestamp { get; init; } = Tools.UnixTime;
}
