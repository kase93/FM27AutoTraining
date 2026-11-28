using System;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes;
using SI.Bindable;
using SI.Core;
using TypedDict = Il2CppSystem.Collections.Generic.Dictionary<uint, SI.Core.TypedValue>;
using TypedList = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;
using Key = SI.Bindable.Bindings.Key;
using Span = Il2CppSystem.ReadOnlySpan<char>;

namespace Fm27AutoTraining.Fm
{
    /// <summary>
    /// Minimal access to the <c>SI.Bindable.Bindings</c> tree: creating own nodes, writing
    /// context values (person / team / date) and reading game values.
    /// Only the real state is read: to change it, core events are used.
    /// </summary>
    internal static class Bind
    {
        private static SI.Bindable.Bindings? _bindings;

        public static SI.Bindable.Bindings? All => _bindings;

        public static bool Ensure(out string why)
        {
            why = "";
            if (_bindings != null) return true;

            try
            {
                if (!GameSubsystems.TryGet(out BindingSubsystem subsystem) || subsystem == null)
                {
                    why = "BindingSubsystem not available yet";
                    return false;
                }

                _bindings = subsystem;
                return true;
            }
            catch (Exception e)
            {
                why = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        public static bool Available { get { return Ensure(out _); } }

        /// <summary>
        /// Drops every bound path and forgets the subsystem. The tree belongs to one career: a reload
        /// (main menu -> another save, or a new career) replaces its nodes, so cached keys go stale.
        /// </summary>
        public static void Invalidate()
        {
            var bindings = _bindings;
            if (bindings != null)
            {
                try
                {
                    var paths = new System.Collections.Generic.List<string>(Bound.Keys);
                    foreach (var path in paths) UnbindPath(path);
                }
                catch { }
            }

            Bound.Clear();
            BoundCallbacks.Clear();
            _bindings = null;
        }

        private static readonly System.Collections.Generic.Dictionary<string, Bindings.Key> Bound =
            new System.Collections.Generic.Dictionary<string, Bindings.Key>(StringComparer.Ordinal);
        private static readonly System.Collections.Generic.Dictionary<string, Bindings.ValueChangedCallback> BoundCallbacks =
            new System.Collections.Generic.Dictionary<string, Bindings.ValueChangedCallback>(StringComparer.Ordinal);

        public static Span ToSpan(string path) { return Il2CppSystem.MemoryExtensions.AsSpan(path); }

        // ── nodes ────────────────────────────────────────────────────────────────

        public static Key Create(string path)
        {
            if (_bindings == null) throw new InvalidOperationException("Bindings not available");
            var span = ToSpan(path);
            return _bindings.Create(ref span, (Bindings.NodeFlags)0);
        }

        public static bool Set(string path, TypedValue value)
        {
            try
            {
                if (_bindings == null) return false;
                var key = Create(path);
                _bindings.Set(ref key, value, (Bindings.SetFlags)0);
                return true;
            }
            catch { return false; }
        }

        public static void Set(Key key, TypedValue value)
        {
            if (_bindings == null) return;
            _bindings.Set(ref key, value, (Bindings.SetFlags)0);
        }

        public static void Remove(Key key)
        {
            try { _bindings?.Remove(ref key); } catch { }
        }

        /// <summary>Binds a path once and returns its key (repeats are free).</summary>
        public static Key BindPath(string path)
        {
            if (Bound.TryGetValue(path, out var existing)) return existing;

            var bindings = _bindings ?? throw new InvalidOperationException("Bindings not available");
            var span = ToSpan(path);
            Bindings.ValueChangedCallback callback = (Action<Bindings.Key, TypedValue>)OnAnyChange;
            Il2CppSystem.Object owner = bindings;
            var key = bindings.Bind(ref span, owner, callback);

            Bound[path] = key;
            BoundCallbacks[path] = callback;
            return key;
        }

        public static void UnbindPath(string path)
        {
            var bindings = _bindings;
            if (bindings == null) return;
            if (!Bound.TryGetValue(path, out var key)) return;

            try
            {
                if (BoundCallbacks.TryGetValue(path, out var callback)) bindings.Unbind(ref key, callback);
            }
            catch { }

            Bound.Remove(path);
            BoundCallbacks.Remove(path);
        }

        private static void OnAnyChange(Bindings.Key key, TypedValue value) { }

        /// <summary>Reads a path from the tree (binds it if it was not bound yet). Null if missing or failing.</summary>
        public static TypedValue? Get(string path)
        {
            try
            {
                if (_bindings == null) return null;
                var key = BindPath(path);
                return _bindings.Get(ref key);
            }
            catch { return null; }
        }

        public static TypedValue? Get(Key key)
        {
            try
            {
                if (_bindings == null) return null;
                return _bindings.Get(ref key);
            }
            catch { return null; }
        }

        // ── typed read ───────────────────────────────────────────────────────

        public static string TypeName(TypedValue? value)
        {
            if (value == null) return "<none>";
            try { return value.IsNull ? "<null>" : value.DataType?.FullName ?? "?"; }
            catch { return "?"; }
        }

        public static string Text(TypedValue? value)
        {
            if (value == null) return "";
            try { return value.IsNull ? "" : value.AsString() ?? ""; }
            catch { return ""; }
        }

        public static bool? Bool(TypedValue? value)
        {
            if (value == null) return null;
            try
            {
                if (value.IsNull) return null;
                if (value.DataType?.FullName != "System.Boolean") return null;
                return value.Get<bool>();
            }
            catch { return null; }
        }

        public static TypedValue? Copy(TypedValue? value)
        {
            if (value == null) return null;
            try { return TypedValue.CreateCopyFrom(value); } catch { return null; }
        }

        public static Record? AsRecord(TypedValue? value)
        {
            if (value == null) return null;
            try
            {
                if (value.IsNull) return null;
                var obj = value.Get();
                return obj == null ? null : ((Il2CppObjectBase)obj).Cast<Record>();
            }
            catch { return null; }
        }

        public static TypedList? AsList(TypedValue? value)
        {
            if (value == null) return null;
            try
            {
                if (value.IsNull) return null;
                var obj = value.Get();
                return obj == null ? null : ((Il2CppObjectBase)obj).Cast<TypedList>();
            }
            catch { return null; }
        }

        public static Il2CppObjectBase? AsObject(TypedValue? value)
        {
            if (value == null) return null;
            try
            {
                if (value.IsNull) return null;
                var obj = value.Get();
                return obj == null ? null : (Il2CppObjectBase)obj;
            }
            catch { return null; }
        }

        public static TypedValue Tag(object? native)
        {
            switch (native)
            {
                case null: return TypedValue.Null;
                case TypedValue typed: return typed;
                case Record record: return TypedValue.Create<Record>(record);
                case TypedList list: return TypedValue.Create<TypedList>(list);
                case string text: return TypedValue.Create(text);
                case bool flag: return TypedValue.Create(flag);
                default: throw new ArgumentException("cannot wrap " + native.GetType().Name);
            }
        }

        public static TypedValue? Entry(Record record, uint key)
        {
            try
            {
                var dict = (TypedDict)(object)record;
                return dict.ContainsKey(key) ? dict[key] : null;
            }
            catch { return null; }
        }

        public static Record? EntryRecord(Record record, uint key)
        {
            return AsRecord(Entry(record, key));
        }

        public static string EntryText(Record record, uint key)
        {
            return Text(Entry(record, key));
        }

        public static bool EntryHas(Record record, uint key)
        {
            try { return ((TypedDict)(object)record).ContainsKey(key); } catch { return false; }
        }

        public static void Put(Record record, uint key, TypedValue value)
        {
            var dict = (TypedDict)(object)record;
            dict[key] = value;
        }

        // ── cloning ──────────────────────────────────────────────────────────────

        /// <summary>Deep copy of Record/List: the payload is modified before sending it.</summary>
        public static TypedValue? Clone(TypedValue? value, int depth = 0, int budget = 4096)
        {
            if (value == null || budget <= 0) return value;
            if (depth > 8) return Copy(value);

            try
            {
                if (value.IsNull) return Copy(value);

                var record = AsRecord(value);
                if (record != null)
                {
                    var isDynamic = AsObject(value).TryCast<DynamicReference>() != null;
                    Record copy = isDynamic ? new DynamicReference() : new Record();
                    var source = (TypedDict)(object)record;
                    var target = (TypedDict)(object)copy;
                    var it = source.GetEnumerator();
                    while (it.MoveNext())
                    {
                        var pair = it.Current;
                        Put(copy, pair.Key, Clone(pair.Value, depth + 1, budget - 1) ?? TypedValue.Null);
                    }
                    return TypedValue.Create<Record>(copy);
                }

                var list = AsList(value);
                if (list != null)
                {
                    var copy = new TypedList();
                    var it = list.GetEnumerator();
                    while (it.MoveNext())
                        copy.Add(Clone(it.Current, depth + 1, budget - 1) ?? TypedValue.Null);
                    return TypedValue.Create<TypedList>(copy);
                }
            }
            catch { }

            return Copy(value);
        }

        // ── node walking ───────────────────────────────────────────────────

        /// <summary>Walks the children of an own node (the names are the properties).</summary>
        public static void Walk(Key key, int maxDepth, Action<string, TypedValue?> visit, ref int budget)
        {
            var bindings = _bindings;
            if (bindings == null) return;

            IReadOnlyNode? node = null;
            try { node = bindings.GetNode(ref key); } catch { }
            if (node == null) return;

            WalkNode(node, 0, "", maxDepth, visit, ref budget);
        }

        private static void WalkNode(IReadOnlyNode node, int depth, string path, int maxDepth,
                                     Action<string, TypedValue?> visit, ref int budget)
        {
            var cursor = SafeChild(node);
            var guard = 0;

            while (cursor != null && guard++ < 500 && budget > 0)
            {
                budget--;

                var name = SafeName(cursor);
                var full = path.Length == 0 ? name : path + "/" + name;

                TypedValue? value = null;
                try { value = cursor.Value; } catch { }

                visit(full, value);

                if (depth + 1 < maxDepth) WalkNode(cursor, depth + 1, full, maxDepth, visit, ref budget);

                cursor = SafeSibling(cursor);
            }
        }

        private static IReadOnlyNode? SafeChild(IReadOnlyNode node) { try { return node.FirstChild; } catch { return null; } }
        private static IReadOnlyNode? SafeSibling(IReadOnlyNode node) { try { return node.NextSibling; } catch { return null; } }
        private static string SafeName(IReadOnlyNode node) { try { return node.Name ?? ""; } catch { return "?"; } }

        // ── dump for the log ─────────────────────────────────────────────────────

        public static string Describe(TypedValue? value, int depth = 0, int budget = 300)
        {
            return Describe(value, depth, ref budget);
        }

        private static string Describe(TypedValue? value, int depth, ref int budget)
        {
            if (value == null) return "<none>";
            if (budget <= 0 || depth > 5) return "…";

            try
            {
                if (value.IsNull) return "null";

                var record = AsRecord(value);
                if (record != null)
                {
                    var sb = new StringBuilder("{");
                    var dict = (TypedDict)(object)record;
                    var it = dict.GetEnumerator();
                    var first = true;
                    while (it.MoveNext() && budget-- > 0)
                    {
                        var pair = it.Current;
                        if (!first) sb.Append(", ");
                        first = false;
                        sb.Append(KeyName(pair.Key)).Append('=').Append(Describe(pair.Value, depth + 1, ref budget));
                    }
                    return sb.Append('}').ToString();
                }

                var list = AsList(value);
                if (list != null)
                {
                    var sb = new StringBuilder("[");
                    for (var i = 0; i < list.Count && budget-- > 0; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(Describe(list[i], depth + 1, ref budget));
                    }
                    return sb.Append(']').ToString();
                }

                var text = Text(value);
                var type = TypeName(value);
                return type == "System.String" ? "\"" + text + "\"" : type + ":" + text;
            }
            catch (Exception e) { return "<err " + e.GetType().Name + ">"; }
        }

        /// <summary>The tree's property names are 32-bit hashes: they are shown in hex.</summary>
        public static string KeyName(uint key) { return "0x" + key.ToString("x8"); }
    }
}
