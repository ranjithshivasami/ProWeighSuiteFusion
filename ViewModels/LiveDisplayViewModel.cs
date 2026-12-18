// Shop-floor display for a running batch: big banner, progress and key figures.
// Refreshes immediately after a live weigh, with a 1 s poll as a fallback;
// closed with the Exit button or Esc.
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using ProWeighSuitePlatforms.Configuration;
using ProWeighSuitePlatforms.Data;
using ProWeighSuitePlatforms.Models;
using ProWeighSuitePlatforms.Services;

namespace ProWeighSuitePlatforms.ViewModels
{
    public sealed class LiveDisplayLot
    {
        public string Lot { get; set; } = string.Empty;
        public string Supplier { get; set; } = string.Empty;
        public string LotColor { get; set; } = string.Empty;   // Orange / Blue / Mixed / Virtual
        public bool IsActive { get; set; }                    // true for the active transaction lot
        public string AchievedWeight { get; set; } = string.Empty;
        public string DonePlan { get; set; } = string.Empty;
        public double Pct { get; set; }
    }

    public sealed class LiveDisplayViewModel : ViewModels.BaseViewModel
    {
        public string BatchNo { get; }

        private string _bannerText = string.Empty;
        public string BannerText { get => _bannerText; private set => SetProperty(ref _bannerText, value); }
        private string _subText = string.Empty;
        public string SubText { get => _subText; private set => SetProperty(ref _subText, value); }
        private string _alertText = string.Empty;
        public string AlertText { get => _alertText; private set => SetProperty(ref _alertText, value); }
        private double _progressPct;
        public double ProgressPct { get => _progressPct; private set => SetProperty(ref _progressPct, value); }
        private string _targetWeightText = string.Empty;
        public string TargetWeightText { get => _targetWeightText; private set => SetProperty(ref _targetWeightText, value); }
        private string _weightText = "-";
        public string WeightText { get => _weightText; private set => SetProperty(ref _weightText, value); }
        private string _tubsText = "-";
        public string TubsText { get => _tubsText; private set => SetProperty(ref _tubsText, value); }
        private string _nutsText = "-";
        public string NutsText { get => _nutsText; private set => SetProperty(ref _nutsText, value); }
        private string _tatText = "-";
        public string TatText { get => _tatText; private set => SetProperty(ref _tatText, value); }

        private string _activeLotNo = string.Empty;
        public string ActiveLotNo { get => _activeLotNo; private set => SetProperty(ref _activeLotNo, value); }

        public ObservableCollection<LiveDisplayLot> Lots { get; } = new();

        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _alertTimer;
        private bool _loading;
        private bool _reloadRequested;
        private bool _stopped;

        public LiveDisplayViewModel(string batchNo)
        {
            BatchNo = batchNo;
            // Fallback poll for pauses/completions; live weighs refresh instantly.
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += async (_, __) => await LoadAsync();
            _timer.Start();
            _alertTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
            _alertTimer.Tick += (_, __) => ClearAlert();
            FusionLiveUpdates.BatchChanged += OnBatchChanged;
            FusionLiveUpdates.ScanRejected += OnScanRejected;
            _ = LoadAsync();
        }

        public void Stop()
        {
            _stopped = true;
            _timer.Stop();
            _alertTimer.Stop();
            FusionLiveUpdates.BatchChanged -= OnBatchChanged;
            FusionLiveUpdates.ScanRejected -= OnScanRejected;
        }

        private void OnBatchChanged(string batchNo)
        {
            if (_stopped || !string.Equals(batchNo, BatchNo, StringComparison.OrdinalIgnoreCase)) return;
            RunOnUi(() =>
            {
                ClearAlert();
                _ = LoadAsync();
            });
        }

        private void OnScanRejected(string batchNo, string message)
        {
            if (_stopped || !string.Equals(batchNo, BatchNo, StringComparison.OrdinalIgnoreCase)) return;
            RunOnUi(() =>
            {
                AlertText = message;
                _alertTimer.Stop();
                _alertTimer.Start();
            });
        }

        private void ClearAlert()
        {
            _alertTimer.Stop();
            AlertText = string.Empty;
        }

        private static void RunOnUi(Action action)
        {
            var disp = System.Windows.Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess())
                disp.InvokeAsync(action);
            else
                action();
        }

        public async Task LoadAsync()
        {
            if (_loading)
            {
                // A weigh committed while a poll was running; refresh again after it.
                _reloadRequested = true;
                return;
            }
            _loading = true;
            try
            {
                do
                {
                    _reloadRequested = false;
                    await LoadOnceAsync();
                } while (_reloadRequested && !_stopped);
            }
            finally
            {
                _loading = false;
            }
        }

        private async Task LoadOnceAsync()
        {
            try
            {
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                var batch = (await repo.GetBatchesAsync())
                    .FirstOrDefault(b => string.Equals(b.BatchNo, BatchNo, StringComparison.OrdinalIgnoreCase));
                if (batch == null)
                {
                    BannerText = "Batch not found.";
                    SubText = BatchNo;
                    return;
                }
                var lots = await repo.GetPlanLotsAsync(BatchNo);
                int done = lots.Sum(l => l.DoneTubs);
                double kg = lots.Sum(l => l.DoneKg);
                int target = batch.TargetTubs > 0 ? batch.TargetTubs : lots.Sum(l => l.Tubs);
                double targetKg = batch.TargetKg > 0 ? batch.TargetKg : lots.Sum(l => l.WeightKg);
                var (tot, pz) = FusionLiveViewModel.TatFor(batch);
                BannerText = $"{batch.BatchNo} · {(batch.Status ?? string.Empty).ToUpperInvariant()}";
                SubText = $"Turn around {FusionLiveViewModel.FDur(tot)} · running {FusionLiveViewModel.FDur(tot - pz)}";
                // Progress is weight-based: achieved kg against the batch target weight.
                // No cap — overachievement shows as >100% (e.g. 1035/1000 = 103.5%).
                ProgressPct = targetKg > 0
                    ? kg / targetKg * 100
                    : (target > 0 ? (double)done / target * 100 : 0);
                TargetWeightText = targetKg > 0 ? $"{targetKg:N0} kg" : string.Empty;
                WeightText = $"{kg:N0} kg";
                TubsText = $"{done:N0} / {target:N0}";
                // Coconut count is weight-derived (actual weighed nuts), never tubs x nuts-per-tub.
                NutsText = $"{lots.Sum(l => ActualNuts(l, batch)):N0}";
                TatText = FusionLiveViewModel.FDur(tot);
                Lots.Clear();
                // Active lot = lot of the most recent transaction; fallback to first
                // incomplete, non-paused lot when no transactions exist yet.
                var recentTx = (await repo.GetTransactionsAsync(BatchNo, 1)).FirstOrDefault();
                var activeLot = !string.IsNullOrEmpty(recentTx?.LotNo)
                    ? lots.FirstOrDefault(l => string.Equals(l.LotNo, recentTx!.LotNo, StringComparison.OrdinalIgnoreCase)
                        && !l.IsCompleted && !l.IsPaused)
                    ?? lots.FirstOrDefault(l => !l.IsCompleted && !l.IsPaused)
                    : lots.FirstOrDefault(l => !l.IsCompleted && !l.IsPaused);
                ActiveLotNo = activeLot?.LotNo ?? string.Empty;
                int lotIndex = 0;
                foreach (var l in lots)
                {
                    // Derive tub colour when the persisted value is empty: first lot Orange,
                    // second lot Blue, rest Mixed (mirrors the batch planner).
                    string colour = string.IsNullOrWhiteSpace(l.Colour)
                        ? lotIndex switch { 0 => "Orange", 1 => "Blue", _ => "Mixed" }
                        : l.Colour;
                    Lots.Add(new LiveDisplayLot
                    {
                        Lot = l.LotNo,
                        Supplier = l.SupplierName,
                        LotColor = colour,
                        IsActive = string.Equals(l.LotNo, ActiveLotNo, StringComparison.OrdinalIgnoreCase),
                        AchievedWeight = $"{l.DoneKg:N0} kg",
                        DonePlan = $"{l.DoneTubs:N0} / {l.Tubs:N0}",
                        Pct = l.WeightKg > 0
                            ? l.DoneKg / l.WeightKg * 100
                            : (l.Tubs > 0 ? (double)l.DoneTubs / l.Tubs * 100 : 0),
                    });
                    lotIndex++;
                }
            }
            catch
            {
                // Keep the last frame on transient errors.
            }
        }

        // Actual coconuts are recorded per weigh as Round(weight / lot APW). Use that
        // weight-derived count; fall back to the lot APW calculation for older rows
        // that predate done_nuts population.
        private static int ActualNuts(FusionPlanLot lot, FusionBatch batch)
        {
            if (lot.DoneNuts > 0) return lot.DoneNuts;
            if (lot.DoneKg <= 0) return 0;
            double apw = lot.Nuts > 0 && lot.WeightKg > 0
                ? lot.WeightKg / lot.Nuts
                : batch.TargetApwKg;
            return apw > 0 ? Math.Max(1, (int)Math.Round(lot.DoneKg / apw)) : 0;
        }
    }
}
