using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;

namespace UmbraInspector.Database;

internal sealed class RetainerTrackContext : DbContext
{
    public DbSet<Retainer> Retainers { get; set; } = null!;
    public DbSet<Player> Players { get; set; } = null!;
    public DbSet<PlayerNameHistory> PlayerNameHistories { get; set; } = null!;
    public DbSet<PlayerWorldHistory> PlayerWorldHistories { get; set; } = null!;
    public DbSet<PlayerAccountHistory> PlayerAccountHistories { get; set; } = null!;
    public DbSet<PlayerFcHistory> PlayerFcHistories { get; set; } = null!;
    public DbSet<FreeCompany> FreeCompanies { get; set; } = null!;
    public DbSet<FreeCompanyNameHistory> FreeCompanyNameHistories { get; set; } = null!;
    public DbSet<FreeCompanyTagHistory> FreeCompanyTagHistories { get; set; } = null!;
    public DbSet<Category> Categories { get; set; } = null!;
    public DbSet<PlayerCategory> PlayerCategories { get; set; } = null!;
    public DbSet<Tag> Tags { get; set; } = null!;
    public DbSet<PlayerTag> PlayerTags { get; set; } = null!;
    public DbSet<ManualAltLink> ManualAltLinks { get; set; } = null!;
    public DbSet<PlayerTerritoryHistory> PlayerTerritoryHistories { get; set; } = null!;
    public DbSet<PlayerCustomizationHistory> PlayerCustomizationHistories { get; set; } = null!;
    public DbSet<RetainerNameHistory> RetainerNameHistories { get; set; } = null!;
    public DbSet<RetainerWorldHistory> RetainerWorldHistories { get; set; } = null!;

    public RetainerTrackContext(DbContextOptions<RetainerTrackContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Player>().HasIndex(p => p.AccountId);
        modelBuilder.Entity<Player>().HasIndex(p => p.Name);
        modelBuilder.Entity<Player>().HasIndex(p => p.FreeCompanyId);

        modelBuilder.Entity<Retainer>().HasIndex(r => r.OwnerLocalContentId);
        modelBuilder.Entity<Retainer>().HasIndex(r => r.Name);
        modelBuilder.Entity<Retainer>().HasIndex(r => r.WorldId);

        modelBuilder.Entity<PlayerNameHistory>().HasIndex(h => h.PlayerLocalContentId);
        modelBuilder.Entity<PlayerWorldHistory>().HasIndex(h => h.PlayerLocalContentId);
        modelBuilder.Entity<PlayerAccountHistory>().HasIndex(h => h.PlayerLocalContentId);
        modelBuilder.Entity<PlayerAccountHistory>().HasIndex(h => h.AccountId);
        modelBuilder.Entity<PlayerFcHistory>().HasIndex(h => h.PlayerLocalContentId);
        modelBuilder.Entity<PlayerFcHistory>().HasIndex(h => h.FreeCompanyId);
        modelBuilder.Entity<FreeCompanyNameHistory>().HasIndex(h => h.FreeCompanyId);
        modelBuilder.Entity<FreeCompanyTagHistory>().HasIndex(h => h.FreeCompanyId);
        modelBuilder.Entity<Category>().HasIndex(c => c.Name).IsUnique();
        modelBuilder.Entity<PlayerCategory>().HasIndex(pc => pc.PlayerLocalContentId);
        modelBuilder.Entity<PlayerCategory>().HasIndex(pc => pc.CategoryId);
        modelBuilder.Entity<Tag>().HasIndex(t => t.Name).IsUnique();
        modelBuilder.Entity<PlayerTag>().HasIndex(pt => pt.PlayerLocalContentId);
        modelBuilder.Entity<PlayerTag>().HasIndex(pt => pt.TagId);
        modelBuilder.Entity<ManualAltLink>().HasIndex(m => new { m.ContentIdA, m.ContentIdB }).IsUnique();
        modelBuilder.Entity<ManualAltLink>().HasIndex(m => m.ContentIdB);
        modelBuilder.Entity<PlayerTerritoryHistory>().HasIndex(h => h.PlayerLocalContentId);
        modelBuilder.Entity<PlayerCustomizationHistory>().HasIndex(h => h.PlayerLocalContentId);
        modelBuilder.Entity<RetainerNameHistory>().HasIndex(h => h.RetainerLocalContentId);
        modelBuilder.Entity<RetainerWorldHistory>().HasIndex(h => h.RetainerLocalContentId);
    }

    public void InitializeSchema()
    {
        Database.OpenConnection();
        try
        {
            Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");

            Database.ExecuteSqlRaw("""
                CREATE TABLE IF NOT EXISTS "Players" (
                    "LocalContentId" INTEGER NOT NULL CONSTRAINT "PK_Players" PRIMARY KEY,
                    "Name" TEXT NOT NULL,
                    "AccountId" INTEGER NULL,
                    "HomeWorldId" INTEGER NULL,
                    "FirstSeenAt" INTEGER NOT NULL DEFAULT 0,
                    "LastSeenAt" INTEGER NOT NULL DEFAULT 0
                );
                """);

            Database.ExecuteSqlRaw("""
                CREATE TABLE IF NOT EXISTS "Retainers" (
                    "LocalContentId" INTEGER NOT NULL CONSTRAINT "PK_Retainers" PRIMARY KEY,
                    "Name" TEXT NOT NULL,
                    "WorldId" INTEGER NOT NULL,
                    "OwnerLocalContentId" INTEGER NOT NULL,
                    "FirstSeenAt" INTEGER NOT NULL DEFAULT 0,
                    "LastSeenAt" INTEGER NOT NULL DEFAULT 0
                );
                """);

            EnsureColumnExists("Players", "AccountId", "INTEGER NULL");
            EnsureColumnExists("Players", "HomeWorldId", "INTEGER NULL");
            EnsureColumnExists("Players", "FreeCompanyTag", "TEXT NULL");
            EnsureColumnExists("Players", "FreeCompanyId", "INTEGER NULL");
            EnsureColumnExists("Players", "Notes", "TEXT NULL");
            EnsureColumnExists("Players", "CustomColor", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists("Players", "CustomIcon", "TEXT NULL");
            EnsureColumnExists("Players", "ProximityAlertOverride", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists("Players", "PSyncId", "TEXT NULL");
            EnsureColumnExists("Players", "FirstSeenAt", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists("Players", "LastSeenAt", "INTEGER NOT NULL DEFAULT 0");

            EnsureColumnExists("Retainers", "FirstSeenAt", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists("Retainers", "LastSeenAt", "INTEGER NOT NULL DEFAULT 0");

            Database.ExecuteSqlRaw("""
                CREATE TABLE IF NOT EXISTS "PlayerNameHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerNameHistories" PRIMARY KEY AUTOINCREMENT,
                    "PlayerLocalContentId" INTEGER NOT NULL,
                    "Name" TEXT NOT NULL,
                    "CreatedAt" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "PlayerWorldHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerWorldHistories" PRIMARY KEY AUTOINCREMENT,
                    "PlayerLocalContentId" INTEGER NOT NULL,
                    "WorldId" INTEGER NOT NULL,
                    "CreatedAt" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "PlayerAccountHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerAccountHistories" PRIMARY KEY AUTOINCREMENT,
                    "PlayerLocalContentId" INTEGER NOT NULL,
                    "AccountId" INTEGER NOT NULL,
                    "FirstSeenAt" INTEGER NOT NULL DEFAULT 0,
                    "LastSeenAt" INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS "PlayerFcHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerFcHistories" PRIMARY KEY AUTOINCREMENT,
                    "PlayerLocalContentId" INTEGER NOT NULL,
                    "FcTag" TEXT NOT NULL,
                    "FreeCompanyId" INTEGER NULL,
                    "FcName" TEXT NULL,
                    "FirstSeenAt" INTEGER NOT NULL DEFAULT 0,
                    "LastSeenAt" INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS "FreeCompanies" (
                    "FreeCompanyId" INTEGER NOT NULL CONSTRAINT "PK_FreeCompanies" PRIMARY KEY,
                    "Name" TEXT NOT NULL DEFAULT '',
                    "Tag" TEXT NOT NULL DEFAULT '',
                    "WorldId" INTEGER NULL,
                    "MasterName" TEXT NULL,
                    "MemberCount" INTEGER NULL,
                    "Slogan" TEXT NULL,
                    "EstateName" TEXT NULL,
                    "FirstSeenAt" INTEGER NOT NULL DEFAULT 0,
                    "LastSeenAt" INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS "FreeCompanyNameHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_FreeCompanyNameHistories" PRIMARY KEY AUTOINCREMENT,
                    "FreeCompanyId" INTEGER NOT NULL,
                    "Name" TEXT NOT NULL,
                    "CreatedAt" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "FreeCompanyTagHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_FreeCompanyTagHistories" PRIMARY KEY AUTOINCREMENT,
                    "FreeCompanyId" INTEGER NOT NULL,
                    "Tag" TEXT NOT NULL,
                    "CreatedAt" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "Categories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Categories" PRIMARY KEY AUTOINCREMENT,
                    "Name" TEXT NOT NULL,
                    "Rank" INTEGER NOT NULL DEFAULT 0,
                    "Color" INTEGER NOT NULL DEFAULT 0,
                    "Icon" TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS "PlayerCategories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerCategories" PRIMARY KEY AUTOINCREMENT,
                    "PlayerLocalContentId" INTEGER NOT NULL,
                    "CategoryId" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "Tags" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Tags" PRIMARY KEY AUTOINCREMENT,
                    "Name" TEXT NOT NULL,
                    "Color" INTEGER NOT NULL DEFAULT 5,
                    "Icon" TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS "PlayerTags" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerTags" PRIMARY KEY AUTOINCREMENT,
                    "PlayerLocalContentId" INTEGER NOT NULL,
                    "TagId" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "ManualAltLinks" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_ManualAltLinks" PRIMARY KEY AUTOINCREMENT,
                    "ContentIdA" INTEGER NOT NULL,
                    "ContentIdB" INTEGER NOT NULL,
                    "CreatedAt" INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS "PlayerTerritoryHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerTerritoryHistories" PRIMARY KEY AUTOINCREMENT,
                    "PlayerLocalContentId" INTEGER NOT NULL,
                    "TerritoryId" INTEGER NOT NULL,
                    "WorldId" INTEGER NULL,
                    "PlayerPos" TEXT NULL,
                    "FirstSeenAt" INTEGER NOT NULL,
                    "LastSeenAt" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "PlayerCustomizationHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerCustomizationHistories" PRIMARY KEY AUTOINCREMENT,
                    "PlayerLocalContentId" INTEGER NOT NULL,
                    "BodyType" INTEGER NULL,
                    "GenderRace" INTEGER NULL,
                    "Height" INTEGER NULL,
                    "Face" INTEGER NULL,
                    "SkinColor" INTEGER NULL,
                    "Nose" INTEGER NULL,
                    "Jaw" INTEGER NULL,
                    "MuscleMass" INTEGER NULL,
                    "BustSize" INTEGER NULL,
                    "TailShape" INTEGER NULL,
                    "Mouth" INTEGER NULL,
                    "EyeShape" INTEGER NULL,
                    "SmallIris" INTEGER NULL,
                    "CreatedAt" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "RetainerNameHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_RetainerNameHistories" PRIMARY KEY AUTOINCREMENT,
                    "RetainerLocalContentId" INTEGER NOT NULL,
                    "Name" TEXT NOT NULL,
                    "CreatedAt" INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS "RetainerWorldHistories" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_RetainerWorldHistories" PRIMARY KEY AUTOINCREMENT,
                    "RetainerLocalContentId" INTEGER NOT NULL,
                    "WorldId" INTEGER NOT NULL,
                    "CreatedAt" INTEGER NOT NULL
                );
                """);

            EnsureColumnExists("PlayerFcHistories", "FreeCompanyId", "INTEGER NULL");
            EnsureColumnExists("PlayerFcHistories", "FcName", "TEXT NULL");
            EnsureColumnExists("Categories", "Color", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists("Categories", "Icon", "TEXT NULL");
            EnsureColumnExists("Categories", "ProximityAlert", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists("Categories", "Sticky", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists("Tags", "Icon", "TEXT NULL");
            EnsureColumnExists("PlayerTerritoryHistories", "JobId", "INTEGER NULL");
            EnsureColumnExists("PlayerTerritoryHistories", "JobLevel", "INTEGER NULL");
            EnsureColumnExists("PlayerTerritoryHistories", "InParty", "INTEGER NOT NULL DEFAULT 0");

            Database.ExecuteSqlRaw("""
                CREATE INDEX IF NOT EXISTS "IX_Players_AccountId" ON "Players" ("AccountId");
                CREATE INDEX IF NOT EXISTS "IX_Players_Name" ON "Players" ("Name");
                CREATE INDEX IF NOT EXISTS "IX_Players_FreeCompanyId" ON "Players" ("FreeCompanyId");
                CREATE INDEX IF NOT EXISTS "IX_Retainers_OwnerLocalContentId" ON "Retainers" ("OwnerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_Retainers_Name" ON "Retainers" ("Name");
                CREATE INDEX IF NOT EXISTS "IX_Retainers_WorldId" ON "Retainers" ("WorldId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerNameHistories_PlayerLocalContentId" ON "PlayerNameHistories" ("PlayerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerWorldHistories_PlayerLocalContentId" ON "PlayerWorldHistories" ("PlayerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerAccountHistories_PlayerLocalContentId" ON "PlayerAccountHistories" ("PlayerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerAccountHistories_AccountId" ON "PlayerAccountHistories" ("AccountId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerFcHistories_PlayerLocalContentId" ON "PlayerFcHistories" ("PlayerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerFcHistories_FreeCompanyId" ON "PlayerFcHistories" ("FreeCompanyId");
                CREATE INDEX IF NOT EXISTS "IX_FreeCompanyNameHistories_FreeCompanyId" ON "FreeCompanyNameHistories" ("FreeCompanyId");
                CREATE INDEX IF NOT EXISTS "IX_FreeCompanyTagHistories_FreeCompanyId" ON "FreeCompanyTagHistories" ("FreeCompanyId");
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_Categories_Name" ON "Categories" ("Name");
                CREATE INDEX IF NOT EXISTS "IX_PlayerCategories_PlayerLocalContentId" ON "PlayerCategories" ("PlayerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerCategories_CategoryId" ON "PlayerCategories" ("CategoryId");
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_Tags_Name" ON "Tags" ("Name");
                CREATE INDEX IF NOT EXISTS "IX_PlayerTags_PlayerLocalContentId" ON "PlayerTags" ("PlayerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerTags_TagId" ON "PlayerTags" ("TagId");
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_ManualAltLinks_Pair" ON "ManualAltLinks" ("ContentIdA", "ContentIdB");
                CREATE INDEX IF NOT EXISTS "IX_ManualAltLinks_ContentIdB" ON "ManualAltLinks" ("ContentIdB");
                CREATE INDEX IF NOT EXISTS "IX_PlayerTerritoryHistories_PlayerLocalContentId" ON "PlayerTerritoryHistories" ("PlayerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_PlayerCustomizationHistories_PlayerLocalContentId" ON "PlayerCustomizationHistories" ("PlayerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_RetainerNameHistories_RetainerLocalContentId" ON "RetainerNameHistories" ("RetainerLocalContentId");
                CREATE INDEX IF NOT EXISTS "IX_RetainerWorldHistories_RetainerLocalContentId" ON "RetainerWorldHistories" ("RetainerLocalContentId");
                """);

            // Backfill PlayerAccountHistories from existing Players.AccountId values
            Database.ExecuteSqlRaw("""
                INSERT INTO "PlayerAccountHistories" ("PlayerLocalContentId", "AccountId", "FirstSeenAt", "LastSeenAt")
                SELECT p."LocalContentId", p."AccountId", p."FirstSeenAt", p."LastSeenAt"
                FROM "Players" p
                WHERE p."AccountId" IS NOT NULL AND p."AccountId" != 0
                  AND NOT EXISTS (
                      SELECT 1 FROM "PlayerAccountHistories" h
                      WHERE h."PlayerLocalContentId" = p."LocalContentId" AND h."AccountId" = p."AccountId"
                  );
                """);
        }
        finally
        {
            Database.CloseConnection();
        }
    }

    private void EnsureColumnExists(string tableName, string columnName, string columnDefinition)
    {
        var existingColumns = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        using var command = Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            existingColumns.Add(reader.GetString(1));
        }

        if (!existingColumns.Contains(columnName))
        {
#pragma warning disable EF1002
            Database.ExecuteSqlRaw($"ALTER TABLE \"{tableName}\" ADD COLUMN \"{columnName}\" {columnDefinition};");
#pragma warning restore EF1002
        }
    }
}
