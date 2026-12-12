using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ProWeighSuitePlatforms.Configuration;
using ProWeighSuitePlatforms.Data;
using ProWeighSuitePlatforms.Data.Configuration;
using ProWeighSuitePlatforms.ViewModels;
using Xunit;

namespace ProWeighSuitePlatforms.Tests;

/// <summary>
/// End-to-end coverage of the Manual select cascade on the Batch Creation page:
/// load all suppliers -> selecting a supplier loads its GRNs ->
/// selecting a GRN shows best before / days left -> Add appends the lot row.
/// </summary>
public sealed class FusionBatchManualSelectTests : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(),
        "ProWeighSuitePlatforms.Tests",
        $"{Guid.NewGuid():N}.db");

    private DatabaseConfiguration _originalConfig = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        await new FusionDatabaseInit(_dbPath).EnsureCreatedAsync();
        await SeedAsync();

        // FusionBatchViewModel reads the database through the global configuration.
        _originalConfig = AppConfigurationManager.GetDatabaseConfiguration();
        AppConfigurationManager.SetDatabaseConfiguration(new DatabaseConfiguration
        {
            Provider = DatabaseProvider.SQLite,
            ConnectionString = _dbPath,
            AutoInitialize = true,
            CommandTimeout = 30
        });
    }

    public Task DisposeAsync()
    {
        AppConfigurationManager.SetDatabaseConfiguration(_originalConfig);
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
        return Task.CompletedTask;
    }

    private async Task SeedAsync()
    {
        using var conn = new SqliteConnection($"Data Source={_dbPath}");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO fusion_suppliers (id, name, location, phone, is_active) VALUES ('1','Alpha','North','111',1);
            INSERT INTO fusion_suppliers (id, name, location, phone, is_active) VALUES ('2','Beta','South','222',0);
            INSERT INTO fusion_inward (grn_no, supplier_id, weight_kg, received_at, supplier_name, ticket_no,
                                       inward_date, bay_id, material_name, shelf_life_days, coconut_count)
                VALUES ('GRN-A1', 1, 1000, '2026-12-01 08:00:00', 'Alpha', 'T1', '2026-12-01', 'BAY-1', 'Coconut', 30, 2000);
            INSERT INTO fusion_inward (grn_no, supplier_id, weight_kg, received_at, supplier_name, ticket_no,
                                       inward_date, bay_id, material_name, shelf_life_days, coconut_count)
                VALUES ('GRN-A2', 1, 800, '2026-11-15 08:00:00', 'Alpha', 'T2', '2026-11-15', 'BAY-2', 'Coconut', 60, 1600);
            INSERT INTO fusion_inward (grn_no, supplier_id, weight_kg, received_at, supplier_name, ticket_no,
                                       inward_date, bay_id, material_name, shelf_life_days, coconut_count)
                VALUES ('GRN-B1', 2, 500, '2026-12-05 08:00:00', 'Beta', 'T3', '2026-12-05', 'BAY-1', 'Coconut', 45, 1000);";
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<FusionBatchViewModel> CreateLoadedViewModelAsync()
    {
        var vm = new FusionBatchViewModel("test");
        // The constructor starts LoadAsync in the background; wait for it to finish,
        // then reload once more so the state below is deterministic.
        for (int i = 0; i < 400 && string.IsNullOrEmpty(vm.StatusText); i++)
            await Task.Delay(25);
        await vm.LoadAsync();
        return vm;
    }

    [Fact]
    public async Task ManualSelect_Cascades_Supplier_ToGrn_ToBestBeforeAndDaysLeft()
    {
        var vm = await CreateLoadedViewModelAsync();

        // (1) All suppliers are loaded (active first, inactive included).
        Assert.Equal(new[] { "Alpha", "Beta" }, vm.ManualSupplierNames.ToArray());

        vm.SupplierMode = "Manual select";

        // (2) The selected supplier loads only its own GRNs (first one auto-selected).
        Assert.Equal("Alpha", vm.ManualSupplier);
        Assert.Equal(new[] { "GRN-A1", "GRN-A2" }, vm.ManualGrns.ToArray());

        // (3) The selected GRN shows best before and days left.
        //     GRN-A1: inward 2026-12-01 + 30 days shelf life = 2026-12-31.
        Assert.Equal("2026-12-31", vm.ManualBestBefore);
        var expectedDays = (new DateTime(2026, 12, 31) - DateTime.Today).Days;
        Assert.Equal(expectedDays.ToString(), vm.ManualDaysLeft);

        // Picking another GRN of the same supplier updates the preview.
        vm.ManualGrn = "GRN-A2";
        Assert.Equal("2027-01-14", vm.ManualBestBefore);   // 2026-11-15 + 60 days

        // (4) Switching the supplier reloads the GRN list for the new supplier.
        vm.ManualSupplier = "Beta";
        Assert.Equal(new[] { "GRN-B1" }, vm.ManualGrns.ToArray());
        Assert.Equal("2027-01-19", vm.ManualBestBefore);   // 2026-12-05 + 45 days
    }

    [Fact]
    public async Task ManualSelect_AddAndRemoveLot_RoundTripsThePickList()
    {
        var vm = await CreateLoadedViewModelAsync();
        vm.SupplierMode = "Manual select";
        vm.ManualSupplier = "Alpha";
        vm.ManualGrn = "GRN-A1";
        vm.ManualTubs = "2";

        vm.AddLotCommand.Execute(null);

        var lot = Assert.Single(vm.PlanLots);
        Assert.Equal("Alpha", lot.SupplierName);
        Assert.Equal("GRN-A1", lot.GrnNo);
        Assert.Equal("BAY-1", lot.BayId);
        Assert.Equal("2026-12-31", lot.BestBefore);
        Assert.Equal(2, lot.Tubs);
        Assert.Equal(100, lot.Nuts);                       // 2 tubs x 50 nuts per tub
        Assert.Equal(50, lot.WeightKg, 3);                 // 100 nuts x 0.5 kg APW (1000 kg / 2000 nuts)
        Assert.Contains("Added 2 tub(s) from GRN-A1", vm.StatusText);

        // Excess tubs for the GRN are rejected (only 2000 nuts / 50 = 40 tubs, 2 already used).
        vm.ManualTubs = "9999";
        vm.AddLotCommand.Execute(null);
        Assert.Single(vm.PlanLots);

        // Removing the row empties the pick list again.
        vm.RemoveLotCommand.Execute(lot);
        Assert.Empty(vm.PlanLots);
    }
}
