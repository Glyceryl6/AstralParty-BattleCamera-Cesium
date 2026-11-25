using System;
using System.Reflection;
using CesiumLoader.SDK.Inputs;
using BattleCamera.Framework.Unity;
using Core;
using Core.Mark;
using Core.Unit;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace BattleCamera.Features.Battle.CameraExperiments {
    internal sealed partial class BattleCameraControlService {
        private static readonly FieldInfo? CachedMonsterSelect = typeof(UIManager).GetField(
            "_cachedBattleSelectMonsterWindow", BindingFlags.Instance | BindingFlags.NonPublic);
        private bool _manualCenter;
        private Vector3 _manualPivot, _returnOffset, _returnStartPivot;
        private DateTime _returnStarted;
        private bool _returnPending;
        private Quaternion _heldBaseRotation;
        private float _heldBaseDistance, _heldBaseFov, _heldBaseOrthoSize;
        private bool _boardBaseValid;
        private Quaternion _boardBaseRotation;
        private float _boardBaseDistance, _boardBaseFov, _boardBaseOrthoSize;
        private Character? _pressedPortrait;
        private Vector2 _portraitPressPointer;
        private const double ReturnSeconds = .35;
        private const float PortraitDragThresholdSquared = 36f;

        /// <summary>
        /// Resolve the native player portrait under the pointer using its own
        /// FairyGUI bounds. The game's own click handler still runs unchanged.
        /// </summary>
        private bool TryGetPortraitAtPointer(out Character? character) {
            character = null;
            if ((!ZoomOrbit && !Unbounded) || _firstPersonNow || MarkInputConsume.IsConsumed() || !GameLogicManager.hasInstance) return false;
            try {
                BattleInfoPanel? panel = GameLogicManager.inst.battle?.battleInfo;
                UIBattleInfoPanel? ui = panel?.UIObject;
                if (ui == null || ui.isDisposed || !ui.onStage) return false;
                Vector2 pointer = Stage.inst.touchPosition;
                UIBattleInfo_Com_PlayerContainer container = ui.com_BattlePlayer.com_Container;
                if (TrySelectPortrait(pointer, container.com_Player_1, out character)) return true;
                if (TrySelectPortrait(pointer, container.com_Player_2, out character)) return true;
                if (TrySelectPortrait(pointer, container.com_Player_3, out character)) return true;
                if (TrySelectPortrait(pointer, container.com_Player_4, out character)) return true;
            } catch { /* HUD may be rebuilding during the battle transition. */ }
            return false;
        }

        private static bool TrySelectPortrait(Vector2 pointer, UIBattleInfo_Button_PlayerInfo row,
            out Character? character) {
            character = null;
            if (row == null || row.btn_Head == null || !row.btn_Head.visible || !row.btn_Head.touchable ||
                !row.btn_Head.onStage || !IsUnder(GRoot.inst?.touchTarget, row)) return false;
            Rect bounds = row.btn_Head.LocalToGlobal(new Rect(0f, 0f, row.btn_Head.width, row.btn_Head.height));
            if (!bounds.Contains(pointer)) return false;
            character = row.PlayerData?.CharacterInst;
            return character != null;
        }

        private static bool IsMonsterSelectionShowing() {
            if (!UIManager.hasInstance || CachedMonsterSelect == null) return false;
            try {
                return CachedMonsterSelect.GetValue(UIManager.inst) is BattleSelectMonsterWindow window &&
                    window.isShowing && window.contentPane is UIBattleSelectMonsterWindow pane &&
                    !pane.isDisposed && pane.onStage;
            } catch { return false; }
        }

        /// <summary>
        /// 只识别原版头像点击，用于结束手动平移；不拦截或重复调用游戏定位。
        /// </summary>
        private bool TryGetMonsterPortraitAtPointer(out Character? character) {
            character = null;
            if ((!ZoomOrbit && !Unbounded) || _firstPersonNow || !IsMonsterSelectionShowing() ||
                !GameLogicManager.hasInstance) return false;
            try {
                object? cached = CachedMonsterSelect?.GetValue(UIManager.inst);
                if (!(cached is BattleSelectMonsterWindow window)) return false;
                GObject? hit = GRoot.inst?.touchTarget;
                if (!IsUnder(hit, window.contentPane)) return false;
                for (GObject? target = hit; target != null && !ReferenceEquals(target, window.contentPane); target = target.parent) {
                    if (target is UIButton_MonsterItem item && item.data is long playerId) {
                        // 预览列表、不可点击的条目和 Buff 按钮不是角色定位操作。
                        if (!item.touchable || !(item.parent is GList list) || !list.touchable ||
                            (item.btn_showBuff != null && IsUnder(hit, item.btn_showBuff))) return false;
                        character = GameLogicManager.inst.battle?.GetPlayerDataById(playerId)?.CharacterInst;
                        return character != null;
                    }
                }
            } catch { /* Monster selection is closing or being rebuilt. */ }
            return false;
        }

        private static bool IsUnder(GObject? node, GObject? ancestor) {
            if (ancestor == null) return false;
            for (int depth = 0; node != null && depth < 64; depth++, node = node.parent)
                if (ReferenceEquals(node, ancestor)) return true;
            return false;
        }

        private bool TryGetFocusPortrait(out Character? character) =>
            TryGetPortraitAtPointer(out character) || TryGetMonsterPortraitAtPointer(out character);

        private bool BeginPortraitPress(bool pointerOverPanel) {
            _pressedPortrait = null;
            if (pointerOverPanel || MarkInputConsume.IsConsumed() || !TryGetFocusPortrait(out Character? character)) return false;
            // 只有按下和释放均位于同一角色的头像、且未发生拖动，才重新定位。
            if (_manualCenter && InputService.TryGetMousePosition(out _portraitPressPointer))
                _pressedPortrait = character;
            return true;
        }

        private void CheckPortraitRelease(bool pointerOverPanel) {
            if (_pressedPortrait == null) return;
            if (pointerOverPanel || MarkInputConsume.IsConsumed() ||
                !InputService.TryGetMousePosition(out Vector2 pointer) ||
                (pointer - _portraitPressPointer).sqrMagnitude > PortraitDragThresholdSquared) {
                _pressedPortrait = null;
                return;
            }
            if (InputService.IsMouseButtonReleased(0)) {
                Character? pressed = _pressedPortrait;
                _pressedPortrait = null;
                if (TryGetFocusPortrait(out Character? clicked) && clicked == pressed) ReturnToNative();
            } else if (!InputService.IsMouseButtonHeld(0)) {
                _pressedPortrait = null;
            }
        }

        // 原版继续跟随和处理回合；只锁定地图的最终观察点及基准镜头参数。
        // 不写 FreeCameraObject.status，也不拦截 SwitchCamera，避免影响原版行动流程。
        private void RememberBoardBase() {
            _heldBaseRotation = _boardBaseValid ? _boardBaseRotation : _nativeRotation;
            _heldBaseDistance = _boardBaseValid ? _boardBaseDistance : _nativeDistance;
            _heldBaseFov = _boardBaseValid ? _boardBaseFov : _nativeFov;
            _heldBaseOrthoSize = _boardBaseValid ? _boardBaseOrthoSize : _nativeOrthoSize;
        }

        private void BeginBoardReturn(Vector3 from) {
            RememberBoardBase();
            _returnStartPivot = from;
            // 等下一次 Brain 输出后再计算偏移，避免使用头像点击前的旧目标。
            _returnPending = true;
        }

        private void ReturnToNative() {
            if (!_manualCenter) return;
            _manualCenter = false;
            BeginBoardReturn(_manualPivot);
        }

        private Vector3 ResolveBoardPivot(out float heldWeight) {
            if (_manualCenter) {
                heldWeight = 1f;
                return _manualPivot;
            }
            if (_returnPending) {
                _returnOffset = _returnStartPivot - _nativePivot;
                _returnStarted = DateTime.UtcNow;
                _returnPending = false;
            }
            double t = Math.Max(0, Math.Min(1, (DateTime.UtcNow - _returnStarted).TotalSeconds / ReturnSeconds));
            if (t >= 1) _returnOffset = Vector3.zero;
            heldWeight = (float)(1 - t * t * (3 - 2 * t));
            return _nativePivot + _returnOffset * heldWeight;
        }

        private static float BlendBoardValue(float native, float held, float weight) =>
            weight <= 0f ? native : weight >= 1f ? held : native + (held - native) * weight;

        // 纯托管最短路径归一化插值，避免引入新的 Quaternion 原生入口。
        private static Quaternion BlendBoardRotation(Quaternion native, Quaternion held, float weight) {
            if (weight <= 0f) return native;
            if (weight >= 1f) return held;
            float sign = native.x * held.x + native.y * held.y + native.z * held.z + native.w * held.w < 0f ? -1f : 1f;
            float a = 1f - weight, b = weight * sign;
            float x = a * native.x + b * held.x, y = a * native.y + b * held.y;
            float z = a * native.z + b * held.z, w = a * native.w + b * held.w;
            float length = (float)Math.Sqrt(x * x + y * y + z * z + w * w);
            return length > .00001f ? new Quaternion(x / length, y / length, z / length, w / length) : native;
        }

        private bool FollowFirstPerson() {
            if (!GameLogicManager.hasInstance) return false;
            BattlePlayerData self = GameLogicManager.inst.battle?.GetSelfPlayerData();
            if (self?.CharacterInst == null) return false;
            if (!SafeTransformAccess.TryCharacterTransform(self.CharacterInst, out Transform transform) ||
                !SafeTransformAccess.TryPosition(transform, out Vector3 location)) return false;
            if (!_firstPersonLookInitialized && SafeTransformAccess.TryRotation(transform, out Quaternion facing)) {
                Vector3 forward = facing * Vector3.forward;
                _lookYaw = (float)(Math.Atan2(forward.x, forward.z) * 180 / Math.PI);
                _lookPitch = 0f;
                _firstPersonLookInitialized = true;
            }
            _firstPersonEye = location + new Vector3(0f, EyeHeight, 0f);
            return true;
        }
    }
}
