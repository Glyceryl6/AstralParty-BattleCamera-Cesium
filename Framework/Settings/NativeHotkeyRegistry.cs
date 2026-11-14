using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Configuration;

namespace BattleCamera.Framework.Settings {
    /// <summary>
    /// One shortcut row owned by a feature package. The key is a key in that
    /// package's own ModConfig, not a key in the game's keyboard settings.
    /// </summary>
    public sealed class HotkeyDefinition {
        public string Key { get; }
        public string Label { get; }
        public string Default { get; }

        public HotkeyDefinition(string key, string label, string defaultValue) {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("快捷键配置项不能为空", nameof(key));
            if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException("快捷键名称不能为空", nameof(label));
            Key = key;
            Label = label;
            Default = string.IsNullOrWhiteSpace(defaultValue) ? "None" : defaultValue;
        }
    }

    internal sealed class HotkeySection {
        internal string Id { get; }
        internal string Title { get; }
        internal int Order { get; }
        internal ModConfig Config { get; }
        internal IReadOnlyList<HotkeyDefinition> Rows { get; }
        internal Action<string, string>? OnChanged { get; }

        internal HotkeySection(string id, string title, int order, ModConfig config,
            IReadOnlyList<HotkeyDefinition> rows, Action<string, string>? onChanged) {
            Id = id;
            Title = title;
            Order = order;
            Config = config;
            Rows = rows;
            OnChanged = onChanged;
        }
    }

    /// <summary>
    /// Shared registration point for the original game's keyboard settings page.
    /// Each feature package registers its own title, rows and ModConfig. A
    /// separately distributed MOD can therefore keep its shortcuts in its own
    /// config.json while reusing the host's native settings presentation.
    /// </summary>
    public static class NativeHotkeyRegistry {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, HotkeySection> Sections =
            new Dictionary<string, HotkeySection>(StringComparer.OrdinalIgnoreCase);
        private static int _revision;

        /// <summary>Changes whenever a package adds, replaces or removes a section.</summary>
        public static int Revision {
            get { lock (Gate) return _revision; }
        }

        /// <summary>
        /// Register or replace one package's shortcut group. Use a stable,
        /// package-specific id and pass that package's own ModConfig instance.
        /// </summary>
        public static bool Register(string id, string title, int order, ModConfig? config,
            IEnumerable<HotkeyDefinition>? rows, Action<string, string>? onChanged = null) {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 128 ||
                string.IsNullOrWhiteSpace(title) || config == null || rows == null) return false;
            var copiedRows = new List<HotkeyDefinition>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (HotkeyDefinition row in rows) {
                if (row == null || string.IsNullOrWhiteSpace(row.Key) ||
                    string.IsNullOrWhiteSpace(row.Label) || !keys.Add(row.Key)) return false;
                copiedRows.Add(row);
            }
            if (copiedRows.Count == 0) return false;

            var section = new HotkeySection(id, title, order, config, copiedRows.ToArray(), onChanged);
            lock (Gate) {
                Sections[id] = section;
                _revision++;
            }
            return true;
        }

        /// <summary>Remove a section by its registration id.</summary>
        public static bool Unregister(string id) {
            if (string.IsNullOrWhiteSpace(id)) return false;
            lock (Gate) {
                if (!Sections.Remove(id)) return false;
                _revision++;
                return true;
            }
        }

        /// <summary>
        /// Remove all sections that use a MOD's config. Call this from that
        /// MOD's unload callback so the registry does not retain its config.
        /// </summary>
        public static void UnregisterConfig(ModConfig config) {
            if (config == null) return;
            lock (Gate) {
                var remove = new List<string>();
                foreach (KeyValuePair<string, HotkeySection> pair in Sections) {
                    if (ReferenceEquals(pair.Value.Config, config)) remove.Add(pair.Key);
                }
                if (remove.Count == 0) return;
                foreach (string id in remove) Sections.Remove(id);
                _revision++;
            }
        }

        internal static HotkeySection[] Snapshot() {
            lock (Gate) {
                var snapshot = new List<HotkeySection>(Sections.Values);
                snapshot.Sort((left, right) => {
                    int byOrder = left.Order.CompareTo(right.Order);
                    return byOrder != 0 ? byOrder :
                        StringComparer.OrdinalIgnoreCase.Compare(left.Id, right.Id);
                });
                return snapshot.ToArray();
            }
        }
    }
}
