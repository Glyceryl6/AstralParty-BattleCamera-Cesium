using System;
using System.Reflection;
using BattleCamera.Framework.Unity;
using Core;
using AstralProbe.Input;
using CesiumLoader.SDK.Inputs;
using CesiumLoader.SDK.Logging;
using CesiumLoader.SDK.UserInterface;
using Core.Mark;
using Core.Scene;
using Core.Unit;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace BattleCamera.Features.Battle.CameraExperiments {
    /// <summary>
    /// Always-on battle camera. F6 only toggles free-look while first-person is active;
    /// player focus remains the game's native portrait-click behavior.
    /// </summary>
    internal sealed partial class BattleCameraControlService : IDisposable {
        private Camera? _owned;
        private BattleSceneController? _ownedScene;
        private Behaviour? _ownedBrain;
        private bool _originalBrainEnabled;
        private bool _originalMouseControl;
        private bool _originalOrthographic;
        private float _originalOrthoSize;
        private float _originalFov;
        private float _firstPersonFov;
        private Vector3 _originalPosition;
        private Quaternion _originalRotation;
        private float _baseDistance = 30f;
        private float _zoomFactor = 1f;
        private float _mapYaw;
        private float _mapPitch;
        private float _lookYaw;
        private float _lookPitch;
        private bool _firstPersonLookInitialized;
        private bool _active;
        private float _fightVisibleSince = -1f;
        private SavedBoardView? _fightView;

        // A combat cinematic owns the native camera. Restore the previous board
        // view when the same scene resumes, rather than reinitializing zoom.
        private struct SavedBoardView {
            internal BattleSceneController Scene;
            internal Vector3 Pivot, OriginalOrbitOffset, NativePivotOffset;
            internal Quaternion OriginalRotation;
            internal Vector3 OriginalPosition;
            internal float BaseDistance, ZoomFactor, MapYaw, MapPitch, LookYaw, LookPitch;
            internal float OriginalOrthoSize, OriginalFov, FirstPersonFov;
            internal bool OriginalOrthographic, FirstPerson, FirstPersonLookInitialized;
        }
        private bool _freeLook;
        private bool _firstPersonNow;
        private Vector3 _pivot;
        private Vector3 _originalOrbitOffset;
        private bool _panning, _rotating;
        private Vector3 _lastPanPointer;
        private HotkeyChord _freeLookKey;
        private DateTime _warnAt = DateTime.MinValue;

        internal bool Enabled { get; set; }
        internal bool ZoomOrbit { get; set; }
        internal bool Unbounded { get; set; }
        internal bool FirstPerson { get; set; }
        internal float EyeHeight { get; set; } = 2.65f;
        internal float Sensitivity { get; set; } = 2f;
        internal float ScrollStep { get; set; } = 8f;
        internal float PanSpeed { get; set; } = 2f;
        internal bool Active => _active;
        internal bool InBattle => Enabled && GameLogicManager.hasInstance &&
            BattleSceneActive() && !SettlementShowing();

        internal void Configure(string freeLook) => _freeLookKey = HotkeyChord.Parse(freeLook);

        internal bool GetOption(int index) => index == 0 ? ZoomOrbit :
            index == 1 ? Unbounded : index == 2 && FirstPerson;

        internal void SetOption(int index, bool value) {
            switch (index) {
                case 0:
                    ZoomOrbit = value;
                    if (!value) {
                        _zoomFactor = 1f;
                        _mapYaw = _mapPitch = 0f;
                    }
                    break;
                case 1: Unbounded = value; break;
                case 2:
                    FirstPerson = value;
                    if (!value && _firstPersonNow) {
                        _firstPersonNow = false;
                        _freeLook = false;
                        _firstPersonLookInitialized = false;
                    }
                    break;
            }
        }

        internal float GetParameter(int index) => index == 0 ? Sensitivity :
            index == 1 ? PanSpeed : index == 2 ? ScrollStep : EyeHeight;

        internal void ChangeParameter(int index, int direction) {
            float delta = direction < 0 ? -1f : 1f;
            switch (index) {
                case 0: Sensitivity = Math.Max(.25f, Math.Min(8f, Sensitivity + delta * .25f)); break;
                case 1: PanSpeed = Math.Max(.25f, Math.Min(12f, PanSpeed + delta * .25f)); break;
                case 2: ScrollStep = Math.Max(1f, Math.Min(40f, ScrollStep + delta)); break;
                case 3: EyeHeight = Math.Max(.5f, Math.Min(10f, EyeHeight + delta * .25f)); break;
            }
        }

        private void ToggleFirstPerson() {
            if (!FirstPerson) return;
            _firstPersonNow = !_firstPersonNow;
            if (_firstPersonNow) {
                _firstPersonLookInitialized = false;
                _firstPersonFov = Math.Max(8f, Math.Min(120f, _originalFov));
            } else {
                _freeLook = false;
                _firstPersonLookInitialized = false;
            }
        }

        internal void PanelAction(int index) {
            if (index != 0 || !FirstPerson || !InBattle || FightCombatActive()) return;
            try {
                BattleSceneController scene = BattleSceneController.inst;
                Camera camera = scene.mainCamera;
                if (camera == null) return;
                if (_active && (scene != _ownedScene || camera != _owned)) Release();
                if (!_active && !Acquire(scene, camera)) return;
                ToggleFirstPerson();
                if (_firstPersonNow) FollowFirstPerson();
                else if (HasNativeFollowTarget) FollowNativeTarget();
                ApplyPose(camera);
            } catch (Exception ex) {
                SdkLog.Warn("BattleCamera", "第一人称切换失败：" + ex.Message);
                Release();
            }
        }

        internal void Tick(bool pointerOverPanel = false) {
            if (!Enabled || !GameLogicManager.hasInstance || !UIManager.hasInstance ||
                !BattleSceneActive() || SettlementShowing()) {
                _fightView = null;
                Release();
                return;
            }
            if (!ZoomOrbit && !Unbounded && !_firstPersonNow) {
                Release();
                return;
            }
            if (FightCombatActive()) {
                SuspendForFight();
                return;
            }
            _fightVisibleSince = -1f;
            // A popup may temporarily capture mouse input, but it must not
            // destroy the current map orbit and cause a jump when dismissed.
            if (UiService.IsAnyWindowOpen() && !FightOverlayVisible() &&
                !IsMonsterSelectionShowing()) {
                _panning = _rotating = false;
                return;
            }
            try {
                BattleSceneController scene = BattleSceneController.inst;
                Camera camera = scene.mainCamera;
                if (camera == null) { Release(); return; }
                if (_active && (scene != _ownedScene || camera != _owned)) Release();
                if (!_active && !Acquire(scene, camera)) return;
                // Cinemachine can be reactivated by a game transition; when
                // back on the board we still own the render camera.
                if (_ownedBrain != null && _ownedBrain.enabled) _ownedBrain.enabled = false;
                if (GameSettings.MouseControl) GameSettings.MouseControl = false;

                // The FairyGUI hit target changes when a gesture crosses a
                // character portrait or another image. Decide whether a drag
                // starts only on MouseDown; continue until MouseUp regardless
                // of the hovered object. Never steal a gesture that starts on UI.
                // Stage.isTouchOnUI also returns true for map character and
                // monster textures. Only actual interactive HUD controls must
                // block dragging; character sprites are part of the map.
                bool inputAllowed = !pointerOverPanel && !PointerOverInteractiveControl();
                bool toggleLook = _firstPersonNow && _freeLookKey.Pressed();
                if (toggleLook) _freeLook = !_freeLook;
                if (!Input.GetMouseButton(0)) _panning = false;
                if (!Input.GetMouseButton(1)) _rotating = false;
                if (Input.GetMouseButtonDown(0)) {
                    Character? portraitTarget;
                    bool onPortrait = TryGetPortraitAtPointer(out portraitTarget);
                    if (!onPortrait) onPortrait = TryGetMonsterPortraitAtPointer(out portraitTarget);
                    _panning = inputAllowed && !onPortrait && !_firstPersonNow &&
                        (ZoomOrbit || Unbounded) && !MarkInputConsume.IsConsumed();
                    if (_panning) {
                        _lastPanPointer = Input.mousePosition;
                        CancelNativeFollow();
                        _nativeFocusSuppressed = true;
                        UpdateNativeFocusBaseline();
                    } else if (onPortrait && portraitTarget != null &&
                        !MarkInputConsume.IsConsumed()) {
                        _nativeFocusSuppressed = false;
                        StartNativeFollow(portraitTarget);
                    }
                }
                if (Input.GetMouseButtonDown(1))
                    _rotating = inputAllowed && ZoomOrbit && !_firstPersonNow &&
                        !MarkInputConsume.IsConsumed();
                if (!TrackNativeKeyboardMovement() && !_nativeFocusSuppressed) TrackNativeFocus();
                if (_rotating && Input.GetMouseButton(1)) {
                    _mapYaw += InputService.GetAxis("Mouse X") * Sensitivity;
                    _mapPitch = Clamp(_mapPitch - InputService.GetAxis("Mouse Y") * Sensitivity, -80f, 80f);
                }
                if (_panning && Input.GetMouseButton(0)) {
                    // Use pixel displacement as in the old camera MOD, not
                    // smoothed Unity Mouse X/Y axes. Do not slow panning down
                    // when the user zooms in to inspect the map.
                    Vector3 pointer = Input.mousePosition;
                    Vector3 delta = pointer - _lastPanPointer;
                    _lastPanPointer = pointer;
                    Quaternion rotation = MapRotation();
                    Vector3 right = Vector3.ProjectOnPlane(rotation * Vector3.right, Vector3.up).normalized;
                    Vector3 up = Vector3.ProjectOnPlane(rotation * Vector3.up, Vector3.up).normalized;
                    float speed = .08f * (PanSpeed / 2f) * Math.Max(1f, _zoomFactor);
                    _pivot -= (right * delta.x + up * delta.y) * speed;
                }
                bool leftPressed = Input.GetMouseButton(0) && (_panning ||
                    (_firstPersonNow && inputAllowed));
                // Do not also zoom the map when the native discard/quick-phrase
                // scroll pane is consuming the same wheel event. FairyGUI
                // panels can be scrollable GComponents rather than GLists.
                float scroll = inputAllowed && !PointerOverScrollableUi()
                    ? InputService.GetMouseScroll() : 0f;
                if (Math.Abs(scroll) > .001f) {
                    if (_firstPersonNow) _firstPersonFov = Clamp(_firstPersonFov - scroll * ScrollStep,
                        8f, 120f);
                    else if (ZoomOrbit) _zoomFactor = Clamp(_zoomFactor * (float)Math.Pow(.82f,
                        scroll * ScrollStep / 8f),
                        .06f, 8f);
                }
                if (_firstPersonNow && FirstPerson) {
                    FollowFirstPerson();
                    if (inputAllowed && (_freeLook || leftPressed)) {
                        _lookYaw += InputService.GetAxis("Mouse X") * Sensitivity;
                        _lookPitch = Clamp(_lookPitch - InputService.GetAxis("Mouse Y") * Sensitivity,
                            -85f, 85f);
                    }
                } else if (_nativeFollowCharacter != null) FollowNativeTarget();

                ApplyPose(camera);
                UpdateCharacterBillboards();
            } catch (Exception ex) {
                if (DateTime.UtcNow >= _warnAt) {
                    _warnAt = DateTime.UtcNow.AddSeconds(30);
                    SdkLog.Warn("BattleCamera", "战斗相机暂不可用：" + ex.Message);
                }
                Release();
            }
        }

        internal void ResetView() {
            ZoomOrbit = Unbounded = FirstPerson = false;
            _firstPersonNow = false;
            _zoomFactor = 1f;
            _fightView = null;
            Release();
        }

        private static float Clamp(float value, float minimum, float maximum) =>
            Math.Max(minimum, Math.Min(maximum, value));

        private Quaternion OrbitDelta() =>
            Quaternion.AngleAxis(_mapYaw, Vector3.up) *
            Quaternion.AngleAxis(_mapPitch, _originalRotation * Vector3.right);

        private Quaternion MapRotation() => OrbitDelta() * _originalRotation;

        private static Behaviour? FindBrain(BattleSceneController scene, Camera camera) {
            try {
                PropertyInfo? property = typeof(BattleSceneController).GetProperty("cinemachineBrain");
                if (property?.GetValue(scene) is Behaviour nativeBrain) return nativeBrain;
            } catch { /* Try the Unity component directly on a stripped build. */ }
            return camera.GetComponent("CinemachineBrain") as Behaviour;
        }

        private bool Acquire(BattleSceneController scene, Camera camera) {
            // Capture a real Cinemachine render camera, not Camera.main (which
            // can point at a different overlay camera in HybridCLR builds).
            if (!SafeTransformAccess.TryCameraTransform(camera, out Transform transform) ||
                !SafeTransformAccess.TryPosition(transform, out Vector3 eye) ||
                !SafeTransformAccess.TryRotation(transform, out Quaternion rotation)) return false;
            Behaviour? brain = FindBrain(scene, camera);
            if (brain == null) {
                if (DateTime.UtcNow >= _warnAt) {
                    _warnAt = DateTime.UtcNow.AddSeconds(20);
                    SdkLog.Warn("BattleCamera", "未找到战斗相机的 CinemachineBrain，已跳过镜头接管");
                }
                return false;
            }
            float fov = camera.fieldOfView;
            bool orthographic = camera.orthographic;
            float orthoSize = camera.orthographicSize;
            bool brainEnabled = brain.enabled;
            Vector3 forward = rotation * Vector3.forward;
            float distance = forward.y < -.025f ? -eye.y / forward.y : 30f;
            distance = Clamp(distance, 4f, 100f);
            _baseDistance = distance;
            _originalPosition = eye;
            _originalRotation = rotation;
            // Match the legacy MOD: orbit around the actual authored map
            // movement center, not the ground-ray intersection of the camera.
            // Preserve the initial framing by retaining the original offset.
            try { _pivot = scene.mapRangeManage != null
                ? scene.mapRangeManage.moveCenter : eye + forward * distance; }
            catch { _pivot = eye + forward * distance; }
            _originalOrbitOffset = eye - _pivot;
            _mapYaw = _mapPitch = 0f;
            _originalOrthoSize = orthoSize;
            _originalFov = fov;
            _originalOrthographic = orthographic;
            _firstPersonFov = Clamp(fov, 8f, 120f);
            _zoomFactor = 1f;
            _firstPersonNow = false;
            _firstPersonLookInitialized = false;
            CalibrateNativeFocus();
            // A fight scene temporarily switches to a cinematic virtual cam.
            // Resume the exact board view only in that same live scene.
            if (_fightView.HasValue && _fightView.Value.Scene == scene) {
                SavedBoardView saved = _fightView.Value;
                _originalPosition = saved.OriginalPosition;
                _originalRotation = saved.OriginalRotation;
                _pivot = saved.Pivot;
                _originalOrbitOffset = saved.OriginalOrbitOffset;
                _nativePivotOffset = saved.NativePivotOffset;
                _baseDistance = saved.BaseDistance;
                _zoomFactor = saved.ZoomFactor;
                _mapYaw = saved.MapYaw;
                _mapPitch = saved.MapPitch;
                _lookYaw = saved.LookYaw;
                _lookPitch = saved.LookPitch;
                _originalOrthoSize = saved.OriginalOrthoSize;
                _originalFov = saved.OriginalFov;
                _firstPersonFov = saved.FirstPersonFov;
                _originalOrthographic = saved.OriginalOrthographic;
                _firstPersonNow = saved.FirstPerson && FirstPerson;
                _firstPersonLookInitialized = saved.FirstPersonLookInitialized;
            }
            _fightView = null;
            _originalMouseControl = GameSettings.MouseControl;
            _originalBrainEnabled = brainEnabled;
            _ownedBrain = brain;
            _ownedScene = scene;
            _owned = camera;
            // Disable only the brain driving this render camera. Without this,
            // its LateUpdate overwrites every rotation/zoom from our panel.
            brain.enabled = false;
            GameSettings.MouseControl = false;
            _active = true;
            return true;
        }

        private void SuspendForFight() {
            if (_fightVisibleSince < 0f) {
                _fightVisibleSince = Time.realtimeSinceStartup;
                if (_active && _ownedScene != null) {
                    _fightView = new SavedBoardView {
                        Scene = _ownedScene, OriginalPosition = _originalPosition,
                        OriginalRotation = _originalRotation, Pivot = _pivot,
                        OriginalOrbitOffset = _originalOrbitOffset,
                        NativePivotOffset = _nativePivotOffset,
                        BaseDistance = _baseDistance, ZoomFactor = _zoomFactor,
                        MapYaw = _mapYaw, MapPitch = _mapPitch,
                        LookYaw = _lookYaw, LookPitch = _lookPitch,
                        OriginalOrthoSize = _originalOrthoSize, OriginalFov = _originalFov,
                        OriginalOrthographic = _originalOrthographic,
                        FirstPerson = _firstPersonNow, FirstPersonLookInitialized = _firstPersonLookInitialized,
                        FirstPersonFov = _firstPersonFov
                    };
                }
            }
            // Wait until the fight overlay covers the board before handing
            // back the camera; otherwise native lens values flash onscreen.
            if (_active && Time.realtimeSinceStartup - _fightVisibleSince >= .8f)
                Release(preserveFightView: true);
        }

        private void ApplyPose(Camera camera) {
            if (!_active) return;
            Quaternion rotation = _firstPersonNow
                ? Quaternion.Euler(_lookPitch, _lookYaw, 0f) : MapRotation();
            Vector3 position = _firstPersonNow ? _pivot :
                _pivot + OrbitDelta() * _originalOrbitOffset;
            camera.orthographic = !_firstPersonNow && _originalOrthographic;
            if (_firstPersonNow) camera.fieldOfView = _firstPersonFov;
            else if (_originalOrthographic)
                camera.orthographicSize = Clamp(_originalOrthoSize * _zoomFactor, .12f, 1200f);
            else {
                float half = Clamp(_originalFov, 5f, 170f) * Mathf.Deg2Rad * .5f;
                float fov = 2f * Mathf.Atan(Mathf.Tan(half) * _zoomFactor) * Mathf.Rad2Deg;
                camera.fieldOfView = Clamp(fov, 8f, 150f);
            }
            if (!SafeTransformAccess.TryCameraTransform(camera, out Transform transform) ||
                !SafeTransformAccess.TrySetPosition(transform, position) ||
                !SafeTransformAccess.TrySetRotation(transform, rotation))
                throw new InvalidOperationException("战斗相机位置或旋转写入失败");
        }

        private static bool SettlementShowing() {
            try {
                if (!UIManager.hasInstance) return false;
                // BattleSettlementPanel is the actual match-end screen.
                // BattleSettlement and SinglePlayerSettlement are different
                // internal concepts and must not hide the camera controls.
                return UIManager.inst.currentPanel is BattleSettlementPanel;
            } catch { return false; }
        }

        private static bool PointerOverInteractiveControl() {
            try {
                GObject? target = GRoot.inst?.touchTarget;
                for (int depth = 0; target != null && depth < 32; depth++, target = target.parent) {
                    if (target is GButton || target is GList || target is GTextInput ||
                        target is GComboBox) return true;
                    // Images/Loaders are not themselves interactive controls.
                    // In particular, a monster or hero sprite must not block
                    // the start of a map drag.
                }
            } catch { /* Treat a disappearing UI node as non-interactive. */ }
            return false;
        }

        private static bool PointerOverScrollableUi() {
            try {
                for (GObject? obj = GRoot.inst?.touchTarget; obj != null; obj = obj.parent) {
                    if (obj is GList || obj is GScrollBar) return true;
                    if (obj is GComponent component && component.scrollPane != null) return true;
                    // Some native card/quick-chat panels implement mouse-wheel
                    // navigation without creating an actual ScrollPane.
                    string kind = obj.GetType().Name;
                    string label = obj.name ?? "";
                    if (kind.IndexOf("Discard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        kind.IndexOf("Expression", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        kind.IndexOf("QuickPhrase", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        label.IndexOf("Discard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        label.IndexOf("Expression", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        label.IndexOf("QuickPhrase", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            } catch { /* a popup can be disposed while changing scenes */ }
            return false;
        }

        private static bool BattleSceneActive() {
            BattleSceneController scene = BattleSceneController.inst;
            return scene != null && GameLogicManager.inst.battle != null;
        }

        private static bool FightOverlayVisible() {
            FightWindow fight = UIManager.inst.Fight;
            return fight is { isShowing: true };
        }

        // FightWindow.step: 0=idle, 1=challenge/confirmation,
        // 2=showtime, 3=cards, 4=dice, 5=choice, 6=result.
        // The window opens BEFORE a fight starts. Handing Cinemachine back
        // on window visibility alone resets the user's view prematurely.
        private static bool FightCombatActive() {
            try {
                FightWindow fight = UIManager.inst.Fight;
                return fight != null && fight.isShowing &&
                    fight.contentPane is UIFightWindow pane &&
                    pane.step != null && pane.step.selectedIndex >= 2;
            } catch { return false; }
        }

        internal void Release(bool preserveFightView = false) {
            bool sameBattle = GameLogicManager.hasInstance && _ownedScene != null &&
                _ownedScene == BattleSceneController.inst;
            if (_active) {
                if (sameBattle) RestoreCharacterBillboards();
                else ForgetCharacterBillboards();
                // The Unity camera/brain can survive beyond the HybridCLR
                // BattleSceneController. Always try restoring them, including
                // when the logic singleton has already been disposed.
                try {
                    if (_owned != null) {
                        _owned.orthographic = _originalOrthographic;
                        _owned.orthographicSize = _originalOrthoSize;
                        _owned.fieldOfView = _originalFov;
                        if (!_originalBrainEnabled &&
                            SafeTransformAccess.TryCameraTransform(_owned, out Transform transform)) {
                            SafeTransformAccess.TrySetPosition(transform, _originalPosition);
                            SafeTransformAccess.TrySetRotation(transform, _originalRotation);
                        }
                    }
                    if (_ownedBrain != null) _ownedBrain.enabled = _originalBrainEnabled;
                } catch (Exception e) {
                    SdkLog.Warn("BattleCamera", "恢复原版镜头状态失败：" + e.Message);
                }
                // MouseControl is a static game setting, not a scene object.
                // Restore it even after battle teardown to avoid disabling
                // native mouse control in the lobby.
                try { GameSettings.MouseControl = _originalMouseControl; }
                catch (Exception e) {
                    SdkLog.Warn("BattleCamera", "恢复原版鼠标设置失败：" + e.Message);
                }
            }
            _owned = null;
            _ownedScene = null;
            _ownedBrain = null;
            _active = false;
            _firstPersonNow = false;
            _freeLook = false;
            _firstPersonLookInitialized = false;
            _panning = _rotating = false;
            ResetNativeFocusTracking();
            if (!preserveFightView) _fightView = null;
        }

        internal void OnSceneChanged() {
            // Restore a still-live original brain before invalidating cached
            // references. Never dereference a destroyed native scene object.
            Release();
            _fightView = null;
            _fightVisibleSince = -1f;
            CesiumLoader.SDK.Cameras.CameraService.InvalidateCaches();
        }

        public void Dispose() => Release();
    }
}
