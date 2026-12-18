// Fusion inward entry + stock register (mirrors fusion_link_v3_ui.html tab t2).
// Ticket/bay/count captured at the gate; APW, best-before, GRN and coconut
// condition are calculated. fusion_inward (+ fusion_suppliers for names) only.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using ProWeighSuitePlatforms.Configuration;
using ProWeighSuitePlatforms.Data;
using ProWeighSuitePlatforms.Security;
using ProWeighSuitePlatforms.Services;
using ProWeighSuitePlatforms.Services.Scanners;
using System.Text.Json;

using ProWeighSuitePlatforms.Models;
namespace ProWeighSuitePlatforms.ViewModels
{
    public sealed class InwardStockViewModel : ViewModels.BaseViewModel
    {
        public string Title => "Inward";

        private readonly AuditService _audit = new();
        private readonly string _username;
        private readonly ICurrentUserContext? _main;

        public bool CanImportInward => _main == null || HasPermission(_main.CurrentUser, Permission.ImportInward);
        public bool CanDownloadInwardTemplate => _main == null || HasPermission(_main.CurrentUser, Permission.DownloadInwardTemplate);
        public bool CanExportInward => _main == null || HasPermission(_main.CurrentUser, Permission.ExportInward);

        public ObservableCollection<string> SupplierNames { get; } = new();
        public ObservableCollection<string> MaterialNames { get; } = new();
        public ObservableCollection<string> BayNames { get; } = new();
        public ObservableCollection<FusionInwardRow> Rows { get; } = new();

        // Supplier-master parity: search + paging over the inward register.
        public ObservableCollection<FusionInwardRow> PagedRows { get; } = new();
        public ObservableCollection<PageNumberItem> PageNumbers { get; } = new();

        private string _filterText = string.Empty;
        public string FilterText
        {
            get => _filterText;
            set
            {
                if (SetProperty(ref _filterText, value))
                {
                    CurrentPage = 1;
                    UpdatePagedData();
                }
            }
        }

        private int _pageSize = 10;
        public int PageSize
        {
            get => _pageSize;
            set
            {
                if (SetProperty(ref _pageSize, value))
                {
                    CurrentPage = 1;
                    UpdatePagedData();
                }
            }
        }

        private int _currentPage = 1;
        public int CurrentPage
        {
            get => _currentPage;
            set
            {
                if (SetProperty(ref _currentPage, value))
                {
                    UpdatePagedData();
                    RaisePropertyChanged(nameof(TotalPages));
                    RaisePropertyChanged(nameof(PageInfo));
                }
            }
        }

        public int TotalPages => Math.Max(1, (int)Math.Ceiling((double)FilteredRows.Count / Math.Max(1, PageSize)));

        private int _totalRecords;
        public int TotalRecords
        {
            get => _totalRecords;
            private set => SetProperty(ref _totalRecords, value);
        }

        public string PageInfo => $"Page {CurrentPage} of {TotalPages}  ({TotalRecords} records)";

        public string ShowingText
        {
            get
            {
                if (TotalRecords == 0) return "Showing 0 to 0 of 0 entries";
                var from = (CurrentPage - 1) * PageSize + 1;
                var to = Math.Min(CurrentPage * PageSize, TotalRecords);
                return $"Showing {from} to {to} of {TotalRecords} entries";
            }
        }

        private List<FusionInwardRow> FilteredRows
        {
            get
            {
                if (string.IsNullOrWhiteSpace(FilterText))
                    return Rows.ToList();
                var search = FilterText.Trim();
                return Rows.Where(r => RowMatches(r, search)).ToList();
            }
        }

        private static bool RowMatches(FusionInwardRow r, string search)
        {
            return (r.GrnNo?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                || (r.SupplierName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                || (r.MaterialName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                || (r.BayId?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                || (r.TicketNo?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                || (r.Condition?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
        }

        private int _nextGrn = 1;
        private int _nearExpiryDays = FusionSettingsDefaults.NearExpiryDays;
        private int _expiredBelowDays = FusionSettingsDefaults.ExpiredBelowDays;
        private List<FusionSupplier> _suppliers = new();
        private readonly Dictionary<string, int> _materialShelf = new(StringComparer.OrdinalIgnoreCase);

        private string _ticketNo = string.Empty;
        public string TicketNo { get => _ticketNo; set { if (SetProperty(ref _ticketNo, value)) ValidateTicketNo(); } }
        private DateTime? _inwardDate;
        public DateTime? InwardDate { get => _inwardDate; set { if (SetProperty(ref _inwardDate, value)) { ValidateInwardDate(); Recalc(); } } }
        private string _supplierName = string.Empty;
        public string SupplierName
        {
            get => _supplierName;
            set
            {
                if (SetProperty(ref _supplierName, value))
                {
                    ValidateSupplierName();
                    Recalc();
                }
            }
        }
        private string _bayId = string.Empty;
        public string BayId { get => _bayId; set { if (SetProperty(ref _bayId, value)) ValidateBayId(); } }
        private string _materialName = string.Empty;
        public string MaterialName
        {
            get => _materialName;
            set
            {
                if (SetProperty(ref _materialName, value))
                {
                    ValidateMaterialName();
                    Recalc();
                }
            }
        }
        private string _shelfLifeText = string.Empty;
        public string ShelfLifeText { get => _shelfLifeText; set { if (SetProperty(ref _shelfLifeText, value)) { ValidateShelfLifeText(); Recalc(); } } }
        private string _weightKgText = string.Empty;
        public string WeightKgText { get => _weightKgText; set { if (SetProperty(ref _weightKgText, value)) { ValidateWeightKgText(); Recalc(); } } }
        private string _countText = string.Empty;
        public string CountText { get => _countText; set { if (SetProperty(ref _countText, value)) { ValidateCountText(); Recalc(); } } }

        private string? _ticketNoError;
        public string? TicketNoError { get => _ticketNoError; private set => SetProperty(ref _ticketNoError, value); }
        private string? _inwardDateError;
        public string? InwardDateError { get => _inwardDateError; private set => SetProperty(ref _inwardDateError, value); }
        private string? _supplierNameError;
        public string? SupplierNameError { get => _supplierNameError; private set => SetProperty(ref _supplierNameError, value); }
        private string? _bayIdError;
        public string? BayIdError { get => _bayIdError; private set => SetProperty(ref _bayIdError, value); }
        private string? _materialNameError;
        public string? MaterialNameError { get => _materialNameError; private set => SetProperty(ref _materialNameError, value); }
        private string? _shelfLifeTextError;
        public string? ShelfLifeTextError { get => _shelfLifeTextError; private set => SetProperty(ref _shelfLifeTextError, value); }
        private string? _weightKgTextError;
        public string? WeightKgTextError { get => _weightKgTextError; private set => SetProperty(ref _weightKgTextError, value); }
        private string? _countTextError;
        public string? CountTextError { get => _countTextError; private set => SetProperty(ref _countTextError, value); }

        public bool HasFormErrors => !string.IsNullOrEmpty(TicketNoError)
            || !string.IsNullOrEmpty(InwardDateError)
            || !string.IsNullOrEmpty(SupplierNameError)
            || !string.IsNullOrEmpty(BayIdError)
            || !string.IsNullOrEmpty(MaterialNameError)
            || !string.IsNullOrEmpty(ShelfLifeTextError)
            || !string.IsNullOrEmpty(WeightKgTextError)
            || !string.IsNullOrEmpty(CountTextError);

        // Edit state: Edit fills the entry form above and the submit button flips to "Update inward".
        // GRN is the PK, so it stays locked while editing.
        private bool _isEditing;
        public bool IsEditing
        {
            get => _isEditing;
            private set
            {
                if (SetProperty(ref _isEditing, value))
                {
                    RaisePropertyChanged(nameof(FormTitle));
                    RaisePropertyChanged(nameof(SubmitButtonText));
                }
            }
        }

        private string _editingGrnNo = string.Empty;
        public string EditingGrnNo { get => _editingGrnNo; private set => SetProperty(ref _editingGrnNo, value); }

        private bool _isFormExpanded = true;
        public bool IsFormExpanded
        {
            get => _isFormExpanded;
            set => SetProperty(ref _isFormExpanded, value);
        }

        public string FormTitle => IsEditing
            ? $"Edit inward entry ({EditingGrnNo})"
            : "New inward entry (from main-gate weighbridge ticket)";
        public string SubmitButtonText => IsEditing ? "Update inward" : "Save inward";

        private string _apwText = string.Empty;
        public string ApwText { get => _apwText; private set => SetProperty(ref _apwText, value); }
        private string _bestBeforeText = string.Empty;
        public string BestBeforeText { get => _bestBeforeText; private set => SetProperty(ref _bestBeforeText, value); }
        private string _nextGrnText = string.Empty;
        public string NextGrnText { get => _nextGrnText; private set => SetProperty(ref _nextGrnText, value); }
        private string _conditionText = string.Empty;
        public string ConditionText { get => _conditionText; private set => SetProperty(ref _conditionText, value); }

        private string _kpiStock = "-";
        public string KpiStock { get => _kpiStock; private set => SetProperty(ref _kpiStock, value); }
        private string _kpiNuts = "-";
        public string KpiNuts { get => _kpiNuts; private set => SetProperty(ref _kpiNuts, value); }
        private string _kpiUsable = "-";
        public string KpiUsable { get => _kpiUsable; private set => SetProperty(ref _kpiUsable, value); }
        private string _kpiExpired = "-";
        public string KpiExpired { get => _kpiExpired; private set => SetProperty(ref _kpiExpired, value); }

        private string _statusText = string.Empty;
        public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

        // Legend labels reflecting the active Fusion Settings thresholds.
        public string LegendFreshText => $"Fresh (> {_nearExpiryDays} days)";
        public string LegendNearText => $"Near Expiry ({_expiredBelowDays}–{_nearExpiryDays} days)";
        public string LegendExpiredText => $"Expired (< {_expiredBelowDays} days)";

        public ICommand RefreshCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand ToggleFormCommand { get; }
        public ICommand CancelEditCommand { get; }
        public ICommand PrevPageCommand { get; }
        public ICommand NextPageCommand { get; }
        public ICommand GoToPageCommand { get; }
        public ICommand ImportCsvCommand { get; }
        public ICommand DownloadTemplateCommand { get; }
        public ICommand ExportInwardsCommand { get; }
        public ICommand ScanQrCommand { get; }
        public ICommand CancelQrCommand { get; }

        private bool _qrScanning;
        public bool QrScanning
        {
            get => _qrScanning;
            set
            {
                if (SetProperty(ref _qrScanning, value))
                {
                    RaisePropertyChanged(nameof(QrScanButtonText));
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested();
                }
            }
        }
        public string QrScanButtonText => QrScanning ? "Scanning… (press Cancel)" : "Scan QR";

        private string _lastQrLabel = string.Empty;
        public string LastQrLabel { get => _lastQrLabel; private set => SetProperty(ref _lastQrLabel, value); }

        private string _qrScanStatus = string.Empty;
        public string QrScanStatus { get => _qrScanStatus; private set => SetProperty(ref _qrScanStatus, value); }

        private bool _qrSubscribed;

        public InwardStockViewModel(string username = "System", ICurrentUserContext? main = null)
        {
            _username = string.IsNullOrWhiteSpace(username) ? "System" : username;
            _main = main;
            RefreshCommand = new ViewModels.RelayCommand(async _ => await LoadAsync());
            SaveCommand = new ViewModels.RelayCommand(async _ => await AddOrUpdateAsync());
            ToggleFormCommand = new ViewModels.RelayCommand(_ => IsFormExpanded = !IsFormExpanded);
            CancelEditCommand = new ViewModels.RelayCommand(_ => CancelEdit());
            PrevPageCommand = new ViewModels.RelayCommand(_ => { if (CurrentPage > 1) CurrentPage--; }, _ => CurrentPage > 1);
            NextPageCommand = new ViewModels.RelayCommand(_ => { if (CurrentPage < TotalPages) CurrentPage++; }, _ => CurrentPage < TotalPages);
            GoToPageCommand = new ViewModels.RelayCommand(param =>
            {
                if (param is int page && page >= 1 && page <= Math.Max(1, TotalPages) && page != CurrentPage)
                    CurrentPage = page;
            });
            ImportCsvCommand = new ViewModels.RelayCommand(async _ => await ImportCsvAsync(), _ => CanImportInward);
            DownloadTemplateCommand = new ViewModels.RelayCommand(_ => DownloadTemplate(), _ => CanDownloadInwardTemplate);
            ExportInwardsCommand = new ViewModels.RelayCommand(async _ => await ExportCsvAsync(), _ => CanExportInward);
            ScanQrCommand = new ViewModels.RelayCommand(async _ => await ToggleQrScanningAsync(), _ => !QrScanning);
            CancelQrCommand = new ViewModels.RelayCommand(_ => CancelQrScanning(), _ => QrScanning);
            _ = LoadAsync();
        }

        internal static FusionInwardRow ToRow(FusionInward g,
            int nearExpiryDays = FusionSettingsDefaults.NearExpiryDays,
            int expiredBelowDays = FusionSettingsDefaults.ExpiredBelowDays)
        {
            string date = !string.IsNullOrEmpty(g.InwardDate) ? g.InwardDate
                : (g.ReceivedAt.Length >= 10 ? g.ReceivedAt[..10] : DateTime.Today.ToString("yyyy-MM-dd"));
            double apw = g.CoconutCount > 0 ? g.WeightKg / g.CoconutCount : 0;
            var bb = FusionConditions.BestBefore(date, g.ShelfLifeDays);
            int left = (bb.Date - DateTime.Today).Days;
            double q = g.SampleKg + g.SpoilKg + g.WaterLossKg + g.BrokenKg + g.RejectionKg;
            double avail = g.WeightKg - q;
            double availNuts = (g.WeightKg > 0 && g.CoconutCount > 0)
                ? Math.Round(avail * g.CoconutCount / g.WeightKg) - g.ConsumedNuts : 0;
            return new FusionInwardRow
            {
                GrnNo = g.GrnNo,
                InwardDate = date,
                TicketNo = string.IsNullOrEmpty(g.TicketNo) ? "-" : g.TicketNo,
                SupplierName = g.SupplierName,
                BayId = g.BayId,
                MaterialName = g.MaterialName,
                ShelfLifeDays = g.ShelfLifeDays,
                BestBefore = bb.ToString("yyyy-MM-dd"),
                DaysLeft = left,
                WeightKg = g.WeightKg,
                CoconutCount = g.CoconutCount,
                ApwKg = apw,
                BalanceKg = avail - g.ConsumedKg,
                BalanceNuts = availNuts,
                Condition = FusionConditions.ForStock(availNuts, left, nearExpiryDays, expiredBelowDays),
            };
        }

        private void Recalc()
        {
            double.TryParse(WeightKgText, out var w);
            double.TryParse(CountText, out var c);
            int.TryParse(ShelfLifeText, out var sl);
            ApwText = (w > 0 && c > 0) ? (w / c).ToString("F3") : string.Empty;
            var d = InwardDate ?? DateTime.Today;
            NextGrnText = IsEditing ? EditingGrnNo : $"GRN-{_nextGrn}";
            if (sl > 0)
            {
                var bb = d.AddDays(sl);
                BestBeforeText = bb.ToString("yyyy-MM-dd");
                ConditionText = FusionConditions.ForPreview((bb.Date - DateTime.Today).Days, _nearExpiryDays, _expiredBelowDays);
            }
            else
            {
                BestBeforeText = string.Empty;
                ConditionText = string.Empty;
            }
        }

        internal static string? ValidateTicketNo(string? ticket)
        {
            var v = (ticket ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(v))
                return "Ticket no is required.";
            if (v.Length > 30)
                return "Ticket no must not exceed 30 characters.";
            return null;
        }

        internal static string? ValidateInwardDate(DateTime? date)
        {
            if (!date.HasValue)
                return "Inward date is required.";
            if (date.Value.Date > DateTime.Today)
                return "Inward date cannot be in the future.";
            return null;
        }

        internal static string? ValidateSupplierName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Supplier is required.";
            return null;
        }

        internal static string? ValidateMaterialName(string? name, bool required)
        {
            if (!required)
                return null;
            if (string.IsNullOrWhiteSpace(name))
                return "Material is required.";
            return null;
        }

        internal static string? ValidateShelfLife(string? text)
        {
            var v = (text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(v))
                return "Shelf life is required.";
            if (!int.TryParse(v, out var days) || days <= 0)
                return "Shelf life must be a whole number greater than 0.";
            if (days > 9999)
                return "Shelf life must not exceed 9999 days.";
            return null;
        }

        internal static string? ValidateBayId(string? bay)
        {
            var v = (bay ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(v))
                return "Bay is required.";
            if (v.Length > 50)
                return "Bay must not exceed 50 characters.";
            return null;
        }

        internal static bool TryParsePositive(string? text, out double value)
        {
            value = 0;
            var v = (text ?? string.Empty).Trim();
            if (!double.TryParse(v, NumberStyles.Number, CultureInfo.CurrentCulture, out value)
                && !double.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
                return false;
            return value > 0;
        }

        internal static string? ValidateWeight(string? text)
        {
            var v = (text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(v))
                return "Weight is required.";
            if (!TryParsePositive(v, out var w))
                return "Weight must be a positive number.";
            if (w > 1000000)
                return "Weight must not exceed 1000000 kg.";
            return null;
        }

        internal static bool TryParseCount(string? text, out long count)
        {
            count = 0;
            var v = (text ?? string.Empty).Trim();
            if (!long.TryParse(v, NumberStyles.Number, CultureInfo.CurrentCulture, out count)
                && !long.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out count))
                return false;
            return count > 0;
        }

        internal static string? ValidateCount(string? text)
        {
            var v = (text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(v))
                return "Coconut count is required.";
            if (!TryParseCount(v, out var c))
                return "Coconut count must be a whole number greater than 0.";
            if (c > 100000000)
                return "Coconut count must not exceed 100000000.";
            return null;
        }

        private void ValidateTicketNo() => TicketNoError = ValidateTicketNo(TicketNo);
        private void ValidateInwardDate() => InwardDateError = ValidateInwardDate(InwardDate);

        private void ValidateSupplierName()
        {
            SupplierNameError = ValidateSupplierName(SupplierName);
            if (SupplierNameError == null && SupplierNames.Count > 0
                && !SupplierNames.Any(n => string.Equals(n, (SupplierName ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)))
                SupplierNameError = "Select an active supplier.";
        }

        private void ValidateMaterialName() => MaterialNameError = ValidateMaterialName(MaterialName, MaterialNames.Count > 0);
        private void ValidateBayId()
        {
            BayIdError = ValidateBayId(BayId);
            if (BayIdError == null && BayNames.Count > 0
                && !BayNames.Any(n => string.Equals(n, (BayId ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)))
                BayIdError = "Select an active bay.";
        }
        private void ValidateShelfLifeText() => ShelfLifeTextError = ValidateShelfLife(ShelfLifeText);
        private void ValidateWeightKgText() => WeightKgTextError = ValidateWeight(WeightKgText);
        private void ValidateCountText() => CountTextError = ValidateCount(CountText);

        private void ValidateForm()
        {
            ValidateTicketNo();
            ValidateInwardDate();
            ValidateSupplierName();
            ValidateMaterialName();
            ValidateBayId();
            ValidateShelfLifeText();
            ValidateWeightKgText();
            ValidateCountText();
        }

        private string? FirstFormError() =>
            !string.IsNullOrEmpty(TicketNoError) ? TicketNoError
            : !string.IsNullOrEmpty(InwardDateError) ? InwardDateError
            : !string.IsNullOrEmpty(SupplierNameError) ? SupplierNameError
            : !string.IsNullOrEmpty(MaterialNameError) ? MaterialNameError
            : !string.IsNullOrEmpty(BayIdError) ? BayIdError
            : !string.IsNullOrEmpty(ShelfLifeTextError) ? ShelfLifeTextError
            : !string.IsNullOrEmpty(WeightKgTextError) ? WeightKgTextError
            : !string.IsNullOrEmpty(CountTextError) ? CountTextError
            : null;

        public async Task LoadAsync()
        {
            try
            {
                await new FusionDatabaseInit(AppConfigurationManager.GetDatabasePath()).EnsureCreatedAsync();
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                (_nearExpiryDays, _expiredBelowDays) = await repo.GetConditionThresholdsAsync();
                _suppliers = await repo.GetSuppliersAsync();
                var active = _suppliers.Where(s => s.IsActive).Select(s => s.Name).ToList();
                SupplierNames.Clear();
                foreach (var n in active) SupplierNames.Add(n);
                if (!string.IsNullOrEmpty(SupplierName) && !active.Contains(SupplierName))
                    SupplierName = string.Empty;
                // No default supplier is pre-filled: the operator must choose one explicitly.

                // Bay dropdown shows active bays only (same rule as suppliers).
                var bays = await repo.GetBaysAsync();
                var activeBays = bays
                    .Where(b => b.IsActive && !string.IsNullOrWhiteSpace(b.BayId))
                    .Select(b => b.BayId.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                BayNames.Clear();
                foreach (var n in activeBays) BayNames.Add(n);

                var materials = await repo.GetActiveMaterialsAsync();
                _materialShelf.Clear();
                foreach (var m in materials) _materialShelf[m.Name] = m.ShelfLife;
                var names = materials.Select(m => m.Name).ToList();
                MaterialNames.Clear();
                foreach (var n in names) MaterialNames.Add(n);
                if (!string.IsNullOrEmpty(MaterialName) && !_materialShelf.ContainsKey(MaterialName))
                    MaterialName = string.Empty;
                // No default material is pre-filled: the operator must choose one explicitly.

                _nextGrn = await repo.GetInwardSequenceAsync();

                var inwardList = await repo.GetInwardAsync(2000);
                var rows = inwardList.Select(g => ToRow(g, _nearExpiryDays, _expiredBelowDays)).ToList();
                Rows.Clear();
                foreach (var r in rows) Rows.Add(r);

                if (CurrentPage > Math.Max(1, (int)Math.Ceiling((double)Rows.Count / Math.Max(1, PageSize))))
                    _currentPage = 1;
                UpdatePagedData();

                KpiStock = $"{rows.Sum(r => r.BalanceKg):N0} kg";
                KpiNuts = $"{rows.Sum(r => r.BalanceNuts):N0}";
                KpiUsable = $"{rows.Where(r => r.Condition != "Expired").Sum(r => r.BalanceNuts):N0}";
                KpiExpired = $"{rows.Where(r => r.Condition == "Expired").Sum(r => r.BalanceNuts):N0}";
                StatusText = $"{rows.Count} inward record(s). < {_expiredBelowDays} Expired · {_expiredBelowDays}–{_nearExpiryDays} Near Expiry · > {_nearExpiryDays} Fresh.";
                RaisePropertyChanged(nameof(LegendFreshText));
                RaisePropertyChanged(nameof(LegendNearText));
                RaisePropertyChanged(nameof(LegendExpiredText));
                Recalc();
            }
            catch (Exception ex)
            {
                StatusText = $"Load failed: {ex.Message}";
            }
        }

        public async Task SaveAsync()
        {
            ValidateForm();
            if (HasFormErrors)
            {
                StatusText = FirstFormError() ?? "Please fix validation errors before saving.";
                return;
            }
            var supplier = (SupplierName ?? string.Empty).Trim();
            var material = (MaterialName ?? string.Empty).Trim();
            var bay = (BayId ?? string.Empty).Trim();
            TryParsePositive(WeightKgText, out var w);
            TryParseCount(CountText, out var c);
            int.TryParse(ShelfLifeText, out var sl);
            try
            {
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                var ticket = (TicketNo ?? string.Empty).Trim();
                if (await repo.InwardTicketExistsAsync(ticket))
                {
                    TicketNoError = $"Ticket no {ticket} is already used by another inward entry.";
                    StatusText = TicketNoError;
                    return;
                }
                var grn = await repo.GetNextInwardGrnAsync();
                var d = (InwardDate ?? DateTime.Today).ToString("yyyy-MM-dd");
                // supplier_id references the shared suppliers table (integer PK);
                // resolve it from the chosen supplier name (mirrors the fusion
                // supplier into the shared table when needed) instead of 0.
                var supplierId = await repo.ResolveSupplierIdByNameAsync(supplier);
                var inward = new FusionInward
                {
                    GrnNo = grn,
                    SupplierId = supplierId,
                    SupplierName = supplier,
                    TicketNo = (TicketNo ?? string.Empty).Trim(),
                    InwardDate = d,
                    ReceivedAt = d,
                    BayId = bay,
                    MaterialName = material,
                    ShelfLifeDays = sl,
                    WeightKg = w,
                    CoconutCount = c,
                };
                await repo.AddInwardFullAsync(inward);
                await _audit.LogFusionEventAsync(_username, "Fusion_Inward_Created",
                    "FusionInward", grn,
                    $"Inward {grn} created: supplier {supplier}, material {material}, bay {bay}, " +
                    $"ticket {inward.TicketNo}, {w:0.###} kg / {c:0} nuts, shelf life {sl} day(s).",
                    AuditCategory.Transaction, AuditSeverity.Info,
                    null, $"GRN={grn}; Supplier={supplier}; Material={material}; Bay={bay}; WeightKg={w}; Nuts={c}; ShelfLifeDays={sl}");
                StatusText = $"{grn} saved to {supplier}'s account, bay {bay}, APW {(w / c):F3}.";
                TicketNo = BayId = ShelfLifeText = WeightKgText = CountText = string.Empty;
                // Clearing fires live validation — reset errors so a fresh form shows no red messages.
                TicketNoError = BayIdError = ShelfLifeTextError = WeightKgTextError = CountTextError = null;
                await LoadAsync();
            }
            catch (Exception ex)
            {
                StatusText = $"Save failed: {ex.Message}";
                await _audit.LogErrorAsync(_username, "Create Fusion inward", ex);
            }
        }

        public async Task AddOrUpdateAsync()
        {
            if (IsEditing)
                await SaveEditAsync();
            else
                await SaveAsync();
        }

        public void BeginEdit(FusionInwardRow row)
        {
            if (row == null) return;
            EditingGrnNo = row.GrnNo ?? string.Empty;
            TicketNo = row.TicketNo == "-" ? string.Empty : (row.TicketNo ?? string.Empty);
            if (DateTime.TryParse(row.InwardDate, out var d))
                InwardDate = d;
            else
                InwardDate = DateTime.Today;
            SupplierName = row.SupplierName ?? string.Empty;
            MaterialName = row.MaterialName ?? string.Empty;
            // Keep the stored shelf life so it can be reviewed or corrected on edit.
            ShelfLifeText = row.ShelfLifeDays > 0 ? row.ShelfLifeDays.ToString() : string.Empty;
            BayId = row.BayId ?? string.Empty;
            WeightKgText = row.WeightKg.ToString(CultureInfo.InvariantCulture);
            CountText = row.CoconutCount.ToString("F0", CultureInfo.InvariantCulture);
            TicketNoError = InwardDateError = SupplierNameError = MaterialNameError
                = BayIdError = ShelfLifeTextError = WeightKgTextError = CountTextError = null;
            IsEditing = true;
            IsFormExpanded = true;
            Recalc();
            StatusText = $"Editing {EditingGrnNo}. Update the details above and click Update inward.";
        }

        public void CancelEdit()
        {
            IsEditing = false;
            EditingGrnNo = string.Empty;
            TicketNo = BayId = ShelfLifeText = WeightKgText = CountText = string.Empty;
            TicketNoError = InwardDateError = SupplierNameError = MaterialNameError
                = BayIdError = ShelfLifeTextError = WeightKgTextError = CountTextError = null;
            Recalc();
        }

        public async Task SaveEditAsync()
        {
            ValidateForm();
            if (HasFormErrors)
            {
                StatusText = FirstFormError() ?? "Please fix validation errors before updating.";
                return;
            }
            var supplier = (SupplierName ?? string.Empty).Trim();
            var material = (MaterialName ?? string.Empty).Trim();
            var bay = (BayId ?? string.Empty).Trim();
            TryParsePositive(WeightKgText, out var w);
            TryParseCount(CountText, out var c);
            int.TryParse(ShelfLifeText, out var sl);
            try
            {
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                var ticket = (TicketNo ?? string.Empty).Trim();
                if (await repo.InwardTicketExistsAsync(ticket, EditingGrnNo))
                {
                    TicketNoError = $"Ticket no {ticket} is already used by another inward entry.";
                    StatusText = TicketNoError;
                    return;
                }
                var d = (InwardDate ?? DateTime.Today).ToString("yyyy-MM-dd");
                // Resolve the shared suppliers.id from the name (never reset the
                // column back to 0 on edit).
                var supplierId = await repo.ResolveSupplierIdByNameAsync(supplier);
                var old = await repo.GetInwardByGrnAsync(EditingGrnNo);
                var inward = new FusionInward
                {
                    GrnNo = EditingGrnNo,
                    SupplierId = supplierId,
                    TicketNo = ticket,
                    InwardDate = d,
                    ReceivedAt = d,
                    SupplierName = supplier,
                    BayId = bay,
                    MaterialName = material,
                    ShelfLifeDays = sl,
                    WeightKg = w,
                    CoconutCount = c,
                };
                await repo.UpdateInwardFullAsync(inward);
                await _audit.LogFusionEventAsync(_username, "Fusion_Inward_Updated",
                    "FusionInward", EditingGrnNo,
                    $"Inward {EditingGrnNo} updated: supplier {supplier}, material {material}, bay {bay}, " +
                    $"ticket {ticket}, {w:0.###} kg / {c:0} nuts, shelf life {sl} day(s).",
                    AuditCategory.Transaction, AuditSeverity.Info,
                    old is null ? null : $"Supplier={old.SupplierName}; Material={old.MaterialName}; Bay={old.BayId}; WeightKg={old.WeightKg}; Nuts={old.CoconutCount}; ShelfLifeDays={old.ShelfLifeDays}",
                    $"Supplier={supplier}; Material={material}; Bay={bay}; WeightKg={w}; Nuts={c}; ShelfLifeDays={sl}");
                StatusText = $"Updated {EditingGrnNo}.";
                CancelEdit();
                await LoadAsync();
            }
            catch (Exception ex)
            {
                StatusText = $"Save failed: {ex.Message}";
                await _audit.LogErrorAsync(_username, "Update Fusion inward", ex);
            }
        }

        // ===== QR scanning for inward entry =====
        private async Task ToggleQrScanningAsync()
        {
            try
            {
                var svc = ScannerServiceLocator.Current;
                if (svc == null)
                {
                    QrScanStatus = "Scanner service not available.";
                    return;
                }
                if (_qrSubscribed) return;

                // Load QR settings from Fusion settings
                var (qrEnabled, _, qrPairs) = await LoadQrSettingsAsync();
                if (!qrEnabled)
                {
                    QrScanStatus = "QR scanning is disabled. Enable it in Fusion settings first.";
                    return;
                }
                if (qrPairs == null || qrPairs.Count == 0)
                {
                    QrScanStatus = "QR field mapping is not configured in Fusion settings.";
                    return;
                }

                svc.BarcodeScanned -= OnQrBarcodeScanned;
                svc.BarcodeScanned += OnQrBarcodeScanned;
                _qrSubscribed = true;
                QrScanning = true;
                LastQrLabel = string.Empty;
                QrScanStatus = "Waiting for QR scan… scan a code now.";
            }
            catch (Exception ex)
            {
                QrScanStatus = $"QR scan start failed: {ex.Message}";
            }
        }

        private void CancelQrScanning()
        {
            try
            {
                var svc = ScannerServiceLocator.Current;
                if (svc != null && _qrSubscribed)
                    svc.BarcodeScanned -= OnQrBarcodeScanned;
            }
            catch { }
            _qrSubscribed = false;
            QrScanning = false;
            QrScanStatus = "QR scanning cancelled.";
        }

        private void OnQrBarcodeScanned(object? sender, ScannerBarcodeEventArgs? e)
        {
            try
            {
                if (e == null) return;
                string label = e.Label ?? string.Empty;
                string raw = e.RawHex ?? string.Empty;
                string data = (label.Trim().Length > 0 ? label : raw).Trim();
                if (string.IsNullOrWhiteSpace(data)) return;

                // Debounce duplicate scans within 800ms
                var now = DateTime.Now;
                if (string.Equals(data, _lastQrLabel, StringComparison.OrdinalIgnoreCase)
                    && (now - _lastQrScanAt).TotalMilliseconds < 800)
                    return;
                _lastQrLabel = data;
                _lastQrScanAt = now;

                _ = ApplyQrToFormAsync(data);
            }
            catch { }
        }
        private DateTime _lastQrScanAt = DateTime.MinValue;

        // QR settings for inward entry are stored in Fusion settings (fusion_settings).
        // Persisted as a flat list: payloadKey1,field1,payloadKey2,field2,...
        private async Task<(bool Enabled, string Format, List<(string Payload, string Field)> Pairs)> LoadQrSettingsAsync()
        {
            var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
            var enabledRaw = await repo.GetSettingAsync(FusionSettingsKeys.QrEnabled, FusionSettingsDefaults.QrEnabled.ToString());
            bool enabled = enabledRaw.Trim().ToLowerInvariant() == "true";
            var format = await repo.GetSettingAsync(FusionSettingsKeys.QrFieldMappingFormat, FusionSettingsDefaults.QrFieldMappingFormat);
            var value = await repo.GetSettingAsync(FusionSettingsKeys.QrFieldMappingValue, FusionSettingsDefaults.QrFieldMappingValue);
            var pairs = ParseQrMappingPairs(value);
            return (enabled, format, pairs);
        }

        private static List<(string Payload, string Field)> ParseQrMappingPairs(string value)
        {
            var pairs = new List<(string Payload, string Field)>();
            if (string.IsNullOrWhiteSpace(value)) return pairs;
            var tokens = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < tokens.Length; i += 2)
                pairs.Add((tokens[i], tokens[i + 1]));
            return pairs;
        }

        private async Task ApplyQrToFormAsync(string qrData)
        {
            try
            {
                var (_, format, qrPairs) = await LoadQrSettingsAsync();
                if (qrPairs == null || qrPairs.Count == 0)
                {
                    SetQrScanStatus("QR field mapping not configured in Fusion settings.");
                    return;
                }

                Dictionary<string, string> fields;
                if (string.Equals(format, "Json", StringComparison.OrdinalIgnoreCase))
                    fields = ParseQrJson(qrData, qrPairs);
                else
                    fields = ParseQrCsv(qrData, qrPairs);

                if (fields.Count == 0)
                {
                    SetQrScanStatus("QR data did not match the configured field mapping.");
                    return;
                }

                var disp = Application.Current?.Dispatcher;
                Action apply = () =>
                {
                    // Populate form fields from mapped QR data. Bay and Shelf Life
                    // are intentionally left for manual entry by the operator.
                    if (fields.TryGetValue("TicketNo", out var ticket)) TicketNo = ticket;
                    if (fields.TryGetValue("Supplier", out var supplier)) SupplierName = supplier;
                    if (fields.TryGetValue("Material", out var material)) MaterialName = material;
                    if (fields.TryGetValue("WeightKg", out var weightStr)
                        && double.TryParse(weightStr, NumberStyles.Number, CultureInfo.InvariantCulture, out var w))
                        WeightKgText = w.ToString("0.###", CultureInfo.InvariantCulture);
                    if (fields.TryGetValue("CoconutCount", out var countStr)
                        && long.TryParse(countStr, NumberStyles.Number, CultureInfo.InvariantCulture, out var c))
                        CountText = c.ToString("0", CultureInfo.InvariantCulture);
                    // InwardDate: if provided in QR, parse it; otherwise leave for user.
                    if (fields.TryGetValue("InwardDate", out var dateStr)
                        && DateTime.TryParseExact(dateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                        InwardDate = parsedDate;

                    // Recalculate derived fields (APW, Best Before, Condition)
                    Recalc();

                    QrScanning = false;
                    _qrSubscribed = false;
                    var svc = ScannerServiceLocator.Current;
                    if (svc != null)
                        svc.BarcodeScanned -= OnQrBarcodeScanned;

                    QrScanStatus = $"QR scanned. Fields auto-filled: {string.Join(", ", fields.Keys)}. Bay and Shelf Life still need manual entry.";
                    LastQrLabel = qrData;
                };
                if (disp != null && !disp.CheckAccess())
                    disp.InvokeAsync(apply);
                else
                    apply();
            }
            catch (Exception ex)
            {
                SetQrScanStatus($"QR apply failed: {ex.Message}");
            }
        }

        private void SetQrScanStatus(string status)
        {
            var disp = Application.Current?.Dispatcher;
            Action set = () => QrScanStatus = status;
            if (disp != null && !disp.CheckAccess())
                disp.InvokeAsync(set);
            else
                set();
        }

        // ---- Field mapping parsers ----
        // Mapping is a list of (payload key → transaction field) pairs.
        // CSV positional: position i of the QR record maps to pairs[i].Field.
        private static Dictionary<string, string> ParseQrCsv(string qrData, List<(string Payload, string Field)> pairs)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var values = qrData.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < pairs.Count && i < values.Length; i++)
            {
                var col = NormalizeQrColumnKey(pairs[i].Field);
                if (!string.IsNullOrEmpty(col) && !result.ContainsKey(col))
                    result[col] = values[i];
            }
            return result;
        }

        // JSON keyname: {"ticket_no":"TICKET-001","supplier":"Sri Murugan",...}
        // Each payload key is looked up in the JSON document and stored under its transaction field.
        private static Dictionary<string, string> ParseQrJson(string qrData, List<(string Payload, string Field)> pairs)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var doc = JsonDocument.Parse(qrData);
                foreach (var (payload, field) in pairs)
                {
                    var col = NormalizeQrColumnKey(field);
                    if (string.IsNullOrEmpty(col)) continue;
                    // Try exact keyname first, then common aliases
                    var lookupKeys = new[] { payload, payload.ToLowerInvariant() };
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        var propName = prop.Name;
                        if (lookupKeys.Any(k => string.Equals(propName, k, StringComparison.OrdinalIgnoreCase)))
                        {
                            result[col] = prop.Value.ValueKind == JsonValueKind.String
                                ? prop.Value.GetString() ?? string.Empty
                                : prop.Value.ToString() ?? string.Empty;
                            break;
                        }
                    }
                }
            }
            catch { }
            return result;
        }

        // Normalize a mapping key to our inward column name (handles common aliases).
        private static string NormalizeQrColumnKey(string key)
        {
            var k = (key ?? string.Empty).Trim().ToLowerInvariant();
            return k switch
            {
                "ticketno" or "ticket" or "ticket_no" or "ticket-no" => "TicketNo",
                "inwarddate" or "date" or "inward_date" or "inward-date" => "InwardDate",
                "supplier" or "suppliername" or "supplier_name" => "Supplier",
                "bay" or "bayid" or "bay_id" or "bay-number" or "baynumber" => "Bay",
                "material" or "materialname" or "material_name" => "Material",
                "shelflifedays" or "shelflife" or "shelf_life" or "shelf-life" => "ShelfLifeDays",
                "weightkg" or "weight" or "weight_kg" => "WeightKg",
                "coconutcount" or "count" or "nuts" or "coconut_count" => "CoconutCount",
                _ => string.Empty
            };
        }

        private void UpdatePagedData()
        {
            var filtered = FilteredRows;
            TotalRecords = filtered.Count;
            if (CurrentPage < 1) _currentPage = 1;
            var pages = Math.Max(1, (int)Math.Ceiling((double)filtered.Count / Math.Max(1, PageSize)));
            if (_currentPage > pages) _currentPage = pages;
            var paged = filtered
                .Skip((CurrentPage - 1) * PageSize)
                .Take(PageSize)
                .ToList();
            PagedRows.Clear();
            foreach (var r in paged)
                PagedRows.Add(r);

            RefreshPageNumbers();
            RaisePropertyChanged(nameof(CurrentPage));
            RaisePropertyChanged(nameof(TotalPages));
            RaisePropertyChanged(nameof(PageInfo));
            RaisePropertyChanged(nameof(ShowingText));
        }

        private void RefreshPageNumbers()
        {
            PageNumbers.Clear();
            var total = Math.Max(1, TotalPages);
            var start = Math.Max(1, Math.Min(CurrentPage - 2, total - 4));
            var end = Math.Min(total, start + 4);
            start = Math.Max(1, end - 4);
            for (var i = start; i <= end; i++)
                PageNumbers.Add(new PageNumberItem { Number = i, IsCurrent = i == CurrentPage });
        }

        public sealed class PageNumberItem
        {
            public int Number { get; set; }
            public bool IsCurrent { get; set; }
        }

        // ===== CSV import / template / export (mirrors supplier master) =====
        // Template columns: TicketNo,InwardDate,Supplier,Bay,Material,ShelfLifeDays,WeightKg,CoconutCount
        // Export adds GrnNo first (auto-generated; import accepts it or leaves blank).
        public static string GetCsvTemplate()
        {
            return "TicketNo,InwardDate,Supplier,Bay,Material,ShelfLifeDays,WeightKg,CoconutCount\r\n" +
                   "TICKET-001,2026-01-05,Sri Murugan Traders,BAY-01,Coconuts,10,1000,1200\r\n" +
                   "TICKET-002,2026-01-06,Annai Suppliers,BAY-02,Coconuts,7,800,960\r\n";
        }

        private sealed record InwardCsvRow(string GrnNo, string TicketNo, string InwardDate, string Supplier, string Bay, string Material, int ShelfLifeDays, double WeightKg, long CoconutCount, int RowNumber);

        private void DownloadTemplate()
        {
            try
            {
                if (!CanDownloadInwardTemplate)
                {
                    _ = _audit.LogSecurityViolationAsync(_username, "Download inward template", "Insufficient permissions");
                    MessageBox.Show("You do not have permission to download the inward template.", "Access Denied",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var dialog = new SaveFileDialog
                {
                    Title = "Download Inward Template",
                    Filter = "CSV Files (*.csv)|*.csv",
                    FileName = "InwardEntry_Template.csv",
                    DefaultExt = "csv"
                };
                if (dialog.ShowDialog() != true) return;
                File.WriteAllText(dialog.FileName, GetCsvTemplate());
                _ = _audit.LogCsvTemplateDownloadedAsync(_username, "Inward", dialog.FileName);
                MessageBox.Show(
                    $"Template saved to:\n{dialog.FileName}\n\nFill in the columns and use 'Import' to import.\n\nNotes:\n  - Ticket no: required, unique, max 30 characters.\n  - Inward date: required, yyyy-MM-dd, not in the future.\n  - Supplier / Bay / Material: required, must match an active master record.\n  - Shelf life: whole number greater than 0.\n  - Weight (kg) and Coconut count: required, greater than 0.\n  - GRN: optional (auto-generated if blank).",
                    "Template Downloaded",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error saving template: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExportCsvAsync()
        {
            try
            {
                if (!CanExportInward)
                {
                    await _audit.LogSecurityViolationAsync(_username, "Export inward CSV", "Insufficient permissions");
                    MessageBox.Show("You do not have permission to export inward entries.", "Access Denied",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var dialog = new SaveFileDialog
                {
                    Title = "Export Inward Entries",
                    Filter = "CSV Files (*.csv)|*.csv",
                    FileName = $"InwardEntries_{DateTime.Now:yyyyMMddHHmmss}.csv",
                    DefaultExt = "csv"
                };
                if (dialog.ShowDialog() != true) return;

                var rows = Rows.OrderBy(r => r.GrnNo, StringComparer.OrdinalIgnoreCase).ToList();
                var sb = new StringBuilder();
                sb.AppendLine("GrnNo,TicketNo,InwardDate,Supplier,Bay,Material,ShelfLifeDays,WeightKg,CoconutCount");
                foreach (var r in rows)
                {
                    sb.AppendLine($"{EscapeCsv(r.GrnNo)},{EscapeCsv(r.TicketNo)},{EscapeCsv(r.InwardDate)},{EscapeCsv(r.SupplierName)},{EscapeCsv(r.BayId)},{EscapeCsv(r.MaterialName)},{r.ShelfLifeDays},{r.WeightKg.ToString("0.###", CultureInfo.InvariantCulture)},{r.CoconutCount.ToString("0", CultureInfo.InvariantCulture)}");
                }
                File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);

                await _audit.LogReportExportedAsync(_username, "Fusion Inward (CSV)", rows.Count);
                StatusText = $"Exported {rows.Count} inward record(s) to {Path.GetFileName(dialog.FileName)}.";
                MessageBox.Show(
                    $"Exported {rows.Count} inward record(s) to:\n{dialog.FileName}",
                    "Export Successful",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText = $"Export failed: {ex.Message}";
                await _audit.LogErrorAsync(_username, "Export Fusion inward CSV", ex);
                MessageBox.Show($"Error exporting inward entries: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ImportCsvAsync()
        {
            try
            {
                if (!CanImportInward)
                {
                    await _audit.LogSecurityViolationAsync(_username, "Import inward CSV", "Insufficient permissions");
                    MessageBox.Show("You do not have permission to import inward entries.", "Access Denied",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var dialog = new OpenFileDialog
                {
                    Title = "Select Inward CSV File",
                    Filter = "CSV Files (*.csv)|*.csv",
                    DefaultExt = "csv"
                };
                if (dialog.ShowDialog() != true) return;

                string[] lines;
                try
                {
                    lines = await File.ReadAllLinesAsync(dialog.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Could not read file: {ex.Message}", "Import",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (lines.Length < 2)
                {
                    MessageBox.Show("CSV file is empty or has no data rows.", "Import",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var header = ParseCsvLine(lines[0]).Select(h => h.Trim()).ToList();
                int FindColumn(params string[] names) =>
                    header.FindIndex(h => names.Any(n => string.Equals(h, n, StringComparison.OrdinalIgnoreCase)));

                var grnIdx = FindColumn("GrnNo", "Grn", "GRN");
                var ticketIdx = FindColumn("TicketNo", "Ticket", "TicketNo");
                var dateIdx = FindColumn("InwardDate", "Date", "Inward Date");
                var supplierIdx = FindColumn("Supplier", "SupplierName");
                var bayIdx = FindColumn("Bay", "BayId");
                var materialIdx = FindColumn("Material", "MaterialName");
                var shelfIdx = FindColumn("ShelfLifeDays", "ShelfLife", "Shelf Life");
                var weightIdx = FindColumn("WeightKg", "Weight", "WeightKg");
                var countIdx = FindColumn("CoconutCount", "Coconut", "Count", "Nuts");

                if (ticketIdx < 0 || dateIdx < 0 || supplierIdx < 0 || bayIdx < 0 || materialIdx < 0
                    || shelfIdx < 0 || weightIdx < 0 || countIdx < 0)
                {
                    MessageBox.Show("Invalid CSV format. Expected header: TicketNo,InwardDate,Supplier,Bay,Material,ShelfLifeDays,WeightKg,CoconutCount (GRN optional).",
                        "Import", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var errors = new List<string>();
                var rows = new List<InwardCsvRow>();
                var ticketsInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var grnsInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 1; i < lines.Length; i++)
                {
                    var line = lines[i].Trim();
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    int rowNo = i + 1;
                    var cols = ParseCsvLine(line);
                    string At(int idx) => idx >= 0 && cols.Length > idx ? cols[idx].Trim() : string.Empty;

                    var grn = At(grnIdx);
                    var ticket = At(ticketIdx);
                    var inwardDate = At(dateIdx);
                    var supplier = At(supplierIdx);
                    var bay = At(bayIdx);
                    var material = At(materialIdx);
                    var shelfText = At(shelfIdx);
                    var weightText = At(weightIdx);
                    var countText = At(countIdx);

                    if (!DateTime.TryParseExact(inwardDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                    {
                        errors.Add($"Row {rowNo}: Inward date is required (yyyy-MM-dd).");
                        continue;
                    }
                    if (parsedDate.Date > DateTime.Today)
                    {
                        errors.Add($"Row {rowNo}: Inward date cannot be in the future.");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(ticket))
                    {
                        errors.Add($"Row {rowNo}: Ticket no is required.");
                        continue;
                    }
                    if (ticket.Length > 30)
                    {
                        errors.Add($"Row {rowNo}: Ticket no must not exceed 30 characters.");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(supplier))
                    {
                        errors.Add($"Row {rowNo}: Supplier is required.");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(bay))
                    {
                        errors.Add($"Row {rowNo}: Bay is required.");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(material))
                    {
                        errors.Add($"Row {rowNo}: Material is required.");
                        continue;
                    }

                    if (!int.TryParse(shelfText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var shelfLife) || shelfLife <= 0)
                    {
                        errors.Add($"Row {rowNo}: Shelf life must be a whole number greater than 0.");
                        continue;
                    }
                    if (!TryParsePositive(weightText, out var weightKg))
                    {
                        errors.Add($"Row {rowNo}: Weight must be a positive number.");
                        continue;
                    }
                    if (!TryParseCount(countText, out var coconutCount))
                    {
                        errors.Add($"Row {rowNo}: Coconut count must be a whole number greater than 0.");
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(grn))
                    {
                        if (!grnsInFile.Add(grn))
                        {
                            errors.Add($"Row {rowNo}: Duplicate GRN '{grn}' within the file.");
                            continue;
                        }
                    }

                    if (!ticketsInFile.Add(ticket))
                    {
                        errors.Add($"Row {rowNo}: Duplicate ticket no '{ticket}' within the file.");
                        continue;
                    }

                    rows.Add(new InwardCsvRow(grn, ticket, inwardDate, supplier, bay, material, shelfLife, weightKg, coconutCount, rowNo));
                }

                if (errors.Count > 0)
                {
                    Views.ScrollableMessageBox.Show(
                        $"The following errors were found in the CSV file:\n\n{string.Join("\n", errors)}",
                        "CSV Validation Errors",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                if (rows.Count == 0)
                {
                    MessageBox.Show("No valid rows found in the CSV file.", "Import",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // Cross-check master data + existing inward records.
                var repo = new FusionRepository(AppConfigurationManager.GetDatabasePath());
                var activeSuppliers = (await repo.GetSuppliersAsync())
                    .Where(s => s.IsActive)
                    .Select(s => s.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var activeBays = (await repo.GetBaysAsync())
                    .Where(b => b.IsActive && !string.IsNullOrWhiteSpace(b.BayId))
                    .Select(b => b.BayId.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var activeMaterials = (await repo.GetActiveMaterialsAsync())
                    .Select(m => m.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var existingInward = await repo.GetInwardAsync(2000);
                var existingByTicket = existingInward
                    .Where(g => !string.IsNullOrWhiteSpace(g.TicketNo))
                    .GroupBy(g => g.TicketNo.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var masterErrors = new List<string>();
                foreach (var r in rows)
                {
                    if (!activeSuppliers.Contains(r.Supplier))
                        masterErrors.Add($"Row {r.RowNumber}: Supplier '{r.Supplier}' is not an active supplier.");
                    if (!activeBays.Contains(r.Bay))
                        masterErrors.Add($"Row {r.RowNumber}: Bay '{r.Bay}' is not an active bay.");
                    if (!activeMaterials.Contains(r.Material))
                        masterErrors.Add($"Row {r.RowNumber}: Material '{r.Material}' is not an active material.");
                }
                if (masterErrors.Count > 0)
                {
                    Views.ScrollableMessageBox.Show(
                        $"The following errors were found in the CSV file:\n\n{string.Join("\n", masterErrors)}",
                        "CSV Validation Errors",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                var duplicates = rows.Where(r => existingByTicket.ContainsKey(r.TicketNo)).ToList();
                var overrideTickets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (duplicates.Count > 0)
                {
                    var dupSummary = string.Join("\n", duplicates.Select(d => $"  Row {d.RowNumber}: Ticket {d.TicketNo}"));
                    var choice = Views.ScrollableMessageBox.Show(
                        $"{duplicates.Count} inward record(s) already exist (matched by ticket no):\n\n{dupSummary}\n\n" +
                        "Click YES to override (update) the existing records.\n" +
                        "Click NO to skip duplicates and only import new records.\n" +
                        "Click CANCEL to abort the import.",
                        "Duplicate Inward Records Found",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Warning);
                    if (choice == MessageBoxResult.Cancel) return;
                    if (choice == MessageBoxResult.Yes)
                        foreach (var d in duplicates)
                            overrideTickets.Add(d.TicketNo);
                }

                int inserted = 0, updated = 0, skipped = 0;
                foreach (var r in rows)
                {
                    var existing = existingByTicket.TryGetValue(r.TicketNo, out var existingRow) ? existingRow : null;
                    try
                    {
                        var supplierId = await repo.ResolveSupplierIdByNameAsync(r.Supplier);
                        var receivedAt = $"{r.InwardDate} 00:00:00";
                        var inward = new Models.FusionInward
                        {
                            GrnNo = string.IsNullOrWhiteSpace(r.GrnNo) ? await repo.GetNextInwardGrnAsync() : r.GrnNo,
                            SupplierId = supplierId,
                            SupplierName = r.Supplier,
                            TicketNo = r.TicketNo,
                            InwardDate = r.InwardDate,
                            ReceivedAt = receivedAt,
                            BayId = r.Bay,
                            MaterialName = r.Material,
                            ShelfLifeDays = r.ShelfLifeDays,
                            WeightKg = r.WeightKg,
                            CoconutCount = r.CoconutCount,
                        };
                        if (existing != null)
                        {
                            if (!overrideTickets.Contains(r.TicketNo))
                            {
                                skipped++;
                                continue;
                            }
                            inward.GrnNo = existing.GrnNo;
                            inward.SupplierId = existing.SupplierId;
                            await repo.UpdateInwardFullAsync(inward);
                            updated++;
                        }
                        else
                        {
                            await repo.AddInwardFullAsync(inward);
                            existingByTicket[r.TicketNo] = inward;
                            inserted++;
                        }
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"Row {r.RowNumber}: {ex.Message}");
                    }
                }

                await LoadAsync();
                await _audit.LogFusionEventAsync(_username, "Fusion_Inward_Import",
                    "FusionInward", null,
                    $"Inward CSV import: {inserted} inserted, {updated} updated, {skipped} skipped, {errors.Count} error(s).",
                    AuditCategory.Transaction, errors.Count > 0 ? AuditSeverity.Warning : AuditSeverity.Info);

                StatusText = $"CSV import: {inserted} inserted, {updated} updated, {skipped} skipped.";
                if (errors.Count > 0)
                {
                    Views.ScrollableMessageBox.Show(
                        $"Import finished with {errors.Count} error(s):\n\n{string.Join("\n", errors)}\n\nInserted: {inserted}\nUpdated: {updated}\nSkipped: {skipped}",
                        "Import Completed With Errors",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else
                {
                    Views.ScrollableMessageBox.Show(
                        $"Import completed successfully!\n\n  Inserted : {inserted}\n  Updated  : {updated}\n  Skipped  : {skipped}",
                        "Import Complete",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                StatusText = $"Import failed: {ex.Message}";
                await _audit.LogErrorAsync(_username, "Import Fusion inward CSV", ex);
                MessageBox.Show($"Error importing CSV: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string EscapeCsv(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        private static string[] ParseCsvLine(string line)
        {
            var result = new List<string>();
            bool inQuotes = false;
            var current = new StringBuilder();
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else if (c == ',' && !inQuotes)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            result.Add(current.ToString());
            return result.ToArray();
        }
    }
}
