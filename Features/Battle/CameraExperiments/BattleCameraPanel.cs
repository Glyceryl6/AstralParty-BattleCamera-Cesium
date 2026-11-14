using System;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using UI;
using UnityEngine;

namespace AstralProbe.Features.Battle.CameraExperiments {
    /// <summary>
    /// Runtime-only camera controls. This is not a configuration page: only
    /// shortcut assignments are persisted through NativeHotkeyRegistry.
    /// The panel uses the game's own Setting widgets and disappears outside
    /// the battle board or when a regular window is open.
    /// </summary>
    internal sealed class BattleCameraPanel : IDisposable {
        private const float Width = 350f;
        private const float HeaderWidth = 182f;
        private const float HeaderHeight = 43f;
        private const float BodyHeight = 458f;
        private static readonly string[] Toggles = {
            "滚轮缩放 / 右键旋转", "自由移动镜头", "第一人称跟随"
        };
        private static readonly string[] Adjustments = {
            "视角灵敏度", "平移速度", "滚轮速度", "第一人称高度"
        };
        private static readonly string[] Actions = {
            "切换第一人称", "定位自己的角色", "定位下个怪物"
        };

        private readonly UISetting_Com_Toggle[] _toggles = new UISetting_Com_Toggle[3];
        private readonly GTextField[] _values = new GTextField[4];
        private GComponent? _container;
        private GComponent? _details;
        private UISetting_Item_Title? _header;
        private GTextField? _resetText;
        private GRoot? _owner;
        private bool _expanded;
        private bool _confirmReset;
        private DateTime _confirmUntil;
        private DateTime _retryAt;
        private DateTime _loadRetryAt;
        private bool _loading;
        private bool _registered;
        private bool _warned;

        internal Action<int, bool>? OnSwitch;
        internal Func<int, bool>? ReadSwitch;
        internal Action<int>? OnAction;
        internal Action? OnReset;
        internal Action<int, int>? OnAdjust;
        internal Func<int, float>? ReadValue;

        internal bool ContainsPointer {
            get {
                if (_container == null || _container.isDisposed || !_container.onStage) return false;
                GObject target = GRoot.inst.touchTarget;
                return target != null && (ReferenceEquals(target, _container) ||
                    _container.IsAncestorOf(target));
            }
        }

        internal void Tick(bool visible) {
            if (!visible) { Clear(); return; }
            if (_container == null || _container.isDisposed || _owner != GRoot.inst || !_container.onStage) {
                Clear();
                if (DateTime.UtcNow < _retryAt || !EnsureSettingPackage() || !TryBuild()) return;
            }
            if (_container == null || _owner == null) return;
            float width = _expanded ? Width : HeaderWidth;
            float height = _expanded ? BodyHeight + HeaderHeight : HeaderHeight;
            _container.SetSize(width, height);
            _container.SetXY(Math.Max(6f, _owner.width - width - 18f),
                Math.Max(8f, Math.Min(_owner.height * .10f, _owner.height - height - 8f)));
            if (_header != null) {
                _header.SetXY(width - HeaderWidth, 0f);
                _header.title = _expanded ? "战斗相机  ▴" : "战斗相机  ▾";
            }
            if (_details != null) _details.visible = _expanded;
            if (_confirmReset && DateTime.UtcNow > _confirmUntil) {
                _confirmReset = false;
                if (_resetText != null) _resetText.text = "恢复原版视角（点击两次）";
            }
            if (!_expanded) return;
            for (int i = 0; i < _toggles.Length; i++) {
                if (_toggles[i] != null && ReadSwitch != null)
                    _toggles[i].selected = ReadSwitch(i);
            }
            for (int i = 0; i < _values.Length; i++) {
                if (_values[i] != null && ReadValue != null)
                    _values[i].text = ReadValue(i).ToString("0.00");
            }
        }

        private bool EnsureSettingPackage() {
            if (UIPackage.GetByName("Setting") != null) return true;
            if (_loading || DateTime.UtcNow < _loadRetryAt) return false;
            _loading = true;
            try {
                var awaiter = UIPackage.AddPackageAsync("Setting", "").GetAwaiter();
                if (awaiter.IsCompleted) FinishLoad(() => awaiter.GetResult());
                else awaiter.OnCompleted(() => FinishLoad(() => awaiter.GetResult()));
            } catch (Exception ex) { FinishLoadError(ex); }
            return false;
        }

        private void FinishLoad(Action finish) {
            try { finish(); _loading = false; }
            catch (Exception ex) { FinishLoadError(ex); }
        }

        private void FinishLoadError(Exception ex) {
            _loading = false;
            _loadRetryAt = DateTime.UtcNow.AddSeconds(8);
            if (_warned) return;
            _warned = true;
            SdkLog.Warn("BattleCamera", "控制面板资源尚未加载：" + ex.Message);
        }

        private bool TryBuild() {
            try {
                if (!_registered) {
                    UIObjectFactory.SetPackageItemExtension(UISetting_Item_Title.URL, typeof(UISetting_Item_Title));
                    UIObjectFactory.SetPackageItemExtension(UISetting_Item_Bg.URL, typeof(UISetting_Item_Bg));
                    UIObjectFactory.SetPackageItemExtension(UISetting_Com_Toggle.URL, typeof(UISetting_Com_Toggle));
                    UIObjectFactory.SetPackageItemExtension(UISetting_Com_ButtonBind.URL, typeof(UISetting_Com_ButtonBind));
                    _registered = true;
                }
                _owner = GRoot.inst;
                var container = new GComponent { name = "BattleCamera.ControlPanel", touchable = true };
                container.SetSize(HeaderWidth, HeaderHeight);
                _owner.AddChild(container);
                _container = container;

                UISetting_Item_Title heading = UISetting_Item_Title.CreateInstance();
                heading.SetSize(HeaderWidth, HeaderHeight - 2f);
                heading.title = "战斗相机  ▾";
                heading.onClick.Set(() => { _expanded = !_expanded; _confirmReset = false; });
                container.AddChild(heading);
                _header = heading;

                var body = new GComponent { name = "BattleCamera.Controls", touchable = true };
                body.SetSize(Width, BodyHeight);
                body.SetXY(0f, HeaderHeight);
                container.AddChild(body);
                _details = body;
                UISetting_Item_Bg background = UISetting_Item_Bg.CreateInstance();
                background.SetSize(Width, BodyHeight);
                body.AddChild(background);
                body.SetChildIndex(background, 0);
                for (int i = 0; i < Toggles.Length; i++) {
                    int index = i;
                    AddLabel(body, Toggles[i], 16, 14f, 8f + i * 43f, 246f, 34f);
                    UISetting_Com_Toggle toggle = UISetting_Com_Toggle.CreateInstance();
                    toggle.SetXY(Width - toggle.width - 16f, 10f + i * 43f);
                    toggle.onClick.Set(() => {
                        bool next = !(ReadSwitch?.Invoke(index) ?? toggle.selected);
                        OnSwitch?.Invoke(index, next);
                        toggle.selected = next;
                    });
                    body.AddChild(toggle);
                    _toggles[i] = toggle;
                }
                AddLabel(body, "镜头参数（本局即时生效）", 15, 14f, 137f, 300f, 26f);
                for (int i = 0; i < Adjustments.Length; i++) {
                    int index = i;
                    float y = 166f + 37f * i;
                    AddLabel(body, Adjustments[i], 15, 14f, y, 126f, 30f);
                    AddClickControl(body, "−", 143f, y, 36f, 30f, () => OnAdjust?.Invoke(index, -1));
                    _values[i] = AddLabel(body, "", 15, 183f, y, 69f, 30f);
                    _values[i].align = AlignType.Center;
                    AddClickControl(body, "+", 257f, y, 36f, 30f, () => OnAdjust?.Invoke(index, 1));
                }
                for (int i = 0; i < Actions.Length; i++) {
                    int index = i;
                    AddClickControl(body, Actions[i], 12f, 318f + 34f * i, Width - 24f, 30f,
                        () => OnAction?.Invoke(index));
                }
                var reset = AddLabel(body, "恢复原版视角（点击两次）", 16, 12f, 420f,
                    Width - 24f, 25f);
                reset.touchable = true;
                reset.onClick.Set(() => {
                    if (!_confirmReset || DateTime.UtcNow > _confirmUntil) {
                        _confirmReset = true;
                        _confirmUntil = DateTime.UtcNow.AddSeconds(6);
                        reset.text = "请再次点击确认恢复视角";
                    } else {
                        _confirmReset = false;
                        reset.text = "恢复原版视角（点击两次）";
                        OnReset?.Invoke();
                    }
                });
                _resetText = reset;
                body.visible = false;
                return true;
            } catch (Exception ex) {
                Clear();
                _retryAt = DateTime.UtcNow.AddSeconds(5);
                if (!_warned) { _warned = true; SdkLog.Warn("BattleCamera", "控制面板创建失败：" + ex.Message); }
                return false;
            }
        }

        private static GTextField AddLabel(GComponent parent, string value, int size,
            float x, float y, float width, float height) {
            var label = new GTextField {
                text = value, autoSize = AutoSizeType.None, singleLine = true,
                verticalAlign = VertAlignType.Middle,
                color = Color.white, touchable = false
            };
            TextFormat fmt = label.textFormat;
            fmt.size = size;
            label.textFormat = fmt;
            label.SetXY(x, y);
            label.SetSize(width, height);
            parent.AddChild(label);
            return label;
        }

        private static void AddClickControl(GComponent parent, string text, float x, float y,
            float width, float height, Action action) {
            UISetting_Com_ButtonBind button = UISetting_Com_ButtonBind.CreateInstance();
            button.SetXY(x, y);
            button.SetSize(width, height);
            button.title.text = text;
            button.title.autoSize = AutoSizeType.None;
            button.title.align = AlignType.Center;
            button.title.verticalAlign = VertAlignType.Middle;
            button.title.SetXY(0f, 0f);
            button.title.SetSize(width, height);
            button.onClick.Set(action);
            parent.AddChild(button);
        }

        internal void Clear() {
            if (_container != null && !_container.isDisposed) {
                _container.RemoveFromParent();
                _container.Dispose();
            }
            _container = null;
            _owner = null;
            _details = null;
            _header = null;
            _resetText = null;
            _expanded = false;
            _confirmReset = false;
            Array.Clear(_toggles, 0, _toggles.Length);
            Array.Clear(_values, 0, _values.Length);
        }
        public void Dispose() => Clear();
    }
}
