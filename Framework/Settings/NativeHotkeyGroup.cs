using System;
using System.Collections.Generic;
using AstralProbe.Input;
using CesiumLoader.SDK.Inputs;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using UI;
using UnityEngine;

namespace BattleCamera.Framework.Settings {
    /// <summary>
    /// Adds one native Setting_Com_BindingList for every registered feature
    /// package. Each row reads and writes the ModConfig supplied by its owner.
    /// </summary>
    internal sealed class NativeHotkeyGroup : IDisposable {
        private static readonly KeyCode[] CaptureKeys = BuildCaptureKeys();
        private readonly List<UISetting_Com_BindingList> _groups =
            new List<UISetting_Com_BindingList>();
        private IReadOnlyList<HotkeySection> _sections = Array.Empty<HotkeySection>();
        private UISettingWindow? _pane;
        private BoundHotkey? _capture;
        private int _registryRevision = -1;
        private bool _ignoreCaptureFrame;
        private bool _warned;

        private sealed class BoundHotkey {
            internal readonly HotkeySection Section;
            internal readonly HotkeyDefinition Definition;

            internal BoundHotkey(HotkeySection section, HotkeyDefinition definition) {
                Section = section;
                Definition = definition;
            }
        }

        internal bool Capturing => _capture != null;

        internal void Tick() {
            RefreshRegistry();
            if (_sections.Count == 0 || !UIManager.hasInstance) { Clear(); return; }

            SettingWindow setting = UIManager.inst.setting;
            if (setting == null || !setting.isShowing ||
                !(setting.contentPane is UISettingWindow pane)) { Clear(); return; }
            if (pane.tab == null || pane.tab.selectedIndex != 5) { CancelCapture(); return; }

            UISetting_Com_BindingView view = pane.com_Button.bindingView;
            if (view == null) { Clear(); return; }
            if (_pane != pane || !AllAttached(view)) {
                Clear();
                if (!TryCreate(pane, view)) return;
            }
            // Other MODs may have added or removed sections since the last
            // frame. Reflow every registered native group together, independent
            // of MOD load order, so no sections overlap or leave blank gaps.
            Reflow(view);
            if (Capturing) { CaptureInput(); return; }
            RefreshRows();
        }

        private void RefreshRegistry() {
            int revision = NativeHotkeyRegistry.Revision;
            if (revision == _registryRevision) return;
            _sections = NativeHotkeyRegistry.Snapshot();
            _registryRevision = revision;
            Clear();
        }

        private bool AllAttached(UISetting_Com_BindingView view) {
            if (_pane == null || _groups.Count != _sections.Count) return false;
            for (int i = 0; i < _groups.Count; i++) {
                if (_groups[i].isDisposed || _groups[i].parent != view) return false;
            }
            return true;
        }

        private bool TryCreate(UISettingWindow pane, UISetting_Com_BindingView view) {
            if (UIPackage.GetByName("Setting") == null) return false;
            try {
                for (int i = 0; i < _sections.Count; i++) {
                    HotkeySection section = _sections[i];
                    UISetting_Com_BindingList group = UISetting_Com_BindingList.CreateInstance();
                    if (group == null) throw new InvalidOperationException("原版按键分组组件不可用");
                    _groups.Add(group);
                    group.name = "Cesium.NativeHotkeys." + section.Id;
                    group.lable_title.title = section.Title;
                    GList list = group.binding_List;
                    IReadOnlyList<HotkeyDefinition> definitions = section.Rows;
                    list.itemRenderer = (index, target) => RenderRow(section, index, target);
                    list.numItems = definitions.Count;
                    list.ResizeToFit();
                    float height = Math.Max(group.height, list.y + list.height + 42f);
                    group.SetSize(view.com_other.width, height);
                    group.SetXY(view.com_other.x, 0f);
                    group.bg.SetSize(group.bg.width, Math.Max(1f, height - group.bg.y));
                    view.AddChild(group);
                }
                Reflow(view, refreshBounds: true);
                _pane = pane;
                return true;
            } catch (Exception ex) {
                Clear();
                if (!_warned) {
                    _warned = true;
                    SdkLog.Warn("BattleCamera", "原版按键分组暂时无法显示：" + ex.Message);
                }
                return false;
            }
        }

        private void RenderRow(HotkeySection section, int index, GObject target) {
            if (!(target is UISetting_Com_BindingItem row) ||
                index < 0 || index >= section.Rows.Count) return;
            HotkeyDefinition definition = section.Rows[index];
            row.txt_option.text = definition.Label;
            row.binding_Item.data = new BoundHotkey(section, definition);
            row.binding_Item.title.text = section.Config.GetString(definition.Key, definition.Default);
            row.binding_Item.onClick.Set(OnRowClicked);
        }

        private void OnRowClicked(EventContext context) {
            if (_capture != null || !(context.sender is UISetting_Com_ButtonBind button) ||
                !(button.data is BoundHotkey binding)) return;
            _capture = binding;
            _ignoreCaptureFrame = true;
            button.title.text = "请按新快捷键（Backspace 清除，Esc 取消）";
        }

        private void CaptureInput() {
            if (_ignoreCaptureFrame) { _ignoreCaptureFrame = false; return; }
            if (InputService.IsKeyDown(KeyCode.Escape)) { CancelCapture(); return; }
            if (InputService.IsKeyDown(KeyCode.Backspace)) { SaveCapture("None"); return; }
            foreach (KeyCode key in CaptureKeys) {
                if (!InputService.IsKeyDown(key)) continue;
                string value = (Held(KeyCode.LeftControl, KeyCode.RightControl) ? "Ctrl+" : "") +
                    (Held(KeyCode.LeftShift, KeyCode.RightShift) ? "Shift+" : "") +
                    (Held(KeyCode.LeftAlt, KeyCode.RightAlt) ? "Alt+" : "") +
                    HotkeyChord.DisplayKey(key);
                SaveCapture(value);
                return;
            }
        }

        private void SaveCapture(string value) {
            BoundHotkey binding = _capture!;
            _capture = null;
            binding.Section.Config.Set(binding.Definition.Key, value);
            binding.Section.Config.Save();
            // The SDK's config-watch callback is not guaranteed to run on an
            // in-process Set/Save, so apply the new camera binding immediately.
            try { binding.Section.OnChanged?.Invoke(binding.Definition.Key, value); }
            catch (Exception ex) {
                SdkLog.Warn("BattleCamera", "快捷键已保存，但即时应用失败：" + ex.Message);
            }
            RefreshRows();
        }

        private static bool IsNativeSection(GObject child) {
            if (child == null || child.isDisposed || child.name == null) return false;
            return child.name.StartsWith("Cesium.NativeHotkeys.", StringComparison.Ordinal) ||
                child.name.StartsWith("AstralProbe.Hotkeys.", StringComparison.Ordinal);
        }

        /// <summary>统一整理页面中所有独立 MOD 的分组，不依赖其他 MOD 的私有注册表。</summary>
        private static void Reflow(UISetting_Com_BindingView view, bool refreshBounds = false) {
            var sections = new List<GObject>();
            for (int i = 0; i < view.numChildren; i++) {
                GObject child = view.GetChildAt(i);
                if (IsNativeSection(child)) sections.Add(child);
            }
            sections.Sort((a, b) => StringComparer.Ordinal.Compare(a.name, b.name));
            float bottom = Math.Max(Math.Max(Bottom(view.com_camera), Bottom(view.com_game)),
                Math.Max(Bottom(view.com_video), Bottom(view.com_other)));
            bool moved = false;
            foreach (GObject section in sections) {
                float y = bottom + 16f;
                if (Math.Abs(section.x - view.com_other.x) > .1f ||
                    Math.Abs(section.y - y) > .1f) {
                    section.SetXY(view.com_other.x, y);
                    moved = true;
                }
                bottom += section.height + 16f;
            }
            if (moved || refreshBounds) view.EnsureBoundsCorrect();
        }

        private void RefreshRows() {
            for (int j = 0; j < _groups.Count && j < _sections.Count; j++) {
                HotkeySection section = _sections[j];
                GList list = _groups[j].binding_List;
                IReadOnlyList<HotkeyDefinition> definitions = section.Rows;
                for (int i = 0; i < list.numChildren && i < definitions.Count; i++) {
                    if (list.GetChildAt(i) is UISetting_Com_BindingItem row) {
                        HotkeyDefinition definition = definitions[i];
                        string configured = section.Config.GetString(definition.Key, definition.Default);
                        if (row.binding_Item.title.text != configured)
                            row.binding_Item.title.text = configured;
                    }
                }
            }
        }

        private static bool Held(KeyCode left, KeyCode right) =>
            InputService.IsKeyHeld(left) || InputService.IsKeyHeld(right);

        private static float Bottom(GObject target) => target.y + target.height;

        private static KeyCode[] BuildCaptureKeys() {
            var keys = new List<KeyCode>();
            foreach (KeyCode key in Enum.GetValues(typeof(KeyCode))) {
                if (HotkeyChord.IsSupportedPrimary(key)) keys.Add(key);
            }
            return keys.ToArray();
        }

        private void CancelCapture() {
            if (_capture == null) return;
            _capture = null;
            RefreshRows();
        }

        internal void Hide() => Clear();
        internal void OnSceneChanged() => Clear();

        private void Clear() {
            UISettingWindow? paneBeforeClear = _pane;
            _capture = null;
            _ignoreCaptureFrame = false;
            for (int i = 0; i < _groups.Count; i++) {
                UISetting_Com_BindingList group = _groups[i];
                if (group == null || group.isDisposed) continue;
                try { group.RemoveFromParent(); } catch { /* The game may have disposed the settings page. */ }
                try { group.Dispose(); } catch { /* The game may have disposed the settings page. */ }
            }
            _groups.Clear();
            _pane = null;
            if (paneBeforeClear != null) {
                try {
                    UISetting_Com_BindingView? view = paneBeforeClear.com_Button?.bindingView;
                    if (view != null && !view.isDisposed) Reflow(view, refreshBounds: true);
                } catch { /* UI may already be torn down. */ }
            }
        }

        public void Dispose() => Clear();
    }
}
