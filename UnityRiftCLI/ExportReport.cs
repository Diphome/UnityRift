using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using UnityRift;
using Ansi = UnityRift.ColorConsole;

namespace UnityRiftCLI
{
    /// <summary>
    /// Per-run outcome of every asset (exported / skipped / failed), so a run can end with one line per kind of failure,
    /// an exit code that tells partial failure apart from success, and an optional machine-readable summary
    /// (--summary-json) instead of callers having to scrape "[Error]" lines.
    /// </summary>
    internal static class ExportReport
    {
        public const int ExitOk = 0;
        public const int ExitFatal = 1;
        public const int ExitPartial = 2;

        private enum Outcome { Exported, Skipped, Failed }

        private sealed class Entry
        {
            public Outcome Outcome;
            public string Type;
            public string Name;
            public string Source;
            public string Reason;     // skip reason or failure message
            public string Exception;  // failure exception type
        }

        // First outcome recorded for an asset wins: an exporter that reports a precise failure/skip is not overwritten by
        // the generic "returned false" fallback of its caller.
        // AssetItem has reference equality, so even same-named fake items (Texture2DArray layers) stay distinct.
        private static readonly ConcurrentDictionary<AssetItem, Entry> Entries = new ConcurrentDictionary<AssetItem, Entry>();
        private static readonly ConcurrentQueue<string> FatalErrors = new ConcurrentQueue<string>();

        private static readonly Regex Numbers = new Regex(@"\d+(\.\d+)?(E[+-]?\d+)?", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool HasEntries => !Entries.IsEmpty;

        public static void Exported(AssetItem item) => Record(item, Outcome.Exported, null, null);

        public static void Skipped(AssetItem item, string reason) => Record(item, Outcome.Skipped, reason, null);

        public static void Failed(AssetItem item, string message, string exceptionType = "ExportError") => Record(item, Outcome.Failed, message, exceptionType);

        public static void Failed(AssetItem item, Exception ex)
        {
            var inner = Unwrap(ex);
            Record(item, Outcome.Failed, FirstLine(inner.Message), inner.GetType().FullName);
        }

        public static void Fatal(string message) => FatalErrors.Enqueue(message);

        /// <summary>Logs a one-line error for a failed asset; the full trace goes to the log file (and to the console at debug level).</summary>
        public static void LogFailure(AssetItem item, Exception ex)
        {
            Failed(item, ex);
            var inner = Unwrap(ex);
            Logger.Error($"{item.SourceFile.originalPath ?? item.SourceFile.fullName}: [{$"{item.Type}: {item.Text}".Color(Ansi.BrightRed)}] : Export error: {inner.GetType().Name}: {FirstLine(inner.Message)}");
            if (Logger.Default is CLILogger cliLogger)
                cliLogger.LogDetail(ex.ToString());
            else
                Logger.Debug(ex.ToString());
        }

        private static void Record(AssetItem item, Outcome outcome, string reason, string exceptionType)
        {
            Entries.TryAdd(item, new Entry
            {
                Outcome = outcome,
                Type = item.TypeString ?? item.Type.ToString(),
                Name = item.Text,
                Source = item.SourceFile?.originalPath ?? item.SourceFile?.fullName,
                Reason = reason,
                Exception = exceptionType,
            });
        }

        public static int ExitCode
        {
            get
            {
                if (!FatalErrors.IsEmpty)
                    return ExitFatal;
                return Entries.Values.Any(e => e.Outcome == Outcome.Failed) ? ExitPartial : ExitOk;
            }
        }

        /// <summary>Prints one line per kind of failure (grouped by exception type and message shape) and per skip reason.</summary>
        public static void PrintSummary()
        {
            if (Entries.IsEmpty)
                return;

            var entries = Entries.Values.ToList();
            var exported = entries.Count(e => e.Outcome == Outcome.Exported);
            var skipped = entries.Count(e => e.Outcome == Outcome.Skipped);
            var failed = entries.Count(e => e.Outcome == Outcome.Failed);
            var summary = $"Summary: {exported} exported, {skipped} skipped, {failed} failed";
            if (failed > 0)
                Logger.Default.Log(LoggerEvent.Warning, summary, ignoreLevel: true);
            else
                Logger.Default.Log(LoggerEvent.Info, summary, ignoreLevel: true);

            foreach (var g in FailureGroups(entries))
                Logger.Default.Log(LoggerEvent.Warning, $"  {g.Count,6} failed  {ShortType(g.Exception)}: {g.Sample}", ignoreLevel: true);
            foreach (var g in entries.Where(e => e.Outcome == Outcome.Skipped).GroupBy(e => e.Reason).OrderByDescending(g => g.Count()))
                Logger.Default.Log(LoggerEvent.Info, $"  {g.Count(),6} skipped {g.Key}", ignoreLevel: true);
        }

        private sealed class FailureGroup
        {
            public string Exception;
            public string Message;
            public string Sample;
            public int Count;
            public List<Entry> Assets;
        }

        private static List<FailureGroup> FailureGroups(IEnumerable<Entry> entries)
        {
            return entries.Where(e => e.Outcome == Outcome.Failed)
                .GroupBy(e => (e.Exception, Shape: Numbers.Replace(e.Reason ?? "", "#")))
                .Select(g => new FailureGroup
                {
                    Exception = g.Key.Exception,
                    Message = g.Key.Shape,
                    Sample = g.First().Reason,
                    Count = g.Count(),
                    Assets = g.ToList(),
                })
                .OrderByDescending(g => g.Count)
                .ToList();
        }

        public static void WriteJson(string path, string mode, IEnumerable<string> inputs, string output)
        {
            var entries = Entries.Values.ToList();
            var byType = entries.GroupBy(e => e.Type).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => new
            {
                exported = g.Count(e => e.Outcome == Outcome.Exported),
                skipped = g.Count(e => e.Outcome == Outcome.Skipped),
                failed = g.Count(e => e.Outcome == Outcome.Failed),
            });
            var report = new
            {
                tool = "UnityRiftCLI",
                version = typeof(ExportReport).Assembly.GetName().Version?.ToString(),
                mode,
                inputs,
                output,
                exitCode = ExitCode,
                fatal = FatalErrors.ToArray(),
                totals = new
                {
                    exported = entries.Count(e => e.Outcome == Outcome.Exported),
                    skipped = entries.Count(e => e.Outcome == Outcome.Skipped),
                    failed = entries.Count(e => e.Outcome == Outcome.Failed),
                },
                byType,
                errors = FailureGroups(entries).Select(g => new
                {
                    exception = g.Exception,
                    message = g.Message,
                    example = g.Sample,
                    count = g.Count,
                    assets = g.Assets.Select(a => new { type = a.Type, name = a.Name, source = a.Source, message = a.Reason }),
                }),
                skips = entries.Where(e => e.Outcome == Outcome.Skipped).GroupBy(e => e.Reason).OrderByDescending(g => g.Count()).Select(g => new
                {
                    reason = g.Key,
                    count = g.Count(),
                    assets = g.Select(a => new { type = a.Type, name = a.Name, source = a.Source }),
                }),
            };

            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonConvert.SerializeObject(report, Formatting.Indented));
            Logger.Info($"Summary written to \"{path}\"");
        }

        private static Exception Unwrap(Exception ex)
        {
            while ((ex is AggregateException || ex is System.Reflection.TargetInvocationException || ex is TypeInitializationException) && ex.InnerException != null)
                ex = ex.InnerException;
            return ex;
        }

        private static string FirstLine(string message)
        {
            if (string.IsNullOrEmpty(message))
                return "";
            var i = message.IndexOfAny(new[] { '\r', '\n' });
            return i < 0 ? message : message.Substring(0, i);
        }

        private static string ShortType(string fullName)
        {
            if (string.IsNullOrEmpty(fullName))
                return "Error";
            var i = fullName.LastIndexOf('.');
            return i < 0 ? fullName : fullName.Substring(i + 1);
        }
    }
}
