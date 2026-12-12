using System;
using System.Collections.Generic;
using System.Linq;
using ProWeighSuitePlatforms.Models;
using ProWeighSuitePlatforms.Services;
using Xunit;

namespace ProWeighSuitePlatforms.Tests;

public sealed class FusionBatchPlannerTests
{
    private static readonly DateTime Today = new(2026, 12, 12);

    // Stock matching the 12-12-2026 screenshot: GRN-1 Prabanjan 60,000 kg, GRN-2 Tamil 40,000 kg, APW 0.5.
    private static FusionInward Grn(string grn, string supplier, double kg, double count, string bay, DateTime? inwardDate = null) => new()
    {
        GrnNo = grn,
        SupplierName = supplier,
        WeightKg = kg,
        CoconutCount = count,
        InwardDate = (inwardDate ?? Today).ToString("yyyy-MM-dd"),
        ShelfLifeDays = 10,
        BayId = bay,
    };

    private static FusionTub Tub(string id, string colour, int usedCycles = 0) => new()
    {
        TubId = id,
        Epc = "EPC-" + id,
        Colour = colour,
        UsedCycles = usedCycles,
    };

    private static List<FusionTub> StandardTubs(int orangeUsed = 0) => new()
    {
        Tub("O1", "Orange", orangeUsed),
        Tub("O2", "Orange", orangeUsed),
        Tub("B1", "Blue"),
        Tub("B2", "Blue"),
    };

    private static List<FusionInward> StandardStock() => new()
    {
        Grn("GRN-1", "Prabanjan", 60000, 120000, "Bay1"),
        Grn("GRN-2", "Tamil", 40000, 80000, "Bay2"),
    };

    private static FusionPlanData Data(IEnumerable<FusionInward> stock, IEnumerable<FusionTub> tubs, IEnumerable<string>? active = null) => new()
    {
        ActiveSuppliers = (active ?? new[] { "Prabanjan", "Tamil", "Kumar" }).ToList(),
        Inward = stock.ToList(),
        Tubs = tubs.ToList(),
        Today = Today,
    };

    private static PlanRequest Auto(double targetKg) => new()
    {
        Mode = PlanSupplierMode.Auto,
        TargetKg = targetKg,
    };

    private static PlanRequest Manual(double targetKg, params (string Supplier, string Kg)[] rows) => new()
    {
        Mode = PlanSupplierMode.Manual,
        TargetKg = targetKg,
        ManualRows = rows.Select(r => new ManualSupplierRow { Supplier = r.Supplier, WeightText = r.Kg }).ToList(),
    };

    private static (string Supplier, string Grn, int Tubs, string Colour, int Pool, double Cycles) Lot(FusionPlanLot l)
        => (l.SupplierName, l.GrnNo, l.Tubs, l.Colour, l.TubsInPool, l.CyclesPerTub);

    private static bool Blocked(PlanResult r, string title)
        => r.Checks.Any(c => c.Blocking && !c.Passed && c.Title == title);

    [Fact]
    public void Auto_plan_matches_the_screenshot_lots()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs()), Auto(100000));

        Assert.True(r.CanCreate);
        Assert.Equal(2, r.Lots.Count);
        Assert.Equal(("Prabanjan", "GRN-1", 2400, "Orange", 2, 1200d), Lot(r.Lots[0]));
        Assert.Equal(("Tamil", "GRN-2", 1600, "Blue", 2, 800d), Lot(r.Lots[1]));
        Assert.Equal(100000, r.PlannedKg, 3);
    }

    [Fact]
    public void Auto_blank_target_cannot_be_created()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs()), Auto(0));

        Assert.False(r.CanCreate);
        Assert.Empty(r.Lots);
        Assert.True(Blocked(r, "Target weight entered"));
    }

    [Fact]
    public void Auto_blocks_when_a_tub_would_pass_its_replacement_limit()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs(orangeUsed: 900)), Auto(100000));

        Assert.False(r.CanCreate);
        Assert.True(Blocked(r, "Tub cycles within limit"));
    }

    [Fact]
    public void Auto_does_not_plan_stock_held_by_an_open_batch()
    {
        var data = Data(StandardStock(), StandardTubs());
        data.Reserved = new Dictionary<string, (double Kg, double Nuts)> { ["GRN-1"] = (30000.0, 60000.0) };

        var r = FusionBatchPlanner.Plan(data, Auto(100000));

        Assert.False(r.CanCreate);
        Assert.True(Blocked(r, "Stock covers the target"));
    }

    [Fact]
    public void Auto_skips_expired_and_inactive_suppliers()
    {
        var expired = Grn("GRN-1", "Prabanjan", 60000, 120000, "Bay1", Today.AddDays(-30));
        var withExpired = Data(new[] { expired, Grn("GRN-2", "Tamil", 40000, 80000, "Bay2") }, StandardTubs());
        var r1 = FusionBatchPlanner.Plan(withExpired, Auto(100000));
        Assert.DoesNotContain(r1.Lots, l => l.GrnNo == "GRN-1");

        var inactive = Data(StandardStock(), StandardTubs(), active: new[] { "Prabanjan" });
        var r2 = FusionBatchPlanner.Plan(inactive, Auto(60000));
        Assert.NotEmpty(r2.Lots);
        Assert.All(r2.Lots, l => Assert.Equal("Prabanjan", l.SupplierName));
    }

    [Fact]
    public void Manual_rows_that_total_the_target_plan_the_same_lots_as_auto()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs()), Manual(100000, ("Prabanjan", "60000"), ("Tamil", "40000")));

        Assert.True(r.CanCreate);
        Assert.Equal(("Prabanjan", "GRN-1", 2400, "Orange", 2, 1200d), Lot(r.Lots[0]));
        Assert.Equal(("Tamil", "GRN-2", 1600, "Blue", 2, 800d), Lot(r.Lots[1]));
    }

    [Fact]
    public void Manual_rows_below_the_target_are_blocked()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs()), Manual(100000, ("Prabanjan", "60000"), ("Tamil", "30000")));

        Assert.False(r.CanCreate);
        Assert.True(Blocked(r, "Allocation matches target"));
        Assert.Contains("remaining", r.BlockedReason);
    }

    [Fact]
    public void Manual_row_above_supplier_stock_is_blocked()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs()), Manual(105000, ("Prabanjan", "60000"), ("Tamil", "45000")));

        Assert.False(r.CanCreate);
        Assert.True(Blocked(r, "Within supplier stock"));
        Assert.False(r.Rows[1].StockOk);
    }

    [Fact]
    public void Manual_same_supplier_twice_is_blocked()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs()), Manual(100000, ("Prabanjan", "50000"), ("Prabanjan", "50000")));

        Assert.False(r.CanCreate);
        Assert.True(Blocked(r, "Supplier rows complete"));
    }

    [Fact]
    public void Manual_missing_or_non_numeric_weight_is_blocked()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs()), Manual(100000, ("Prabanjan", "60000"), ("Tamil", "abc")));

        Assert.False(r.CanCreate);
        Assert.Equal("Enter the product weight (kg)", r.Rows[1].Error);
    }

    [Fact]
    public void Manual_three_suppliers_are_blocked_in_colour_mode_and_allowed_in_virtual_mode()
    {
        var stock = StandardStock();
        stock.Add(Grn("GRN-3", "Kumar", 20000, 40000, "Bay3"));
        var tubs = StandardTubs();
        tubs.Add(Tub("X1", "Blue"));
        tubs.Add(Tub("X2", "Blue"));
        var rows = new[] { ("Prabanjan", "50000"), ("Tamil", "30000"), ("Kumar", "20000") };

        var colour = FusionBatchPlanner.Plan(Data(stock, tubs), Manual(100000, rows));
        Assert.False(colour.CanCreate);
        Assert.True(Blocked(colour, "Supplier limit"));

        var virt = Manual(100000, rows);
        virt.VirtualTubs = true;
        virt.VirtualAssignments = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Prabanjan"] = new() { "EPC-O1", "EPC-O2" },
            ["Tamil"] = new() { "EPC-B1", "EPC-B2" },
            ["Kumar"] = new() { "EPC-X1", "EPC-X2" },
        };
        var r = FusionBatchPlanner.Plan(Data(stock, tubs), virt);
        Assert.True(r.CanCreate);
        Assert.All(r.Lots, l => Assert.Equal("Virtual", l.Colour));
    }

    [Fact]
    public void Manual_supplier_with_only_expired_stock_is_blocked()
    {
        var stock = new List<FusionInward>
        {
            Grn("GRN-1", "Prabanjan", 60000, 120000, "Bay1", Today.AddDays(-30)),
            Grn("GRN-2", "Tamil", 40000, 80000, "Bay2"),
        };

        var r = FusionBatchPlanner.Plan(Data(stock, StandardTubs()), Manual(60000, ("Prabanjan", "60000")));

        Assert.False(r.CanCreate);
        Assert.True(Blocked(r, "Within supplier stock"));
    }

    [Fact]
    public void Manual_whole_tub_rounding_stays_within_tolerance()
    {
        var r = FusionBatchPlanner.Plan(Data(StandardStock(), StandardTubs()), Manual(99990, ("Prabanjan", "59990"), ("Tamil", "40000")));

        Assert.True(r.CanCreate);
        Assert.Equal(100000, r.PlannedKg, 3);
    }

    [Fact]
    public void Near_best_before_stock_is_a_warning_and_does_not_block()
    {
        var data = Data(StandardStock(), StandardTubs());
        data.NearExpiryDays = 10;

        var r = FusionBatchPlanner.Plan(data, Auto(100000));

        Assert.True(r.CanCreate);
        Assert.Contains(r.Checks, c => c.Title == "Stock near best-before" && !c.Passed && !c.Blocking);
    }

}
