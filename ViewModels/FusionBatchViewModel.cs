// Fusion batch creation + FEFO lot planning (mirrors fusion_link_v3_ui.html tab t3).
// Targets -> live FEFO pick list (or manual supplier rows) -> colour/virtual tub assignment ->
// blocking checks -> create batch (persists fusion_batches + fusion_plan_lots). fusion_* only.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using ProWeighSuitePlatforms.Configuration;
using ProWeighSuitePlatforms.Data;
using ProWeighSuitePlatforms.Services;

using ProWeighSuitePlatforms.Navigation;
using ProWeighSuitePlatforms.Models;
namespace ProWeighSuitePlatforms.ViewModels
{
    public sealed class BatchCheck
    {
        public bool Passed { get; set; }
        public bool Blocking { get; set; } = true;
        public string Title { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public string Label => Passed ? "Pass" : Blocking ? "Check" : "Warning";
    }

    public sealed class AssignGroup : ViewModels.BaseViewModel
    {
        public string Supplier { get; set; } = string.Empty;
        public string Colour { get; set; } = string.Empty;
        private string _scanText = string.Empty;
        public string ScanText { get => _scanText; set => SetProperty(ref _scanText, value); }
        private string _assignedDisplay = string.Empty;
        public string AssignedDisplay { get => _assignedDisplay; set => SetProperty(ref _assignedDisplay, value); }
        private string _summary = string.Empty;
        public string Summary { get => _summary; set => SetProperty(ref _summary, value); }
    }

    public sealed class ManualAllocRow : ViewModels.BaseViewModel
    {
        private readonly Action _onChanged;

        public ManualAllocRow(Action onChanged)
        {
            _onChanged = onChanged;
        }

        private string? _supplier;
        public string? Supplier { get => _supplier; set { if (SetProperty(ref _supplier, value)) _onChanged(); } }

        private string _weightText = string.Empty;
        public string WeightText { get => _weightText; set { if (SetProperty(ref _weightText, value ?? string.Empty)) _onChanged(); } }

        private string _availableText = string.Empty;
        public string AvailableText { get => _availableText; set => SetProperty(ref _availableText, value); }

        private string _loadsText = string.Empty;
        public string LoadsText { get => _loadsText; set => SetProperty(ref _loadsText, value); }

        private string? _errorText;
        public string? ErrorText { get => _errorText; set => SetProperty(ref _errorText, value); }

        private string _color = string.Empty;
        public string Color { get => _color; set { if (SetProperty(ref _color, value)) _onChanged(); } }

        private List<string> _availableColors = new() { "Orange", "Blue" };
        public List<string> AvailableColors { get => _availableColors; set => SetProperty(ref _availableColors, value); }
    }

    public sealed class FusionBatchViewModel : ViewModels.BaseViewModel
    {
        public string Title => "Batch creation and lots";

        private readonly AuditService _audit = new();
        private readonly string _username;

        private const string ManualSupplierLabel = "Manual (suppliers & weights)";

        public List<string> SupplierModes { get; } = new() { "Auto FEFO (any suppliers)", ManualSupplierLabel };
        public List<string> TubModes { get; } = new() { "Colour based (orange / blue)", "Virtual (scan tub EPC)" };
        public List<string> LotModes { get; } = new() { "Auto FEFO, all lots now", "Auto FEFO, first lot only", "Supplier wise, add lots manually" };
        public List<string> ColorOptions { get; } = new() { "Orange", "Blue" };
        public ObservableCollection<string> SupplierNames { get; } = new();

        public bool IsManualColourMode => IsManualAlloc && TubMode.StartsWith("Colour", StringComparison.Ordinal);

        private List<FusionSupplier> _suppliers = new();
        private FusionPlanData _data = new();
        private bool _loaded;
        private readonly Dictionary<string, List<string>> _asg = new(StringComparer.OrdinalIgnoreCase);
        private string _assignNote = string.Empty;

        // ---- targets ----
        private DateTime? _batchDate = DateTime.Today;
        public DateTime? BatchDate
        {
            get => _batchDate;
            set { if (SetProperty(ref _batchDate, value)) { _ = RefreshBatchNoAsync(); Replan(); } }
        }
        private string _batchNo = string.Empty;
        public string BatchNo { get => _batchNo; private set => SetProperty(ref _batchNo, value); }
        private string _supplierMode = "Auto FEFO (any suppliers)";
        public string SupplierMode
        {
            get => _supplierMode;
            set
            {
                if (!SetProperty(ref _supplierMode, value)) return;
                RaisePropertyChanged(nameof(IsManualAlloc));
                RaisePropertyChanged(nameof(IsLotModeEnabled));
                RaisePropertyChanged(nameof(IsManualColourMode));
                RaisePropertyChanged(nameof(IsTubAssignmentVisible));
                if (IsManualAlloc && ManualRows.Count == 0) ManualRows.Add(NewManualRow());
                Replan();
            }
        }
        public bool IsManualAlloc => SupplierMode == ManualSupplierLabel;
        public bool IsLotModeEnabled => !IsManualAlloc;
        public bool IsTubAssignmentVisible => !IsManualColourMode;
        private string _tubMode = "Colour based (orange / blue)";
        public string TubMode { get => _tubMode; set { if (SetProperty(ref _tubMode, value)) { Replan(); RaisePropertyChanged(nameof(IsManualColourMode)); RaisePropertyChanged(nameof(IsTubAssignmentVisible)); } } }
        public bool IsVirtual => TubMode.StartsWith("Virtual", StringComparison.Ordinal);
        private string _lotMode = "Auto FEFO, all lots now";
        public string LotMode { get => _lotMode; set { if (SetProperty(ref _lotMode, value)) Replan(); } }
        public bool IsLotManual => !IsManualAlloc && LotMode.StartsWith("Supplier wise", StringComparison.Ordinal);
        private bool FirstLotOnly => !IsManualAlloc && LotMode.StartsWith("Auto FEFO, first", StringComparison.Ordinal);
        private string _targetWeight = string.Empty;
        public string TargetWeight { get => _targetWeight; set { if (SetProperty(ref _targetWeight, value)) Replan(); } }
        private string? _targetWeightError;
        public string? TargetWeightError { get => _targetWeightError; private set => SetProperty(ref _targetWeightError, value); }
        private string _targetApw = "0.5";
        public string TargetApw { get => _targetApw; set { if (SetProperty(ref _targetApw, value)) Replan(); } }
        private string _nutsPerTub = "50";
        public string NutsPerTub { get => _nutsPerTub; set { if (SetProperty(ref _nutsPerTub, value)) Replan(); } }
        private string _targetHours = "16";
        public string TargetHours { get => _targetHours; set { if (SetProperty(ref _targetHours, value)) Replan(); } }
        private string _loopMin = "10";
        public string LoopMin { get => _loopMin; set { if (SetProperty(ref _loopMin, value)) Replan(); } }

        private string _orangePool = "-";
        public string OrangePool { get => _orangePool; private set => SetProperty(ref _orangePool, value); }
        private string _bluePool = "-";
        public string BluePool { get => _bluePool; private set => SetProperty(ref _bluePool, value); }

        public ObservableCollection<ManualAllocRow> ManualRows { get; } = new();
        private string _manualSummary = string.Empty;
        public string ManualSummary { get => _manualSummary; private set => SetProperty(ref _manualSummary, value); }

        // ---- plan outputs ----
        public ObservableCollection<FusionPlanLot> PlanLots { get; } = new();
        public ObservableCollection<AssignGroup> AssignGroups { get; } = new();
        public ObservableCollection<BatchCheck> Checks { get; } = new();
        private string _planNotice = string.Empty;
        public string PlanNotice { get => _planNotice; private set => SetProperty(ref _planNotice, value); }
        private string? _createBlockedReason;
        public string? CreateBlockedReason { get => _createBlockedReason; private set => SetProperty(ref _createBlockedReason, value); }

        private string _kpiCount = "-"; public string KpiCount { get => _kpiCount; private set => SetProperty(ref _kpiCount, value); }
        private string _kpiTubs = "-"; public string KpiTubs { get => _kpiTubs; private set => SetProperty(ref _kpiTubs, value); }
        private string _kpiTph = "-"; public string KpiTph { get => _kpiTph; private set => SetProperty(ref _kpiTph, value); }
        private string _kpiTpm = "-"; public string KpiTpm { get => _kpiTpm; private set => SetProperty(ref _kpiTpm, value); }
        private string _kpiInterval = "-"; public string KpiInterval { get => _kpiInterval; private set => SetProperty(ref _kpiInterval, value); }
        private string _kpiPlanned = "-"; public string KpiPlanned { get => _kpiPlanned; private set => SetProperty(ref _kpiPlanned, value); }

        // ---- saved ----
        public ObservableCollection<FusionBatch> Batches { get; } = new();
        public ObservableCollection<FusionPlanLot> SavedLots { get; } = new();
        private FusionBatch? _selectedBatch;
        public FusionBatch? SelectedBatch
        {
            get => _selectedBatch;
            set { if (SetProperty(ref _selectedBatch, value)) _ = LoadSavedLotsAsync(); }
        }

        private bool _canCreate;
        public bool CanCreate { get => _canCreate; private set => SetProperty(ref _canCreate, value); }

        private string _statusText = string.Empty;
        public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

        private bool _isFormExpanded = true;
        public bool IsFormExpanded
        {
            get => _isFormExpanded;
            set => SetProperty(ref _isFormExpanded, value);
        }

        public ICommand RefreshCommand { get; }
        public ICommand CreateBatchCommand { get; }
        public ICommand CloseBatchCommand { get; }
        public ICommand AutoAssignCommand { get; }
        public ICommand ClearAssignCommand { get; }
        public ICommand ScanTubCommand { get; }
        public ICommand ToggleFormCommand { get; }
        public ICommand AddRowCommand { get; }
        public ICommand RemoveRowCommand { get; }

        public FusionBatchViewModel(string username = "System")
        {
            _username = string.IsNullOrWhiteSpace(username) ? "System" : username;
            RefreshCommand = new ViewModels.RelayCommand(async _ => await LoadAsync());
            CreateBatchCommand = new ViewModels.RelayCommand(async _ => await CreateBatchAsync(), _ => CanCreate);
            CloseBatchCommand = new ViewModels.RelayCommand(async _ => await CloseBatchAsync());
            AutoAssignCommand = new ViewModels.RelayCommand(p => { if (p is AssignGroup g) AutoAssign(g); });
            ClearAssignCommand = new ViewModels.RelayCommand(p => { if (p is AssignGroup g) { _asg[g.Supplier] = new List<string>(); _assignNote = string.Empty; Replan(); } });
            ScanTubCommand = new ViewModels.RelayCommand(p => { if (p is AssignGroup g) ScanTub(g); });
            ToggleFormCommand = new ViewModels.RelayCommand(_ => IsFormExpanded = !IsFormExpanded);
            AddRowCommand = new ViewModels.RelayCommand(_ => AddManualRow());
            RemoveRowCommand = new ViewModels.RelayCommand(p => { if (p is ManualAllocRow row && ManualRows.Remove(row)) Replan(); });
            _ = LoadAsync();
        }

        private static double Num(string s, double dflt)
            => double.TryParse(s, out var v) && v > 0 ? v : dflt;
        private static int NumInt(string s, int dflt)
            => int.TryParse(s, out var v) && v > 0 ? v : dflt;
        private static double ParseKg(string? s)
            => double.TryParse(s, out var v) && v > 0 ? v : 0;
        private static int TargetTubsFor(double tw, double ta, int np)
        {
            int count = (int)Math.Round(tw / ta);
            return (int)Math.Ceiling((double)count / np);
        }

        private bool Eligible(FusionTub t) => FusionBatchPlanner.IsEligible(t, _data.ReplaceAtCycles);

        private PlanRequest BuildRequest(double tw, double ta, int np, double th, double lp) => new()
        {
            Mode = IsManualAlloc ? PlanSupplierMode.Manual : PlanSupplierMode.Auto,
            ManualRows = ManualRows.Select(x => new ManualSupplierRow { Supplier = x.Supplier ?? string.Empty, WeightText = x.WeightText }).ToList(),
            VirtualTubs = IsVirtual,
            FirstLotOnly = FirstLotOnly,
            VirtualAssignments = _asg,
            TargetKg = tw,
            TargetApw = ta,
            NutsPerTub = np,
            TargetHours = th,
            LoopMin = lp,
        };

        private ManualAllocRow NewManualRow() => new(() => { Replan(); RefreshAvailableColors(); });

        // One colour per supplier only: when a row picks Orange/Blue, that colour is
        // removed from every other row's dropdown.
        private void RefreshAvailableColors()
        {
            foreach (var row in ManualRows)
            {
                var takenByOthers = ManualRows
                    .Where(r => r != row
                        && !string.IsNullOrWhiteSpace(r.Supplier)
                        && !string.IsNullOrEmpty(r.Color))
                    .Select(r => r.Color)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                row.AvailableColors = ColorOptions
                    .Where(c => !takenByOthers.Contains(c))
                    .ToList();
            }
        }

        private void AddManualRow()
        {
            ManualRows.Add(NewManualRow());
            Replan();
        }

        private void ShowKpis(int nuts, int loads, double th)
        {
            KpiCount = nuts > 0 ? $"{nuts:N0} nuts" : "-";
            KpiTubs = loads > 0 ? $"{loads:N0}" : "-";
            KpiTph = loads > 0 && th > 0 ? $"{loads / th:N0}" : "-";
            KpiTpm = loads > 0 && th > 0 ? (loads / th / 60).ToString("F2") : "-";
            KpiInterval = loads > 0 && th > 0 ? $"{th * 3600 / loads:F1} s/tub" : "-";
        }

        private void Replan()
        {
            if (!_loaded) return;
            try
            {
                double tw = Num(TargetWeight, 0);
                double ta = Num(TargetApw, 0.5);
                int np = NumInt(NutsPerTub, 50);
                double th = Num(TargetHours, 16);
                double lp = Num(LoopMin, 10);

                TargetWeightError = tw > 0 ? null : "Enter the target weight (kg)";
                OrangePool = _data.Tubs.Count(t => t.Colour == "Orange" && Eligible(t)).ToString();
                BluePool = _data.Tubs.Count(t => t.Colour == "Blue" && Eligible(t)).ToString();

                PlanLots.Clear();
                AssignGroups.Clear();
                Checks.Clear();
                PlanNotice = string.Empty;
                ManualSummary = string.Empty;

                if (IsLotManual)
                {
                    ShowKpis((int)Math.Round(tw / ta), TargetTubsFor(tw, ta, np), th);
                    KpiPlanned = "-";
                    PlanNotice = "Supplier wise mode: create the batch, then add each lot in the Live view after the batch is created.";
                    Checks.Add(new BatchCheck { Passed = tw > 0, Title = "Target weight entered", Detail = tw > 0 ? $"{tw:N0} kg" : "Enter the target weight (kg)" });
                    CanCreate = tw > 0;
                    CreateBlockedReason = tw > 0 ? null : "Enter the target weight (kg).";
                    return;
                }

                var r = FusionBatchPlanner.Plan(_data, BuildRequest(tw, ta, np, th, lp));
                foreach (var l in r.Lots) PlanLots.Add(l);
                ShowKpis(r.Nuts, r.Loads, th);
                KpiPlanned = $"{r.PlannedKg:N0} kg";

                if (IsManualAlloc)
                {
                    for (int i = 0; i < ManualRows.Count && i < r.Rows.Count; i++)
                    {
                        var row = ManualRows[i];
                        var res = r.Rows[i];
                        row.AvailableText = string.IsNullOrEmpty(res.Supplier) ? string.Empty : $"{res.AvailableKg:N0} kg";
                        row.LoadsText = res.Loads > 0 ? $"{res.Loads:N0} loads · {res.PlannedKg:N0} kg" : string.Empty;
                        row.ErrorText = res.Error;
                    }
                    double remaining = tw - r.EnteredKg;
                    ManualSummary = tw <= 0 ? "Enter the target weight first"
                        : $"Allocated {r.EnteredKg:N0} of {tw:N0} kg · "
                          + (Math.Abs(remaining) <= 0.5 ? "matches target" : remaining > 0 ? $"{remaining:N0} kg remaining" : $"{-remaining:N0} kg over");
                }

                int freeAv = r.FreeTubs;
                var notes = new List<string>();
                if (freeAv < _data.Tubs.Count) notes.Add($"Free tubs: {freeAv} of {_data.Tubs.Count}");
                if (!string.IsNullOrEmpty(_assignNote)) notes.Add(_assignNote);
                PlanNotice = string.Join(" · ", notes);

                bool virt = IsVirtual;
                foreach (var s in r.Suppliers)
                {
                    var g = new AssignGroup { Supplier = s, Colour = r.ColourBySupplier[s] };
                    int pool = r.PoolBySupplier[s];
                    if (!virt)
                    {
                        g.Summary = g.Colour == "Mixed"
                            ? $"Colour based: all available tubs · {pool} tubs available"
                            : $"Colour based: {g.Colour} tubs · {pool} tubs available";
                    }
                    else
                    {
                        if (!_asg.TryGetValue(s, out var al)) { al = new List<string>(); _asg[s] = al; }
                        int rec = r.Suppliers.Count == 1 ? freeAv : Math.Max(2, (int)Math.Round(r.ShareBySupplier[s] * freeAv));
                        g.Summary = $"Assigned {al.Count} · recommended {rec}";
                        g.AssignedDisplay = al.Count == 0 ? "No tubs yet" : string.Join(", ", al.Select(e =>
                        {
                            var t = _data.Tubs.FirstOrDefault(x => x.Epc == e);
                            return t != null ? t.TubId : e;
                        }));
                    }
                    AssignGroups.Add(g);
                }

                foreach (var c in r.Checks)
                    Checks.Add(new BatchCheck { Passed = c.Passed, Blocking = c.Blocking, Title = c.Title, Detail = c.Detail });
                CanCreate = r.CanCreate;
                CreateBlockedReason = string.IsNullOrEmpty(r.BlockedReason) ? null : r.BlockedReason;
            }
            catch
            {
                CanCreate = false;
                CreateBlockedReason = "Could not plan the batch. Check the inputs.";
            }
        }

        private FusionTub? FindTub(string val)
        {
            string q = val.Trim().ToLowerInvariant().TrimStart('0');
            return _data.Tubs.FirstOrDefault(t =>
                string.Equals(t.Epc?.TrimStart('0'), q, StringComparison.OrdinalIgnoreCase)
                || string.Equals(t.TubId, val.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        private void ScanTub(AssignGroup g)
        {
            var val = g.ScanText?.Trim() ?? string.Empty;
            g.ScanText = string.Empty;
            if (string.IsNullOrEmpty(val)) return;
            var t = FindTub(val);
            if (t == null) { _assignNote = $"Tub {val} not found in the tub master."; Replan(); return; }
            if (t.IsBlocked) { _assignNote = $"{t.TubId} is blocked."; Replan(); return; }
            if (t.UsedCycles >= _data.ReplaceAtCycles) { _assignNote = $"{t.TubId} has reached its cycle limit and needs replacement."; Replan(); return; }
            if (!string.IsNullOrEmpty(t.AssignedTo) || !string.IsNullOrEmpty(t.AssignedSupplier))
            {
                _assignNote = string.IsNullOrEmpty(t.AssignedTo)
                    ? $"{t.TubId} is already assigned to {t.AssignedSupplier}."
                    : $"{t.TubId} is already assigned to {t.AssignedTo}.";
                Replan();
                return;
            }
            var other = _asg.FirstOrDefault(kv => kv.Value.Contains(t.Epc));
            if (!string.IsNullOrEmpty(other.Key) && !string.Equals(other.Key, g.Supplier, StringComparison.OrdinalIgnoreCase))
            { _assignNote = $"{t.TubId} is already assigned to {other.Key}."; Replan(); return; }
            if (!_asg.TryGetValue(g.Supplier, out var list)) { list = new List<string>(); _asg[g.Supplier] = list; }
            if (!list.Contains(t.Epc)) list.Add(t.Epc);
            _assignNote = string.Empty;
            Replan();
        }

        private void AutoAssign(AssignGroup g)
        {
            var used = _asg.Values.SelectMany(x => x).ToHashSet();
            var free = _data.Tubs.Where(t => Eligible(t) && !used.Contains(t.Epc)).OrderBy(t => t.UsedCycles).ToList();
            if (!_asg.TryGetValue(g.Supplier, out var list)) { list = new List<string>(); _asg[g.Supplier] = list; }
            int freeAv = _data.Tubs.Count(Eligible);
            int need = Math.Max(0, Math.Max(2, (int)Math.Round(freeAv * 0.5)) - list.Count);
            if (free.Count == 0) { _assignNote = "No free tub to assign."; Replan(); return; }
            foreach (var t in free.Take(need)) list.Add(t.Epc);
            _assignNote = string.Empty;
            Replan();
        }

        public async Task LoadAsync()
        {
            try
            {
                await new FusionDatabaseInit(AppConfigurationManager.GetDatabasePath()).EnsureCreatedAsync();
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                var (data, suppliers) = await ReadPlanDataAsync(repo);
                _data = data;
                _suppliers = suppliers;
                _loaded = true;

                var active = _suppliers.Where(s => s.IsActive).Select(s => s.Name).ToList();
                if (!SupplierNames.SequenceEqual(active))
                {
                    SupplierNames.Clear();
                    foreach (var n in active) SupplierNames.Add(n);
                }
                var batches = await repo.GetBatchesAsync();
                Batches.Clear();
                foreach (var b in batches) Batches.Add(b);

                await RefreshBatchNoAsync();
                Replan();
                await LoadSavedLotsAsync();
                StatusText = $"{batches.Count} saved batch(es). Orange = first supplier, blue = second (FEFO).";
            }
            catch (Exception ex)
            {
                StatusText = $"Load failed: {ex.Message}";
            }
        }

        private static async Task<(FusionPlanData Data, List<FusionSupplier> Suppliers)> ReadPlanDataAsync(FusionRepository repo)
        {
            var suppliers = await repo.GetSuppliersAsync();
            var thresholds = await repo.GetConditionThresholdsAsync();
            var replace = await repo.GetTubReplacementSettingsAsync();
            var data = new FusionPlanData
            {
                ActiveSuppliers = suppliers.Where(s => s.IsActive).Select(s => s.Name).ToList(),
                Inward = await repo.GetInwardAsync(2000),
                Tubs = await repo.GetTubsAsync(),
                Reserved = await repo.GetReservedByGrnAsync(),
                ExpiredBelowDays = thresholds.ExpiredBelowDays,
                NearExpiryDays = thresholds.NearExpiryDays,
                ReplaceAtCycles = replace.ReplaceAtCycles,
                WarnCycles = (int)Math.Round(replace.ReplaceAtCycles * replace.WarnPercent / 100.0),
                Today = DateTime.Today,
            };
            return (data, suppliers);
        }

        private async Task RefreshBatchNoAsync()
        {
            try
            {
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                string part = (_batchDate ?? DateTime.Today).ToString("yyyyMMdd");
                int seq = await repo.GetBatchSequenceAsync(part);
                BatchNo = $"BATCH-{part}-{seq:D3}";
            }
            catch { BatchNo = $"BATCH-{(_batchDate ?? DateTime.Today):yyyyMMdd}-001"; }
        }

        private async Task LoadSavedLotsAsync()
        {
            SavedLots.Clear();
            if (SelectedBatch == null) return;
            try
            {
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                foreach (var l in await repo.GetPlanLotsAsync(SelectedBatch.BatchNo)) SavedLots.Add(l);
            }
            catch { }
        }

        public async Task CreateBatchAsync()
        {
            if (string.IsNullOrWhiteSpace(BatchNo)) return;
            try
            {
                double tw = Num(TargetWeight, 0);
                double ta = Num(TargetApw, 0.5);
                int np = NumInt(NutsPerTub, 50);
                double th = Num(TargetHours, 16);
                double lp = Num(LoopMin, 10);
                if (tw <= 0) throw new InvalidOperationException("Enter the target weight (kg) before creating the batch.");

                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                // Re-read stock and tubs so the rules run on current balances, not the screen snapshot.
                var (fresh, _) = await ReadPlanDataAsync(repo);
                List<FusionPlanLot> lots = new();
                if (!IsLotManual)
                {
                    var plan = FusionBatchPlanner.Plan(fresh, BuildRequest(tw, ta, np, th, lp));
                    if (!plan.CanCreate)
                        throw new InvalidOperationException($"Cannot create batch: {plan.BlockedReason}");
                    if (!SameAllocation(plan.Lots, PlanLots))
                        throw new InvalidOperationException("Stock or tub availability changed since the plan was shown. Review the plan and create again.");
                    lots = plan.Lots;
                }

                var batch = new FusionBatch
                {
                    BatchNo = BatchNo.Trim(),
                    TargetKg = tw,
                    BatchDate = (_batchDate ?? DateTime.Today).ToString("yyyy-MM-dd"),
                    SupplierMode = IsManualAlloc ? "manual" : "auto",
                    SupplierName = string.Empty,
                    TubMode = IsVirtual ? "virtual" : "colour",
                    LotMode = IsLotManual ? "manual" : FirstLotOnly ? "first" : "all",
                    TargetApwKg = ta,
                    NutsPerTub = np,
                    TargetHours = th,
                    TubLoopMin = lp,
                };
                foreach (var l in lots) l.BatchNo = batch.BatchNo;
                batch.TargetTubs = IsLotManual ? TargetTubsFor(tw, ta, np) : lots.Sum(l => l.Tubs);
                batch.TargetNuts = IsLotManual ? 0 : lots.Sum(l => l.Nuts);
                await repo.CreateBatchFullAsync(batch);
                await repo.SavePlanLotsAsync(batch.BatchNo, lots);
                await repo.AddBatchEventAsync(batch.BatchNo, "Batch Created");
                foreach (var l in lots)
                    await repo.AddBatchEventAsync(batch.BatchNo, "Lot Created");
                await repo.AddBatchEventAsync(batch.BatchNo, "Running");
                int assigned = await AssignTubsToBatchAsync(repo, batch.BatchNo, lots, fresh.Tubs, fresh.ReplaceAtCycles);
                string allocation = IsManualAlloc
                    ? $"; requested {string.Join(", ", ManualRows.Select(x => $"{x.Supplier} {ParseKg(x.WeightText):0.###} kg"))}"
                      + $"; planned {string.Join(", ", lots.GroupBy(l => l.SupplierName).Select(g => $"{g.Key} {g.Sum(l => l.WeightKg):0.###} kg"))}"
                    : string.Empty;
                await _audit.LogFusionEventAsync(_username, "Fusion_Batch_Created",
                    "FusionBatch", batch.BatchNo,
                    $"Batch {batch.BatchNo} created: target {batch.TargetKg:0.###} kg, {lots.Count} lot(s), " +
                    $"{batch.TargetTubs} target tub(s), {assigned} tub(s) assigned; supplier mode {batch.SupplierMode}, " +
                    $"tub mode {batch.TubMode}, lot mode {batch.LotMode}{allocation}.");
                // Create-and-start needs a live scale: auto-connect when not already reading.
                bool scaleReady = await ScaleConnectionService.EnsureConnectedAsync();
                StatusText = scaleReady
                    ? $"Created batch {batch.BatchNo} with {lots.Count} lot(s). Scale connected."
                    : $"Created batch {batch.BatchNo} with {lots.Count} lot(s). Scale not connected.";
                _asg.Clear();
                _assignNote = string.Empty;
                if (IsManualAlloc)
                {
                    ManualRows.Clear();
                    ManualRows.Add(NewManualRow());
                }
                await LoadAsync();
                // Create-and-start: switch to the live view with the new batch selected.
                FusionNavigation.RequestShowModule("LiveView", batch.BatchNo);
            }
            catch (Exception ex)
            {
                StatusText = $"Create failed: {ex.Message}";
                await _audit.LogErrorAsync(_username, "Create Fusion batch", ex);
            }
        }

        private static bool SameAllocation(IReadOnlyList<FusionPlanLot> a, IReadOnlyList<FusionPlanLot> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i].SupplierName, b[i].SupplierName, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(a[i].GrnNo, b[i].GrnNo, StringComparison.OrdinalIgnoreCase)
                    || a[i].Tubs != b[i].Tubs)
                    return false;
            }
            return true;
        }

        // Holds tubs for the running batch and records the supplier each tub belongs
        // to. The supplier mapping is persisted, not inferred from colour at weigh time.
        private async Task<int> AssignTubsToBatchAsync(FusionRepository repo, string batchNo, List<FusionPlanLot> lots, IReadOnlyList<FusionTub> tubs, int replaceAt)
        {
            var groups = new List<FusionTubAssignmentRequest>();
            if (IsVirtual)
            {
                var plannedSuppliers = new HashSet<string>(
                    lots.Select(l => l.SupplierName), StringComparer.OrdinalIgnoreCase);
                foreach (var kv in _asg)
                {
                    if (!plannedSuppliers.Contains(kv.Key)) continue;
                    string supplier = lots.First(l =>
                        string.Equals(l.SupplierName, kv.Key, StringComparison.OrdinalIgnoreCase)).SupplierName;
                    var ids = new List<string>();
                    foreach (var epc in kv.Value.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var t = tubs.FirstOrDefault(x => string.Equals(x.Epc, epc, StringComparison.OrdinalIgnoreCase));
                        if (t == null)
                            throw new InvalidOperationException($"Tub EPC {epc} was not found in the tub master.");
                        if (!FusionBatchPlanner.IsEligible(t, replaceAt))
                            throw new InvalidOperationException(
                                $"Tub {t.TubId} is no longer free" +
                                (string.IsNullOrEmpty(t.AssignedTo) ? "." : $" (assigned to {t.AssignedTo})."));
                        ids.Add(t.TubId);
                    }
                    if (ids.Count > 0)
                        groups.Add(new FusionTubAssignmentRequest { SupplierName = supplier, TubIds = ids });
                }
            }
            else
            {
                // Colour-based manual mode: each supplier row has its own color selection.
                // Build a supplier -> color map from manual rows so all tubs of that color
                // are assigned to that supplier for this batch.
                var supplierColors = ManualRows
                    .Where(r => !string.IsNullOrWhiteSpace(r.Supplier))
                    .ToDictionary(r => r.Supplier!, r => r.Color, StringComparer.OrdinalIgnoreCase);

                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var supplier in lots.Select(l => l.SupplierName).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var colour = supplierColors.TryGetValue(supplier, out var c) ? c : "Mixed";
                    int planned = lots.Where(l => string.Equals(l.SupplierName, supplier, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Tubs);
                    var pool = tubs
                        .Where(t => FusionBatchPlanner.IsEligible(t, replaceAt) && !used.Contains(t.TubId)
                            && (string.Equals(colour, "Mixed", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(t.Colour, colour, StringComparison.OrdinalIgnoreCase)))
                        .OrderBy(t => t.UsedCycles)
                        .Select(t => t.TubId)
                        .ToList();
                    foreach (var id in pool) used.Add(id);
                    if (pool.Count > 0)
                        groups.Add(new FusionTubAssignmentRequest { SupplierName = supplier, TubIds = pool });
                }
            }

            if (groups.Count == 0) return 0;
            try
            {
                await repo.AssignTubsToBatchAsync(batchNo, groups, _username);
            }
            catch
            {
                // Do not leave a half-created batch running with no supplier-owned
                // tubs. Closing releases whatever assignment made it through.
                await repo.CloseBatchAsync(batchNo, "Tub assignment failed");
                throw;
            }
            return groups.Sum(g => g.TubIds.Count);
        }

        public async Task CloseBatchAsync()
        {
            if (SelectedBatch == null)
            {
                StatusText = "Select a saved batch first.";
                return;
            }
            try
            {
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                int released = await repo.CloseBatchAsync(SelectedBatch.BatchNo, "Batch closed");
                await _audit.LogFusionEventAsync(_username, "Fusion_Batch_Closed",
                    "FusionBatch", SelectedBatch.BatchNo,
                    $"Batch {SelectedBatch.BatchNo} closed; {released} tub(s) released.");
                StatusText = $"Closed batch {SelectedBatch.BatchNo} ({released} tub(s) released).";
                await LoadAsync();
            }
            catch (Exception ex)
            {
                StatusText = $"Close failed: {ex.Message}";
                await _audit.LogErrorAsync(_username, "Close Fusion batch", ex);
            }
        }
    }
}
