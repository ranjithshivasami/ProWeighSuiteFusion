using System;

namespace ProWeighSuitePlatforms.Services
{
    /// <summary>
    /// Process-wide signal for changes that affect an open Fusion live display.
    /// Kept tiny and exception-safe so a listener can never break a weigh write.
    /// </summary>
    public static class FusionLiveUpdates
    {
        /// <summary>Raised after a live weigh has been committed for a batch.</summary>
        public static event Action<string>? BatchChanged;

        /// <summary>Raised when a tub scan is rejected for a batch (unassigned, wrong batch, blocked, etc.).</summary>
        public static event Action<string, string>? ScanRejected;

        public static void NotifyBatchChanged(string? batchNo)
        {
            if (string.IsNullOrWhiteSpace(batchNo)) return;
            try { BatchChanged?.Invoke(batchNo); }
            catch { /* listeners must never affect the weigh path */ }
        }

        public static void NotifyScanRejected(string? batchNo, string? message)
        {
            if (string.IsNullOrWhiteSpace(batchNo) || string.IsNullOrWhiteSpace(message)) return;
            try { ScanRejected?.Invoke(batchNo, message); }
            catch { /* listeners must never affect the scan path */ }
        }
    }
}
