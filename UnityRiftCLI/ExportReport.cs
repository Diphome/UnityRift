using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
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
            public long PathId;
        }

        // First outcome recorded for an asset wins: an exporter that reports a precise failure/skip is not overwritten by
        // the generic "returned false" fallback of its caller.
        // AssetItem has reference equality, so even same-named fake items (Texture2DArray layers) stay distinct.
        private static readonly ConcurrentDictionary<AssetItem, Entry> Entries = new ConcurrentDictionary<AssetItem, Entry>();
        private static readonly ConcurrentQueue<string> FatalErrors = new ConcurrentQueue<string>();

        // Outputs that are not Unity assets (-m dotnet's .cs stubs and assembly copies) have no AssetItem: they are counted
        // per output type, so the summary does not report an empty export for them.
        private sealed class FileCount
        {
            public int Exported;
            public int Failed;
        }
        private static readonly ConcurrentDictionary<string, FileCount> FileCounts = new ConcurrentDictionary<string, FileCount>();

        private static readonly Regex Numbers = new Regex(@"\d+(\.\d+)?(E[+-]?\d+)?", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool HasEntries => !Entries.IsEmpty || !FileCounts.IsEmpty;

        /// <summary>Counts written / failed output files that do not come from an asset (e.g. type "cs", "dll").</summary>
        public static void Files(string type, int exported, int failed)
        {
            var count = FileCounts.GetOrAdd(type, _ => new FileCount());
            Interlocked.Add(ref count.Exported, exported);
            Interlocked.Add(ref count.Failed, failed);
        }

        private static int FilesExported => FileCounts.Values.Sum(c => c.Exported);
        private static int FilesFailed => FileCounts.Values.Sum(c => c.Failed);

        public static void Exported(AssetItem item) => Record(item, Outcome.Exported, null, null);

        public static void Skipped(AssetItem item, string reason) => Record(item, Outcome.Skipped, reason, null);

        public static void Failed(AssetItem item, string message, string exceptionType = "ExportError") => Record(item, Outcome.Failed, message, exceptionType);

        public static void Failed(AssetItem item, Exception ex)
        {
            var inner = Unwrap(ex);
            Record(item, Outcome.Failed, FirstLine(inner.Message), inner.GetType().FullName);
        }

        public static void Fatal(string message) => FatalErrors.Enqueue(message);

        // Input files the loader could not read at all (e.g. stripped Unity version): their assets are missing from the run.
        private static readonly ConcurrentQueue<(string File, string Reason)> UnreadableFiles = new ConcurrentQueue<(string File, string Reason)>();

        public static void Unreadable(string file, string reason) => UnreadableFiles.Enqueue((file, FirstLine(reason)));

        private static string SourceOf(AssetItem item) => item.SourceFile?.originalPath ?? item.SourceFile?.fullName;

        private sealed class FailedSet
        {
            // Source paths are compared case-insensitively (Windows paths; the summary may come from another shell).
            public readonly HashSet<string> ByPathId = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Summaries written before pathId was recorded: fall back to source + type + name (may also select a
            // same-named sibling, which is harmless for a re-export).
            public readonly HashSet<string> ByName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private static FailedSet _onlyFailed;

        private static string PathIdKey(string source, long pathId) => $"{source}|{pathId}";
        private static string NameKey(string source, string type, string name) => $"{source}|{type}|{name}";

        /// <summary>--only-failed: true when the asset failed in the previous run's summary (always true without the option).</summary>
        public static bool IsSelectedForRetry(AssetItem item)
        {
            if (string.IsNullOrEmpty(UnityRiftCLI.Options.CLIOptions.o_onlyFailed.Value))
                return true;
            if (_onlyFailed == null)
                _onlyFailed = LoadFailed(UnityRiftCLI.Options.CLIOptions.o_onlyFailed.Value);
            var source = SourceOf(item) ?? "";
            return _onlyFailed.ByPathId.Contains(PathIdKey(source, item.m_PathID))
                || _onlyFailed.ByName.Contains(NameKey(source, item.TypeString ?? item.Type.ToString(), item.Text));
        }

        private static FailedSet LoadFailed(string summaryPath)
        {
            var set = new FailedSet();
            var root = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(summaryPath));
            foreach (var error in root["errors"] ?? new Newtonsoft.Json.Linq.JArray())
            {
                foreach (var asset in error["assets"] ?? new Newtonsoft.Json.Linq.JArray())
                {
                    var source = (string)asset["source"] ?? "";
                    var pathId = asset["pathId"];
                    if (pathId != null)
                        set.ByPathId.Add(PathIdKey(source, (long)pathId));
                    else
                        set.ByName.Add(NameKey(source, (string)asset["type"] ?? "", (string)asset["name"] ?? ""));
                }
            }
            if (set.ByName.Count > 0)
                Logger.Warning($"--only-failed: {set.ByName.Count} failed asset(s) in \"{summaryPath}\" have no pathId (older summary); matching them by source file, type and name");
            Logger.Info($"--only-failed: {set.ByPathId.Count + set.ByName.Count} previously failed asset(s) selected from \"{summaryPath}\"");
            return set;
        }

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
                Source = SourceOf(item),
                PathId = item.m_PathID,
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
                return Entries.Values.Any(e => e.Outcome == Outcome.Failed) || FilesFailed > 0 || !UnreadableFiles.IsEmpty ? ExitPartial : ExitOk;
            }
        }

        /// <summary>Prints one line per kind of failure (grouped by exception type and message shape) and per skip reason.</summary>
        public static void PrintSummary()
        {
            foreach (var g in UnreadableFiles.GroupBy(f => f.Reason))
                Logger.Default.Log(LoggerEvent.Warning, $"  {g.Count(),6} input file(s) not loaded: {g.Key}", ignoreLevel: true);
            if (!HasEntries)
                return;

            var entries = Entries.Values.ToList();
            var exported = entries.Count(e => e.Outcome == Outcome.Exported) + FilesExported;
            var skipped = entries.Count(e => e.Outcome == Outcome.Skipped);
            var failed = entries.Count(e => e.Outcome == Outcome.Failed) + FilesFailed;
            var summary = $"Summary: {exported} exported, {skipped} skipped, {failed} failed";
            if (failed > 0)
                Logger.Default.Log(LoggerEvent.Warning, summary, ignoreLevel: true);
            else
                Logger.Default.Log(LoggerEvent.Info, summary, ignoreLevel: true);

            foreach (var g in FailureGroups(entries))
                Logger.Default.Log(LoggerEvent.Warning, $"  {g.Count,6} failed  {ShortType(g.Exception)}: {g.Sample}", ignoreLevel: true);
            foreach (var f in FileCounts.Where(f => f.Value.Failed > 0).OrderBy(f => f.Key))
                Logger.Default.Log(LoggerEvent.Warning, $"  {f.Value.Failed,6} failed  {FileFailureMessage(f.Key)}", ignoreLevel: true);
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
            var byType = entries.GroupBy(e => e.Type).ToDictionary(g => g.Key, g => new
            {
                exported = g.Count(e => e.Outcome == Outcome.Exported),
                skipped = g.Count(e => e.Outcome == Outcome.Skipped),
                failed = g.Count(e => e.Outcome == Outcome.Failed),
            });
            foreach (var f in FileCounts)
            {
                byType.TryGetValue(f.Key, out var c);
                byType[f.Key] = new
                {
                    exported = (c?.exported ?? 0) + f.Value.Exported,
                    skipped = c?.skipped ?? 0,
                    failed = (c?.failed ?? 0) + f.Value.Failed,
                };
            }
            var report = new
            {
                tool = "UnityRiftCLI",
                version = typeof(ExportReport).Assembly.GetName().Version?.ToString(),
                mode,
                inputs,
                output,
                exitCode = ExitCode,
                fatal = FatalErrors.ToArray(),
                unreadableFiles = UnreadableFiles.GroupBy(f => f.Reason).Select(g => new
                {
                    reason = g.Key,
                    count = g.Count(),
                    files = g.Select(f => f.File),
                }),
                totals = new
                {
                    exported = entries.Count(e => e.Outcome == Outcome.Exported) + FilesExported,
                    skipped = entries.Count(e => e.Outcome == Outcome.Skipped),
                    failed = entries.Count(e => e.Outcome == Outcome.Failed) + FilesFailed,
                },
                byType = byType.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value),
                errors = FailureGroups(entries).Select(g => new
                {
                    exception = g.Exception,
                    message = g.Message,
                    example = g.Sample,
                    count = g.Count,
                    assets = g.Assets.Select(a => new { type = a.Type, name = a.Name, source = a.Source, pathId = a.PathId, message = a.Reason }),
                }).Concat(FileCounts.Where(f => f.Value.Failed > 0).OrderBy(f => f.Key).Select(f => new
                {
                    exception = "ExportError",
                    message = FileFailureMessage(f.Key),
                    example = FileFailureMessage(f.Key),
                    count = f.Value.Failed,
                    // Not assets: nothing for --only-failed to select; the log names each file.
                    assets = Enumerable.Empty<object>().Select(a => new { type = "", name = "", source = "", pathId = 0L, message = "" }),
                })),
                skips = entries.Where(e => e.Outcome == Outcome.Skipped).GroupBy(e => e.Reason).OrderByDescending(g => g.Count()).Select(g => new
                {
                    reason = g.Key,
                    count = g.Count(),
                    assets = g.Select(a => new { type = a.Type, name = a.Name, source = a.Source, pathId = a.PathId }),
                }),
            };

            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonConvert.SerializeObject(report, Formatting.Indented));
            Logger.Info($"Summary written to \"{path}\"");
        }

        private static string FileFailureMessage(string type) => $"{type} file(s) could not be written (see the log for each one)";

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
