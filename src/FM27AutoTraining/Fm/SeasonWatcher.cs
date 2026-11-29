using System;
using System.IO;
using BepInEx.Logging;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// Once per season, when the game date crosses the configured day (July 1 by default),
    /// it fills the next year with each team's schedule rotation.
    ///
    /// State in <c>%TEMP%\fm27settraining\rollover.txt</c>: year already applied, so it is not repeated.
    /// </summary>
    internal sealed class SeasonWatcher
    {
        private readonly ManualLogSource _log;
        private readonly Func<DateTime?> _gameDate;
        private readonly Func<bool, bool> _run;
        private readonly Func<bool> _isRunning;
        private readonly Func<string> _outcome;
        private readonly string _statePath;

        private DateTime _nextCheck = DateTime.MinValue;
        private bool _loggedWaiting;
        private DateTime _lastDate = DateTime.MinValue;
        private DateTime _stableAt = DateTime.MinValue;

        /// <summary>Year of the refill in flight: the state is written only when it ends as "completed".</summary>
        private int _pendingYear;

        /// <summary>One re-fire per session after a run that did not complete (closed, stopped, timed out).</summary>
        private int _retriesLeft = 1;
        private bool _gaveUp;

        public SeasonWatcher(ManualLogSource log, Func<DateTime?> gameDate, Func<bool, bool> run,
                             string statePath, Func<bool> isRunning, Func<string> outcome)
        {
            _log = log;
            _gameDate = gameDate;
            _run = run;
            _statePath = statePath;
            _isRunning = isRunning;
            _outcome = outcome;
        }

        public bool Enabled { get; set; }
        public int Month { get; set; } = 7;
        public int Day { get; set; } = 1;
        public int Weeks { get; set; } = 52;

        /// <summary>Days of margin after the date to consider it "just passed".</summary>
        public int WindowDays { get; set; } = 21;

        /// <summary>Checks the date at most once per second.</summary>
        public void Tick()
        {
            if (!Enabled) return;
            if (DateTime.UtcNow < _nextCheck) return;
            _nextCheck = DateTime.UtcNow.AddSeconds(1);

            // The year used to be marked as soon as the run started, so a refill cut short (game closed,
            // stopped, a team skipped) blocked the season for good. Now it is marked only on completion.
            if (_pendingYear != 0)
            {
                if (_isRunning()) return;

                var year = _pendingYear;
                _pendingYear = 0;
                // ponytail: any run that ends while the refill is pending counts, including a manual F9
                // started during the wait: it fills the same three teams, so the year is safe to mark.
                if (_outcome() == "completed")
                {
                    WriteAppliedYear(year);
                    _log.LogInfo($"[Season] season {year} refilled: state saved");
                    return;
                }

                if (_retriesLeft-- > 0)
                {
                    _log.LogWarning($"[Season] the refill of season {year} ended as \"{_outcome()}\": " +
                                    "year not marked, retrying");
                    return;
                }

                _gaveUp = true;
                _log.LogWarning($"[Season] the refill of season {year} failed again (\"{_outcome()}\"): " +
                                "year not marked; run `season` by hand once the game is ready");
                return;
            }

            if (_gaveUp) return;

            var date = _gameDate();
            if (date == null) return;

            // Writes made while the game is still resolving the rollover land on a calendar the game then
            // rebuilds, so they are lost even though the readback inside the run says otherwise
            // (seen 2026-11-28: the U19s reported 50/50 but the screen kept the pre-season schedules).
            // Fire only once the game date has been still for a few seconds and the game is idle.
            if (date.Value != _lastDate) { _lastDate = date.Value; _stableAt = DateTime.UtcNow; return; }
            if (Runner.Busy() || DateTime.UtcNow < _stableAt.AddSeconds(4)) return;

            var trigger = new DateTime(date.Value.Year, Math.Max(1, Math.Min(12, Month)),
                                       Math.Max(1, Math.Min(28, Day)));

            if (date.Value < trigger)
            {
                // The state file is not per save: loading a game before the trigger must allow the
                // refill to fire again (otherwise a previous save's "2037 applied" blocks 2037 forever).
                var already = ReadAppliedYear();
                if (already >= date.Value.Year)
                {
                    WriteAppliedYear(0);
                    _pendingYear = 0;
                    _gaveUp = false;
                    _retriesLeft = 1;
                    _loggedWaiting = false;
                    _log.LogInfo($"[Season] date {date.Value:yyyy-MM-dd} is before the trigger " +
                                 $"and season {already} was already applied: state reset, the refill will fire again");
                }

                if (!_loggedWaiting)
                {
                    _loggedWaiting = true;
                    _log.LogInfo($"[Season] the season refills on {trigger:yyyy-MM-dd} (" +
                                 $"{(trigger - date.Value).Days} game days left)");
                }
                return;
            }

            // No upper window: FM's season rollover can jump the date past the trigger in one processing
            // step (June 1 -> July), and the old 21-day window silently marked the year as applied without
            // filling anything. Now any date past the trigger with the year not yet applied fires the refill.
            var applied = ReadAppliedYear();
            if (applied >= date.Value.Year)
            {
                if (!_loggedWaiting)
                {
                    _loggedWaiting = true;
                    _log.LogInfo($"[Season] season {date.Value.Year} already applied ({applied})");
                }
                return;
            }

            _loggedWaiting = false;
            _log.LogInfo($"[Season] {trigger:yyyy-MM-dd}: refilling {Weeks} weeks of season " +
                         $"{date.Value.Year} for the three teams");

            // The year is only marked as applied once the run actually started: if the runner is busy
            // the refill would be skipped and the season never filled. It is written when the run ends.
            if (!_run(true))
            {
                _log.LogWarning("[Season] the runner is busy, the refill will be retried");
                return;
            }

            _pendingYear = date.Value.Year;
            _retriesLeft = 1;
        }

        /// <summary>Fires the season fill-up right now (`season` command).</summary>
        public void Force()
        {
            _loggedWaiting = false;
            _log.LogInfo($"[Season] forced by hand: {Weeks} weeks");
            if (!_run(true))
                _log.LogWarning("[Season] the runner is busy, nothing was fired");
        }

        /// <summary>Marks the year as applied without firing anything (to test by hand).</summary>
        public void MarkApplied(int year) { WriteAppliedYear(year); }

        private int ReadAppliedYear()
        {
            try
            {
                if (!File.Exists(_statePath)) return 0;
                return int.TryParse(File.ReadAllText(_statePath).Trim(), out var year) ? year : 0;
            }
            catch { return 0; }
        }

        private void WriteAppliedYear(int year)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
                File.WriteAllText(_statePath, year.ToString());
            }
            catch (Exception e) { _log.LogWarning("[Season] could not save the state: " + e.Message); }
        }
    }
}
