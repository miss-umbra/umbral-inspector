using System.ComponentModel.DataAnnotations;

namespace UmbraInspector.Database;

public class Retainer
{
    [Key, Required]
    public ulong LocalContentId { get; set; }

    [MaxLength(32), Required]
    public string? Name { get; set; }

    [Required]
    public ushort WorldId { get; set; }

    [Required]
    public ulong OwnerLocalContentId { get; set; }

    public long FirstSeenAt { get; set; }

    public long LastSeenAt { get; set; }
}
