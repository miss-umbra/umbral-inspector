using System.ComponentModel.DataAnnotations;

namespace UmbraInspector.Database;

public class PlayerNameHistory
{
    [Key]
    public long Id { get; set; }

    public ulong PlayerLocalContentId { get; set; }

    [MaxLength(32), Required]
    public string Name { get; set; } = string.Empty;

    public long CreatedAt { get; set; }
}

public class PlayerWorldHistory
{
    [Key]
    public long Id { get; set; }

    public ulong PlayerLocalContentId { get; set; }

    public ushort WorldId { get; set; }

    public long CreatedAt { get; set; }
}

public class PlayerAccountHistory
{
    [Key]
    public long Id { get; set; }

    public ulong PlayerLocalContentId { get; set; }

    public ulong AccountId { get; set; }

    public long FirstSeenAt { get; set; }

    public long LastSeenAt { get; set; }
}

public class PlayerFcHistory
{
    [Key]
    public long Id { get; set; }

    public ulong PlayerLocalContentId { get; set; }

    [MaxLength(16), Required]
    public string FcTag { get; set; } = string.Empty;

    public ulong? FreeCompanyId { get; set; }

    [MaxLength(64)]
    public string? FcName { get; set; }

    public long FirstSeenAt { get; set; }

    public long LastSeenAt { get; set; }
}

public class FreeCompany
{
    [Key]
    public ulong FreeCompanyId { get; set; }

    [MaxLength(64)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(16)]
    public string Tag { get; set; } = string.Empty;

    public ushort? WorldId { get; set; }

    [MaxLength(64)]
    public string? MasterName { get; set; }

    public int? MemberCount { get; set; }

    [MaxLength(256)]
    public string? Slogan { get; set; }

    [MaxLength(128)]
    public string? EstateName { get; set; }

    public long FirstSeenAt { get; set; }

    public long LastSeenAt { get; set; }
}

public class FreeCompanyNameHistory
{
    [Key]
    public long Id { get; set; }

    public ulong FreeCompanyId { get; set; }

    [MaxLength(64), Required]
    public string Name { get; set; } = string.Empty;

    public long CreatedAt { get; set; }
}

public class FreeCompanyTagHistory
{
    [Key]
    public long Id { get; set; }

    public ulong FreeCompanyId { get; set; }

    [MaxLength(16), Required]
    public string Tag { get; set; } = string.Empty;

    public long CreatedAt { get; set; }
}

public class Category
{
    [Key]
    public long Id { get; set; }

    [MaxLength(64), Required]
    public string Name { get; set; } = string.Empty;

    public int Rank { get; set; }

    public uint Color { get; set; }

    [MaxLength(16)]
    public string? Icon { get; set; }

    public bool ProximityAlert { get; set; }

    public bool Sticky { get; set; }
}

public class PlayerCategory
{
    [Key]
    public long Id { get; set; }

    public ulong PlayerLocalContentId { get; set; }

    public long CategoryId { get; set; }
}

public class Tag
{
    [Key]
    public long Id { get; set; }

    [MaxLength(64), Required]
    public string Name { get; set; } = string.Empty;

    public uint Color { get; set; }

    [MaxLength(16)]
    public string? Icon { get; set; }
}

public class PlayerTag
{
    [Key]
    public long Id { get; set; }

    public ulong PlayerLocalContentId { get; set; }

    public long TagId { get; set; }
}

public class ManualAltLink
{
    [Key]
    public long Id { get; set; }

    public ulong ContentIdA { get; set; }

    public ulong ContentIdB { get; set; }

    public long CreatedAt { get; set; }
}

public class PlayerTerritoryHistory
{
    [Key]
    public long Id { get; set; }

    public ulong PlayerLocalContentId { get; set; }

    public ushort TerritoryId { get; set; }

    public ushort? WorldId { get; set; }

    [MaxLength(64)]
    public string? PlayerPos { get; set; }

    public byte? JobId { get; set; }

    public byte? JobLevel { get; set; }

    public bool InParty { get; set; }

    public long FirstSeenAt { get; set; }

    public long LastSeenAt { get; set; }
}

public class PlayerCustomizationHistory
{
    [Key]
    public long Id { get; set; }

    public ulong PlayerLocalContentId { get; set; }

    public byte? BodyType { get; set; }
    public byte? GenderRace { get; set; }
    public byte? Height { get; set; }
    public byte? Face { get; set; }
    public byte? SkinColor { get; set; }
    public byte? Nose { get; set; }
    public byte? Jaw { get; set; }
    public byte? MuscleMass { get; set; }
    public byte? BustSize { get; set; }
    public byte? TailShape { get; set; }
    public byte? Mouth { get; set; }
    public byte? EyeShape { get; set; }
    public bool? SmallIris { get; set; }

    public long CreatedAt { get; set; }
}

public class RetainerNameHistory
{
    [Key]
    public long Id { get; set; }

    public ulong RetainerLocalContentId { get; set; }

    [MaxLength(32), Required]
    public string Name { get; set; } = string.Empty;

    public long CreatedAt { get; set; }
}

public class RetainerWorldHistory
{
    [Key]
    public long Id { get; set; }

    public ulong RetainerLocalContentId { get; set; }

    public ushort WorldId { get; set; }

    public long CreatedAt { get; set; }
}
