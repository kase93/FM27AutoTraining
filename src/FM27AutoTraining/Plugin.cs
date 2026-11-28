using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Fm27AutoTraining.Fm;

namespace Fm27AutoTraining
{
    /// <summary>
    /// FM27 · Set Training.
    ///
    /// Applies a rotation of training schedules (the game's "custom schedules")
    /// to the team's free weeks, one after another, without touching the UI:
    /// it reads the weeks through bindings and applies with <c>EventFmxConfirmTrainingSchedule</c>.
    ///
    /// F9 = run · command channel: %TEMP%\fm27settraining\cmd.txt
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInProcess("fm.exe")]
    public sealed class SetTrainingPlugin : BasePlugin
    {
        public const string PluginGuid = "fm27.autotraining";
        public const string PluginName = "FM27 — AutoTraining";
        public const string PluginVersion = "0.1.0";

        public override void Load()
        {
            PluginHost.Log = Log;
            Log.LogInfo($"{PluginName} v{PluginVersion}");

            var config = SetTrainingConfig.Bind(Config, Log);
            Commands.Configure(Log, config);

            var harmony = new Harmony(PluginGuid);
            try { harmony.PatchAll(typeof(TickPatch)); }
            catch (Exception e) { Log.LogWarning("[Init] TickPatch not applied: " + e.Message); }

            Log.LogInfo("[Init] F9 = run; commands in " + Commands.CommandPath);
        }
    }

    internal static class PluginHost
    {
        public static ManualLogSource? Log { get; set; }
    }

    /// <summary>Settings for the season's annual fill-up.</summary>
    public sealed class SeasonConfig
    {
        public bool AutoRollover { get; set; } = true;
        public int Month { get; set; } = 6;
        public int Day { get; set; } = 1;
        public int Weeks { get; set; } = 52;
    }

    /// <summary>Configuration (<c>BepInEx/config/fm27.autotraining.cfg</c>).</summary>
    public sealed class SetTrainingConfig
    {
        public RunnerConfig Runner { get; private set; } = new RunnerConfig();
        public bool Commands { get; private set; } = true;
        public SeasonConfig Season { get; private set; } = new SeasonConfig();

        public static SetTrainingConfig Bind(ConfigFile file, ManualLogSource log)
        {
            var schedules = file.Bind(
                "SetTraining", "Schedules", "",
                "Training schedules applied in rotation, comma separated, with the exact name that " +
                "appears in the game (Training > Schedules). Empty = every Custom schedule, " +
                "in game order.");

            var mainSchedules = file.Bind(
                "Teams", "MainSchedules", "",
                "Main team schedules, in rotation. Empty = uses SetTraining/Schedules.");

            var reserveSchedules = file.Bind(
                "Teams", "ReserveSchedules", "",
                "Reserve / B team schedules (Club.ReservesTeam), in rotation.");

            var youthSchedules = file.Bind(
                "Teams", "YouthSchedules", "",
                "Youth / u18 schedules (Club.YouthTeam), in rotation.");

            var maxWeeks = file.Bind(
                "SetTraining", "MaxWeeks", 60,
                "Maximum number of weeks to fill from the first free week.");

            var skipWeeks = file.Bind(
                "SetTraining", "SkipWeeks", 1,
                "Weeks to skip from the game date before starting (1 = next week).");

            var weeksPerSchedule = file.Bind(
                "SetTraining", "WeeksPerSchedule", 1,
                "Weeks each schedule is kept before moving to the next one (1 = one per week).");

            var intervalMs = file.Bind(
                "SetTraining", "IntervalMs", 600,
                "Milliseconds between applies. Higher = more room for the game to settle.");

            var onlyEmpty = file.Bind(
                "SetTraining", "OnlyEmpty", false,
                "true = only weeks with no schedule (FM assigns one to almost every week, so this is usually 0). " +
                "false = every editable week, following the cycle.");

            var dryRun = file.Bind(
                "SetTraining", "DryRun", true,
                "true = only logs the plan, applies nothing. Set false to apply for real.");

            var verbose = file.Bind(
                "SetTraining", "Verbose", false,
                "Logs the detail of every observed week.");

            var import = file.Bind(
                "SetTraining", "Import", false,
                "Loads the .fmf files that are not in the game yet (EventLoadAddOn) before applying. " +
                "They are named after the file.");

            var importFolder = file.Bind(
                "SetTraining", "ImportFolder", "",
                "Folder of the .fmf files. Empty = the schedules folder the game already uses.");

            var autoRollover = file.Bind(
                "Season", "AutoRollover", true,
                "Refills the next season once a year, when the game date passes " +
                "Season/Month-Season/Day (June 1 by default).");

            var rolloverMonth = file.Bind("Season", "Month", 6, "Month when the season is refilled.");
            var rolloverDay = file.Bind("Season", "Day", 1, "Day of the month when the season is refilled.");
            var seasonWeeks = file.Bind("Season", "Weeks", 52, "Weeks to fill on each season refill.");

            var commands = file.Bind(
                "SetTraining", "Commands", true,
                "File based command channel (%TEMP%\\fm27settraining\\cmd.txt). Useful because injected " +
                "keys do not always reach Unity.");

            var result = new SetTrainingConfig
            {
                Commands = commands.Value,
                Season = new SeasonConfig
                {
                    AutoRollover = autoRollover.Value,
                    Month = Math.Clamp(rolloverMonth.Value, 1, 12),
                    Day = Math.Clamp(rolloverDay.Value, 1, 28),
                    Weeks = Math.Max(1, seasonWeeks.Value),
                },
                Runner = new RunnerConfig
                {
                    Schedules = SplitList(schedules.Value),
                    MainSchedules = SplitList(mainSchedules.Value),
                    ReserveSchedules = SplitList(reserveSchedules.Value),
                    YouthSchedules = SplitList(youthSchedules.Value),
                    MaxWeeks = Math.Max(1, maxWeeks.Value),
                    SkipWeeks = Math.Max(0, skipWeeks.Value),
                    WeeksPerSchedule = Math.Max(1, weeksPerSchedule.Value),
                    IntervalMs = Math.Max(120, intervalMs.Value),
                    OnlyEmpty = onlyEmpty.Value,
                    DryRun = dryRun.Value,
                    Verbose = verbose.Value,
                    Import = import.Value,
                    ImportFolder = importFolder.Value,
                    SeasonWeeks = Math.Max(1, seasonWeeks.Value),
                },
            };

            var main = result.Runner.MainSchedules.Length > 0 ? result.Runner.MainSchedules : result.Runner.Schedules;
            log.LogInfo($"[Init] main: {(main.Length == 0 ? "(all Custom)" : string.Join(", ", main))}");
            log.LogInfo($"[Init] reserve B: {(result.Runner.ReserveSchedules.Length == 0 ? "(not configured)" : string.Join(", ", result.Runner.ReserveSchedules))}");
            log.LogInfo($"[Init] youth: {(result.Runner.YouthSchedules.Length == 0 ? "(not configured)" : string.Join(", ", result.Runner.YouthSchedules))}");
            log.LogInfo($"[Init] DryRun={result.Runner.DryRun} MaxWeeks={result.Runner.MaxWeeks} " +
                        $"SkipWeeks={result.Runner.SkipWeeks} WeeksPerSchedule={result.Runner.WeeksPerSchedule} Import={result.Runner.Import}");
            return result;
        }

        private static string[] SplitList(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();

            var parts = value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
            return parts;
        }
    }
}
