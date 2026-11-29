using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// Keyless control channel: the game listens to <c>%TEMP%\fm27settraining\cmd.txt</c>.
    /// Comandos: <c>run</c>, <c>scan</c>, <c>stop</c>, <c>dry</c>, <c>apply</c>.
    /// </summary>
    internal static class Commands
    {
        private static ManualLogSource? _log;
        private static SetTrainingConfig? _config;
        private static Runner? _runner;
        private static TeamProbe? _probe;
        private static SeasonWatcher? _season;
        private static LibraryProbe? _library;
        private static string _lastSeen = "";
        private static int _frame;

        public static string CommandPath { get; } = Path.Combine(
            Path.GetTempPath(), "fm27settraining", "cmd.txt");

        public static void Configure(ManualLogSource log, SetTrainingConfig config)
        {
            _log = log;
            _config = config;
            _runner = new Runner(log, config.Runner);
            _probe = new TeamProbe(log);

            _library = new LibraryProbe(log);

            Selection.Configure(log, Path.Combine(BepInEx.Paths.ConfigPath, "fm27.autotraining.selection.txt"));
            Selection.SeedFrom(config.Runner, config.Season);
            Selection.ApplyTo(config.Runner, config.Season);

            Ui.Configure(log);
            Ui.OnRun = dry => RunFromUi(dry);
            Ui.OnSeason = () => _season?.Force();
            Ui.OnStop = () => _runner?.Stop("button");
            Ui.Status = UiStatus;
            Ui.Library = () => _library?.Names ?? new List<string>();
            Ui.OnSelectionChanged = () =>
            {
                Selection.ApplyTo(_config!.Runner, _config.Season);
                if (_season != null)
                {
                    _season.Enabled = _config.Season.AutoRollover;
                    _season.Month = _config.Season.Month;
                    _season.Day = _config.Season.Day;
                }

                _library?.Reset();
            };

            _season = new SeasonWatcher(
                log,
                Runner.GameDateOrNull,
                season => _runner != null && _runner.Start(season),
                Path.Combine(Path.GetTempPath(), "fm27settraining", "rollover.txt"),
                () => _runner != null && _runner.IsRunning,
                () => _runner == null ? "-" : _runner.LastOutcome)
            {
                Enabled = config.Season.AutoRollover,
                Month = config.Season.Month,
                Day = config.Season.Day,
                Weeks = config.Season.Weeks,
            };

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CommandPath)!);
                if (!File.Exists(CommandPath)) File.WriteAllText(CommandPath,
                    "# commands: run | scan | stop | dry | apply\n");
            }
            catch (Exception e) { log.LogWarning("[Cmd] could not prepare the channel: " + e.Message); }
        }

        public static void Tick()
        {
            int frame = ++_frame;
            bool commands = _config == null || _config.Commands;

            // F9 has to be sampled every frame: checking it once every 20 frames loses almost every press.
            if (commands)
            {
                try
                {
                    var keyboard = UnityEngine.InputSystem.Keyboard.current;
                    if (keyboard != null && keyboard.f9Key.wasPressedThisFrame) Run();
                    else if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F9)) Run();
                }
                catch { }
            }

            // The command file is polled every 20 frames: reading it every frame is wasted I/O.
            if (frame % 20 != 0) return;
            if (!commands) return;

            try
            {
                if (!File.Exists(CommandPath)) return;
                var text = File.ReadAllText(CommandPath).Trim();
                if (text.Length == 0) return;
                if (text == _lastSeen) return;

                _lastSeen = text;
                var line = text.Split('\n')[0].Trim().ToLowerInvariant();
                _log?.LogInfo("[Cmd] " + line);

                var parts = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var verb = parts.Length > 0 ? parts[0] : "";

                if (verb == "run" || verb == "apply" || verb == "scan")
                    ApplyOptions(_config!.Runner, parts);

                switch (verb)
                {
                    case "run":
                    case "apply":
                        if (verb == "apply") _config!.Runner.DryRun = false;
                        Run();
                        break;
                    case "scan":
                        _config!.Runner.DryRun = true;
                        Run();
                        break;
                    case "dry":
                        _config!.Runner.DryRun = true;
                        _log?.LogInfo("[Cmd] dry-run mode enabled");
                        break;
                    case "season":
                        _season?.Force();
                        break;
                    case "teams":
                        _probe?.Start();
                        break;
                    case "diag":
                        _runner?.Diagnose();
                        break;
                    case "stop":
                        _runner?.Stop("command");
                        break;
                    default:
                        _log?.LogInfo("[Cmd] commands: run | scan | season | teams | diag | stop | dry | apply");
                        break;
                }

                // Consumed: delete the file so the same text can be sent again (a command written
                // before the career is loaded must not block the retry).
                try { File.Delete(CommandPath); } catch { }
            }
            catch (Exception e) { _log?.LogWarning("[Cmd] " + e.Message); }
        }

        /// <summary>Command-line options: <c>run max=60 skip=1 dry=0 per=1 ms=600</c>.</summary>
        private static void ApplyOptions(RunnerConfig runner, string[] parts)
        {
            foreach (var part in parts)
            {
                var split = part.IndexOf('=');
                if (split <= 0) continue;

                var key = part.Substring(0, split).Trim().ToLowerInvariant();
                var value = part.Substring(split + 1).Trim();

                switch (key)
                {
                    case "max": if (int.TryParse(value, out var max)) runner.MaxWeeks = Math.Max(1, max); break;
                    case "skip": if (int.TryParse(value, out var skip)) runner.SkipWeeks = Math.Max(0, skip); break;
                    case "per": if (int.TryParse(value, out var per)) runner.WeeksPerSchedule = Math.Max(1, per); break;
                    case "ms": if (int.TryParse(value, out var ms)) runner.IntervalMs = Math.Max(120, ms); break;
                    case "dry": runner.DryRun = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                    case "team":
                        runner.OnlyRole = value.ToLowerInvariant() switch
                        {
                            "main" => TeamRole.Main,
                            "reserve" or "b" => TeamRole.Reserve,
                            "youth" or "u18" => TeamRole.Youth,
                            _ => null,
                        };
                        break;
                    case "onlyempty":
                        runner.OnlyEmpty = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "all":
                        // all=1 = fill every editable week (the opposite of onlyempty=1).
                        runner.OnlyEmpty = !(value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
                        break;
                }
            }

            _log?.LogInfo($"[Cmd] max={runner.MaxWeeks} skip={runner.SkipWeeks} per={runner.WeeksPerSchedule} " +
                          $"ms={runner.IntervalMs} dry={runner.DryRun} onlyEmpty={runner.OnlyEmpty}");
        }

        /// <summary>"Apply"/"Simulate" button of the panel.</summary>
        private static void RunFromUi(bool dry)
        {
            if (_runner == null) return;
            if (_runner.IsRunning) { _log?.LogInfo("[Ui] already running"); return; }

            Selection.ApplyTo(_config!.Runner, _config.Season);
            _config.Runner.DryRun = dry;
            _runner.Start();
        }

        private static string UiStatus()
        {
            if (_runner == null) return "";
            return _runner.IsRunning ? "running: " + _runner.Describe() : "idle · last: " + _runner.LastOutcome;
        }

        private static string UiTeams()
        {
            var runner = _config?.Runner;
            if (runner == null) return "";
            return "Main: " + Names(runner.MainSchedules.Length > 0 ? runner.MainSchedules : runner.Schedules) +
                   "\nReserve B: " + Names(runner.ReserveSchedules) +
                   "\nYouth: " + Names(runner.YouthSchedules);
        }

        private static string Names(string[] list)
        {
            return list == null || list.Length == 0 ? "(not set)" : string.Join(", ", list);
        }

        public static void Run()
        {
            if (_runner == null) return;
            if (_runner.IsRunning)
            {
                _log?.LogInfo("[Cmd] already running: " + _runner.Describe());
                return;
            }
            _runner.Start();
        }

        public static void RunnerTick()
        {
            try { _probe?.Tick(); } catch { }
            try { _library?.Tick(); } catch { }
            try { Ui.Tick(); } catch { }
            try { if (_runner != null && !_runner.IsRunning) _season?.Tick(); } catch { }
            _runner?.Tick();
        }
    }

    /// <summary>
    /// Single hook: <c>GameInteropSubsystem.Tick()</c> (every frame, no parameters).
    /// </summary>
    [HarmonyPatch(typeof(FM.GamePlugin.GameInteropSubsystem), nameof(FM.GamePlugin.GameInteropSubsystem.Tick))]
    internal static class TickPatch
    {
        private static void Postfix()
        {
            try { Commands.Tick(); } catch { }
            try { Commands.RunnerTick(); } catch { }
        }
    }
}
