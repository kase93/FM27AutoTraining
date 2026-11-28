using System;
using System.Collections.Generic;
using BepInEx.Logging;
using SI.Core;
using DateTime = System.DateTime;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// Reads the club's list of schedules (the game's "custom schedules") to paint it in the panel.
    ///
    /// It uses its OWN context node ("fm27st.ui") so it does not fight the runner, and it keeps the
    /// model between attempts: a freshly created node does not return its value in the same frame.
    /// </summary>
    internal sealed class LibraryProbe
    {
        private readonly ManualLogSource _log;
        private TrainingModel? _model;
        private int _frames;
        private int _attempts;
        private string _lastReason = "";
        private bool _calendarWarmup;

        public LibraryProbe(ManualLogSource log)
        {
            _log = log;
        }

        public List<string> Names { get; } = new List<string>();
        public bool IsReady { get; private set; }

        public void Tick()
        {
            if (IsReady) return;
            if (++_frames % 4 != 0) return;          // every 4 frames: cheap and enough
            if (!Bind.Ensure(out _)) return;

            try
            {
                Step();
            }
            catch (Exception e)
            {
                Complain(e.GetType().Name + ": " + e.Message);
                Reset();
            }
        }

        private void Step()
        {
            var today = Runner.GameDateOrNull();
            if (today == null) { Complain("no game date"); return; }

            if (_model == null)
            {
                var model = new TrainingModel("fm27st.ui");
                if (!model.CaptureIdentity())
                {
                    Complain("identity: " + model.Failure);
                    model.Dispose();
                    return;
                }

                var team = Bind.Get("game.GameCurrentManagerClubTeam.Club.MainTeam");
                if (Bind.TypeName(team) != "FM.UI.TeamReference")
                {
                    Complain("team: " + Bind.TypeName(team));
                    model.Dispose();
                    return;
                }

                model.SetTarget(team!, "main");
                _model = model;
                _calendarWarmup = false;
            }

            var monday = TrainingModel.MondayOf(today.Value);

            if (_model.Calendar == null || Bind.TypeName(_model.Calendar) != "FM.UI.CalendarReference")
            {
                if (!_calendarWarmup)
                {
                    _calendarWarmup = true;          // let one frame pass between creating and reading
                    _model.CaptureCalendar(monday);
                    return;
                }

                if (!_model.CaptureCalendar(monday))
                {
                    Complain("calendar: " + _model.Failure);
                    return;
                }
            }

            var library = _model.ReadLibrary(monday);
            if (library == null) { Complain("library: " + _model.Failure); return; }
            if (library.Count == 0) { Complain("library empty"); return; }

            Names.Clear();
            foreach (var entry in library)
            {
                if (entry.Name.Length == 0) continue;
                if (Names.Contains(entry.Name)) continue;
                Names.Add(entry.Name);
            }

            IsReady = Names.Count > 0;
            if (IsReady) _log.LogInfo($"[Ui] library: {Names.Count} schedules ({string.Join(", ", Names)})");
        }

        /// <summary>One line per reason, and only once per 100 attempts: no log flooding before a save is loaded.</summary>
        private void Complain(string reason)
        {
            _attempts++;
            if (reason == _lastReason && _attempts % 100 != 0) return;
            _lastReason = reason;
            _log.LogInfo($"[Ui] library unread ({_attempts}): " + reason);
        }

        /// <summary>Forces a re-read (in case new schedules were imported).</summary>
        public void Reset()
        {
            IsReady = false;
            Names.Clear();
            _model?.Dispose();
            _model = null;
            _calendarWarmup = false;
            _frames = 0;
        }
    }
}
