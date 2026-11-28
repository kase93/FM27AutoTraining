using System;
using System.Collections.Generic;
using BepInEx.Logging;
using SI.Core;

namespace Fm27AutoTraining.Fm
{
    public enum TeamRole
    {
        Main,
        Reserve,
        Youth,
    }

    /// <summary>A target team: which team and which schedules in rotation.</summary>
    internal sealed class TeamTarget
    {
        public TeamRole Role;
        public string[] Schedules = Array.Empty<string>();
        public TypedValue? Reference;
        public string Label = "";

        public override string ToString()
        {
            return Label.Length > 0 ? Label : Role.ToString();
        }
    }

    /// <summary>
    /// Resolves each role's team by reading the candidates across several frames.
    ///
    /// Why several frames: a freshly created binding does not return its value in the same frame.
    /// Reading it right away gives values from the previous candidate (or empty ones), and with that
    /// you cannot tell the first team apart from the reserves or the youth teams.
    ///
    /// Club relations: MainTeam, ReservesTeam, YouthTeam + Teams / TrainingTeams / YouthTeams lists.
    /// Every TeamReference brings Name, TeamType, UniqueId, Club.UniqueId, CanViewTraining.
    /// </summary>
    internal sealed class TeamResolver
    {
        private const string Club = "game.GameCurrentManagerClubTeam.Club.";

        private sealed class Candidate
        {
            public string Node = "";
            public string Source = "";
            public string Name = "";
            public string Type = "";
            public string Id = "";
        }

        private readonly TeamRole _role;
        private readonly ManualLogSource _log;
        private readonly List<Candidate> _candidates = new List<Candidate>();
        private readonly List<TypedValue> _references = new List<TypedValue>();
        private int _index;
        private int _collectTries;
        private int _readPass;
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
        private bool _armed;

        public TeamResolver(TeamRole role, ManualLogSource log)
        {
            _role = role;
            _log = log;
        }

        public bool IsReady { get; private set; }
        public bool HasFailed { get; private set; }
        public string Failure { get; private set; } = "";
        public TypedValue? Team { get; private set; }
        public string Label { get; private set; } = "";
        public string Source { get; private set; } = "";

        /// <summary>Creates nodes for all candidates (keeps growing while later frames reveal more).</summary>
        public void Begin()
        {
            _candidates.Clear();
            _references.Clear();
            _seen.Clear();
            _index = 0;
            _readPass = 0;
            _collectTries = 0;
            _armed = false;
            IsReady = false;
            HasFailed = false;
            Collect();
        }

        /// <summary>
        /// Adds every candidate that is readable in this frame. A freshly bound path is empty on its
        /// first frame (the club's Teams list returns blank names, YouthTeam returns null), so this is
        /// called again on later frames instead of trusting the first pass.
        /// </summary>
        private void Collect()
        {
            var count = _candidates.Count;

            foreach (var path in DirectPaths(_role))
                Add(Bind.Get(Club + path), path, _seen, ref count);

            foreach (var list in new[] { "Teams", "TrainingTeams", "YouthTeams" })
            {
                var items = Bind.AsList(Bind.Get(Club + list));
                if (items == null) continue;

                for (var i = 0; i < items.Count && i < 12; i++)
                    Add(items[i], list + "[" + i + "]", _seen, ref count);
            }
        }

        private void Add(TypedValue? value, string source, HashSet<string> seen, ref int count)
        {
            if (Bind.TypeName(value) != "FM.UI.TeamReference") return;

            var identity = TeamProbe.IdentityText(value);
            if (identity.Length == 0 || !seen.Add(identity)) return;

            var node = TrainingModel.CtxNode + ".tr" + (++count);
            Bind.Set(node, value);

            _candidates.Add(new Candidate { Node = node, Source = source });
            _references.Add(value);
        }

        /// <summary>One step per frame: reads the next candidate and, at the end, picks one.</summary>
        public void Tick()
        {
            if (IsReady || HasFailed) return;

            if (!_armed) { _armed = true; return; }

            // Keep collecting for a few frames: the club exposes its Teams list lazily.
            if (_candidates.Count < 3 && _collectTries < 25)
            {
                _collectTries++;
                Collect();
                _armed = false;
                return;
            }

            if (_index < _candidates.Count)
            {
                var candidate = _candidates[_index];
                candidate.Name = TeamProbe.Visible(Bind.Text(Bind.Get(candidate.Node + ".Name")));
                candidate.Type = TeamProbe.Visible(Bind.Text(Bind.Get(candidate.Node + ".TeamType")));
                candidate.Id = Bind.Text(Bind.Get(candidate.Node + ".UniqueId"));

                _log.LogInfo($"[AutoTraining]   candidate team {candidate.Source}: \"{candidate.Name}\" " +
                             $"type={candidate.Type} id={candidate.Id}");

                _index++;
                _armed = false;
                return;
            }

            // A second read pass fills the names that were still empty on the first one.
            if (_readPass < 2 && _candidates.Exists(c => c.Name.Length == 0))
            {
                _readPass++;
                _index = 0;
                _armed = false;
                return;
            }

            if (_candidates.Count == 0)
            {
                HasFailed = true;
                Failure = "the club exposes no TeamReference";
                return;
            }

            Choose();
            _armed = false;
        }

        private void Choose()
        {
            var best = -1;
            var bestScore = 0;

            for (var i = 0; i < _candidates.Count; i++)
            {
                var score = Score(_role, _candidates[i]);
                if (score <= bestScore) continue;

                best = i;
                bestScore = score;
            }

            if (best < 0)
            {
                HasFailed = true;
                Failure = "no club team matches role " + _role;
                return;
            }

            var chosen = _candidates[best];
            Team = _references[best];
            Source = chosen.Source;
            Label = $"{chosen.Name} · {chosen.Type} · id={chosen.Id}";
            IsReady = true;
        }

        private static int Score(TeamRole role, Candidate candidate)
        {
            var text = (candidate.Name + " " + candidate.Type).ToLowerInvariant();
            var isYouth = text.Contains("youth") || text.Contains("u18") || text.Contains("u19") ||
                          text.Contains("u20") || text.Contains("juvenil") || text.Contains("u21");
            var isReserve = text.Contains("reserve") || text.Contains("filial") ||
                            text.Contains(" b ") || text.EndsWith(" b") || text == "b" || text.Contains("b team");

            switch (role)
            {
                case TeamRole.Reserve:
                    return isReserve ? 10 : 0;

                case TeamRole.Youth:
                    return isYouth ? 10 : 0;

                default:
                    if (isYouth || isReserve) return 0;
                    // Only Club.MainTeam is the main squad: a locale-named side ("Primer equipo", "First Team")
                    // must never win the Main slot just because its name does not match the patterns above.
                    return candidate.Source == "MainTeam" ? 20 : 0;
            }
        }

        private static string[] DirectPaths(TeamRole role)
        {
            switch (role)
            {
                case TeamRole.Main: return new[] { "MainTeam", "MainTeamReference" };
                // In Spain the B team shows up as Club.YouthTeam ("Celta B"); ReservesTeam is usually missing.
                case TeamRole.Reserve: return new[] { "ReservesTeam", "ReserveTeam", "BTeam", "YouthTeam" };
                default: return new[] { "YouthTeam", "HighestLevelYouthTeam", "U18Team" };
            }
        }
    }
}
