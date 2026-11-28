using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using BepInEx.Logging;
using SI.Core;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// <c>teams</c> command: lists the teams the club exposes (main, reserves, youth)
    /// with their visible name, type and id.
    ///
    /// Each entry is read on the frame AFTER it is created: native bindings do not return
    /// their value in the same frame they are bound.
    /// </summary>
    internal sealed class TeamProbe
    {
        private static readonly string[] Lists = { "Teams", "TrainingTeams", "YouthTeams" };
        private static readonly string[] Fields = { "Name", "TeamType", "UniqueId", "CanViewTraining" };

        private static readonly Regex Translation = new Regex(
            "\u0001[^\u0001\u0002]*\u0002([^\u0001]*)\u0001", RegexOptions.Compiled);

        private readonly ManualLogSource _log;
        private readonly List<string> _nodes = new List<string>();
        private readonly List<string> _labels = new List<string>();
        private int _index;
        private int _retries;
        private bool _armed;
        private bool _running;

        public TeamProbe(ManualLogSource log)
        {
            _log = log;
        }

        public bool IsRunning { get { return _running; } }

        /// <summary>Visible text of a game-translated name.</summary>
        public static string Visible(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            try { return Translation.Replace(value, "$1").Trim(); }
            catch { return value.Trim(); }
        }

        /// <summary>Native identity (id:value pairs) of an InteropReference.</summary>
        public static string IdentityText(TypedValue? value)
        {
            var parts = new List<string>();
            try
            {
                var reference = Bind.AsObject(value)?.Cast<SI.Interop.InteropReference>();
                if (reference == null) return "";

                var ids = reference.m_id;
                if (ids == null) return "";

                for (var i = 0; i < ids.Count; i++) parts.Add(ids[i].ID + ":" + ids[i].Value);
            }
            catch { }

            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts);
        }

        /// <summary>Identity values (without the key) to compare references of different types.</summary>
        public static List<ulong> IdentityValues(TypedValue? value)
        {
            var result = new List<ulong>();
            try
            {
                var reference = Bind.AsObject(value)?.Cast<SI.Interop.InteropReference>();
                if (reference == null) return result;

                var ids = reference.m_id;
                if (ids == null) return result;

                for (var i = 0; i < ids.Count; i++) result.Add((uint)ids[i].Value);
            }
            catch { }

            return result;
        }

        public void Start()
        {
            _nodes.Clear();
            _labels.Clear();
            _index = 0;
            _armed = false;
            _running = true;

            try
            {
                foreach (var list in Lists)
                {
                    var items = Bind.AsList(Bind.Get("game.GameCurrentManagerClubTeam.Club." + list));
                    if (items == null)
                    {
                        _log.LogInfo($"[Teams] {list}: not available");
                        continue;
                    }

                    _log.LogInfo($"[Teams] {list}: {items.Count} entry(ies)");

                    for (var i = 0; i < items.Count && i < 8; i++)
                    {
                        if (Bind.TypeName(items[i]) != "FM.UI.TeamReference") continue;

                        var node = TrainingModel.CtxNode + ".probe." + list + i;
                        Bind.Set(node, items[i]);
                        _nodes.Add(node);
                        _labels.Add(list + "[" + i + "]");
                    }
                }
            }
            catch (Exception e)
            {
                _log.LogWarning("[Teams] " + e.GetType().Name + ": " + e.Message);
                _running = false;
            }

            if (_nodes.Count == 0)
            {
                if (_retries++ < 12)
                {
                    _running = true;     // retried from Tick
                    _armed = true;       // waits a few frames before retrying
                    return;
                }

                _log.LogWarning("[Teams] the club exposes no teams in these lists");
                _running = false;
            }
        }

        /// <summary>One step per frame.</summary>
        public void Tick()
        {
            if (!_running) return;

            if (!_armed)
            {
                _armed = true;
                return;
            }

            if (_nodes.Count == 0)
            {
                if (_retries++ < 12)
                {
                    System.Threading.Thread.Sleep(0);
                    _armed = false;
                    _running = false;
                    Start();
                    return;
                }

                _running = false;
                return;
            }

            try
            {
                var node = _nodes[_index];
                var parts = new List<string>();

                foreach (var field in Fields)
                {
                    var value = Bind.Get(node + "." + field);
                    var text = Bind.TypeName(value) == "System.String" ? Visible(Bind.Text(value)) : Bind.Text(value);
                    parts.Add(field + "=" + (text.Length == 0 ? Bind.TypeName(value) : text));
                }

                _log.LogInfo($"[Teams] {_labels[_index]} · " + string.Join(" · ", parts));
            }
            catch (Exception e)
            {
                _log.LogWarning($"[Teams] {_labels[_index]} · error {e.GetType().Name}");
            }

            _armed = false;
            _index++;

            if (_index >= _nodes.Count)
            {
                _running = false;
                _log.LogInfo("[Teams] end of list");
            }
        }
    }
}
