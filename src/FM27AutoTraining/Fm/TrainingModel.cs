using System;
using System.Collections.Generic;
using Fm27AutoTraining.Fm;
using Il2CppInterop.Runtime.InteropTypes;
using SI.Bindable;
using SI.Core;
using UnityEngine;
using DateTime = System.DateTime;
using Key = SI.Bindable.Bindings.Key;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// Read-only access to the game's training model.
    ///
    /// Paths used (all observed in the FM27 bindings tree):
    ///   game.GameCurrentManager                        → FM.UI.PersonReference (manager)
    ///   game.GameCurrentManagerClubTeam.Club.MainTeam  → FM.UI.TeamReference
    ///   &lt;ctx&gt;.Human + &lt;ctx&gt;.team + &lt;ctx&gt;.Date        → &lt;ctx&gt;.Human.TrainingCalendar
    ///   &lt;cal&gt;.TrainingScheduleWeek.WeekStartDate | CanEditTrainingSchedule
    ///                                     | TrainingScheduleID | TrainingScheduleName
    ///   &lt;cal&gt;.TrainingScheduleWeek.Monday … Sunday
    ///   &lt;cal&gt;.TrainingScheduleCategoryDropdown      → categories (7 = Custom)
    ///   &lt;cal&gt;.TrainingSchedules                     → schedules of the category
    ///   &lt;cal&gt;.GeneralTrainingHumanControlled        → training control
    /// </summary>
    internal sealed class TrainingModel
    {
        public const string CtxNode = "fm27st.tag";

        private readonly string _root;
        private int _probeSeq;

        public TrainingModel(string root = CtxNode)
        {
            _root = root;
        }

        private static readonly string[] Days =
            { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };

        private readonly List<Key> _keys = new List<Key>();
        private readonly List<Bindings.ValueChangedCallback> _callbacks = new List<Bindings.ValueChangedCallback>();

        public string ManagerId { get; private set; } = "";
        public TypedValue? Manager { get; private set; }
        public TypedValue? Team { get; private set; }
        public TypedValue? Calendar { get; private set; }
        public string Failure { get; private set; } = "";
        public string LastControlType { get; private set; } = "";

        /// <summary>Sets the target team (main, B or youth) before resolving its schedule.</summary>
        public void SetTarget(TypedValue team, string label)
        {
            var identity = TeamProbe.IdentityText(team);
            if (identity.Length > 0 && identity == TeamIdentity) return;   // same team: do not restart

            TeamIdentity = identity;
            Team = Bind.Copy(team);
            TeamLabel = label;
            _calNode = null;      // new context only when the team changes
            Calendar = null;
        }

        public string TeamIdentity { get; private set; } = "";

        public string TeamLabel { get; private set; } = "";

        public bool HasCalendar
        {
            get { return Bind.TypeName(Calendar) == "FM.UI.CalendarReference"; }
        }

        // ── identity capture ─────────────────────────────────────────────────

        /// <summary>Reads manager, team and training schedule. Requires live bindings.</summary>
        public bool CaptureIdentity()
        {
            Failure = "";
            try
            {
                var managerId = Bind.Text(Bind.Get("game.GameCurrentManager.UniqueId"));
                var manager = Bind.Get("game.GameCurrentManager");

                if (string.IsNullOrEmpty(managerId) || manager == null || Bind.TypeName(manager) != "FM.UI.PersonReference")
                {
                    Failure = "manager not available (" + Bind.TypeName(manager) + ")";
                    return false;
                }

                ManagerId = managerId;
                Manager = Bind.Copy(manager);
                return true;
            }
            catch (Exception e)
            {
                Failure = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        private string? _calNode;
        private int _calSeq;

        /// <summary>
        /// Resolves the team's training CalendarReference for a date.
        /// The context node is NEW per team: reusing the same path makes the
        /// binding return the previous team's schedule.
        /// </summary>
        public bool CaptureCalendar(DateTime monday)
        {
            Failure = "";
            try
            {
                if (_calNode == null)
                {
                    _calNode = _root + ".cal" + (++_calSeq);
                    if (!Bind.Set(_calNode + ".Human", Manager!) ||
                        !Bind.Set(_calNode + ".team", Team!) ||
                        !Bind.Set(_calNode + ".Date", DateValue(monday)))
                    {
                        Failure = "training context could not be set";
                        return false;
                    }

                    // Paths are bound once for this team. The full native field set is bound on purpose:
                    // the game only materialises `GeneralTrainingHumanControlled` (training control) once its
                    // whole model context is bound — proven with `diag` (2026-11-28).
                    Bind.BindPath(_calNode + ".Human.TrainingCalendar");
                    Bind.BindPath(_calNode + ".Human.TrainingCalendar.IsTrainingCalendar");
                    Bind.BindPath(_calNode + ".Human.TrainingCalendar.GeneralTrainingHumanControlled");
                    foreach (var field in ProbeFields)
                    {
                        try { Bind.BindPath(_calNode + "." + field); } catch { }
                    }
                }

                var node = _calNode;
                var calendar = Read(node + ".Human.TrainingCalendar");
                if (Bind.TypeName(calendar) != "FM.UI.CalendarReference")
                {
                    Failure = "TrainingCalendar not available (" + Bind.TypeName(calendar) + ")";
                    return false;
                }

                var isTraining = Bind.Bool(Read(node + ".Human.TrainingCalendar.IsTrainingCalendar"));
                if (isTraining != true)
                {
                    Failure = "calendar is not a training one (IsTrainingCalendar=" + (isTraining?.ToString() ?? "?") + ")";
                    return false;
                }

                Calendar = Bind.Copy(calendar);
                return true;
            }
            catch (Exception e)
            {
                Failure = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        /// <summary>
        /// Checks that the resolved schedule belongs to the target team (not the main one).
        /// They share at least one native identity value (club/team id).
        /// </summary>
        public bool VerifyOwnership()
        {
            var teamIds = TeamProbe.IdentityValues(Team);
            var calendarIds = TeamProbe.IdentityValues(Calendar);

            var shared = false;
            foreach (var id in teamIds)
            {
                if (calendarIds.Contains(id)) { shared = true; break; }
            }

            Ownership = $"team[{TeamProbe.IdentityText(Team)}] calendar[{TeamProbe.IdentityText(Calendar)}]";
            if (shared) return true;

            Ownership += " NO overlap";
            return false;
        }

        public string Ownership { get; private set; } = "";

        /// <summary>Short dump to understand why the schedule does not resolve.</summary>
        public List<string> Diagnose()
        {
            var lines = new List<string>();

            void Add(string label, string path)
            {
                try { lines.Add(label + " = " + Bind.Describe(Bind.Get(path))); }
                catch (Exception e) { lines.Add(label + " = <err " + e.GetType().Name + ">"); }
            }

            Add("game.GameCurrentManager", "game.GameCurrentManager");
            Add("game.GameCurrentManagerClubTeam", "game.GameCurrentManagerClubTeam");
            Add("game.GameCurrentManagerClubTeam.Club.MainTeam", "game.GameCurrentManagerClubTeam.Club.MainTeam");
            Add("game.CurrentGameDate", "game.CurrentGameDate");
            Add("team.Name", CtxNode + ".team.Name");
            Add("team.TeamType", CtxNode + ".team.TeamType");
            if (_calNode != null)
            {
                Add("Human.TrainingCalendar", _calNode + ".Human.TrainingCalendar");
                Add("Human.TrainingCalendar.IsTrainingCalendar", _calNode + ".Human.TrainingCalendar.IsTrainingCalendar");
            }
            return lines;
        }

        // ── week ───────────────────────────────────────────────────────────────

        /// <summary>
        /// Dumps what the game exposes for the week mounted with <see cref="BeginWeek"/>: the calendar
        /// record keys and every field the apply path needs. Used by the `diag` command.
        /// </summary>
        public List<string> DiagnoseWeek()
        {
            var lines = new List<string>();
            if (_weekNode.Length == 0)
            {
                lines.Add("no week mounted");
                return lines;
            }

            var cal = _weekNode + ".calendar";
            lines.Add("week = " + _lastMonday.ToString("yyyy-MM-dd"));
            lines.Add("calendar = " + Bind.Describe(Read(cal)));
            lines.Add("IsTrainingCalendar = " + Bind.Describe(Read(cal + ".IsTrainingCalendar")));
            lines.Add("MonthIndexForDate = " + Bind.Describe(Read(cal + ".MonthIndexForDate")));
            lines.Add("TrainingScheduleName = " + Bind.Describe(Read(cal + ".TrainingScheduleName")));
            lines.Add("Week.CanEdit = " + Bind.Describe(Read(cal + ".TrainingScheduleWeek.CanEditTrainingSchedule")));
            lines.Add("Week.Start = " + Bind.Describe(Read(cal + ".TrainingScheduleWeek.WeekStartDate")));
            lines.Add("Week.Id = " + Bind.Describe(Read(cal + ".TrainingScheduleWeek.TrainingScheduleID")));
            lines.Add("HumanControlled = " + Bind.Describe(Read(cal + ".GeneralTrainingHumanControlled")));

            // Candidate paths for the control record: if the game moved it in this build, one of these hits.
            foreach (var suffix in ControlPaths)
            {
                try { lines.Add(suffix + " = " + Bind.Describe(Read(cal + suffix))); }
                catch (Exception e) { lines.Add(suffix + " = <err " + e.GetType().Name + ">"); }
            }

            // The week record itself may publish the control.
            var weekRecord = Bind.AsRecord(Read(cal + ".TrainingScheduleWeek"));
            lines.Add("week record = " + (weekRecord == null ? "<none>" : DumpKeys(weekRecord)));
            if (_calNode != null)
            {
                var human = _calNode + ".Human.TrainingCalendar";
                lines.Add("human.TrainingCalendar = " + Bind.Describe(Read(human)));
                lines.Add("human.HumanControlled = " + Bind.Describe(Read(human + ".GeneralTrainingHumanControlled")));
            }

            // Keys the game actually publishes on the calendar record: this tells us whether the
            // control record exists at all in this save / game build.
            var record = Bind.AsRecord(Read(cal));
            if (record != null)
            {
                lines.Add("calendar keys = " + DumpKeys(record));
            }
            else
            {
                lines.Add("calendar record = <none>");
            }

            return lines;
        }

        private static readonly string[] ControlPaths =
        {
            ".HumanControlled",
            ".IsHumanControlled",
            ".TrainingScheduleWeek.GeneralTrainingHumanControlled",
            ".TrainingScheduleWeek.HumanControlled",
            ".TrainingSchedule.GeneralTrainingHumanControlled",
        };

        private static string DumpKeys(Record record)
        {
            try
            {
                var dict = (Il2CppSystem.Collections.Generic.Dictionary<uint, TypedValue>)(object)record;
                var text = dict.Count + " keys";
                foreach (var pair in dict)
                    text += " · 0x" + pair.Key.ToString("x8") + "=" + Bind.Describe(pair.Value);
                return text;
            }
            catch (Exception e) { return "<err " + e.GetType().Name + ">"; }
        }

        /// <summary>Can the mounted week be edited (false for closed/historic weeks).</summary>
        public bool? CanEdit()
        {
            if (_weekNode.Length == 0) return null;
            try { return Bind.Bool(Read(_weekNode + ".calendar.TrainingScheduleWeek.CanEditTrainingSchedule")); }
            catch { return null; }
        }

        public sealed class Week
        {
            public DateTime Monday;
            public bool Editable;
            public string ScheduleId = "";
            public string ScheduleName = "";
            public bool HasAccessor;
            public string[] DayTypes = new string[7];

            public bool IsFree
            {
                get { return Editable && string.IsNullOrEmpty(ScheduleId) && string.IsNullOrEmpty(ScheduleName); }
            }

            public override string ToString()
            {
                return Monday.ToString("yyyy-MM-dd") +
                       (Editable ? " editable" : " locked") +
                       " id=" + (ScheduleId.Length == 0 ? "-" : ScheduleId) +
                       " name=" + (ScheduleName.Length == 0 ? "-" : ScheduleName);
            }
        }

        private readonly List<string> _weekPaths = new List<string>();
        private string _weekNode = "";
        private DateTime _lastMonday;
        private int _weekSeq;

        /// <summary>
        /// Mounts a fresh read node for a week. It is rebuilt per week (as the game
        /// itself does): changing only the <c>Date</c> value does not always refresh the native caches.
        /// </summary>
        public bool BeginWeek(DateTime monday)
        {
            try
            {
                EndWeek();
                _lastMonday = monday;

                _weekNode = _root + ".w" + (++_weekSeq);
                Bind.Set(_weekNode + ".calendar", Calendar!);
                Bind.Set(_weekNode + ".Date", DateValue(monday));

                _weekPaths.Clear();
                _weekPaths.Add(_weekNode + ".calendar.TrainingScheduleWeek");
                _weekPaths.Add(_weekNode + ".calendar.TrainingScheduleWeek.WeekStartDate");
                _weekPaths.Add(_weekNode + ".calendar.TrainingScheduleWeek.CanEditTrainingSchedule");
                _weekPaths.Add(_weekNode + ".calendar.TrainingScheduleWeek.TrainingScheduleID");
                _weekPaths.Add(_weekNode + ".calendar.TrainingScheduleWeek.TrainingScheduleName");
                foreach (var day in Days)
                    _weekPaths.Add(_weekNode + ".calendar.TrainingScheduleWeek." + day);

                foreach (var path in _weekPaths) Bind.BindPath(path);
                return true;
            }
            catch (Exception e)
            {
                Failure = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        public void EndWeek()
        {
            if (_weekPaths.Count == 0) return;

            foreach (var path in _weekPaths) Bind.UnbindPath(path);
            _weekPaths.Clear();

            try { Bind.Remove(Bind.Create(_weekNode)); } catch { }
            _weekNode = "";
        }

        /// <summary>Reads the mounted week. <c>HasAccessor=false</c> = end of the horizon.</summary>
        public Week? ReadWeek(DateTime monday)
        {
            Failure = "";
            if (_weekPaths.Count == 0)
            {
                Failure = "no week mounted";
                return null;
            }

            var accessor = Read(_weekPaths[0]);
            if (accessor == null)
            {
                Failure = "week accessor not materialized";
                return null;
            }

            if (accessor.IsNull)
                return new Week { Monday = monday, HasAccessor = false };

            var start = Read(_weekPaths[1]);
            if (!TryDate(start, out var startDate))
            {
                Failure = "WeekStartDate is not a GameDate (" + Bind.TypeName(start) + ")";
                return null;
            }

            if (startDate != monday.Date)
            {
                Failure = "returned week is " + startDate.ToString("yyyy-MM-dd") +
                          ", asked for " + monday.ToString("yyyy-MM-dd");
                return null;
            }

            var editable = Bind.Bool(Read(_weekPaths[2]));
            if (editable == null)
            {
                Failure = "CanEditTrainingSchedule not available";
                return null;
            }

            var week = new Week
            {
                Monday = monday.Date,
                Editable = editable.Value,
                ScheduleId = Numeric(Read(_weekPaths[3])),
                ScheduleName = Visible(Read(_weekPaths[4])),
                HasAccessor = true,
            };

            for (var i = 0; i < Days.Length; i++)
                week.DayTypes[i] = Bind.Describe(Read(_weekPaths[5 + i]));

            return week;
        }

        // ── schedule library ────────────────────────────────────────────

        public sealed class ScheduleChoice
        {
            public string Name = "";
            public string Id = "";
            public bool Available;
            public TypedValue? Descriptor;
            public TypedValue? EventData;
        }

        /// <summary>
        /// Lists the schedules of the "Custom" category (the one used by the .fmf import).
        /// </summary>
        public List<ScheduleChoice>? ReadLibrary(DateTime monday)
        {
            Failure = "";
            var result = new List<ScheduleChoice>();

            try
            {
                var node = _root + ".lib";
                Bind.Set(node + ".calendar", Calendar!);
                Bind.Set(node + ".Date", DateValue(monday));

                var dropdownKey = BindPath(node + ".calendar.TrainingScheduleCategoryDropdown");
                var categories = Bind.AsList(Bind.Get(dropdownKey));
                var category = FindCustomCategory(categories);
                if (category == null)
                {
                    Failure = "no Custom category in TrainingScheduleCategoryDropdown";
                    return null;
                }

                Bind.Set(node + ".TrainingScheduleCategory", TypedValue.Create<Record>(Bind.AsRecord(category)!));

                var schedulesKey = BindPath(node + ".calendar.TrainingSchedules");
                var schedules = Bind.AsList(Bind.Get(schedulesKey));
                if (schedules == null)
                {
                    Failure = "TrainingSchedules not materialized";
                    return null;
                }

                foreach (var item in schedules)
                {
                    var record = Bind.AsRecord(item);
                    if (record == null) continue;

                    var eventData = Bind.EntryRecord(record, Keys.EventData);
                    result.Add(new ScheduleChoice
                    {
                        Name = Visible(Bind.Entry(record, Keys.Name)),
                        Available = Bind.Bool(Bind.Entry(record, Keys.Available)) == true,
                        Id = eventData == null ? "" : Numeric(Bind.Entry(eventData, Keys.ScheduleId)),
                        Descriptor = Bind.Copy(item),
                        EventData = eventData == null ? null : Bind.Clone(TypedValue.Create<Record>(eventData)),
                    });
                }

                return result;
            }
            catch (Exception e)
            {
                Failure = e.GetType().Name + ": " + e.Message;
                return null;
            }
        }

        /// <summary>The game's schedules come duplicated per language: the first one per id is kept.</summary>
        private static TypedValue? FindCustomCategory(Il2CppSystem.Collections.Generic.List<TypedValue>? list)
        {
            if (list == null) return null;

            var budget = 512;
            TypedValue? found = null;
            WalkCategories(TypedValue.Create<Il2CppSystem.Collections.Generic.List<TypedValue>>(list), ref found, ref budget, 0);
            return found;
        }

        private static void WalkCategories(TypedValue? raw, ref TypedValue? found, ref int budget, int depth)
        {
            if (raw == null || raw.IsNull || --budget < 0 || depth > 8) return;

            var list = Bind.AsList(raw);
            if (list != null)
            {
                for (var i = 0; i < list.Count && budget > 0; i++)
                    WalkCategories(list[i], ref found, ref budget, depth + 1);
                return;
            }

            var record = Bind.AsRecord(raw);
            if (record == null) return;

            var row = Bind.EntryHas(record, Keys.RowData) ? Bind.EntryRecord(record, Keys.RowData) ?? record : record;
            if (Bind.EntryHas(row, Keys.Display) && Bind.EntryHas(row, Keys.Value) &&
                Bind.TypeName(Bind.Entry(row, Keys.Value)) == "SI.Core.DynamicNumber" &&
                Bind.Text(Bind.Entry(row, Keys.Value)) == "7")
            {
                if (found == null) found = Bind.Clone(TypedValue.Create<Record>(row));
            }

            if (Bind.EntryHas(record, Keys.Children))
                WalkCategories(Bind.Entry(record, Keys.Children), ref found, ref budget, depth + 1);
        }

        // ── training control ─────────────────────────────────────────────────────

        /// <summary>
        /// Control record (who the training belongs to) of the week mounted with
        /// <see cref="BeginWeek"/>. It is read from the same node so the date is the real one.
        /// </summary>
        public TypedValue? ReadControl()
        {
            if (_weekPaths.Count == 0) return null;

            try
            {
                // Control is served through the human context on the calendar node (same as SaveMyTime).
                if (_calNode != null)
                {
                    var humanPath = _calNode + ".Human.TrainingCalendar.GeneralTrainingHumanControlled";
                    Bind.BindPath(humanPath);
                    var humanValue = Bind.Get(humanPath);
                    LastControlType = Bind.TypeName(humanValue);
                    var humanRecord = Bind.AsRecord(humanValue);
                    if (humanRecord != null) return Bind.Clone(TypedValue.Create<Record>(humanRecord));
                }

                var path = _weekNode + ".calendar.GeneralTrainingHumanControlled";
                Bind.BindPath(path);
                var value = Bind.Get(path);
                LastControlType = Bind.TypeName(value);

                var record = Bind.AsRecord(value);
                if (record != null) return Bind.Clone(TypedValue.Create<Record>(record));

                // Fallback: "human" shape (the one used by the game model's context).
                if (Manager != null && Team != null && _weekNode.Length > 0)
                {
                    var node = _root + ".ctl";
                    if (!Bind.Set(node + ".Human", Manager) ||
                        !Bind.Set(node + ".team", Team) ||
                        !Bind.Set(node + ".Date", DateValue(_lastMonday)))
                        return null;

                    var humanPath = node + ".Human.TrainingCalendar.GeneralTrainingHumanControlled";
                    var humanKey = BindPath(humanPath);
                    try
                    {
                        var humanValue = Bind.Get(humanKey);
                        LastControlType += " / human=" + Bind.TypeName(humanValue);

                        var humanRecord = Bind.AsRecord(humanValue);
                        if (humanRecord != null) return Bind.Clone(TypedValue.Create<Record>(humanRecord));
                    }
                    finally { Unbind(humanKey); }
                }

                return null;
            }
            catch (Exception e)
            {
                LastControlType = "err " + e.GetType().Name;
                return null;
            }
        }

        // ── probe context ─────────────────────────────────────────────────────

        // The exact field set SaveMyTime binds on its model context. Binding them all may force the
        // game to materialise the training-control record, which is otherwise absent.
        private static readonly string[] ProbeFields =
        {
            "Human.UniqueId",
            "team.UniqueId",
            "Human.TrainingCalendar",
            "Human.CustomTrainingSchedule",
            "Human.TrainingCalendar.IsTrainingCalendar",
            "Human.TrainingCalendar.GeneralTrainingHumanControlled",
            "Human.TrainingCalendar.TrainingScheduleWeek",
            "Human.CustomTrainingSchedule.TrainingScheduleDropdownName",
            "Human.CustomTrainingSchedule.CanSave",
            "Human.CustomTrainingSchedule.TrainingScheduleDropdown",
            "Human.TrainingCalendar.TrainingScheduleWeek.WeekStartDate",
            "Human.TrainingCalendar.TrainingScheduleWeek.CanEditTrainingSchedule",
            "Human.TrainingCalendar.TrainingScheduleWeek.TrainingScheduleID",
            "Human.TrainingCalendar.TrainingScheduleWeek.ScheduleIndex",
            "Human.TrainingCalendar.TrainingScheduleWeek.TrainingScheduleName",
        };

        private string _probeNode = "";

        /// <summary>Creates a probe context with the full native field set (see <see cref="ProbeFields"/>).</summary>
        public bool BeginProbe(DateTime monday)
        {
            try
            {
                EndProbe();
                if (Manager == null || Team == null) { Failure = "no manager/team"; return false; }

                _probeNode = _root + ".probe" + (++_probeSeq);
                if (!Bind.Set(_probeNode + ".Human", Manager) ||
                    !Bind.Set(_probeNode + ".team", Team) ||
                    !Bind.Set(_probeNode + ".Date", DateValue(monday)))
                {
                    Failure = "probe context could not be set";
                    return false;
                }

                foreach (var field in ProbeFields) Bind.BindPath(_probeNode + "." + field);
                return true;
            }
            catch (Exception e)
            {
                Failure = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        public List<string> ProbeReport()
        {
            var lines = new List<string>();
            if (_probeNode.Length == 0) { lines.Add("no probe context"); return lines; }

            foreach (var field in ProbeFields)
            {
                try { lines.Add("probe " + field + " = " + Bind.Describe(Read(_probeNode + "." + field))); }
                catch (Exception e) { lines.Add("probe " + field + " = <err " + e.GetType().Name + ">"); }
            }

            return lines;
        }

        public void EndProbe()
        {
            if (_probeNode.Length == 0) return;
            foreach (var field in ProbeFields) Bind.UnbindPath(_probeNode + "." + field);
            try { Bind.Remove(Bind.Create(_probeNode)); } catch { }
            _probeNode = "";
        }

        // ── helpers ───────────────────────────────────────────────────────────

        private Key BindPath(string path)
        {
            var bindings = Bind.All ?? throw new InvalidOperationException("Bindings not available");
            var span = Bind.ToSpan(path);
            Bindings.ValueChangedCallback callback = (Action<Bindings.Key, TypedValue>)OnAnyChange;
            Il2CppSystem.Object owner = bindings;
            var key = bindings.Bind(ref span, owner, callback);
            _keys.Add(key);
            _callbacks.Add(callback);
            return key;
        }

        private static void OnAnyChange(Key key, TypedValue value) { }

        private TypedValue? Read(Key key) { return Bind.Get(key); }

        private TypedValue? Read(string path) { return Bind.Get(path); }

        public void Dispose()
        {
            EndWeek();
            UnbindAll();

            // Nothing of the previous team survives: a new run must capture its own calendar.
            _calNode = null;
            Calendar = null;
            TeamIdentity = "";
            _weekPaths.Clear();
        }

        private void Unbind(Key key)
        {
            var bindings = Bind.All;
            if (bindings == null) return;

            var index = _keys.IndexOf(key);
            if (index < 0) return;

            try
            {
                var copy = key;
                bindings.Unbind(ref copy, _callbacks[index]);
            }
            catch { }

            _keys.RemoveAt(index);
            _callbacks.RemoveAt(index);
        }

        private void UnbindAll()
        {
            var bindings = Bind.All;
            if (bindings == null) return;

            for (var i = 0; i < _keys.Count; i++)
            {
                try
                {
                    var key = _keys[i];
                    bindings.Unbind(ref key, _callbacks[i]);
                }
                catch { }
            }

            _keys.Clear();
            _callbacks.Clear();
        }

        public static TypedValue DateValue(DateTime date)
        {
            return TypedValue.Create(new FM.GamePlugin.GameDate(
                new Il2CppSystem.DateTime(date.Year, date.Month, date.Day)));
        }

        public static bool TryDate(TypedValue? value, out DateTime date)
        {
            date = default;
            if (value == null || value.IsNull) return false;
            try
            {
                if (Bind.TypeName(value) != "FM.GamePlugin.GameDate") return false;
                var converted = FM.GamePlugin.GameDate.ToDateTime(value.Get<FM.GamePlugin.GameDate>());
                if (converted.Year < 2000 || converted.Year > 2100) return false;
                date = new DateTime(converted.Year, converted.Month, converted.Day);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Visible name (strips the text engine's translation markers).</summary>
        public static string Visible(TypedValue? value)
        {
            return TeamProbe.Visible(Bind.Text(value));
        }

        public static string Numeric(TypedValue? value)
        {
            var text = Bind.Text(value).Trim();
            if (text.Length == 0 || text == "0") return "";
            return text;
        }

        /// <summary>First editable Monday from the game date.</summary>
        public static DateTime FirstMonday(DateTime gameDate, int skipWeeks)
        {
            var monday = gameDate.Date.AddDays(-(((int)gameDate.DayOfWeek + 6) % 7));
            return monday.AddDays(7 * Math.Max(0, skipWeeks));
        }

        public static DateTime MondayOf(DateTime date)
        {
            return date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        }
    }

    /// <summary>Property keys of the bindings tree (32-bit hashes).</summary>
    internal static class Keys
    {
        public const uint Name = 1851878757u;
        public const uint Available = 1682912877u;
        public const uint EventData = 1702257780u;
        public const uint ScheduleId = 1970170212u;
        public const uint Date = 1131498817u;
        public const uint Control = 1832409396u;
        public const uint HumanControlled = 1986096245u;
        public const uint RowData = 1383036740u;
        public const uint Display = 1903577654u;
        public const uint Value = 1886680684u;
        public const uint Children = 876950356u;

        // Import de calendarios (.fmf) — EventLoadAddOn
        public const uint Team = 1415930221u;
        public const uint Selected = 1936487524u;
        public const uint FileName = 1818715758u;
        public const uint Folder = 1718052462u;
        public const uint Title = 1851878758u;
    }
}
