// YRT-GPT. Honor explicit site wait instructions without changing connection routes.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public enum GequhaiAttentionKind { Other, RateLimited, HumanVerification, AccessDenied }

    public class GequhaiSiteAttentionException : Exception
    {
        public GequhaiAttentionKind Kind { get; private set; }
        public int? ReportedWaitSeconds { get; private set; }
        internal bool CooldownRecorded;
        public GequhaiSiteAttentionException(string message, GequhaiAttentionKind kind, int? reportedWaitSeconds)
            : base(message)
        {
            if (reportedWaitSeconds.HasValue && reportedWaitSeconds.Value < 0) throw new ArgumentOutOfRangeException("reportedWaitSeconds");
            Kind = kind; ReportedWaitSeconds = kind == GequhaiAttentionKind.RateLimited ? reportedWaitSeconds : null;
        }
    }

    internal static class GequhaiAttentionParser
    {
        private static readonly Regex WaitSeconds = new Regex(@"(?:请\s*)?(?<![0-9+\-.,\u2212\uFF0B\uFF0D\uFF0E\uFF0C])([0-9]{1,8})(?![0-9.,\uFF0E\uFF0C])\s*秒后(?:再试|重试)", RegexOptions.CultureInvariant);
        internal static bool TryRead(string text, out GequhaiAttentionKind kind, out string marker, out int? seconds)
        {
            text = text ?? ""; kind = GequhaiAttentionKind.Other; marker = null; seconds = null;
            // A human/security check takes precedence over any rate text on the same page.
            if (Find(text, new[] { "人机验证", "安全验证", "Verify you are human", "Just a moment" }, out marker))
            { kind = GequhaiAttentionKind.HumanVerification; return true; }
            if (Find(text, new[] { "Forbidden", "Access denied" }, out marker))
            { kind = GequhaiAttentionKind.AccessDenied; return true; }
            if (Find(text, new[] { "请求过于频繁", "访问过于频繁", "429 Too Many" }, out marker))
            {
                kind = GequhaiAttentionKind.RateLimited;
                int at = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                string nearby = text.Substring(at, Math.Min(240, text.Length - at));
                Match match = WaitSeconds.Match(nearby); int parsed;
                if (match.Success && Int32.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed)) seconds = parsed;
                return true;
            }
            return Find(text, new[] { "访问异常" }, out marker);
        }
        private static bool Find(string text, string[] markers, out string found)
        {
            foreach (string marker in markers)
                if (text.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) { found = marker; return true; }
            found = null; return false;
        }
    }

    internal sealed class GequhaiRequestPolicy
    {
        private readonly object sync = new object();
        private readonly SemaphoreSlim previewTurn = new SemaphoreSlim(1, 1);
        private readonly Func<double> clockSeconds;
        private readonly Func<TimeSpan, CancellationToken, Task> delay;
        private double notBefore;
        private int automaticRetries;
        // One second absorbs local scheduling/network timing around an explicit site countdown.
        private const double WaitMarginSeconds = 1;

        internal GequhaiRequestPolicy() : this(() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency, (span, token) => Task.Delay(span, token)) { }
        internal GequhaiRequestPolicy(Func<double> monotonicSeconds, Func<TimeSpan, CancellationToken, Task> wait)
        {
            if (monotonicSeconds == null) throw new ArgumentNullException("monotonicSeconds");
            if (wait == null) throw new ArgumentNullException("wait");
            clockSeconds = monotonicSeconds; delay = wait;
        }
        internal int AutomaticRateLimitRetries
        {
            get { lock (sync) return automaticRetries; }
            set { if (value < 0 || value > 1) throw new ArgumentOutOfRangeException("value"); lock (sync) automaticRetries = value; }
        }
        internal TimeSpan RemainingWait
        { get { lock (sync) return TimeSpan.FromSeconds(Math.Max(0, notBefore - clockSeconds())); } }
        internal void Observe(Exception error)
        {
            var attention = error as GequhaiSiteAttentionException;
            if (attention == null || attention.Kind != GequhaiAttentionKind.RateLimited || !attention.ReportedWaitSeconds.HasValue) return;
            lock (attention)
            {
                if (attention.CooldownRecorded) return;
                lock (sync) notBefore = Math.Max(notBefore, clockSeconds() + attention.ReportedWaitSeconds.Value + WaitMarginSeconds);
                attention.CooldownRecorded = true;
            }
        }
        internal async Task WaitAsync(CancellationToken token)
        {
            for (;;)
            {
                token.ThrowIfCancellationRequested(); TimeSpan remaining = RemainingWait;
                if (remaining <= TimeSpan.Zero) return;
                // Chunk long reported waits so cancellation remains prompt and Task.Delay stays in range.
                await delay(remaining > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : remaining, token).ConfigureAwait(false);
            }
        }
        internal async Task<T> ExecutePreviewAsync<T>(Func<CancellationToken, Task<T>> attempt, CancellationToken token)
        {
            if (attempt == null) throw new ArgumentNullException("attempt");
            await previewTurn.WaitAsync(token).ConfigureAwait(false);
            try
            {
                int retries = 0;
                for (;;)
                {
                    await WaitAsync(token).ConfigureAwait(false);
                    Exception failure = null; T result = default(T);
                    try { result = await attempt(token).ConfigureAwait(false); }
                    catch (Exception error) { failure = error; }
                    if (failure == null) return result;
                    Observe(failure);
                    var attention = failure as GequhaiSiteAttentionException;
                    bool canRetry = attention != null && attention.Kind == GequhaiAttentionKind.RateLimited && attention.ReportedWaitSeconds.HasValue && retries < AutomaticRateLimitRetries;
                    if (!canRetry) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                    retries++;
                    // Keep this preview turn (and the service operation lock) during the wait;
                    // another queued source cannot consume the blocked item's first retry slot.
                }
            }
            finally { previewTurn.Release(); }
        }
    }
}
