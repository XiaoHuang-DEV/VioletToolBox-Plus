using System;
using System.Collections.Generic;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Pure confirm-token grammars for the visual-flash replay and the EDL selected-flash
    /// entry. Tokens are joined by <c>+</c>; unknown tokens and missing required tokens reject
    /// before any device command. No WPF or bridge dependency so the rules are unit-testable.
    /// </summary>
    public static class VfConfirmGrammar
    {
        public static readonly IReadOnlySet<string> ReplayTokens = new HashSet<string>(StringComparer.Ordinal)
        {
            "FLASH-BOOT", "ERASE", "SWITCH-SLOT", "WIPE-DATA", "BL-LOCK",
        };

        public static readonly IReadOnlySet<string> FlashSelectedTokens = new HashSet<string>(StringComparer.Ordinal)
        {
            "FLASH-BOOT", "ERASE",
        };

        /// <summary>
        /// Replay grammar: every required token (derived from selected steps and post options)
        /// must be present; any other token rejects.
        /// </summary>
        public static void ValidateReplay(string? confirm, IReadOnlySet<string> required)
        {
            var seen = SplitTokens(confirm, ReplayTokens);
            foreach (var need in required)
            {
                if (!seen.Contains(need))
                    throw new InvalidOperationException(
                        $"未通过破坏性操作确认：需要确认词「{need}」才能执行（已阻止）。");
            }
        }

        /// <summary>
        /// edl.flashSelected grammar: FLASH-BOOT is mandatory; ERASE is required only when the
        /// post-flash format option is requested.
        /// </summary>
        public static void ValidateFlashSelected(string? confirm, bool formatDataAfter)
        {
            var seen = SplitTokens(confirm, FlashSelectedTokens);
            if (!seen.Contains("FLASH-BOOT"))
                throw new InvalidOperationException(
                    "未通过破坏性操作确认：需要输入确认词「FLASH-BOOT」才能执行（已阻止）。");
            if (formatDataAfter && !seen.Contains("ERASE"))
                throw new InvalidOperationException("刷后格式化需要追加确认词「ERASE」，已阻止。");
        }

        private static HashSet<string> SplitTokens(string? confirm, IReadOnlySet<string> allowed)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in (confirm ?? string.Empty).Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!allowed.Contains(raw))
                    throw new InvalidOperationException($"确认词含无法识别的令牌: {raw}");
                seen.Add(raw);
            }
            return seen;
        }
    }
}
