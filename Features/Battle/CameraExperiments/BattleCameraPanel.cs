using System;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using UnityEngine;

namespace BattleCamera.Features.Battle.CameraExperiments {
    /// <summary>
    /// Independent battle overlay. Never create, resize, register or dispose an
    /// instance of a Setting package widget: those are shared with the game's
    /// settings screen and are not suitable as free-standing action buttons.
    /// Only the objects owned by this panel are changed or disposed.
    /// </summary>
    internal sealed class BattleCameraPanel : IDisposable {
        private const float Width = 468f;
        private const float PanelScale = 1.18f;
        private const float HeaderWidth = 260f;
        private const float HeaderHeight = 54f;
        private const float BodyHeight = 650f;
        private const float SwitchWidth = 126f;
        private const float SwitchHeight = 39f;

        private static readonly Color Border = new Color(.98f, .79f, .42f, 1f);
        private static readonly Color HeaderFill = new Color(.02f, .025f, .035f, .74f);
        private static readonly Color BodyFill = new Color(.055f, .08f, .14f, .86f);
        private static readonly Color ButtonFill = new Color(.14f, .20f, .30f, .89f);
        private static readonly Color EnabledFill = new Color(.18f, .34f, .25f, .94f);
        private static readonly Color DisabledFill = new Color(.23f, .18f, .21f, .91f);
        private static readonly Color PrimaryText = new Color(1f, .93f, .78f, 1f);
        private static readonly Color SecondaryText = new Color(.93f, .86f, .69f, 1f);

        private static readonly string[] Toggles = {
            "滚轮缩放 / 右键旋转", "自由移动镜头", "第一人称跟随", "正交投影（棋盘）"
        };
        private static readonly string[] Adjustments = {
            "视角灵敏度", "平移速度", "滚轮速度", "第一人称高度"
        };

        private readonly GGraph[] _switchFrames = new GGraph[4];
        private readonly GTextField[] _switchCaptions = new GTextField[4];
        private readonly GTextField[] _values = new GTextField[4];
        private readonly bool[] _switchStates = new bool[4];
        private GComponent? _container;
        private GComponent? _details;
        private GTextField? _heading;
        private GRoot? _owner;
        private bool _expanded;
        private DateTime _retryAt;
        private DateTime _nextWarningAt;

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

        internal void Tick(bool visible, bool expressionExpanded = false) {
            if (!visible) { Clear(); return; }
            if (_container == null || _container.isDisposed || _owner != GRoot.inst || !_container.onStage) {
                Clear();
                if (DateTime.UtcNow < _retryAt || !TryBuild()) return;
            }
            if (_container == null || _owner == null) return;
            // This overlay must render above board portraits and hit-tested
            // world-space decorations, but an open native chat/emoji list
            // takes precedence over the camera controls.
            _container.sortingOrder = 32760;
            _container.visible = !expressionExpanded;
            if (expressionExpanded) return;
            float width = _expanded ? Width : HeaderWidth;
            float height = _expanded ? BodyHeight + HeaderHeight : HeaderHeight;
            _container.SetSize(width, height);
            // Scale the whole native overlay (labels, borders and controls)
            // together. Its right edge stays just LEFT of ExpressionWindow,
            // with a modest gap before ExpressionWindow.
            float scale = Math.Min(PanelScale,
                Math.Min((_owner.width - 18f) / Width,
                    (_owner.height - 26f) / (BodyHeight + HeaderHeight)));
            scale = Math.Max(.5f, scale);
            _container.SetScale(scale, scale);
            float visibleWidth = width * scale;
            float visibleHeight = height * scale;
            float rightLimit = _owner.width * .875f;
            float x = Math.Max(6f, Math.Min(_owner.width - visibleWidth - 8f,
                rightLimit - visibleWidth));
            _container.SetXY(x,
                Math.Max(8f, Math.Min(_owner.height * .10f,
                    _owner.height - visibleHeight - 8f)));
            if (_heading != null) {
                _heading.text = _expanded ? "战斗相机  ▴" : "战斗相机  ▾";
            }
            // Keep the clickable header and its border aligned when collapsed.
            if (_container.GetChildAt(0) is GComponent header)
                header.SetXY(width - HeaderWidth, 0f);
            if (_details != null) _details.visible = _expanded;
            if (!_expanded) return;
            for (int i = 0; i < _switchFrames.Length; i++) {
                bool enabled = ReadSwitch?.Invoke(i) ?? _switchStates[i];
                _switchStates[i] = enabled;
                _switchCaptions[i].text = enabled ? "已开启" : "已关闭";
                _switchFrames[i].DrawRect(SwitchWidth, SwitchHeight, 2, Border,
                    enabled ? EnabledFill : DisabledFill);
            }
            for (int i = 0; i < _values.Length; i++) {
                if (ReadValue != null) _values[i].text = ReadValue(i).ToString("0.00");
            }
        }

        private bool TryBuild() {
            try {
                _owner = GRoot.inst;
                var panel = new GComponent { name = "BattleCamera.ControlPanel", touchable = true };
                panel.SetSize(HeaderWidth, HeaderHeight);
                panel.sortingOrder = 32760;
                _owner.AddChild(panel);
                _container = panel;

                var header = new GComponent { name = "BattleCamera.Header", touchable = true, opaque = true };
                header.SetSize(HeaderWidth, HeaderHeight);
                AddRect(header, HeaderWidth, HeaderHeight, 3, HeaderFill);
                _heading = AddText(header, "战斗相机  ▾", 25, 0, 0, HeaderWidth, HeaderHeight,
                    PrimaryText, center: true, bold: true);
                header.onClick.Set((EventCallback0)(() => _expanded = !_expanded));
                panel.AddChild(header);

                var body = new GComponent { name = "BattleCamera.Controls", touchable = true, opaque = true };
                body.SetSize(Width, BodyHeight);
                body.SetXY(0f, HeaderHeight);
                AddRect(body, Width, BodyHeight, 2, BodyFill);
                panel.AddChild(body);
                _details = body;

                for (int i = 0; i < Toggles.Length; i++) {
                    int index = i;
                    float y = 18f + i * 48f;
                    AddText(body, Toggles[i], 21, 20f, y, 305f, 42f, PrimaryText);
                    var toggle = MakeButton(body, "BattleCamera.Switch." + i, "已关闭",
                        Width - SwitchWidth - 17f, y, SwitchWidth, SwitchHeight,
                        () => {
                            bool current = ReadSwitch?.Invoke(index) ?? _switchStates[index];
                            OnSwitch?.Invoke(index, !current);
                            _switchStates[index] = !current;
                        }, DisabledFill);
                    _switchFrames[i] = (GGraph)toggle.GetChildAt(0);
                    _switchCaptions[i] = (GTextField)toggle.GetChildAt(1);
                }

                AddText(body, "镜头参数（仅本局生效）", 22, 18f, 211f, 405f, 35f,
                    SecondaryText, bold: true);
                for (int i = 0; i < Adjustments.Length; i++) {
                    int index = i;
                    float y = 252f + i * 44f;
                    AddText(body, Adjustments[i], 21, 20f, y, 186f, 38f, PrimaryText);
                    MakeButton(body, "BattleCamera.Minus." + i, "−", 219f, y, 43f, 38f,
                        () => OnAdjust?.Invoke(index, -1), ButtonFill);
                    _values[i] = AddText(body, "—", 21, 272f, y, 87f, 38f,
                        PrimaryText, center: true);
                    MakeButton(body, "BattleCamera.Plus." + i, "+", 385f, y, 43f, 38f,
                        () => OnAdjust?.Invoke(index, 1), ButtonFill);
                }
                AddText(body, "固定视角（俯视、前视、右视为正交）", 19,
                    20f, 430f, Width - 40f, 30f, SecondaryText, bold: true);
                string[] views = { "俯视", "前视", "右视", "原版角度" };
                for (int i = 0; i < views.Length; i++) {
                    int action = i + 1;
                    MakeButton(body, "BattleCamera.View." + action, views[i],
                        20f + i * 108f, 464f, 103f, 39f, () => OnAction?.Invoke(action), ButtonFill);
                }
                MakeButton(body, "BattleCamera.FirstPerson", "切换第一人称",
                    20f, 514f, Width - 40f, 39f, () => OnAction?.Invoke(0), ButtonFill);
                MakeButton(body, "BattleCamera.Reset", "恢复原版视角",
                    20f, 561f, Width - 40f, 39f, () => OnReset?.Invoke(), ButtonFill);
                AddText(body, "F6：第一人称模式下切换自由环顾", 17,
                    20f, 612f, Width - 40f, 24f, SecondaryText, center: true);
                body.visible = false;
                return true;
            } catch (Exception ex) {
                Clear();
                _retryAt = DateTime.UtcNow.AddSeconds(5);
                if (DateTime.UtcNow >= _nextWarningAt) {
                    _nextWarningAt = DateTime.UtcNow.AddSeconds(15);
                    SdkLog.Warn("BattleCamera", "控制面板创建失败：" + ex.Message);
                }
                return false;
            }
        }

        private static GGraph AddRect(GComponent parent, float width, float height,
            int line, Color fill) {
            var frame = new GGraph { touchable = false };
            frame.SetSize(width, height);
            frame.DrawRect(width, height, line, Border, fill);
            parent.AddChild(frame);
            return frame;
        }

        private static GTextField AddText(GComponent parent, string text, int size,
            float x, float y, float width, float height, Color color,
            bool center = false, bool bold = false) {
            var field = new GTextField {
                text = text, touchable = false, autoSize = AutoSizeType.None,
                singleLine = true, color = color,
                align = center ? AlignType.Center : AlignType.Left,
                verticalAlign = VertAlignType.Middle
            };
            TextFormat format = field.textFormat;
            format.size = size;
            format.bold = bold;
            field.textFormat = format;
            field.SetSize(width, height);
            field.SetXY(x, y);
            parent.AddChild(field);
            return field;
        }

        private static GComponent MakeButton(GComponent parent, string name, string caption,
            float x, float y, float width, float height, Action onClick, Color fill) {
            var button = new GComponent { name = name, touchable = true, opaque = true };
            button.SetSize(width, height);
            AddRect(button, width, height, 2, fill);
            AddText(button, caption, 21, 4f, 0f, width - 8f, height,
                PrimaryText, center: true, bold: true);
            button.SetXY(x, y);
            button.onClick.Set((EventCallback0)(() => onClick()));
            parent.AddChild(button);
            return button;
        }

        internal void Clear() {
            if (_container != null && !_container.isDisposed) {
                _container.RemoveFromParent();
                _container.Dispose();
            }
            _container = null;
            _owner = null;
            _details = null;
            _heading = null;
            _expanded = false;
            Array.Clear(_switchFrames, 0, _switchFrames.Length);
            Array.Clear(_switchCaptions, 0, _switchCaptions.Length);
            Array.Clear(_values, 0, _values.Length);
        }
        public void Dispose() => Clear();
    }
}
