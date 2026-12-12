using System;

namespace WpfApp1.Ouga
{
    /// <summary>
    /// Selects the slot a whole-package flash writes to. Keeping this policy
    /// separate from the bridge makes the destructive slot rules testable and
    /// prevents the normal, force, pure-FBD and A/B paths from drifting apart.
    /// </summary>
    public static class OugaFlashSlotPolicy
    {
        public static string NormalizeSlot(string? slot)
        {
            var value = (slot ?? string.Empty).Trim().TrimStart('_').ToLowerInvariant();
            return value is "a" or "b" ? value : string.Empty;
        }

        /// <summary>
        /// Returns the slot the package must be written to. Normal keeps the current
        /// slot; Force always targets A; Pure FBD targets the opposite slot so the
        /// running system stays bootable; A/B uses the operator-selected slot.
        /// The bridge switches the active slot only after all writes succeed.
        /// </summary>
        public static string Resolve(string mode, string? currentSlot, string? abTargetSlot = null)
        {
            var current = NormalizeSlot(currentSlot);
            if (current.Length == 0)
                throw new InvalidOperationException("无法确认当前槽位（current-slot 非 a/b）");

            if (mode.Equals("Force", StringComparison.OrdinalIgnoreCase))
                return "a";

            if (mode.Equals("PureFastbootd", StringComparison.OrdinalIgnoreCase))
                return current == "a" ? "b" : "a";

            if (mode.Equals("Ab", StringComparison.OrdinalIgnoreCase))
            {
                var target = NormalizeSlot(abTargetSlot);
                if (target.Length == 0)
                    throw new InvalidOperationException("A/B 通刷必须指定目标活动槽位 a 或 b");
                return target;
            }

            return current;
        }
    }
}
