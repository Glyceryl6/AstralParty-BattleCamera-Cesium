using System;
using AstralProbe.Input;
using CesiumLoader.SDK.Cameras;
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
        private CameraState _saved;
        private bool _active;
        private bool _freeLook;
        private bool _firstPersonNow;
        private Vector3 _pivot;
        private float _yaw;
        private float _pitch;
        private float _distance = 30f;
        private float _lastDistance = 30f;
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
        internal bool InBattle => Enabled && GameLogicManager.hasInstance && BattleSceneActive();

        internal void Configure(string freeLook) => _freeLookKey = HotkeyChord.Parse(freeLook);

        internal bool GetOption(int index) => index == 0 ? ZoomOrbit :
            index == 1 ? Unbounded : index == 2 && FirstPerson;

        internal void SetOption(int index, bool value) {
            switch (index) {
                case 0: ZoomOrbit = value; break;
                case 1: Unbounded = value; break;
                case 2:
                    FirstPerson = value;
                    if (!value && _firstPersonNow) {
                        _firstPersonNow = false;
                        _freeLook = false;
                        _distance = Math.Max(2f, _lastDistance);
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
                _lastDistance = _distance;
                _distance = 1f;
            } else {
                _freeLook = false;
                _distance = Math.Max(2f, _lastDistance);
            }
        }

        internal void PanelAction(int index) {
            if (index != 0 || !FirstPerson || !InBattle || FightOverlayVisible()) return;
            try {
                Camera camera = CameraService.GetMainCamera();
                if (camera == null || !CameraService.IsCameraAlive(camera)) return;
                if (_owned != null && !ReferenceEquals(camera, _owned)) Release();
                if (!_active && !Acquire(camera)) return;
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
            if (!Enabled || !GameLogicManager.hasInstance ||
                !UIManager.hasInstance || !BattleSceneActive()) {
                Release();
                return;
            }
            if (FightOverlayVisible() || UiService.IsAnyWindowOpen()) return;
            try {
                Camera camera = CameraService.GetMainCamera();
                if (camera == null || !CameraService.IsCameraAlive(camera)) { Release(); return; }
                if (_owned != null && !ReferenceEquals(camera, _owned)) Release();
                bool toggleLook = _freeLookKey.Pressed() && _firstPersonNow;
                if (toggleLook) _freeLook = !_freeLook;
                // The game's own portrait buttons call CameraManager.MoveCameraToPlayer.
                // We only follow that selected Character; dragging the map cancels it.
                Character? portraitTarget = null;
                bool pointerOverPortrait = Input.GetMouseButton(0) && TryGetPortraitAtPointer(out portraitTarget);
                bool mapPointerHeld = !pointerOverPanel && !pointerOverPortrait &&
                    !Stage.isTouchOnUI && Input.GetMouseButton(0);
                if (mapPointerHeld) {
                    if (Input.GetMouseButtonDown(0)) CancelNativeFollow();
                    _nativeFocusSuppressed = true;
                    UpdateNativeFocusBaseline();
                    // With free movement disabled, release our camera override so
                    // the original FreeCameraObject can handle the map drag.
                    if (!Unbounded || _firstPersonNow) { Release(); _nativeFocusSuppressed = true; return; }
                } else {
                    if (Input.GetMouseButtonDown(0) && pointerOverPortrait && portraitTarget != null &&
                        !MarkInputConsume.IsConsumed()) {
                        _nativeFocusSuppressed = false;
                        StartNativeFollow(portraitTarget);
                    }
                    if (!_nativeFocusSuppressed) TrackNativeFocus();
                }

                float scroll = pointerOverPanel ? 0f : InputService.GetMouseScroll();
                bool rotate = !pointerOverPanel && ZoomOrbit && InputService.IsMouseButtonHeld(1);
                bool pan = !pointerOverPanel && Unbounded && !_firstPersonNow &&
                    InputService.IsMouseButtonHeld(0) && !Stage.isTouchOnUI;
                bool nativeFollow = HasNativeFollowTarget;
                if (!toggleLook && !rotate && !pan && Math.Abs(scroll) < .001f &&
                    !nativeFollow && !_active) return;
                if (!_active && !Acquire(camera)) return;

                if (rotate || (_firstPersonNow && _freeLook)) {
                    _yaw += InputService.GetAxis("Mouse X") * Sensitivity;
                    _pitch -= InputService.GetAxis("Mouse Y") * Sensitivity;
                    _pitch = Math.Max(-85f, Math.Min(85f, _pitch));
                }
                if (pan) {
                    // A map drag is the native gesture that releases automatic portrait focus.
                    CancelNativeFollow();
                    float deltaX = InputService.GetAxis("Mouse X") * PanSpeed;
                    float deltaY = InputService.GetAxis("Mouse Y") * PanSpeed;
                    double heading = _yaw * Math.PI / 180d;
                    _pivot.x += (float)(Math.Cos(heading) * -deltaX + Math.Sin(heading) * -deltaY);
                    _pivot.z += (float)(-Math.Sin(heading) * -deltaX + Math.Cos(heading) * -deltaY);
                }
                if (Math.Abs(scroll) >= .001f && ZoomOrbit && !_firstPersonNow)
                    _distance = Math.Max(1.5f, Math.Min(1200f, _distance - scroll * ScrollStep));
                if (_firstPersonNow && FirstPerson) FollowFirstPerson();
                else if (_nativeFollowCharacter != null) FollowNativeTarget();
                else if (_hasNativeFocusTarget) EaseToNativeFocus(_lastNativeFocusTarget);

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

        internal void ResetView() => Release();

        private bool Acquire(Camera camera) {
            _saved = CameraService.CaptureState(camera);
            if (!_saved.Valid || !CameraService.TryGetCenterRay(camera, out Vector3 eye, out Vector3 direction)) return false;
            _owned = camera;
            _pivot = eye + direction * 30f;
            _yaw = (float)(Math.Atan2(direction.x, direction.z) * 180d / Math.PI);
            _pitch = (float)(-Math.Asin(Math.Max(-1d, Math.Min(1d, direction.y))) * 180d / Math.PI);
            _distance = 30f;
            _active = true;
            _firstPersonNow = false;
            return true;
        }

        private void ApplyPose(Camera camera) {
            double yaw = _yaw * Math.PI / 180d;
            double pitch = _pitch * Math.PI / 180d;
            Vector3 forward = new Vector3((float)(Math.Sin(yaw) * Math.Cos(pitch)),
                (float)-Math.Sin(pitch), (float)(Math.Cos(yaw) * Math.Cos(pitch)));
            Vector3 position = _pivot - forward * _distance;
            if (_firstPersonNow && position.y < EyeHeight) position.y = EyeHeight;
            CameraService.SetPosition(camera, position);
            CameraService.SetEulerAngles(camera, new Vector3(_pitch, _yaw, 0f));
        }

        private static bool BattleSceneActive() {
            BattleSceneController scene = BattleSceneController.inst;
            return scene != null && GameLogicManager.inst.battle != null;
        }

        private static bool FightOverlayVisible() {
            FightWindow fight = UIManager.inst.Fight;
            return fight is { isShowing: true };
        }

        internal void Release() {
            if (_active && _owned != null && CameraService.IsCameraAlive(_owned) && GameLogicManager.hasInstance) {
                RestoreCharacterBillboards();
                CameraService.RestoreState(_owned, _saved);
            } else {
                ForgetCharacterBillboards();
            }
            _owned = null;
            _active = false;
            _firstPersonNow = false;
            _freeLook = false;
            ResetNativeFocusTracking();
        }

        internal void OnSceneChanged() {
            // Scene objects may have been destroyed: never dereference old handles.
            ForgetCharacterBillboards();
            _owned = null;
            _active = false;
            _firstPersonNow = false;
            _freeLook = false;
            ResetNativeFocusTracking();
            CameraService.InvalidateCaches();
        }

        public void Dispose() => Release();
    }
}
