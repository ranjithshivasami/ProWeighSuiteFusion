// Batch planning rules for fusion batches: Auto FEFO, single supplier and manual supplier rows.
// Pure logic (no database or UI) so the batch screen, the live add-lot check and the unit tests share one set of rules.
using System;
using System.Collections.Generic;
using System.Linq;
using ProWeighSuitePlatforms.Models;

namespace ProWeighSuitePlatforms.Services
{
    public enum PlanSupplierMode
    {
        Auto,
        Manual,
    }

    public sealed class FusionPlanData
    {
        public IReadOnlyList<string> ActiveSuppliers { get; set; } = Array.Empty<string>();
        public IReadOnlyList<FusionInward> Inward { get; set; } = Array.Empty<FusionInward>();
        public IReadOnlyList<FusionTub> Tubs { get; set; } = Array.Empty<FusionTub>();
        public IReadOnlyDictionary<string, (double Kg, double Nuts)> Reserved { get; set; } =
            new Dictionary<string, (double Kg, double Nuts)>(StringComparer.OrdinalIgnoreCase);
        public int ExpiredBelowDays { get; set; } = FusionSettingsDefaults.ExpiredBelowDays;
        public int NearExpiryDays { get; set; } = FusionSettingsDefaults.NearExpiryDays;
        public int ReplaceAtCycles { get; set; } = FusionSettingsDefaults.TubReplaceAtCycles;
        public int WarnCycles { get; set; } = 1600;
        public DateTime Today { get; set; } = DateTime.Today;
    }

    public sealed class ManualSupplierRow
    {
        public string Supplier { get; set; } = string.Empty;
        public string WeightText { get; set; } = string.Empty;
    }

    public sealed class PlanRequest
    {
        public PlanSupplierMode Mode { get; set; } = PlanSupplierMode.Auto;
        public IReadOnlyList<ManualSupplierRow> ManualRows { get; set; } = Array.Empty<ManualSupplierRow>();
        public bool VirtualTubs { get; set; }
        public bool FirstLotOnly { get; set; }
        public IReadOnlyDictionary<string, List<string>> VirtualAssignments { get; set; } =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        public double TargetKg { get; set; }
        public double TargetApw { get; set; } = 0.5;
        public int NutsPerTub { get; set; } = 50;
        public double TargetHours { get; set; } = 16;
        public double LoopMin { get; set; } = 10;
    }

    public sealed class ManualRowResult
    {
        public int Index { get; set; }
        public string Supplier { get; set; } = string.Empty;
        public double RequestedKg { get; set; }
        public double AvailableKg { get; set; }
        public double PlannedKg { get; set; }
        public int Loads { get; set; }
        public bool Complete { get; set; }
        public bool StockOk { get; set; } = true;
        public string? Error { get; set; }
    }

    public sealed class PlanCheck
    {
        public bool Passed { get; set; }
        public bool Blocking { get; set; } = true;
        public string Title { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
    }

    public sealed class PlanResult
    {
        public List<FusionPlanLot> Lots { get; } = new();
        public List<ManualRowResult> Rows { get; } = new();
        public List<PlanCheck> Checks { get; } = new();
        public List<string> Suppliers { get; } = new();
        public Dictionary<string, string> ColourBySupplier { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> PoolBySupplier { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, double> ShareBySupplier { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int FreeTubs { get; set; }
        public int Loads { get; set; }
        public int Nuts { get; set; }
        public double PlannedKg { get; set; }
        public double EnteredKg { get; set; }
        public double AvailableKg { get; set; }
        public bool CanCreate { get; set; }
        public string BlockedReason { get; set; } = string.Empty;
    }

    public static class FusionBatchPlanner
    {
        private const double KgTolerance = 0.5;
        private const double TargetTolerancePct = 0.03;

        public static bool IsEligible(FusionTub t, int replaceAtCycles)
            => !t.IsBlocked
               && string.IsNullOrEmpty(t.AssignedTo)
               && string.IsNullOrEmpty(t.AssignedSupplier)
               && t.UsedCycles < replaceAtCycles;

        public static PlanResult Plan(FusionPlanData data, PlanRequest req)
        {
            var r = new PlanResult();
            int np = Math.Max(1, req.NutsPerTub);
            double tw = Math.Max(0, req.TargetKg);
            bool hasTarget = tw > 0;
            double ta = req.TargetApw > 0 ? req.TargetApw : 0.5;
            bool manual = req.Mode == PlanSupplierMode.Manual;
            bool virt = req.VirtualTubs;

            var eligible = data.Tubs.Where(t => IsEligible(t, data.ReplaceAtCycles)).ToList();
            r.FreeTubs = eligible.Count;
            int orangePool = eligible.Count(t => t.Colour == "Orange");
            int bluePool = eligible.Count(t => t.Colour == "Blue");

            int count = (int)Math.Round(tw / ta);
            int tubsNeeded = (int)Math.Ceiling((double)count / np);
            var slices = UsableSlices(data, np);
            var lots = manual
                ? AllocateManual(data, req, np, slices, r)
                : AllocateFefo(req, np, slices, tubsNeeded, r);

            for (int i = 0; i < lots.Count; i++) lots[i].LotNo = $"LOT-{i + 1}";
            r.Lots.AddRange(lots);

            var sps = lots.Select(l => l.SupplierName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            r.Suppliers.AddRange(sps);
            bool one = sps.Count == 1, two = sps.Count == 2;
            foreach (var l in lots)
            {
                int k = sps.FindIndex(s => Same(s, l.SupplierName));
                l.Colour = virt ? "Virtual" : one ? "Mixed" : two ? (k == 1 ? "Blue" : "Orange") : "-";
            }

            int totalTubs = lots.Sum(l => l.Tubs);
            int loads = manual ? totalTubs : tubsNeeded;
            double tpm = req.TargetHours > 0 ? loads / req.TargetHours / 60 : 0;
            foreach (var s in sps)
            {
                int k = sps.FindIndex(x => Same(x, s));
                int supplierTubs = lots.Where(l => Same(l.SupplierName, s)).Sum(l => l.Tubs);
                r.PoolBySupplier[s] = virt ? AssignedFor(req, s).Count
                    : one ? orangePool + bluePool
                    : two ? (k == 1 ? bluePool : orangePool) : 0;
                r.ShareBySupplier[s] = totalTubs > 0 ? (double)supplierTubs / totalTubs : 0;
                r.ColourBySupplier[s] = lots.First(l => Same(l.SupplierName, s)).Colour;
            }
            foreach (var l in lots)
            {
                int pool = r.PoolBySupplier[l.SupplierName];
                l.TubsInPool = pool;
                l.CyclesPerTub = pool > 0
                    ? (double)lots.Where(x => Same(x.SupplierName, l.SupplierName)).Sum(x => x.Tubs) / pool
                    : 0;
            }

            r.Loads = loads;
            r.Nuts = manual ? lots.Sum(l => l.Nuts) : count;
            r.PlannedKg = lots.Sum(l => l.WeightKg);

            int worstProjected = 0;
            string worstFor = string.Empty;
            double mx = double.MaxValue;
            foreach (var s in sps)
            {
                int pool = r.PoolBySupplier[s];
                if (pool <= 0) continue;
                int supplierTubs = lots.Where(l => Same(l.SupplierName, s)).Sum(l => l.Tubs);
                int projected = WorstUsedCycles(data, req, s, r.ColourBySupplier[s], eligible)
                    + (int)Math.Ceiling((double)supplierTubs / pool);
                if (projected > worstProjected)
                {
                    worstProjected = projected;
                    worstFor = s;
                }
                if (r.ShareBySupplier[s] > 0 && tpm > 0)
                    mx = Math.Min(mx, pool / (tpm * r.ShareBySupplier[s]));
            }

            var checks = r.Checks;
            checks.Add(Check(hasTarget, "Target weight entered", hasTarget ? $"{tw:N0} kg" : "Enter the target weight (kg)"));
            if (manual)
            {
                var rows = r.Rows;
                var incomplete = rows.FirstOrDefault(x => !x.Complete);
                checks.Add(Check(rows.Count > 0 && incomplete == null, "Supplier rows complete",
                    rows.Count == 0 ? "Add at least one supplier row"
                    : incomplete == null ? $"{rows.Count} supplier row(s)"
                    : $"Row {incomplete.Index}: {incomplete.Error}"));

                double entered = rows.Where(x => x.Complete).Sum(x => x.RequestedKg);
                r.EnteredKg = entered;
                double gap = tw - entered;
                bool allocated = hasTarget && rows.Count > 0 && Math.Abs(gap) <= KgTolerance;
                checks.Add(Check(allocated, "Allocation matches target",
                    $"{entered:N1} of {tw:N1} kg allocated"
                    + (allocated ? string.Empty : gap > 0 ? $" · {gap:N1} kg remaining" : $" · {-gap:N1} kg over")));

                var overStock = rows.FirstOrDefault(x => x.Complete && !x.StockOk);
                checks.Add(Check(rows.Count > 0 && overStock == null, "Within supplier stock",
                    overStock == null ? "Every row is within its supplier's available kg" : $"Row {overStock.Index}: {overStock.Error}"));
            }
            else
            {
                checks.Add(Check(hasTarget && totalTubs >= tubsNeeded, "Stock covers the target",
                    $"Planned {totalTubs * np:N0} of {count:N0} nuts"));
            }

            checks.Add(Check(sps.Count <= 2 || virt, "Supplier limit",
                virt ? "Virtual assignment allows any number of suppliers" : $"{sps.Count} supplier(s); orange and blue cover only 2"));
            checks.Add(Check(sps.Count > 0 && sps.All(s => r.PoolBySupplier[s] > 0), "Every supplier has tubs",
                virt ? "Scan or auto-assign tubs for each supplier" : "Colour pools have available tubs"));
            checks.Add(Check(worstProjected <= data.ReplaceAtCycles, "Tub cycles within limit",
                worstProjected == 0 ? "No tubs to check yet"
                : $"Worst tub after this batch: {worstProjected:N0} of {data.ReplaceAtCycles:N0} cycles ({worstFor})"));

            double oneTubKg = lots.Sum(l => l.Tubs > 0 ? l.WeightKg / l.Tubs : 0);
            double tolerance = Math.Max(TargetTolerancePct * tw, oneTubKg);
            checks.Add(Check(hasTarget && Math.Abs(r.PlannedKg - tw) <= tolerance, "Planned weight within tolerance",
                $"{r.PlannedKg:N0} kg vs {tw:N0} kg (±{tolerance:N0} kg)"));

            if (!manual)
            {
                checks.Add(Check(hasTarget && r.AvailableKg >= tw, "Target weight within available stock",
                    $"Available {r.AvailableKg:N0} kg vs target {tw:N0} kg"));
            }

            checks.Add(Check(loads <= 0 || (mx != double.MaxValue && mx >= req.LoopMin), "Each supplier's tubs can keep up with the line",
                $"Max tub loop {(mx == double.MaxValue ? "-" : mx.ToString("F1"))} min; your loop time {req.LoopMin} min", blocking: false));
            int nearReplacement = eligible.Count(t => t.UsedCycles >= data.WarnCycles);
            checks.Add(Check(nearReplacement == 0, "Tub life",
                $"Tubs near or past replacement in this pool: {nearReplacement}", blocking: false));
            int nearExpiry = lots.Count(l => l.DaysLeft <= data.NearExpiryDays);
            checks.Add(Check(nearExpiry == 0, "Stock near best-before",
                $"{nearExpiry} lot(s) use GRNs within {data.NearExpiryDays} day(s) of best-before", blocking: false));

            r.CanCreate = lots.Count > 0 && checks.All(c => !c.Blocking || c.Passed);
            var firstFail = checks.FirstOrDefault(c => c.Blocking && !c.Passed);
            r.BlockedReason = firstFail != null ? $"{firstFail.Title}: {firstFail.Detail}"
                : lots.Count == 0 ? "No lots can be planned from the available stock."
                : string.Empty;
            return r;
        }

        // Usable GRNs in FEFO order. Balances are net of consumed kg/nuts and of planned-but-unweighed
        // lots in open batches, so two batches cannot plan the same stock.
        private static List<GrnSlice> UsableSlices(FusionPlanData data, int np)
        {
            var active = new HashSet<string>(data.ActiveSuppliers, StringComparer.OrdinalIgnoreCase);
            var list = new List<GrnSlice>();
            foreach (var g in data.Inward)
            {
                if (!active.Contains(g.SupplierName)) continue;
                string date = !string.IsNullOrEmpty(g.InwardDate) ? g.InwardDate
                    : (g.ReceivedAt.Length >= 10 ? g.ReceivedAt[..10] : data.Today.ToString("yyyy-MM-dd"));
                var bb = FusionConditions.BestBefore(date, g.ShelfLifeDays);
                int left = (bb.Date - data.Today.Date).Days;
                if (left < data.ExpiredBelowDays) continue;

                double q = g.SampleKg + g.SpoilKg + g.WaterLossKg + g.BrokenKg + g.RejectionKg;
                double avail = g.WeightKg - q;
                double availNuts = (g.WeightKg > 0 && g.CoconutCount > 0)
                    ? Math.Round(avail * g.CoconutCount / g.WeightKg) - g.ConsumedNuts : 0;
                double availKg = avail - g.ConsumedKg;
                if (data.Reserved.TryGetValue(g.GrnNo, out var held))
                {
                    availNuts -= held.Nuts;
                    availKg -= held.Kg;
                }
                if (availNuts < np) continue;

                list.Add(new GrnSlice
                {
                    GrnNo = g.GrnNo,
                    Supplier = g.SupplierName,
                    Bay = g.BayId,
                    Date = date,
                    BestBefore = bb.ToString("yyyy-MM-dd"),
                    DaysLeft = left,
                    Apw = g.CoconutCount > 0 ? g.WeightKg / g.CoconutCount : 0,
                    AvailNuts = availNuts,
                    AvailableKg = availKg,
                });
            }
            return list.OrderBy(s => s.DaysLeft)
                .ThenBy(s => s.Date, StringComparer.Ordinal)
                .ThenBy(s => s.GrnNo, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static List<FusionPlanLot> AllocateFefo(PlanRequest req, int np, List<GrnSlice> slices, int tubsNeeded, PlanResult r)
        {
            r.AvailableKg = slices.Sum(s => s.AvailableKg);

            var lots = new List<FusionPlanLot>();
            int rem = tubsNeeded;
            foreach (var x in slices)
            {
                int pt = Math.Min((int)Math.Floor(x.AvailNuts / np), rem);
                if (pt <= 0) continue;
                lots.Add(NewLot(x, pt, np));
                rem -= pt;
                if (rem <= 0) break;
            }
            if (req.FirstLotOnly && lots.Count > 1) lots.RemoveRange(1, lots.Count - 1);
            return lots;
        }

        // Each row's kg is drawn from that supplier's GRNs oldest best-before first, in whole tubs.
        private static List<FusionPlanLot> AllocateManual(FusionPlanData data, PlanRequest req, int np, List<GrnSlice> slices, PlanResult r)
        {
            var active = new HashSet<string>(data.ActiveSuppliers, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lots = new List<FusionPlanLot>();

            for (int i = 0; i < req.ManualRows.Count; i++)
            {
                var row = req.ManualRows[i];
                var res = new ManualRowResult { Index = i + 1, Supplier = (row.Supplier ?? string.Empty).Trim() };
                r.Rows.Add(res);

                bool hasKg = double.TryParse(row.WeightText, out var kg);
                res.RequestedKg = hasKg ? kg : 0;

                if (res.Supplier.Length == 0) { res.Error = "Choose a supplier"; continue; }
                if (!active.Contains(res.Supplier)) { res.Error = $"{res.Supplier} is not an active supplier"; continue; }
                if (!seen.Add(res.Supplier)) { res.Error = $"{res.Supplier} is already in an earlier row"; continue; }
                if (!hasKg) { res.Error = "Enter the product weight (kg)"; continue; }
                if (kg <= 0) { res.Error = "Weight must be greater than 0"; continue; }
                res.Complete = true;

                var own = slices.Where(s => Same(s.Supplier, res.Supplier)).ToList();
                res.AvailableKg = own.Sum(s => s.AvailableKg);
                if (own.Count == 0)
                {
                    res.StockOk = false;
                    res.Error = $"No usable GRN for {res.Supplier} (expired or under one tub)";
                    continue;
                }
                if (kg > res.AvailableKg + KgTolerance)
                {
                    res.StockOk = false;
                    res.Error = $"Only {res.AvailableKg:N0} kg available from {res.Supplier}";
                    continue;
                }

                double left = kg;
                foreach (var s in own)
                {
                    if (left <= 0) break;
                    double tubKg = np * s.Apw;
                    int maxTubs = (int)Math.Floor(s.AvailNuts / np);
                    if (tubKg <= 0 || maxTubs <= 0) continue;
                    int want = Math.Max(1, (int)Math.Round(left / tubKg, MidpointRounding.AwayFromZero));
                    var lot = NewLot(s, Math.Min(maxTubs, want), np);
                    lots.Add(lot);
                    res.PlannedKg += lot.WeightKg;
                    res.Loads += lot.Tubs;
                    left -= lot.WeightKg;
                }
            }
            return lots;
        }

        private static FusionPlanLot NewLot(GrnSlice x, int tubs, int np) => new()
        {
            SupplierName = x.Supplier,
            GrnNo = x.GrnNo,
            BayId = x.Bay,
            BestBefore = x.BestBefore,
            DaysLeft = x.DaysLeft,
            Tubs = tubs,
            Nuts = tubs * np,
            WeightKg = tubs * np * x.Apw,
        };

        private static int WorstUsedCycles(FusionPlanData data, PlanRequest req, string supplier, string colour, List<FusionTub> eligible)
        {
            IEnumerable<FusionTub> pool;
            if (req.VirtualTubs)
            {
                var epcs = new HashSet<string>(AssignedFor(req, supplier), StringComparer.OrdinalIgnoreCase);
                pool = data.Tubs.Where(t => epcs.Contains(t.Epc));
            }
            else
            {
                pool = colour == "Mixed" ? eligible : eligible.Where(t => t.Colour == colour);
            }
            return pool.Any() ? pool.Max(t => t.UsedCycles) : 0;
        }

        private static IReadOnlyList<string> AssignedFor(PlanRequest req, string supplier)
            => req.VirtualAssignments.TryGetValue(supplier, out var epcs)
                ? (IReadOnlyList<string>)epcs
                : Array.Empty<string>();

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static PlanCheck Check(bool passed, string title, string detail, bool blocking = true)
            => new() { Passed = passed, Blocking = blocking, Title = title, Detail = detail };

        private sealed class GrnSlice
        {
            public string GrnNo { get; set; } = string.Empty;
            public string Supplier { get; set; } = string.Empty;
            public string Bay { get; set; } = string.Empty;
            public string Date { get; set; } = string.Empty;
            public string BestBefore { get; set; } = string.Empty;
            public int DaysLeft { get; set; }
            public double Apw { get; set; }
            public double AvailNuts { get; set; }
            public double AvailableKg { get; set; }
        }
    }
}
