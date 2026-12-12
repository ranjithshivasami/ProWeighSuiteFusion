using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ProWeighSuitePlatforms.Data;
using ProWeighSuitePlatforms.Models;
using Xunit;

namespace ProWeighSuitePlatforms.Tests;

public sealed class FusionReservationRepositoryTests : IAsyncLifetime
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
    public async Task Open_lots_reserve_only_the_part_not_yet_weighed()
    {
        await CreateBatchWithLot("BATCH-1", "LOT-1", "GRN-1", tubs: 10, nuts: 500, kg: 250);
        await _repository.UpdateLotRunAsync("BATCH-1", "LOT-1", 4, 100, 200);

        var reserved = await _repository.GetReservedByGrnAsync();

        Assert.Equal((150.0, 300.0), reserved["GRN-1"]);
    }

    [Fact]
    public async Task Completed_batches_release_their_reservation()
    {
        await CreateBatchWithLot("BATCH-2", "LOT-1", "GRN-1", tubs: 10, nuts: 500, kg: 250);

        await _repository.CompleteBatchRunAsync("BATCH-2");

        Assert.False((await _repository.GetReservedByGrnAsync()).ContainsKey("GRN-1"));
    }

    [Fact]
    public async Task Completed_lots_release_their_reservation()
    {
        await CreateBatchWithLot("BATCH-3", "LOT-1", "GRN-1", tubs: 10, nuts: 500, kg: 250);

        await _repository.SetLotCompletedAsync("BATCH-3", "LOT-1", true);

        Assert.False((await _repository.GetReservedByGrnAsync()).ContainsKey("GRN-1"));
    }

    private async Task CreateBatchWithLot(string batchNo, string lotNo, string grnNo, int tubs, int nuts, double kg)
    {
        await _repository.CreateBatchFullAsync(new FusionBatch
        {
            BatchNo = batchNo,
            TargetKg = kg,
            SupplierMode = "auto",
            LotMode = "all",
            TubMode = "colour",
        });
        await _repository.SavePlanLotsAsync(batchNo, new List<FusionPlanLot>
        {
            new()
            {
                BatchNo = batchNo,
                LotNo = lotNo,
                SupplierName = "Prabanjan",
                GrnNo = grnNo,
                Tubs = tubs,
                Nuts = nuts,
                WeightKg = kg,
                Colour = "Orange",
                TubsInPool = 2,
                CyclesPerTub = tubs / 2.0,
            },
        });
    }
}
