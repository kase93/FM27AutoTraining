using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Logging;
using SI.Bindable;
using SI.Core;
using TypedDict = Il2CppSystem.Collections.Generic.Dictionary<uint, SI.Core.TypedValue>;
using TypedList = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// Imports <c>.fmf</c> schedules without UI: it re-sends <c>EventLoadAddOn</c> (1330932841) with the
    /// record the native handler expects.
    ///
    ///   { team(0x5271c2c4 → 1415930221) = TeamReference,
    ///     Selected(1936487524) = { FileName(1818715758), Folder(1718052462), Title(1851878758) } }
    ///
    /// Target: <c>app</c> (<c>FM.UI.ApplicationReference</c>).
    /// The name it gets in the library is decided by the game from those fields;
    /// that is why the result is checked by re-reading the library (id diff).
    /// </summary>
    internal sealed class ScheduleImport
    {
        private const uint LoadAddOn = 1330932841u;

        private readonly ManualLogSource _log;
        private readonly TrainingModel _model;

        public ScheduleImport(ManualLogSource log, TrainingModel model)
        {
            _log = log;
            _model = model;
        }

        /// <summary>Schedules folder the game knows about (ApplicationReference.AddOnsList).</summary>
        public string? FindSchedulesFolder()
        {
            try
            {
                var list = Bind.AsList(Bind.Get("app.AddOnsList"));
                if (list == null) return null;

                foreach (var item in list)
                {
                    var record = Bind.AsRecord(item);
                    if (record == null) continue;

                    var folder = Bind.Text(Bind.Entry(record, Keys.Folder));
                    if (folder.Length > 0 && Directory.Exists(folder)) return folder;
                }
            }
            catch (Exception e) { _log.LogWarning("[Import] could not read AddOnsList: " + e.Message); }

            return null;
        }

        /// <summary>Lists the .fmf files in a folder (recursive, 1 level).</summary>
        public List<string> FindFiles(string folder)
        {
            var result = new List<string>();
            try
            {
                if (!Directory.Exists(folder))
                {
                    _log.LogWarning("[Import] folder does not exist: " + folder);
                    return result;
                }

                result.AddRange(Directory.GetFiles(folder, "*.fmf", SearchOption.TopDirectoryOnly));
                foreach (var sub in Directory.GetDirectories(folder))
                    result.AddRange(Directory.GetFiles(sub, "*.fmf", SearchOption.TopDirectoryOnly));
            }
            catch (Exception e) { _log.LogWarning("[Import] " + e.Message); }
            return result;
        }

        /// <summary>Sends the load event for one file. Does not wait for the result.</summary>
        public bool Send(string fullPath)
        {
            try
            {
                var app = Bind.Get("app");
                if (Bind.TypeName(app) != "FM.UI.ApplicationReference")
                {
                    _log.LogWarning("[Import] application reference not available (" + Bind.TypeName(app) + ")");
                    return false;
                }

                var team = _model.Team;
                if (team == null)
                {
                    _log.LogWarning("[Import] team not available");
                    return false;
                }

                var events = default(EventSubsystem);
                if (!GameSubsystems.TryGet(out events) || events == null)
                {
                    _log.LogWarning("[Import] EventSubsystem not available");
                    return false;
                }

                var selected = new Record();
                Bind.Put(selected, Keys.FileName, TypedValue.Create(Path.GetFileName(fullPath)));
                Bind.Put(selected, Keys.Folder, TypedValue.Create(Path.GetDirectoryName(fullPath) ?? ""));
                Bind.Put(selected, Keys.Title, TypedValue.Create(Path.GetFileNameWithoutExtension(fullPath)));

                var payload = new DynamicReference();
                Bind.Put(payload, Keys.Team, team);
                Bind.Put(payload, Keys.Selected, TypedValue.Create<Record>(selected));

                var target = Bind.AsObject(app)?.Cast<SI.Interop.InteropReference>();
                if (target == null)
                {
                    _log.LogWarning("[Import] the application is not an InteropReference");
                    return false;
                }

                events.SendEvent(new FM.GamePlugin.EventToPlugin
                {
                    Target = target,
                    ID = (FM.GamePlugin.InteropEventIDs)LoadAddOn,
                    DataToSend = TypedValue.Create<Record>(payload),
                });

                return true;
            }
            catch (Exception e)
            {
                _log.LogWarning("[Import] send failed: " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        /// <summary>Names present in the library (to avoid re-importing and to see what came in).</summary>
        public static HashSet<string> Names(List<TrainingModel.ScheduleChoice> library)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in library) set.Add(item.Name);
            return set;
        }

        /// <summary>Difference between two library reads, for the log.</summary>
        public static void LogDelta(ManualLogSource log, List<TrainingModel.ScheduleChoice> before,
                                    List<TrainingModel.ScheduleChoice> after)
        {
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in before) known.Add(item.Id + "|" + item.Name);

            foreach (var item in after)
            {
                if (known.Contains(item.Id + "|" + item.Name)) continue;
                log.LogInfo($"[Import] new schedule: \"{item.Name}\" id={item.Id}");
            }
        }
    }
}
