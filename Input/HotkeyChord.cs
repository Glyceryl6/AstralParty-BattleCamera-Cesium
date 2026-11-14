using System;
using CesiumLoader.SDK.Inputs;
using UnityEngine;

namespace AstralProbe.Input {
    /// <summary>Reads keys through InputService instead of direct UnityEngine.Input ECalls.</summary>
    internal readonly struct HotkeyChord {
        private readonly KeyCode _key;
        private readonly bool _ctrl, _shift, _alt;
        internal bool Valid { get; }

        private HotkeyChord(KeyCode key, bool ctrl, bool shift, bool alt) {
            _key = key;
            _ctrl = ctrl;
            _shift = shift;
            _alt = alt;
            Valid = true;
        }

        internal static HotkeyChord Parse(string? text) {
            if (string.IsNullOrWhiteSpace(text) ||
                text!.Equals("None", StringComparison.OrdinalIgnoreCase)) return default;

            bool ctrl = false, shift = false, alt = false;
            KeyCode key = KeyCode.None;
            string[] tokens = text.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in tokens) {
                string token = raw.Trim();
                if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("Control", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("LeftControl", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("RightControl", StringComparison.OrdinalIgnoreCase)) {
                    ctrl = true;
                } else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("LeftShift", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("RightShift", StringComparison.OrdinalIgnoreCase)) {
                    shift = true;
                } else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("LeftAlt", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("RightAlt", StringComparison.OrdinalIgnoreCase)) {
                    alt = true;
                } else {
                    if (key != KeyCode.None) return default;
                    string normalized = token.Length == 1 && char.IsDigit(token[0])
                        ? "Alpha" + token : token;
                    if (!Enum.TryParse(normalized, true, out key) ||
                        !IsSupportedPrimary(key)) return default;
                }
            }
            return key == KeyCode.None ? default : new HotkeyChord(key, ctrl, shift, alt);
        }

        internal bool Pressed() {
            if (!Valid || !InputService.IsKeyDown(_key)) return false;
            bool ctrl = InputService.IsKeyHeld(KeyCode.LeftControl) || InputService.IsKeyHeld(KeyCode.RightControl);
            bool shift = InputService.IsKeyHeld(KeyCode.LeftShift) || InputService.IsKeyHeld(KeyCode.RightShift);
            bool alt = InputService.IsKeyHeld(KeyCode.LeftAlt) || InputService.IsKeyHeld(KeyCode.RightAlt);
            return ctrl == _ctrl && shift == _shift && alt == _alt;
        }

        /// <summary>
        /// Keep the same usable key range as the previous MOD. F12 remains
        /// reserved for Steam; Escape is reserved for cancelling key capture.
        /// </summary>
        internal static bool IsSupportedPrimary(KeyCode key) {
            if (key == KeyCode.None || key == KeyCode.F12 ||
                key == KeyCode.Escape || key == KeyCode.Backspace ||
                key == KeyCode.Return || key == KeyCode.KeypadEnter) return false;

            string name = key.ToString();
            if (name.Length == 1 && name[0] >= 'A' && name[0] <= 'Z') return true;
            if (name.StartsWith("Alpha", StringComparison.Ordinal) && name.Length == 6 &&
                name[5] >= '0' && name[5] <= '9') return true;
            if (name.StartsWith("F", StringComparison.Ordinal) &&
                int.TryParse(name.Substring(1), out int functionNumber))
                return functionNumber >= 1 && functionNumber <= 11;

            return key == KeyCode.Space || key == KeyCode.Insert ||
                key == KeyCode.Home || key == KeyCode.End ||
                key == KeyCode.PageUp || key == KeyCode.PageDown ||
                key == KeyCode.Delete || key == KeyCode.Tab ||
                key == KeyCode.UpArrow || key == KeyCode.DownArrow ||
                key == KeyCode.LeftArrow || key == KeyCode.RightArrow;
        }

        internal static string DisplayKey(KeyCode key) {
            string name = key.ToString();
            return name.StartsWith("Alpha", StringComparison.Ordinal) && name.Length == 6
                ? name.Substring(5) : name;
        }
    }
}
