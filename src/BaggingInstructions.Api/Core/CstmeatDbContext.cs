using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using BaggingInstructions.Api.Entities;

namespace BaggingInstructions.Api.Core;

/// <summary>craftlineaxother データベース用 DbContext（cstmeat, foodtype, eattime, baggedquantity）</summary>
public class CstmeatDbContext : DbContext
{
    public CstmeatDbContext(DbContextOptions<CstmeatDbContext> options) : base(options) { }

    public DbSet<Cstmeat> Cstmeats => Set<Cstmeat>();
    public DbSet<Foodtype> Foodtypes => Set<Foodtype>();
    public DbSet<Eattime> Eattimes => Set<Eattime>();
    public DbSet<BaggedQuantity> BaggedQuantities => Set<BaggedQuantity>();
    public DbSet<Mshokushu> Mshokushus => Set<Mshokushu>();
    public DbSet<MShisetsu> MShisetsus => Set<MShisetsu>();
    public DbSet<ItemDefinitionMaster> ItemDefinitionMasters => Set<ItemDefinitionMaster>();
    public DbSet<ShiireUsage> ShiireUsages => Set<ShiireUsage>();
    public DbSet<ShiireUsageRun> ShiireUsageRuns => Set<ShiireUsageRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // cstmeat は info22 で状態を持つ（"1" = 確定 / "0" = 予定 / "9" = 取消）。
        // 帳票・画面では確定レコード（info22 = "1"）のみを対象とし、予定・取消・NULL は除外する。
        // FromSql を含む全 LINQ クエリに自動適用される（EF Core 9）。
        modelBuilder.Entity<Cstmeat>().HasQueryFilter(c => c.Info22 == "1");

        modelBuilder.Entity<Foodtype>().HasKey(f => f.Foodtypeid);
        modelBuilder.Entity<ShiireUsage>().HasKey(e => e.ShiireUsageId);
        modelBuilder.Entity<ShiireUsageRun>().HasKey(e => e.ShiireUsageRunId);
        modelBuilder.Entity<Eattime>().HasKey(e => e.Eattimecd);

        var dateOnlyConverter = new ValueConverter<DateOnly, DateTime>(
            v => new DateTime(v.Year, v.Month, v.Day, 0, 0, 0, DateTimeKind.Unspecified),
            v => DateOnly.FromDateTime(v));

        modelBuilder.Entity<BaggedQuantity>()
            .HasKey(e => e.BaggedQuantityId);
        // baggedquantityid はアプリ側で採番（テーブルに GENERATED … AS IDENTITY / nextval 既定が無い DDL でも保存可能）
        modelBuilder.Entity<BaggedQuantity>()
            .Property(e => e.BaggedQuantityId)
            .ValueGeneratedNever();
        modelBuilder.Entity<BaggedQuantity>()
            .Property(e => e.ParentItemCode)
            .HasMaxLength(128);
        modelBuilder.Entity<BaggedQuantity>()
            .Property(e => e.ChildItemCode)
            .HasMaxLength(128);
        modelBuilder.Entity<BaggedQuantity>()
            .Property(e => e.ProductDate)
            .HasConversion(dateOnlyConverter);
        modelBuilder.Entity<BaggedQuantity>()
            .Property(e => e.IsPrinted)
            .HasDefaultValue(false);
        modelBuilder.Entity<BaggedQuantity>()
            .Property(e => e.IsInstructionPrinted)
            .HasDefaultValue(false);
        modelBuilder.Entity<BaggedQuantity>()
            .Property(e => e.IsLabelPrinted)
            .HasDefaultValue(false);
        modelBuilder.Entity<BaggedQuantity>()
            .HasIndex(e => new { e.ProductDate, e.ParentItemCode });

        modelBuilder.Entity<Mshokushu>().HasKey(m => m.Id);
        modelBuilder.Entity<MShisetsu>().HasKey(s => s.Id);
        modelBuilder.Entity<ItemDefinitionMaster>().HasKey(e => new { e.ItemCode, e.ItemDef });
    }
}
