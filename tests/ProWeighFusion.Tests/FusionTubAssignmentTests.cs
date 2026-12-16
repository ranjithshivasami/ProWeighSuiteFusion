using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ProWeighSuitePlatforms.Data;
using ProWeighSuitePlatforms.Models;
using ProWeighSuitePlatforms.Services;
using Xunit;

namespace ProWeighSuitePlatforms.Tests;

public sealed class FusionTubAssignmentTests : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(),
        "ProWeighSuitePlatforms.Tests",
        $"{Guid.NewGuid():N}.db");

    private FusionRepository _repository = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        await new FusionDatabaseInit(_dbPath).EnsureCreatedAsync();
        _repository = new FusionRepository(_dbPath);
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task A_tub_cannot_be_assigned_to_a_second_supplier_while_active()
    {
        await SeedBatchAsync("BATCH-1");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-1", new[]
        {
            Group("Prabanjan", "Tub_1")
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.AssignTubsToBatchAsync("BATCH-1", new[]
            {
                Group("Tamil", "Tub_1")
            }));

        Assert.Contains("active supplier assignment", ex.Message);
        var assignment = await _repository.GetActiveTubAssignmentAsync("Tub_1");
        Assert.NotNull(assignment);
        Assert.Equal("Prabanjan", assignment!.SupplierName);
        Assert.Equal("BATCH-1", assignment.BatchNo);
    }

    [Fact]
    public async Task Releasing_a_tub_allows_it_to_be_assigned_to_another_supplier()
    {
        await SeedBatchAsync("BATCH-1");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-1", new[]
        {
            Group("Prabanjan", "Tub_1")
        });

        int released = await _repository.ReleaseTubAssignmentsAsync(new[] { "Tub_1" }, "Operator release");
        Assert.Equal(1, released);
        Assert.Null(await _repository.GetActiveTubAssignmentAsync("Tub_1"));

        await _repository.AssignTubsToBatchAsync("BATCH-1", new[]
        {
            Group("Tamil", "Tub_1")
        });

        var assignment = await _repository.GetActiveTubAssignmentAsync("Tub_1");
        Assert.NotNull(assignment);
        Assert.Equal("Tamil", assignment!.SupplierName);
    }

    [Fact]
    public async Task Active_supplier_assignment_is_visible_on_the_tub()
    {
        await SeedBatchAsync("BATCH-1");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-1", new[]
        {
            Group("Prabanjan", "Tub_1")
        });

        var tub = (await _repository.GetTubsAsync()).Single(t => t.TubId == "Tub_1");
        Assert.Equal("BATCH-1", tub.AssignedTo);
        Assert.Equal("Prabanjan", tub.AssignedSupplier);
    }

    [Fact]
    public async Task Releasing_a_batch_clears_all_of_its_assignments()
    {
        await SeedBatchAsync("BATCH-1");
        await SeedTubAsync("Tub_1", "EPC-1");
        await SeedTubAsync("Tub_2", "EPC-2");
        await _repository.AssignTubsToBatchAsync("BATCH-1", new[]
        {
            Group("Prabanjan", "Tub_1", "Tub_2")
        });

        int released = await _repository.ReleaseBatchTubAssignmentsAsync("BATCH-1", "Batch completed");

        Assert.Equal(2, released);
        Assert.Empty(await _repository.GetActiveTubAssignmentsAsync("BATCH-1"));
        var tubs = await _repository.GetTubsAsync();
        Assert.All(tubs, t => Assert.Equal(string.Empty, t.AssignedTo));
        Assert.All(tubs, t => Assert.Equal(string.Empty, t.AssignedSupplier));
    }

    [Fact]
    public async Task Completing_a_batch_completes_and_releases_all_tubs_together()
    {
        await SeedBatchAsync("BATCH-C");
        await SeedTubAsync("Tub_1", "EPC-1");
        await SeedTubAsync("Tub_2", "EPC-2");
        await _repository.AssignTubsToBatchAsync("BATCH-C", new[]
        {
            Group("Prabanjan", "Tub_1", "Tub_2")
        });

        int released = await _repository.CompleteBatchAndReleaseAsync("BATCH-C", "Batch completed");

        Assert.Equal(2, released);
        var batch = (await _repository.GetBatchesAsync()).Single(b => b.BatchNo == "BATCH-C");
        Assert.Equal("completed", batch.Status);
        Assert.False(string.IsNullOrWhiteSpace(batch.CompletedAt));
        Assert.Empty(await _repository.GetActiveTubAssignmentsAsync("BATCH-C"));
        var tubs = await _repository.GetTubsAsync();
        Assert.All(tubs, t => Assert.Equal(string.Empty, t.AssignedTo));
        Assert.All(tubs, t => Assert.Equal(string.Empty, t.AssignedSupplier));
        var events = await _repository.GetBatchEventsAsync("BATCH-C");
        Assert.Contains(events, e => e.Event == "Batch Completed");
    }

    [Fact]
    public async Task Closing_a_batch_releases_all_of_its_tubs()
    {
        await SeedBatchAsync("BATCH-Z");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-Z", new[] { Group("Prabanjan", "Tub_1") });

        int released = await _repository.CloseBatchAsync("BATCH-Z", "Batch closed");

        Assert.Equal(1, released);
        var batch = (await _repository.GetBatchesAsync()).Single(b => b.BatchNo == "BATCH-Z");
        Assert.Equal("Closed", batch.Status);
        Assert.False(string.IsNullOrWhiteSpace(batch.CompletedAt));
        Assert.Empty(await _repository.GetActiveTubAssignmentsAsync("BATCH-Z"));
        var tub = (await _repository.GetTubsAsync()).Single(t => t.TubId == "Tub_1");
        Assert.Equal(string.Empty, tub.AssignedTo);
        Assert.Equal(string.Empty, tub.AssignedSupplier);
    }

    [Fact]
    public async Task Startup_repair_releases_tubs_left_on_an_ended_batch()
    {
        await SeedBatchAsync("BATCH-R");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-R", new[] { Group("Prabanjan", "Tub_1") });
        // Legacy/interrupted flow: status completed, assignment row still active.
        await _repository.CompleteBatchRunAsync("BATCH-R");
        Assert.Single(await _repository.GetActiveTubAssignmentsAsync("BATCH-R"));

        await new FusionDatabaseInit(_dbPath).EnsureCreatedAsync();

        Assert.Empty(await _repository.GetActiveTubAssignmentsAsync("BATCH-R"));
        var tub = (await _repository.GetTubsAsync()).Single(t => t.TubId == "Tub_1");
        Assert.Equal(string.Empty, tub.AssignedTo);
        Assert.Equal(string.Empty, tub.AssignedSupplier);
    }

    [Fact]
    public async Task Duplicate_tub_in_two_supplier_groups_is_rejected()
    {
        await SeedBatchAsync("BATCH-1");
        await SeedTubAsync("Tub_1", "EPC-1");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.AssignTubsToBatchAsync("BATCH-1", new[]
            {
                Group("Prabanjan", "Tub_1"),
                Group("Tamil", "Tub_1")
            }));

        Assert.Contains("more than one supplier", ex.Message);
        Assert.Empty(await _repository.GetActiveTubAssignmentsAsync("BATCH-1"));
    }

    [Fact]
    public async Task Migration_backfills_legacy_virtual_assignment_without_guessing_the_supplier()
    {
        await SeedBatchAsync("BATCH-V", "virtual");
        await SeedTubAsync("Tub_1", "EPC-1");
        await SetLegacyAssignedToAsync("Tub_1", "BATCH-V");

        await new FusionDatabaseInit(_dbPath).EnsureCreatedAsync();

        var assignment = await _repository.GetActiveTubAssignmentAsync("Tub_1");
        Assert.NotNull(assignment);
        Assert.Equal("BATCH-V", assignment!.BatchNo);
        Assert.Equal(string.Empty, assignment.SupplierName);
    }

    [Fact]
    public async Task Migration_infers_the_supplier_for_a_legacy_colour_assignment()
    {
        await SeedBatchAsync("BATCH-C", "colour");
        await _repository.SavePlanLotsAsync("BATCH-C", new List<FusionPlanLot>
        {
            new()
            {
                BatchNo = "BATCH-C",
                LotNo = "LOT-1",
                SupplierName = "Prabanjan",
                GrnNo = "GRN-1",
                Tubs = 10,
                Nuts = 500,
                WeightKg = 250,
                Colour = "Mixed",
            }
        });
        await SeedTubAsync("Tub_2", "EPC-2");
        await SetLegacyAssignedToAsync("Tub_2", "BATCH-C");

        await new FusionDatabaseInit(_dbPath).EnsureCreatedAsync();

        var assignment = await _repository.GetActiveTubAssignmentAsync("Tub_2");
        Assert.NotNull(assignment);
        Assert.Equal("BATCH-C", assignment!.BatchNo);
        Assert.Equal("Prabanjan", assignment.SupplierName);
    }

    [Fact]
    public async Task Reconciliation_reports_a_tub_weighed_for_two_suppliers()
    {
        await SeedBatchAsync("BATCH-R", "virtual");
        await SeedTubAsync("Tub_1", "EPC-1");
        await RecordWeighAsync("BATCH-R", "Tub_1", "Prabanjan", 40, 80, "LOT-1");
        await RecordWeighAsync("BATCH-R", "Tub_1", "Tamil", 38, 76, "LOT-2");

        var conflicts = await _repository.GetTubSupplierConflictsAsync();

        var conflict = Assert.Single(conflicts);
        Assert.Equal("BATCH-R", conflict.BatchNo);
        Assert.Equal("Tub_1", conflict.TubId);
        Assert.Equal(2, conflict.SupplierCount);
        Assert.Contains("Prabanjan", conflict.Suppliers);
        Assert.Contains("Tamil", conflict.Suppliers);
        Assert.Equal(2, conflict.WeighCount);
    }

    [Fact]
    public async Task Audit_detects_an_active_assignment_on_a_completed_batch()
    {
        await SeedBatchAsync("BATCH-A");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-A", new[] { Group("Prabanjan", "Tub_1") });
        await _repository.CompleteBatchRunAsync("BATCH-A");

        var issues = await _repository.ValidateTubAssignmentsAsync();

        Assert.Contains(issues, i => i.TubId == "Tub_1" && i.Issue == "Completed batch still assigned");
    }

    [Fact]
    public async Task Audit_detects_a_tub_batch_mismatch()
    {
        await SeedBatchAsync("BATCH-A");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-A", new[] { Group("Prabanjan", "Tub_1") });
        await SetLegacyAssignedToAsync("Tub_1", "OTHER-BATCH");

        var issues = await _repository.ValidateTubAssignmentsAsync();

        Assert.Contains(issues, i => i.TubId == "Tub_1" && i.Issue == "Batch mismatch");
    }

    [Fact]
    public async Task Audit_is_clean_for_a_healthy_active_assignment()
    {
        await SeedBatchAsync("BATCH-H");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-H", new[] { Group("Prabanjan", "Tub_1") });

        var issues = await _repository.ValidateTubAssignmentsAsync();

        Assert.DoesNotContain(issues, i => i.TubId == "Tub_1");
    }

    [Fact]
    public async Task Live_weigh_notifies_an_open_display_after_commit()
    {
        await SeedBatchAsync("BATCH-N");
        await SeedTubAsync("Tub_1", "EPC-1");

        string? notified = null;
        void Handler(string batchNo) => notified = batchNo;
        FusionLiveUpdates.BatchChanged += Handler;
        try
        {
            await _repository.RecordLiveWeighAsync(new FusionTransaction
            {
                Id = Guid.NewGuid().ToString("N"),
                BatchNo = "BATCH-N",
                TubId = "Tub_1",
                SupplierName = "Prabanjan",
                Weight = 40,
                Uom = "kg",
                Nuts = 80,
                LotNo = "LOT-1",
                RecordedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                TubCycles = 1,
            }, 1, 40);
        }
        finally
        {
            FusionLiveUpdates.BatchChanged -= Handler;
        }

        Assert.Equal("BATCH-N", notified);
    }

    [Fact]
    public async Task Startup_repair_keeps_running_batch_assignments()
    {
        await SeedBatchAsync("BATCH-A");
        await SeedTubAsync("Tub_1", "EPC-1");
        await _repository.AssignTubsToBatchAsync("BATCH-A", new[] { Group("Prabanjan", "Tub_1") });

        await new FusionDatabaseInit(_dbPath).EnsureCreatedAsync();

        Assert.Single(await _repository.GetActiveTubAssignmentsAsync("BATCH-A"));
        var tub = (await _repository.GetTubsAsync()).Single(t => t.TubId == "Tub_1");
        Assert.Equal("BATCH-A", tub.AssignedTo);
        Assert.Equal("Prabanjan", tub.AssignedSupplier);
    }

    private Task RecordWeighAsync(string batchNo, string tubId, string supplier, double kg, int nuts, string lotNo)
        => _repository.RecordWeighTransactionAsync(new FusionTransaction
        {
            Id = Guid.NewGuid().ToString("N"),
            BatchNo = batchNo,
            TubId = tubId,
            SupplierName = supplier,
            Weight = kg,
            Uom = "kg",
            Nuts = nuts,
            LotNo = lotNo,
            RecordedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        });

    private async Task SeedBatchAsync(string batchNo, string tubMode = "virtual")
    {
        await _repository.CreateBatchFullAsync(new FusionBatch
        {
            BatchNo = batchNo,
            TargetKg = 100,
            SupplierMode = "manual",
            TubMode = tubMode,
            LotMode = "all",
        });
    }

    private async Task SetLegacyAssignedToAsync(string tubId, string batchNo)
    {
        await using var conn = new SqliteConnection($"Data Source={_dbPath}");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE fusion_tubs SET assigned_to=$b WHERE tub_id=$t";
        cmd.Parameters.AddWithValue("$b", batchNo);
        cmd.Parameters.AddWithValue("$t", tubId);
        await cmd.ExecuteNonQueryAsync();
    }

    private Task SeedTubAsync(string tubId, string epc)
        => _repository.AddTubAsync(tubId, epc, "Orange", 50, "Bay1", DateTime.Today.ToString("yyyy-MM-dd"));

    private static FusionTubAssignmentRequest Group(string supplier, params string[] tubIds) => new()
    {
        SupplierName = supplier,
        TubIds = tubIds.ToList(),
    };
}
