using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SI.Bindable;
using BepInEx.Logging;
using SI.Core;
using DateTime = System.DateTime;
using Key = SI.Bindable.Bindings.Key;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// Engine: identifies manager/team/schedule, walks the weeks, picks the schedules
    /// of the rotation and applies one per free week through
    /// <c>EventFmxConfirmTrainingSchedule</c> (no UI, no clicks).
    ///
    /// Everything happens on the main thread, one step per frame.
    /// </summary>
    internal sealed class Runner
    {
        private enum Phase { Idle, Init, Scan, Library, Import, Apply, Verify, Finished }

        private const uint ConfirmTrainingSchedule = 1632595570u;

        private static readonly string[] Days =
            { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };

        private readonly ManualLogSource _log;
        private readonly RunnerConfig _config;
        private readonly TrainingModel _model = new TrainingModel();

        private Phase _phase = Phase.Idle;
        private int _wait;
        private DateTime _waitSince = DateTime.UtcNow;
        private DateTime _diagAt = DateTime.MinValue;
        private int _diagStage;
        private int _diagTries;
        private bool _diagMounted;

        /// <summary>Longest a run may sit waiting for the game before it gives up.</summary>
        private static readonly TimeSpan WaitCap = TimeSpan.FromMinutes(10);
        private int _frame;

        private DateTime _gameDate;
        private DateTime _nextAt = DateTime.MinValue;
        private DateTime _anchor;
        private int _already;
        private int _controlRetries;
        private int _scanFails;
        private int _verifyStage;
        private int _verifyWait;
        private int _verifyTries;
        private bool _retryPass;
        private readonly List<Tuple<TrainingModel.Week, TrainingModel.ScheduleChoice>> _skipped =
            new List<Tuple<TrainingModel.Week, TrainingModel.ScheduleChoice>>();
        private readonly List<Tuple<TrainingModel.Week, TrainingModel.ScheduleChoice>> _sent =
            new List<Tuple<TrainingModel.Week, TrainingModel.ScheduleChoice>>();
        private DateTime _scanDate;
        private DateTime _scanEnd;
        private readonly List<TrainingModel.Week> _weeks = new List<TrainingModel.Week>();
        private readonly List<TrainingModel.Week> _free = new List<TrainingModel.Week>();
        private List<TrainingModel.ScheduleChoice> _library = new List<TrainingModel.ScheduleChoice>();
        private readonly List<TrainingModel.ScheduleChoice> _rotation = new List<TrainingModel.ScheduleChoice>();

        private readonly List<Tuple<TrainingModel.Week, TrainingModel.ScheduleChoice>> _plan =
            new List<Tuple<TrainingModel.Week, TrainingModel.ScheduleChoice>>();

        private readonly ScheduleImport _importer;
        private readonly List<TeamTarget> _targets = new List<TeamTarget>();
        private TeamResolver? _resolver;
        private int _targetIndex;
        private TeamTarget? _target;
        private readonly HashSet<string> _seenCalendars = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> _imports = new List<string>();
        private int _importIndex;
        private int _planIndex;
        private int _applied;
        private int _verified;
        private int _failed;
        private int _attempts;
        private bool _weekReady;
        private bool _teamDumped;
        private DateTime _teamSince = DateTime.MinValue;
        private DateTime _identitySince = DateTime.MinValue;
        private bool _identityCleared;
        private DateTime _teamDumpAt = DateTime.MinValue;

        public Runner(ManualLogSource log, RunnerConfig config)
        {
            _log = log;
            _config = config;
            _importer = new ScheduleImport(log, _model);
        }

        public bool IsRunning
        {
            get { return _phase != Phase.Idle && _phase != Phase.Finished; }
        }

        /// <summary>Game date without logs (for the season watcher).</summary>
        public static DateTime? GameDateOrNull()
        {
            if (!Bind.Ensure(out _)) return null;
            return TrainingModel.TryDate(Bind.Get("game.CurrentGameDate"), out var date) ? date : (DateTime?)null;
        }

        public void Start() { Start(false); }

        /// <summary>
        /// <paramref name="seasonRollover"/> = season fill-up: no skip, whole year,
        /// actually applying and restarting the cycle anchor at the first week.
        /// Returns false when a run is already in progress (nothing was started).
        /// </summary>
        public bool Start(bool seasonRollover)
        {
            // Guard first: a season refill landing on a running dry/scan run must not rewrite its config.
            if (IsRunning)
            {
                _log.LogWarning("[AutoTraining] a run is already in progress");
                return false;
            }

            if (seasonRollover)
            {
                _config.SkipWeeks = 0;
                _config.MaxWeeks = Math.Max(1, _config.SeasonWeeks);
                _config.DryRun = false;
                _config.ResetAnchorOnce = true;
                _config.OnlyRole = null;
                _log.LogInfo($"[AutoTraining] season mode: {_config.MaxWeeks} weeks, anchor reset");
            }

            _attempts = 0;
            _already = 0;
            _controlRetries = 0;
            _scanFails = 0;
            _verifyStage = 0;
            _verifyWait = 0;
            _verifyTries = 0;
            _retryPass = false;
            _skipped.Clear();
            _nextAt = DateTime.MinValue;
            _weeks.Clear();
            _free.Clear();
            _plan.Clear();
            _library.Clear();
            _rotation.Clear();
            _imports.Clear();
            _importIndex = 0;
            _planIndex = 0;
            _applied = 0;
            _verified = 0;
            _failed = 0;
            _wait = 0;
            _weekReady = false;

            BuildTargets();
            if (_targets.Count == 0)
            {
                _log.LogWarning("[AutoTraining] no schedules configured for any team");
                _phase = Phase.Finished;
                return false;
            }

            _log.LogInfo("[AutoTraining] start" +
                         (_config.DryRun ? " (dry run: nothing is applied)" : "") +
                         $" · max {_config.MaxWeeks} weeks · skip {_config.SkipWeeks} · " +
                         $"{_targets.Count} team(s)");
            _targetIndex = 0;
            _seenCalendars.Clear();
            PrepareTarget();
            return true;
        }

        private void BuildTargets()
        {
            _targets.Clear();

            void Add(TeamRole role, string[] schedules, bool allowEmpty = false)
            {
                if (schedules == null) schedules = Array.Empty<string>();
                // An empty list is meaningful for the main team: it means "every Custom schedule".
                if (schedules.Length == 0 && !allowEmpty) return;
                _targets.Add(new TeamTarget { Role = role, Schedules = schedules });
            }

            if (_config.OnlyRole == null || _config.OnlyRole == TeamRole.Main)
                Add(TeamRole.Main, _config.MainSchedules.Length > 0 ? _config.MainSchedules : _config.Schedules,
                    allowEmpty: true);

            if (_config.OnlyRole == null || _config.OnlyRole == TeamRole.Reserve)
                Add(TeamRole.Reserve, _config.ReserveSchedules);

            if (_config.OnlyRole == null || _config.OnlyRole == TeamRole.Youth)
                Add(TeamRole.Youth, _config.YouthSchedules);
        }

        /// <summary>Resets the per-team state and starts the identification phase.</summary>
        private void PrepareTarget()
        {
            _target = _targets[_targetIndex];

            _weeks.Clear();
            _free.Clear();
            _plan.Clear();
            _skipped.Clear();
            _sent.Clear();
            _library.Clear();
            _rotation.Clear();
            _attempts = 0;
            _already = 0;
            _controlRetries = 0;
            _scanFails = 0;
            _verifyStage = 0;
            _verifyWait = 0;
            _verifyTries = 0;
            _retryPass = false;
            _imports.Clear();
            _importIndex = 0;
            _planIndex = 0;
            _applied = 0;
            _verified = 0;
            _failed = 0;
            _wait = 0;
            _nextAt = DateTime.MinValue;
            _weekReady = false;
            _resolver = null;
            _teamDumped = false;
            _teamSince = DateTime.MinValue;

            _log.LogInfo($"[AutoTraining] ── team {_targetIndex + 1}/{_targets.Count}: {_target.Role} · " +
                         $"schedules: {string.Join(", ", _target.Schedules)}");
            _phase = Phase.Init;
        }

        public void Stop(string reason)
        {
            if (_phase == Phase.Idle) return;
            _log.LogInfo("[AutoTraining] stopped: " + reason);
            _phase = Phase.Idle;
            _model.Dispose();
        }

        /// <summary>One step per frame (postfix of GameInteropSubsystem.Tick).</summary>
        public void Tick()
        {
            _frame++;

            // The diag probe runs its own little state machine (mount → wait → read).
            if (_diagStage != 0) DiagStep();

            if (_phase == Phase.Idle || _phase == Phase.Finished) return;

            if (!Bind.Ensure(out var why))
            {
                if (_frame % 300 == 0) _log.LogInfo("[AutoTraining] waiting for bindings: " + why);
                return;
            }

            try
            {
                switch (_phase)
                {
                    case Phase.Init: StepInit(); break;
                    case Phase.Scan: StepScan(); break;
                    case Phase.Library: StepLibrary(); break;
                    case Phase.Import: StepImport(); break;
                    case Phase.Apply: StepApply(); break;
                    case Phase.Verify: StepVerify(); break;
                }
            }
            catch (Exception e)
            {
                _log.LogError("[AutoTraining] " + e.GetType().Name + ": " + e.Message);
                Finish("error");
            }
        }

        // ── init ─────────────────────────────────────────────────────────────────

        private void StepInit()
        {
            if (!_model.CaptureIdentity())
            {
                // No career identity for a couple of seconds means the tree is gone (main menu, another
                // save): the cached binding keys belong to the previous career and must be dropped.
                if (_identitySince == DateTime.MinValue) _identitySince = DateTime.UtcNow;
                else if (!_identityCleared && DateTime.UtcNow > _identitySince.AddSeconds(2))
                {
                    _identityCleared = true;
                    _log.LogInfo("[AutoTraining] identity still missing: dropping the binding cache (career change?)");
                    Bind.Invalidate();
                }

                WaitFor("identity", _model.Failure);
                return;
            }

            _identitySince = DateTime.MinValue;
            _identityCleared = false;

            var gameDate = ReadGameDate();
            _gameDate = gameDate;
            var first = TrainingModel.FirstMonday(gameDate, _config.SkipWeeks);

            // 1) target team
            if (_resolver == null)
            {
                if (_teamSince == DateTime.MinValue) _teamSince = DateTime.UtcNow;
                if (DateTime.UtcNow < _nextAt) return;

                _resolver = new TeamResolver(_target!.Role, _log);
                _resolver.Begin();
                _nextAt = DateTime.UtcNow.AddMilliseconds(600);

                if (!_resolver.HasFailed) return;    // there are candidates: they are read over the next frames

                // The club does not expose teams yet (save still loading) or has none.
                _resolver = null;
                if (_target.Role != TeamRole.Main &&
                    DateTime.UtcNow - _teamSince > TimeSpan.FromSeconds(45))
                {
                    _log.LogWarning($"[AutoTraining] {_target.Role}: skipping team (the club does not expose it)");
                    NextTarget();
                }
                return;
            }

            _resolver.Tick();

            if (!_resolver.IsReady)
            {
                if (_resolver.HasFailed)
                {
                    _log.LogWarning($"[AutoTraining] {_target.Role}: {_resolver.Failure}");
                    _resolver = null;
                    NextTarget();
                }
                return;
            }

            var team = _resolver.Team;
            var source = _resolver.Source;
            if (team == null)
            {
                _log.LogWarning($"[AutoTraining] {_target.Role}: resolver returned no reference");
                NextTarget();
                return;
            }

            _target.Reference = team;
            _target.Label = _resolver.Label;
            _model.SetTarget(team, _target.Label);

            // 2) schedule of THAT team
            if (!_model.CaptureCalendar(first))
            {
                if (_attempts < 3)
                {
                    foreach (var line in _model.Diagnose())
                        _log.LogInfo("[AutoTraining]   " + line);
                }
                WaitFor("calendar of " + _target.Label, _model.Failure);
                return;
            }

            // 3) the calendar must belong to this team: mismatch means the game is still showing another
            //    team's calendar, so nothing is sent (wrong training would be written otherwise).
            if (!_model.VerifyOwnership())
            {
                _log.LogWarning($"[AutoTraining] {_target.Label}: the calendar does not share identity with the team " +
                                $"({_model.Ownership}). Open the training screen of \"{_target.Label}\" and run again " +
                                "(run team=reserve / run team=youth).");
                NextTarget();
                return;
            }

            var calendarId = TeamProbe.IdentityText(_model.Calendar);
            if (calendarId.Length == 0)
            {
                _log.LogWarning($"[AutoTraining] {_target.Label}: the calendar has no native identity; skipping it " +
                                "instead of risking a write to the wrong team.");
                NextTarget();
                return;
            }
            if (!_seenCalendars.Add(calendarId))
            {
                _log.LogWarning($"[AutoTraining] {_target.Label}: the game still shows another team's calendar " +
                                $"({calendarId}). Open the training screen of \"{_target.Label}\" " +
                                "then run again (run team=reserve / run team=youth).");
                NextTarget();
                return;
            }

            _log.LogInfo($"[AutoTraining] {_target.Role}: {_target.Label} (via {source})");
            _log.LogInfo($"[AutoTraining] manager {_model.ManagerId} · game date {gameDate:yyyy-MM-dd} · " +
                         $"{_model.Ownership}");

            _scanDate = first;
            // Locked weeks (end of season, summer break) do not count towards MaxWeeks: scan far enough
            // to find MaxWeeks *editable* weeks, with a hard cap on how far ahead to look.
            _scanEnd = first.AddDays(7 * (Math.Max(1, _config.MaxWeeks) + 30 - 1));
            _wait = 0;
            _phase = Phase.Scan;
        }

        private static readonly string[] DatePaths =
            { "game.CurrentGameDate", "game.Date", "game.GameDate" };

        private DateTime ReadGameDate()
        {
            foreach (var path in DatePaths)
            {
                var value = Bind.Get(path);
                if (TrainingModel.TryDate(value, out var date))
                {
                    _log.LogInfo($"[AutoTraining] game date: {date:yyyy-MM-dd} ({path})");
                    return date;
                }
            }

            _log.LogWarning("[AutoTraining] could not read the game date; using the system one. " +
                            "Check the log if the plan starts on the wrong week.");
            return DateTime.Today;
        }

        /// <summary>A game that is processing/saving does not accept core events.</summary>
        /// <summary>True while the game is processing/saving or a match is being played.</summary>
        public static bool Busy()
        {
            return Bind.Bool(Bind.Get("game.GameProcessing")) == true
                || Bind.Bool(Bind.Get("game.GameSaving")) == true
                || Bind.Bool(Bind.Get("game.IsDuringMatch")) == true;
        }

        // ── scan ─────────────────────────────────────────────────────────────────

        private void StepScan()
        {
            if (_scanDate > _scanEnd)
            {
                CompleteScan();
                return;
            }

            if (_weeks.Count(w => w.Editable) >= Math.Max(1, _config.MaxWeeks))
            {
                CompleteScan();
                return;
            }

            if (Busy()) return;

            if (!_weekReady && !_model.BeginWeek(_scanDate)) { WaitFor("lector", _model.Failure); return; }
            _weekReady = true;

            var week = _model.ReadWeek(_scanDate);

            if (week == null)
            {
                // A week that does not materialise does not invalidate the rest: skip it and move on.
                if (++_scanFails < 240) return;

                _log.LogWarning($"[AutoTraining] {_scanDate:yyyy-MM-dd}: {_model.Failure} (week skipped)");
                _model.EndWeek();
                _weekReady = false;
                _scanFails = 0;
                _scanDate = _scanDate.AddDays(7);
                return;
            }

            _scanFails = 0;
            _wait = 0;

            if (!week.HasAccessor)
            {
                _model.EndWeek();
                _weekReady = false;
                _log.LogInfo($"[AutoTraining] end of horizon: {_scanDate:yyyy-MM-dd} with no training week");
                CompleteScan();
                return;
            }

            _model.EndWeek();
            _weekReady = false;

            _weeks.Add(week);
            if (week.IsFree) _free.Add(week);

            if (_config.Verbose)
                _log.LogInfo("[AutoTraining] " + week + " · " + string.Join(" | ", week.DayTypes));

            _scanDate = _scanDate.AddDays(7);
        }

        private void CompleteScan()
        {
            _log.LogInfo($"[AutoTraining] weeks observed {_weeks.Count} · free {_free.Count}" +
                         (_free.Count > 0
                             ? $" (from {_free[0].Monday:yyyy-MM-dd} to {_free[_free.Count - 1].Monday:yyyy-MM-dd})"
                             : ""));

            foreach (var week in _weeks.Where(w => !w.Editable).Take(5))
                _log.LogInfo("[AutoTraining] locked: " + week);

            var withSchedule = _weeks.Count(w => w.Editable && !w.IsFree);
            if (withSchedule > 0)
                _log.LogInfo($"[AutoTraining] {withSchedule} editable weeks already have a schedule");

            _phase = Phase.Library;
        }

        // ── library ───────────────────────────────────────────────────────────

        private void StepLibrary()
        {
            var monday = _weeks.Count > 0 ? _weeks[0].Monday : _scanDate;
            var library = _model.ReadLibrary(monday);
            if (library == null)
            {
                WaitFor("library", _model.Failure);
                return;
            }

            _library = library;
            _log.LogInfo($"[AutoTraining] schedules available: {_library.Count}");
            foreach (var item in _library)
                _log.LogInfo($"[AutoTraining]   · \"{item.Name}\" id={item.Id} available={item.Available}");

            if (_config.Import && PrepareImports())
            {
                _phase = Phase.Import;
                return;
            }

            if (!BuildRotation()) return;   // BuildRotation already closes or moves to the next team

            _phase = Phase.Apply;
        }

        /// <summary>Builds the rotation and the plan. Returns false if there is nothing left to do.</summary>
        private bool BuildRotation()
        {
            var wanted = _target?.Schedules ?? _config.Schedules;
            if (wanted == null || wanted.Length == 0)
            {
                _rotation.AddRange(_library.Where(s => s.Available && s.EventData != null));
                _log.LogInfo("[AutoTraining] rotation = all available schedules");
            }
            else
            {
                foreach (var name in wanted)
                {
                    var match = _library.FirstOrDefault(s =>
                        string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

                    if (match == null)
                    {
                        _log.LogWarning($"[AutoTraining] cannot find schedule \"{name}\"");
                        continue;
                    }

                    if (!match.Available || match.EventData == null)
                    {
                        _log.LogWarning($"[AutoTraining] \"{name}\" is not available to apply");
                        continue;
                    }

                    _rotation.Add(match);
                }
            }

            if (_rotation.Count == 0)
            {
                _log.LogWarning($"[AutoTraining] {_target?.Role}: no usable schedules " +
                                "(check Teams/*Schedules in the .cfg and the list above)");
                NextTarget();
                return false;
            }

            _log.LogInfo("[AutoTraining] rotation: " + string.Join(" → ", _rotation.Select(s => "\"" + s.Name + "\"")));

            var perSchedule = Math.Max(1, _config.WeeksPerSchedule);
            var candidates = _weeks.Where(w => w.Editable && (_config.OnlyEmpty ? w.IsFree : true)).ToList();

            if (candidates.Count > 0)
            {
                if (_config.ResetAnchorOnce)
                {
                    _anchor = SaveAnchor(candidates[0].Monday);
                    _config.ResetAnchorOnce = false;
                    _log.LogInfo($"[AutoTraining] cycle anchor reset: {_anchor:yyyy-MM-dd}");
                }
                else
                {
                    var first = candidates[0].Monday;
                    _anchor = LoadAnchor(first);

                    // The anchor file is shared by every save: an anchor from another career (or a later
                    // season) makes every slot negative and the plan silently comes out empty.
                    if (_anchor > first || _anchor < first.AddDays(-7 * 120))
                    {
                        _log.LogInfo($"[AutoTraining] anchor {_anchor:yyyy-MM-dd} does not belong to this " +
                                     $"season ({first:yyyy-MM-dd}): reset");
                        _anchor = SaveAnchor(first);
                    }

                    _log.LogInfo($"[AutoTraining] cycle anchor: {_anchor:yyyy-MM-dd}");
                }
            }

            foreach (var week in candidates.Take(Math.Max(1, _config.MaxWeeks)))
            {
                var slot = (int)((week.Monday - _anchor).TotalDays / 7);
                if (slot < 0) continue;

                var schedule = _rotation[(slot / perSchedule) % _rotation.Count];

                // Idempotent: if the week already has exactly that schedule, it is not re-sent.
                if (string.Equals(week.ScheduleName, schedule.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _already++;
                    continue;
                }

                _plan.Add(Tuple.Create(week, schedule));
            }

            _log.LogInfo($"[AutoTraining] plan: {_plan.Count} weeks to change · {_already} already correct · " +
                         $"{candidates.Count} editable · {_rotation.Count} schedules in rotation" +
                         (_config.WeeksPerSchedule > 1 ? $" · {_config.WeeksPerSchedule} weeks each" : ""));
            DumpPlan();

            if (!_config.DryRun) return true;

            foreach (var entry in _plan.Take(40))
                _log.LogInfo($"[AutoTraining]   {entry.Item1.Monday:yyyy-MM-dd} ← \"{entry.Item2.Name}\"");
            if (_plan.Count > 40)
                _log.LogInfo($"[AutoTraining]   … and {_plan.Count - 40} more");

            NextTarget();
            return false;
        }

        private DateTime LoadAnchor(DateTime fallback)
        {
            var path = System.IO.Path.Combine(AnchorFolder, "anchor.txt");
            try
            {
                if (System.IO.File.Exists(path))
                {
                    var text = System.IO.File.ReadAllText(path).Trim();
                    if (DateTime.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                                               System.Globalization.DateTimeStyles.None, out var stored)) return stored.Date;
                }

                System.IO.Directory.CreateDirectory(AnchorFolder);
                System.IO.File.WriteAllText(path, fallback.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                _log.LogInfo("[AutoTraining] anchor created: " + path);
            }
            catch (Exception e) { _log.LogWarning("[AutoTraining] anchor: " + e.Message); }

            return fallback;
        }

        private DateTime SaveAnchor(DateTime monday)
        {
            var path = System.IO.Path.Combine(AnchorFolder, "anchor.txt");
            try
            {
                System.IO.Directory.CreateDirectory(AnchorFolder);
                System.IO.File.WriteAllText(path, monday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception e) { _log.LogWarning("[AutoTraining] anchor: " + e.Message); }
            return monday;
        }

        private static string AnchorFolder
        {
            get { return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fm27settraining"); }
        }

        // ── import .fmf ────────────────────────────────────────────────────────

        /// <summary>Builds the list of .fmf files that are not in the library yet.</summary>
        private bool PrepareImports()
        {
            _imports.Clear();
            _importIndex = 0;

            var folder = string.IsNullOrWhiteSpace(_config.ImportFolder)
                ? _importer.FindSchedulesFolder()
                : _config.ImportFolder;

            if (string.IsNullOrEmpty(folder))
            {
                _log.LogWarning("[Import] cannot find the game schedules folder; " +
                                "set SetTraining/ImportFolder in the .cfg");
                return false;
            }

            _log.LogInfo("[Import] game folder: " + folder);

            var known = ScheduleImport.Names(_library);
            foreach (var file in _importer.FindFiles(folder))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(file);
                if (known.Contains(name)) continue;
                _imports.Add(file);
            }

            if (_imports.Count == 0)
            {
                _log.LogInfo("[Import] no new .fmf files in the folder");
                return false;
            }

            _log.LogInfo($"[Import] {_imports.Count} schedule(s) to import");
            return true;
        }

        private void StepImport()
        {
            if (_importIndex < _imports.Count)
            {
                if (DateTime.UtcNow < _nextAt) return;

                var file = _imports[_importIndex];
                if (_importer.Send(file))
                    _log.LogInfo("[Import] cargando " + System.IO.Path.GetFileName(file));
                else
                {
                    _failed++;
                    _log.LogWarning("[Import] could not load " + System.IO.Path.GetFileName(file));
                }

                _importIndex++;
                _nextAt = DateTime.UtcNow.AddMilliseconds(_config.IntervalMs);
                return;
            }

            if (DateTime.UtcNow < _nextAt) return;

            var monday = _weeks.Count > 0 ? _weeks[0].Monday : _scanDate;
            var library = _model.ReadLibrary(monday);
            if (library != null)
            {
                ScheduleImport.LogDelta(_log, _library, library);
                _library = library;
            }

            if (!BuildRotation()) return;

            _phase = Phase.Apply;
        }

        /// <summary>Leaves the plan in %TEMP%m27settraining\plan.txt to review it outside the log.</summary>
        private void DumpPlan()
        {
            try
            {
                var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fm27settraining");
                System.IO.Directory.CreateDirectory(folder);
                var suffix = _target == null ? "" : "-" + _target.Role.ToString().ToLowerInvariant();
                var path = System.IO.Path.Combine(folder, "plan" + suffix + ".txt");

                var sb = new StringBuilder();
                sb.AppendLine("FM27 AutoTraining · plan");
                sb.AppendLine("team: " + (_target?.Label ?? "") + " · " + (_model.Ownership ?? ""));
                sb.AppendLine("manager: " + _model.ManagerId);
                sb.AppendLine("game date: " + _gameDate.ToString("yyyy-MM-dd"));
                sb.AppendLine("weeks observed: " + _weeks.Count + " · free: " + _free.Count);
                sb.AppendLine();

                sb.AppendLine("schedules available:");
                foreach (var item in _library)
                    sb.AppendLine($"  \"{item.Name}\"  id={item.Id}  available={item.Available}");
                sb.AppendLine();

                sb.AppendLine("rotation: " + string.Join(" -> ", _rotation.Select(x => "\"" + x.Name + "\"")));
                sb.AppendLine();
                sb.AppendLine("week          current                   plan");
                var planned = new Dictionary<DateTime, string>();
                foreach (var entry in _plan) planned[entry.Item1.Monday] = entry.Item2.Name;

                foreach (var week in _weeks.Where(x => x.Editable))
                {
                    var target = planned.TryGetValue(week.Monday, out var name) ? "-> \"" + name + "\"" : "";
                    sb.AppendLine($"{week.Monday:yyyy-MM-dd}    \"{week.ScheduleName}\"".PadRight(34) + target);
                }

                System.IO.File.WriteAllText(path, sb.ToString());
                _log.LogInfo("[AutoTraining] plan written to " + path);
            }
            catch (Exception e) { _log.LogWarning("[AutoTraining] could not write the plan: " + e.Message); }
        }

        // ── apply ──────────────────────────────────────────────────────────────

        private void StepApply()
        {
            if (_planIndex >= _plan.Count)
            {
                if (_skipped.Count > 0 && !_retryPass)
                {
                    _retryPass = true;
                    _log.LogInfo($"[AutoTraining] second pass: {_skipped.Count} weeks pending");
                    _plan.Clear();
                    _plan.AddRange(_skipped);
                    _skipped.Clear();
                    _planIndex = 0;
                    _nextAt = DateTime.UtcNow.AddMilliseconds(Math.Max(400, _config.IntervalMs));
                    return;
                }

                _log.LogInfo($"[AutoTraining] {_applied} sent and {_sent.Count} to verify" +
                             (_skipped.Count > 0 ? $" · {_skipped.Count} not sent" : ""));
                _plan.Clear();
                _plan.AddRange(_sent);
                _sent.Clear();
                _planIndex = 0;
                _nextAt = DateTime.UtcNow.AddMilliseconds(Math.Max(300, _config.IntervalMs));
                _phase = Phase.Verify;
                return;
            }

            if (DateTime.UtcNow < _nextAt) return;
            if (Busy()) { _nextAt = DateTime.UtcNow.AddMilliseconds(250); return; }

            var entry = _plan[_planIndex];

            if (!_model.BeginWeek(entry.Item1.Monday))
            {
                if (!Retry("mount the week", _model.Failure)) return;
                Skip("could not mount the week: " + _model.Failure);
                return;
            }

            // The control record is not always materialised on the first frame: it is retried.
            var control = _model.ReadControl();
            var controlType = _model.LastControlType;
            _model.EndWeek();

            if (control == null)
            {
                if (!Retry("training control", "native type: " + controlType)) return;
                Skip($"training control not available ({controlType})");
                return;
            }

            if (Send(entry.Item1.Monday, entry.Item2, control))
            {
                _controlRetries = 0;
                _applied++;
                _sent.Add(entry);
                _planIndex++;
                _log.LogInfo($"[AutoTraining] {entry.Item1.Monday:yyyy-MM-dd} ← \"{entry.Item2.Name}\" (id {entry.Item2.Id})");
            }
            else
            {
                _controlRetries = 0;
                Skip("send failed");
            }

            _nextAt = DateTime.UtcNow.AddMilliseconds(_config.IntervalMs);
        }

        /// <summary>Retries the same week up to a limit. True = keep waiting.</summary>
        private bool Retry(string what, string why)
        {
            if (++_controlRetries < 40)
            {
                if (_controlRetries == 1)
                    _log.LogInfo($"[AutoTraining] {_plan[_planIndex].Item1.Monday:yyyy-MM-dd}: waiting for {what} ({why})");

                _nextAt = DateTime.UtcNow.AddMilliseconds(250);
                return true;
            }

            return false;
        }

        private void Skip(string reason)
        {
            _controlRetries = 0;
            _log.LogWarning($"[AutoTraining] {_plan[_planIndex].Item1.Monday:yyyy-MM-dd}: " + reason);

            if (!_retryPass) _skipped.Add(_plan[_planIndex]);
            else _failed++;

            _planIndex++;
            _nextAt = DateTime.UtcNow.AddMilliseconds(Math.Max(120, _config.IntervalMs / 4));
        }

        /// <summary>Sends <c>EventFmxConfirmTrainingSchedule</c> with the week, the schedule and the control.</summary>
        private bool Send(DateTime monday, TrainingModel.ScheduleChoice schedule, TypedValue control)
        {
            if (schedule.EventData == null)
            {
                _log.LogWarning("[AutoTraining] the calendar has no native EventData");
                return false;
            }

            var calendar = _model.Calendar;
            if (calendar == null || Bind.TypeName(calendar) != "FM.UI.CalendarReference")
            {
                _log.LogWarning("[AutoTraining] CalendarReference not available");
                return false;
            }

            var humanControlled = Bind.Bool(Bind.Entry(Bind.AsRecord(control)!, Keys.HumanControlled));
            if (humanControlled != true)
            {
                _log.LogWarning($"[AutoTraining] {monday:yyyy-MM-dd}: training is not under human control");
                return false;
            }

            var events = default(EventSubsystem);
            if (!GameSubsystems.TryGet(out events) || events == null)
            {
                _log.LogWarning("[AutoTraining] EventSubsystem not available");
                return false;
            }

            try
            {
                var payload = new DynamicReference();
                Bind.Put(payload, Keys.Date, TrainingModel.DateValue(monday));
                Bind.Put(payload, Keys.EventData, Bind.Clone(schedule.EventData)!);
                Bind.Put(payload, Keys.Control, Bind.Clone(control)!);

                var target = Bind.AsObject(calendar)?.Cast<SI.Interop.InteropReference>();
                if (target == null)
                {
                    _log.LogWarning("[AutoTraining] the calendar is not an InteropReference");
                    return false;
                }

                events.SendEvent(new FM.GamePlugin.EventToPlugin
                {
                    Target = target,
                    ID = (FM.GamePlugin.InteropEventIDs)ConfirmTrainingSchedule,
                    DataToSend = TypedValue.Create<Record>(payload),
                });
                return true;
            }
            catch (Exception e)
            {
                _log.LogWarning("[AutoTraining] send failed: " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        // ── verify ────────────────────────────────────────────────────────────

        private void StepVerify()
        {
            if (_planIndex >= _plan.Count)
            {
                _log.LogInfo($"[AutoTraining] verification: {_verified}/{_plan.Count} weeks with the expected schedule" +
                             (_failed > 0 ? $" · {_failed} failures" : ""));
                NextTarget();
                return;
            }

            var entry = _plan[_planIndex];

            // Stage 0: mount the week node and give a few frames so it materialises.
            if (_verifyStage == 0)
            {
                if (DateTime.UtcNow < _nextAt) return;

                if (!_model.BeginWeek(entry.Item1.Monday))
                {
                    if (++_verifyTries < 30)
                    {
                        _nextAt = DateTime.UtcNow.AddMilliseconds(150);
                        return;
                    }

                    _model.EndWeek();
                    _failed++;
                    _log.LogWarning($"[AutoTraining] {entry.Item1.Monday:yyyy-MM-dd}: could not mount the week ({_model.Failure})");
                    _verifyTries = 0;
                    _planIndex++;
                    _nextAt = DateTime.UtcNow.AddMilliseconds(100);
                    return;
                }

                _verifyTries = 0;
                _verifyWait = 8;
                _verifyStage = 1;
                return;
            }

            // Stage 1: read (retrying) and compare.
            if (_verifyWait-- > 0) return;

            var week = _model.ReadWeek(entry.Item1.Monday);
            if (week == null && ++_verifyTries < 40) return;

            _model.EndWeek();
            _verifyStage = 0;
            _verifyTries = 0;

            if (week == null)
            {
                _failed++;
                _log.LogWarning($"[AutoTraining] {entry.Item1.Monday:yyyy-MM-dd}: read failed ({_model.Failure})");
            }
            else if (week.ScheduleId == entry.Item2.Id || week.ScheduleName == entry.Item2.Name)
            {
                _verified++;
            }
            else
            {
                _failed++;
                _log.LogWarning($"[AutoTraining] {entry.Item1.Monday:yyyy-MM-dd}: expected \"{entry.Item2.Name}\" but found " +
                                $"\"{week.ScheduleName}\" (id {week.ScheduleId})");
            }

            _planIndex++;
            _nextAt = DateTime.UtcNow.AddMilliseconds(Math.Max(80, _config.IntervalMs / 4));
        }

        // ── wrap-up ───────────────────────────────────────────────────────────────

        /// <summary>Moves to the next team or closes.</summary>
        private void NextTarget()
        {
            _model.Dispose();
            _weekReady = false;

            if (_targetIndex + 1 < _targets.Count)
            {
                _targetIndex++;
                PrepareTarget();
                return;
            }

            Finish("completed");
        }

        private void Finish(string reason)
        {
            _model.Dispose();
            _weekReady = false;
            _phase = Phase.Finished;
            LastOutcome = reason;

            if (_plan.Count > 0 && !_config.DryRun)
                _log.LogInfo($"[AutoTraining] summary: {_applied} sent · {_verified} verified · {_failed} failures");

            _log.LogInfo("[AutoTraining] done: " + reason);
        }

        /// <summary>
        /// Patient wait: the command stays armed until a save is loaded. It never aborts,
        /// it just stops insisting in the log.
        /// </summary>
        private void WaitFor(string what, string why)
        {
            _wait++;

            // A wait that never resolves used to keep the runner busy forever, which also blocked the
            // season refill (it only fires when the runner is idle). Cap it instead.
            if (_wait == 1) _waitSince = DateTime.UtcNow;
            if (_wait > 1 && DateTime.UtcNow - _waitSince > WaitCap)
            {
                _log.LogWarning($"[AutoTraining] giving up waiting for {what} ({why}); " +
                                "run again when the game is ready (F9)");
                Finish("wait timeout");
                return;
            }

            if (_wait % 1800 != 0) return;

            if (++_attempts <= 6)
                _log.LogInfo($"[AutoTraining] waiting for {what}: {why}");
            else if (_attempts == 7)
                _log.LogInfo($"[AutoTraining] still waiting for {what} silently; " +
                             "press F9 or write 'run' in cmd.txt once you are in a career");
        }

        /// <summary>`diag` command: what the game exposes for one week of the target team.</summary>
        public void Diagnose()
        {
            if (!Bind.Ensure(out var why))
            {
                _log.LogWarning("[Diag] bindings not available: " + why);
                return;
            }

            if (_diagStage != 0)
            {
                _log.LogInfo("[Diag] already running");
                return;
            }

            _diagTries = 0;
            _diagMounted = false;
            _diagStage = 1;
            _diagAt = DateTime.UtcNow;
            _log.LogInfo("[Diag] starting");
        }

        /// <summary>One diag step: 1 = mount team/calendar (retried), 2 = read the mounted week.</summary>
        private void DiagStep()
        {
            if (DateTime.UtcNow < _diagAt) return;

            if (_diagStage == 1)
            {
                var monday = LiveMonday();

                if (_model.Calendar == null)
                {
                    // Self-contained: resolve the manager's own team and mount a calendar, so `diag` works
                    // without running a scan first.
                    if (!_model.CaptureIdentity())
                    {
                        DiagRetry("no manager: " + _model.Failure);
                        return;
                    }

                    var team = Bind.Get("game.GameCurrentManagerClubTeam");
                    if (Bind.TypeName(team) != "FM.UI.TeamReference")
                    {
                        DiagRetry("the manager club team is not available (" + Bind.TypeName(team) + ")");
                        return;
                    }

                    _model.SetTarget(team!, Bind.Text(Bind.Get("game.GameCurrentManagerClubTeam.Name")));
                    if (!_model.CaptureCalendar(monday))
                    {
                        // The calendar is not materialised right after a career load or a screen change.
                        DiagRetry("calendar: " + _model.Failure);
                        return;
                    }
                }

                if (_weeks.Count > 0) monday = _weeks[0].Monday;

                // Historic weeks (end of season) have no control record: walk to the first editable one.
                // CanEdit only materialises a frame after mounting, so mount, wait, then check (_diagMounted).
                if (_diagMounted)
                {
                    var editable = _model.CanEdit();
                    if (editable != true && _diagTries < 14)
                    {
                        _diagTries++;
                        _log.LogInfo($"[Diag] week {monday:yyyy-MM-dd} canEdit={editable?.ToString() ?? "?"} → trying next");
                        _model.EndWeek();
                        _weeks.Clear();
                        _weeks.Add(new TrainingModel.Week { Monday = monday.AddDays(7) });
                        _diagMounted = false;
                        _diagAt = DateTime.UtcNow.AddMilliseconds(250);
                        return;
                    }

                    _log.LogInfo($"[Diag] week {monday:yyyy-MM-dd} canEdit={editable?.ToString() ?? "?"} · reading");
                    _diagMounted = false;

                    // Bind the full native field set (SaveMyTime's model context): it may be what makes
                    // the game materialise the training-control record.
                    if (_model.BeginProbe(monday))
                        _log.LogInfo("[Diag] probe context bound, reading in 2 s");
                    else
                        _log.LogInfo("[Diag] probe context failed: " + _model.Failure);

                    _diagStage = 2;
                    _diagAt = DateTime.UtcNow.AddSeconds(2);   // let the week values materialise
                    return;
                }

                _log.LogInfo($"[Diag] team {_model.TeamLabel} · {_model.Ownership}");
                if (!_model.BeginWeek(monday))
                {
                    DiagRetry("could not mount the week: " + _model.Failure);
                    return;
                }

                _diagMounted = true;
                _diagAt = DateTime.UtcNow.AddMilliseconds(600);
                return;
            }

            _diagStage = 0;
            try
            {
                foreach (var line in _model.ProbeReport()) _log.LogInfo("[Diag] " + line);
                foreach (var line in _model.DiagnoseWeek()) _log.LogInfo("[Diag] " + line);
            }
            catch (Exception e) { _log.LogWarning("[Diag] " + e.GetType().Name + ": " + e.Message); }
            finally { _model.EndProbe(); _model.EndWeek(); }
        }

        private void DiagRetry(string why)
        {
            if (++_diagTries > 30)
            {
                _diagStage = 0;
                _log.LogWarning("[Diag] gave up: " + why);
                return;
            }

            if (_diagTries % 10 == 1) _log.LogInfo($"[Diag] retry {_diagTries}: " + why);
            _diagAt = DateTime.UtcNow.AddMilliseconds(500);
        }

        /// <summary>Monday of the live game date (falls back to the last known one).</summary>
        private DateTime LiveMonday()
        {
            var date = GameDateOrNull() ?? _gameDate;
            var monday = date.Date;
            while (monday.DayOfWeek != DayOfWeek.Monday) monday = monday.AddDays(-1);
            return monday;
        }

        /// <summary>`teams` command: dump of team relations.</summary>
        public void DumpTeams()
        {
            if (!Bind.Ensure(out var why))
            {
                _log.LogWarning("[AutoTraining] bindings not available: " + why);
                return;
            }

            _log.LogInfo("[AutoTraining] dump: use the 'teams' command for the list");
        }

        public string LastOutcome { get; private set; } = "-";

        public string Describe()
        {
            return _phase + (_phase == Phase.Scan ? $" {_scanDate:yyyy-MM-dd} ({_weeks.Count} weeks)" : "");
        }
    }

    /// <summary>Run settings (they come from the plugin's .cfg).</summary>
    public sealed class RunnerConfig
    {
        public string[] Schedules { get; set; } = Array.Empty<string>();
        public string[] MainSchedules { get; set; } = Array.Empty<string>();
        public string[] ReserveSchedules { get; set; } = Array.Empty<string>();
        public string[] YouthSchedules { get; set; } = Array.Empty<string>();
        public int MaxWeeks { get; set; } = 60;
        public int SkipWeeks { get; set; } = 1;
        public int IntervalMs { get; set; } = 600;
        public bool OnlyEmpty { get; set; }
        public TeamRole? OnlyRole { get; set; }
        public int SeasonWeeks { get; set; } = 52;
        public bool ResetAnchorOnce { get; set; }
        public bool DryRun { get; set; } = true;
        public bool Verbose { get; set; }
        public int WeeksPerSchedule { get; set; } = 1;
        public bool Import { get; set; }
        public string ImportFolder { get; set; } = "";
    }
}
