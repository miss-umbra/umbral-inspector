using System.ComponentModel.DataAnnotations;

namespace UmbraInspector.Database;

public class Player
{
    [Key, Required]
    public ulong LocalContentId { get; set; }

    [MaxLength(32), Required]
    public string? Name { get; set; }

    public ulong? AccountId { get; set; }

    public ushort? HomeWorldId { get; set; }

    [MaxLength(16)]
    public string? FreeCompanyTag { get; set; }

    public ulong? FreeCompanyId { get; set; }

    public string? Notes { get; set; }

    public uint CustomColor { get; set; }

    [MaxLength(16)]
    public string? CustomIcon { get; set; }

    /// <summary>0 = Inherit from categories, 1 = Force enable, 2 = Force disable</summary>
    public int ProximityAlertOverride { get; set; }

    [MaxLength(64)]
    public string? PSyncId { get; set; }

    public long FirstSeenAt { get; set; }

    public long LastSeenAt { get; set; }
}
