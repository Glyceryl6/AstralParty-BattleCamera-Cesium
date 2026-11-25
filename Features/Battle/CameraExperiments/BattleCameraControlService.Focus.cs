using System;
using System.Reflection;
using BattleCamera.Framework.Unity;
using Core;
using Core.Mark;
using Core.Scene;
using Core.Unit;
using Cinemachine;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace BattleCamera.Features.Battle.CameraExperiments {
    internal sealed partial class BattleCameraControlService {
        private static readonly FieldInfo? CachedMonsterSelect = typeof(UIManager).GetField(
            "_cachedBattleSelectMonsterWindow", BindingFlags.Instance | BindingFlags.NonPublic);
        private bool _manualCenter;
        private Vector3 _manualPivot, _returnOffset;
        private DateTime _returnStarted;
        private object? _manualNativeCamera;
        private bool _manualFreePositionValid;
        private Vector3 _manualFreePosition;
        private const double ReturnSeconds = .35;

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
            if (row == null || row.btn_Head == null || !row.btn_Head.visible || !row.btn_Head.onStage) return false;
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
                GObject? target = GRoot.inst?.touchTarget;
                while (target != null && !ReferenceEquals(target, window.contentPane)) {
                    if (target is UIButton_MonsterItem item && item.data is long playerId) {
                        character = GameLogicManager.inst.battle?.GetPlayerDataById(playerId)?.CharacterInst;
                        return character != null;
                    }
                    target = target.parent;
                }
            } catch { /* Monster selection is closing or being rebuilt. */ }
            return false;
        }

        // 原版运镜一直运行。只有手动平移造成的额外偏移需要单独消除，
        // 不能把 freeObject 的瞬时移动当成最终渲染相机的位置。
        private void ReturnToNative() {
            if (!_manualCenter) return;
            _returnOffset = _displayPivot - _nativePivot;
            _manualCenter = false;
            _returnStarted = DateTime.UtcNow;
        }

        private void RememberNativeFocus() {
            _manualNativeCamera = _ownedBrain?.ActiveVirtualCamera;
            _manualFreePositionValid = TryGetFreeCameraPosition(out _manualFreePosition);
        }

        private void TrackNativeFocusWhilePanned(CinemachineBrain brain) {
            if (!_manualCenter) return;
            if (!ReferenceEquals(brain.ActiveVirtualCamera, _manualNativeCamera) ||
                (_manualFreePositionValid && TryGetFreeCameraPosition(out Vector3 position) &&
                 (position - _manualFreePosition).sqrMagnitude > .01f)) {
                ReturnToNative();
            }
        }

        private static bool TryGetFreeCameraPosition(out Vector3 position) {
            position = Vector3.zero;
            try {
                BattleSceneController scene = BattleSceneController.inst;
                return scene != null && scene.freeObject != null &&
                    SafeTransformAccess.TryTransform(scene.freeObject, out Transform transform) &&
                    SafeTransformAccess.TryPosition(transform, out position);
            } catch { return false; }
        }

        private Vector3 ResolveBoardPivot() {
            if (_manualCenter) return _manualPivot;
            double t = Math.Max(0, Math.Min(1, (DateTime.UtcNow - _returnStarted).TotalSeconds / ReturnSeconds));
            if (t >= 1) _returnOffset = Vector3.zero;
            float remaining = (float)(1 - t * t * (3 - 2 * t));
            return _nativePivot + _returnOffset * remaining;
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
