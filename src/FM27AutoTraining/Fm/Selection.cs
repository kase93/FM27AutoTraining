using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// Selection made in the panel: which schedules each team rotates and the annual fill-up date.
    ///
    /// It is saved in <c>BepInEx/config/fm27.autotraining.selection.txt</c> (survives restarts and
    /// .cfg updates). If there is no file, the .cfg values win.
    /// </summary>
    internal static class Selection
    {
        private static readonly Dictionary<TeamRole, List<string>> Checked =
            new Dictionary<TeamRole, List<string>>();

        private static ManualLogSource? _log;
        private static string _path = "";
        private static bool _loaded;

        public static string DateText { get; set; } = "06-01";
        public static bool Auto { get; set; } = true;

        public static void Configure(ManualLogSource log, string path)
        {
            _log = log;
            _path = path;
            Load();
        }

        public static bool Has(TeamRole role) { return Checked.ContainsKey(role) && Checked[role].Count > 0; }

        /// <summary>Rotation positions, in order. The same schedule may repeat.</summary>
        public static List<string> Slots(TeamRole role)
        {
            if (!Checked.TryGetValue(role, out var list))
            {
                list = new List<string>();
                Checked[role] = list;
            }

            return list;
        }

        public static void SetSlot(TeamRole role, int index, string name)
        {
            var list = Slots(role);
            if (index < 0 || index >= list.Count || name.Length == 0) return;
            list[index] = name;
            Save();
        }

        public static void InsertSlot(TeamRole role, int index, string name)
        {
            if (name.Length == 0) return;
            var list = Slots(role);
            list.Insert(Math.Max(0, Math.Min(index, list.Count)), name);
            Save();
        }

        public static void AddSlot(TeamRole role, string name)
        {
            if (name.Length == 0) return;
            Slots(role).Add(name);
            Save();
        }

        public static void RemoveSlot(TeamRole role, int index)
        {
            var list = Slots(role);
            if (index < 0 || index >= list.Count) return;
            list.RemoveAt(index);
            Save();
        }

        public static void Clear(TeamRole role)
        {
            Slots(role).Clear();
            Save();
        }

        /// <summary>
        /// With no selection yet (first run, or empty file) it is seeded from the .cfg values,
        /// so the panel does not come up with an empty cycle. Then it is flushed to the engine.
        /// </summary>
        public static void SeedFrom(RunnerConfig runner, SeasonConfig season)
        {
            try
            {
                Load();

                var seeded = false;
                seeded |= Seed(TeamRole.Main, runner.MainSchedules);
                seeded |= Seed(TeamRole.Reserve, runner.ReserveSchedules);
                seeded |= Seed(TeamRole.Youth, runner.YouthSchedules);

                if (!seeded) return;

                DateText = $"{Math.Max(1, Math.Min(12, season.Month)):00}-{Math.Max(1, Math.Min(28, season.Day)):00}";
                Auto = season.AutoRollover;

                _log?.LogInfo($"[Ui] no saved selection: seeding from the .cfg (main {Slots(TeamRole.Main).Count} · " +
                              $"B {Slots(TeamRole.Reserve).Count} · u19 {Slots(TeamRole.Youth).Count})");
                Save();
            }
            catch (Exception e) { _log?.LogWarning("[Ui] could not seed the selection: " + e.Message); }
        }

        private static bool Seed(TeamRole role, string[] configured)
        {
            if (Has(role) || configured == null || configured.Length == 0) return false;

            foreach (var name in configured)
                if (!string.IsNullOrWhiteSpace(name)) Add(role, name.Trim());

            return Has(role);
        }

        public static void ApplyTo(RunnerConfig runner, SeasonConfig season)
        {
            // Assigned unconditionally: clearing every row of a tab must clear the rotation too
            // (otherwise the panel shows 0 entries and the runner still uses the old ones).
            runner.MainSchedules = Slots(TeamRole.Main).ToArray();
            runner.ReserveSchedules = Slots(TeamRole.Reserve).ToArray();
            runner.YouthSchedules = Slots(TeamRole.Youth).ToArray();

            season.AutoRollover = Auto;
            if (TryParseDate(DateText, out var month, out var day))
            {
                season.Month = month;
                season.Day = day;
            }
        }

        public static bool TryParseDate(string text, out int month, out int day)
        {
            month = 6;
            day = 1;
            if (string.IsNullOrWhiteSpace(text)) return false;

            var parts = text.Trim().Split('-', '/', '.');
            if (parts.Length < 2) return false;

            if (!int.TryParse(parts[0], out month) || !int.TryParse(parts[1], out day)) return false;
            if (month < 1 || month > 12 || day < 1 || day > 28) return false;
            return true;
        }

        // ── file ──────────────────────────────────────────────────────────────

        private static void Load()
        {
            if (_loaded || _path.Length == 0) return;
            _loaded = true;

            try
            {
                if (!File.Exists(_path)) return;

                foreach (var raw in File.ReadAllLines(_path))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;

                    var split = line.IndexOf('=');
                    if (split <= 0) continue;

                    var key = line.Substring(0, split).Trim().ToLowerInvariant();
                    var value = line.Substring(split + 1).Trim();

                    switch (key)
                    {
                        case "main": Add(TeamRole.Main, value); break;
                        case "reserve": Add(TeamRole.Reserve, value); break;
                        case "youth": Add(TeamRole.Youth, value); break;
                        case "date": DateText = value; break;
                        case "auto": Auto = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                    }
                }

                _log?.LogInfo($"[Ui] selection loaded: main {Slots(TeamRole.Main).Count} · " +
                              $"B {Slots(TeamRole.Reserve).Count} · u19 {Slots(TeamRole.Youth).Count} · date {DateText}");
            }
            catch (Exception e) { _log?.LogWarning("[Ui] could not read the selection: " + e.Message); }
        }

        private static void Add(TeamRole role, string name)
        {
            if (name.Length == 0) return;
            Slots(role).Add(name);      // order and duplicates as-is: they are the positions
        }

        public static void Save()
        {
            if (_path.Length == 0) return;

            try
            {
                var lines = new List<string> { "# FM27 AutoTraining · panel selection" };

                foreach (var pair in Checked)
                {
                    var key = pair.Key.ToString().ToLowerInvariant();
                    foreach (var name in pair.Value) lines.Add(key + "=" + name);
                }

                lines.Add("date=" + DateText);
                lines.Add("auto=" + (Auto ? "1" : "0"));

                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllLines(_path, lines);
            }
            catch (Exception e) { _log?.LogWarning("[Ui] could not save the selection: " + e.Message); }
        }
    }
}
