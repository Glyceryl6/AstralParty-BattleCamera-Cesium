using System;
using System.Reflection;
using BattleCamera.Framework.Unity;
using Core;
using Core.Mark;
using Core.Scene;
using Core.Unit;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace BattleCamera.Features.Battle.CameraExperiments {
    internal sealed partial class BattleCameraControlService {
        private Character? _nativeFollowCharacter;
        private Vector3 _lastFreeCameraPosition;
        private Vector3 _lastNativeFocusTarget;
        // Authored map center is not the native FreeCameraObject's origin.
        // Keep their difference when translating native portrait targets.
        private Vector3 _nativePivotOffset;
        private static readonly FieldInfo? CachedMonsterSelect = typeof(UIManager).GetField(
            "_cachedBattleSelectMonsterWindow", BindingFlags.Instance | BindingFlags.NonPublic);
        private bool _freeCameraPositionInitialized;
        private bool _hasNativeFocusTarget;
        private bool _nativeFocusSuppressed;
        private const float NativeFocusEaseSpeed = 8f;

        private bool HasNativeFollowTarget => _nativeFollowCharacter != null || _hasNativeFocusTarget;

        /// <summary>
        /// Resolve the native player portrait under the pointer using its own
        /// FairyGUI bounds. The game's own click handler still runs unchanged.
        /// </summary>
        private bool TryGetPortraitAtPointer(out Character? character) {
            character = null;
            if (!ZoomOrbit || _firstPersonNow || MarkInputConsume.IsConsumed() || !GameLogicManager.hasInstance) return false;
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
        /// The original BattleMonsterWindow selects a Character by the clicked
        /// UIButton_MonsterItem and calls Character.SwitchCamera(). The MOD
        /// owns the output CinemachineBrain, so mirror the same target rather
        /// than waiting for the native camera to take over the render camera.
        /// </summary>
        private bool TryGetMonsterPortraitAtPointer(out Character? character) {
            character = null;
            if (!ZoomOrbit || _firstPersonNow || !IsMonsterSelectionShowing() ||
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

        private void CalibrateNativeFocus() {
            if (TryGetFreeCameraPosition(out Vector3 freePosition)) {
                _nativePivotOffset = _pivot - freePosition;
                _lastFreeCameraPosition = freePosition;
                _freeCameraPositionInitialized = true;
            } else {
                _nativePivotOffset = Vector3.zero;
                _freeCameraPositionInitialized = false;
            }
        }

        private void StartNativeFollow(Character? character) {
            if (character == null) return;
            _nativeFollowCharacter = character;
            _hasNativeFocusTarget = false;
        }

        /// <summary>
        /// The original CameraManager moves BattleSceneController.freeObject
        /// to the clicked player's standLand. Track that native target as a
        /// fallback (including cases where the exact portrait hit target is
        /// hidden by a nested FairyGUI object), then follow the live actor.
        /// </summary>
        private bool TrackNativeKeyboardMovement() {
            if (_firstPersonNow || !GameSettings.KeyControl ||
                !TryGetFreeCameraPosition(out Vector3 position)) return false;
            float horizontal = GameSettings.GetAxis("Horizontal");
            float vertical = GameSettings.GetAxis("Vertical");
            if (Math.Abs(horizontal) < .001f && Math.Abs(vertical) < .001f) return false;
            if (_freeCameraPositionInitialized) {
                Vector3 displacement = position - _lastFreeCameraPosition;
                // Use the 60-units/s movement already applied by the native
                // FreeCameraObject, rather than replacing it with a slower
                // per-frame input multiplier. Reject teleports/focus jumps.
                if (displacement.sqrMagnitude < 25f) {
                    _pivot += new Vector3(displacement.x, 0f, displacement.z);
                    _hasNativeFocusTarget = false;
                    _nativeFollowCharacter = null;
                    _nativeFocusSuppressed = true;
                }
            }
            _lastFreeCameraPosition = position;
            _freeCameraPositionInitialized = true;
            return true;
        }

        private void TrackNativeFocus() {
            if (!ZoomOrbit || _firstPersonNow || _nativeFocusSuppressed || !TryGetFreeCameraPosition(out Vector3 target)) return;
            if (!_freeCameraPositionInitialized) {
                // The native camera may become available one frame after
                // Acquire; calibrate at the moment its transform first exists.
                _nativePivotOffset = _pivot - target;
                _lastFreeCameraPosition = target;
                _freeCameraPositionInitialized = true;
                return;
            }
            if ((target - _lastFreeCameraPosition).sqrMagnitude > .3f) {
                _lastFreeCameraPosition = target;
                _lastNativeFocusTarget = target;
                _hasNativeFocusTarget = true;
                Character? nearest = FindActorAtLand(target);
                if (nearest != null) _nativeFollowCharacter = nearest;
            }
        }

        private bool TryGetFreeCameraPosition(out Vector3 position) {
            position = Vector3.zero;
            try {
                BattleSceneController scene = BattleSceneController.inst;
                if (scene == null || scene.freeObject == null ||
                    !SafeTransformAccess.TryTransform(scene.freeObject, out Transform transform)) return false;
                return SafeTransformAccess.TryPosition(transform, out position);
            } catch { return false; }
        }

        private void UpdateNativeFocusBaseline() {
            if (!TryGetFreeCameraPosition(out Vector3 position)) return;
            _lastFreeCameraPosition = position;
            _freeCameraPositionInitialized = true;
        }

        private Character? FindActorAtLand(Vector3 target) {
            try {
                if (!GameLogicManager.hasInstance || GameLogicManager.inst.battle == null) return null;
                var players = GameLogicManager.inst.battle.PlayerDatas;
                Character? matched = null;
                float closest = 4f;
                for (int i = 0; i < Math.Min(96, players.Count); i++) {
                    Character? character = players[i]?.CharacterInst;
                    UnitLand? land = character?.standLand;
                    if (land == null || !SafeTransformAccess.TryTransform(land, out Transform landTransform) ||
                        !SafeTransformAccess.TryPosition(landTransform, out Vector3 position)) continue;
                    float distance = (new Vector2(position.x, position.z) -
                        new Vector2(target.x, target.z)).sqrMagnitude;
                    if (distance >= closest) continue;
                    closest = distance;
                    matched = character;
                }
                return matched;
            } catch { return null; }
        }

        private void FollowNativeTarget() {
            Character? character = _nativeFollowCharacter;
            UnitLand? land = character?.standLand;
            if (land == null || !SafeTransformAccess.TryTransform(land, out Transform transform) ||
                !SafeTransformAccess.TryPosition(transform, out Vector3 position)) {
                _nativeFollowCharacter = null;
                if (_hasNativeFocusTarget) EaseToNativeFocus(_lastNativeFocusTarget);
                return;
            }
            // CameraManager.MoveCameraToPlayer calls ControlFreeCamera with
            // character.standLand.transform.position. Match that map-plane
            // target, not the animated actor's transform or a +3m eye offset.
            // The zoom changes only the lens; preserving pivot.y also keeps
            // the original Cinemachine board framing at every zoom level.
            _hasNativeFocusTarget = false;
            EaseToNativeFocus(position);
        }

        private void EaseToNativeFocus(Vector3 position) {
            // Mirror the native camera's free-object displacement, not the
            // map center itself. The board view can be many tiles away from
            // freeObject initially, especially after zooming or orbiting.
            Vector3 target = new Vector3(position.x + _nativePivotOffset.x,
                _pivot.y, position.z + _nativePivotOffset.z);
            float dt = Math.Max(0.001f, Time.unscaledDeltaTime);
            float blend = 1f - (float)Math.Exp(-NativeFocusEaseSpeed * dt);
            _pivot = Vector3.Lerp(_pivot, target, blend);
        }

        private void CancelNativeFollow() {
            _nativeFollowCharacter = null;
            _hasNativeFocusTarget = false;
            _lastNativeFocusTarget = Vector3.zero;
        }

        private void ResetNativeFocusTracking() {
            CancelNativeFollow();
            _nativeFocusSuppressed = false;
            _freeCameraPositionInitialized = false;
            _lastFreeCameraPosition = Vector3.zero;
            _nativePivotOffset = Vector3.zero;
        }

        private void FollowFirstPerson() {
            if (!GameLogicManager.hasInstance) return;
            BattlePlayerData self = GameLogicManager.inst.battle?.GetSelfPlayerData();
            if (self?.CharacterInst == null) return;
            if (!SafeTransformAccess.TryCharacterTransform(self.CharacterInst, out Transform transform) ||
                !SafeTransformAccess.TryPosition(transform, out Vector3 location)) return;
            if (!_firstPersonLookInitialized &&
                SafeTransformAccess.TryRotation(transform, out Quaternion facing)) {
                Vector3 forward = facing * Vector3.forward;
                _lookYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
                _lookPitch = 0f;
                _firstPersonLookInitialized = true;
            }
            _pivot = location + new Vector3(0f, EyeHeight, 0f);
        }
    }
}
