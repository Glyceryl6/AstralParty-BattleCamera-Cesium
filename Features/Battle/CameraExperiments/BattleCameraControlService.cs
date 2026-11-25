using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BattleCamera.Framework.Unity;
using Core;
using AstralProbe.Input;
using CesiumLoader.SDK.Cameras;
using CesiumLoader.SDK.Inputs;
using CesiumLoader.SDK.Logging;
using CesiumLoader.SDK.UserInterface;
using Cinemachine;
using Core.Mark;
using Core.Scene;
using Core.Unit;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace BattleCamera.Features.Battle.CameraExperiments {
    /// <summary>保留游戏 Cinemachine 的选角、跟随和过渡，只在它输出后调整观察视角。</summary>
    internal sealed partial class BattleCameraControlService : IDisposable {
        private readonly Dictionary<Transform, Quaternion> _originalRotations = new Dictionary<Transform, Quaternion>();
        private const int MaxBillboards = 80;

        private Camera? _owned;
        private BattleSceneController? _ownedScene;
        private CinemachineBrain? _ownedBrain;
        private bool _active, _originalMouseControl, _originalOrthographic;
        private bool _nativePoseValid;
        private Vector3 _nativeEye, _nativePivot;
        private Quaternion _nativeRotation;
        private float _nativeFov, _nativeOrthoSize, _nativeDistance = 30f;
        private float _zoomFactor = 1f;
        private float _mapYaw, _mapPitch;
        private bool _customOrbit, _orthographic;
        private float _lookYaw, _lookPitch, _firstPersonFov = 60f;
        private bool _firstPersonNow, _firstPersonLookInitialized, _freeLook;
        private Vector3 _firstPersonEye;
        private bool _panning, _rotating;
        private Vector2 _lastPanPointer;
        private float _visibleHalfHeight = 10f, _viewYaw, _viewPitch = 60f;
        private Vector3 _displayPivot;
        // 战斗演出使用独立的 PK 相机；保存的是最后一帧棋盘相机输出。
        private bool _lastViewValid, _fightViewHeld;
        private Vector3 _lastViewEye;
        private Quaternion _lastViewRotation;
        private bool _lastViewOrtho;
        private float _lastViewFov, _lastViewSize;
        private HotkeyChord _freeLookKey;
        private DateTime _warnAt = DateTime.MinValue;
        private DateTime _retryAt = DateTime.MinValue;

        internal bool Enabled { get; set; }
        internal bool ZoomOrbit { get; set; }
        internal bool Unbounded { get; set; }
        internal bool FirstPerson { get; set; }
        internal float EyeHeight { get; set; } = 2.65f;
        internal float Sensitivity { get; set; } = 2f;
        internal float ScrollStep { get; set; } = 8f;
        internal float PanSpeed { get; set; } = 2f;
        internal bool Active => _active;
        internal bool InBattle => Enabled && GameLogicManager.hasInstance && BattleSceneActive() && !SettlementShowing();

        internal void Configure(string freeLook) => _freeLookKey = HotkeyChord.Parse(freeLook);
        internal bool GetOption(int index) => index == 0 ? ZoomOrbit : index == 1 ? Unbounded :
            index == 2 ? FirstPerson : index == 3 && _orthographic;

        internal void SetOption(int index, bool value) {
            switch (index) {
                case 0:
                    ZoomOrbit = value;
                    if (!value) {
                        _zoomFactor = 1f; _customOrbit = false; _orthographic = _originalOrthographic;
                        if (!Unbounded) ReturnToNative();
                    }
                    break;
                case 1:
                    Unbounded = value;
                    if (!value && !ZoomOrbit) ReturnToNative();
                    break;
                case 2:
                    FirstPerson = value;
                    if (!value) LeaveFirstPerson();
                    break;
                case 3:
                    if (!InBattle || FightCombatActive()) return;
                    ZoomOrbit = true;
                    try { if (EnsureAcquired()) _orthographic = value; }
                    catch (Exception ex) { Fail(ex); }
                    break;
            }
        }

        internal float GetParameter(int index) => index == 0 ? Sensitivity : index == 1 ? PanSpeed : index == 2 ? ScrollStep : EyeHeight;
        internal void ChangeParameter(int index, int direction) {
            float delta = direction < 0 ? -1f : 1f;
            switch (index) {
                case 0: Sensitivity = Clamp(Sensitivity + delta * .25f, .25f, 8f); break;
                case 1: PanSpeed = Clamp(PanSpeed + delta * .25f, .25f, 12f); break;
                case 2: ScrollStep = Clamp(ScrollStep + delta, 1f, 40f); break;
                case 3: EyeHeight = Clamp(EyeHeight + delta * .25f, .5f, 10f); break;
            }
        }

        private void LeaveFirstPerson() {
            _firstPersonNow = false;
            _freeLook = false;
            _firstPersonLookInitialized = false;
            _pressedPortrait = null;
        }

        internal void PanelAction(int index) {
            if (!InBattle || FightCombatActive()) return;
            try {
                if (index == 0 && !FirstPerson) return;
                if (!EnsureAcquired()) return;
                if (index == 0) {
                    if (_firstPersonNow) LeaveFirstPerson();
                    else {
                        _firstPersonNow = true;
                        _firstPersonLookInitialized = false;
                        _firstPersonFov = Clamp(_nativeFov, 8f, 120f);
                        FollowFirstPerson();
                    }
                    return;
                }
                // 预设在棋盘模式下生效；第一人称独立保存，不覆盖棋盘的观察点和缩放。
                LeaveFirstPerson();
                ZoomOrbit = true;
                switch (index) {
                    case 1: SetView(0f, 90f); break; // 俯视
                    case 2: SetView(0f, 0f); break;  // 前视（沿 +Z）
                    case 3: SetView(-90f, 0f); break; // 右侧视（从 +X 朝向原点）
                    case 4: _customOrbit = false; _orthographic = _originalOrthographic; break;
                }
            } catch (Exception ex) { Fail(ex); }
        }

        private void SetView(float yaw, float pitch) {
            _customOrbit = _orthographic = true;
            _mapYaw = yaw;
            _mapPitch = pitch;
        }

        internal void Tick(bool pointerOverPanel = false) {
            if (!InBattle) { Release(); return; }
            if (!ZoomOrbit && !Unbounded && !_firstPersonNow) { Release(); return; }
            if (FightCombatActive()) {
                // 不解除订阅、不恢复原版镜头。战斗中地图相机可能停止渲染，
                // 但它的最后一帧、缩放和手动视角必须保留。
                _panning = _rotating = false;
                _pressedPortrait = null;
                if (_active && BattleSceneController.inst != _ownedScene) Release();
                else if (_active && _lastViewValid) _fightViewHeld = true;
                return;
            }
            try {
                if (!EnsureAcquired()) return;
                bool blockedByWindow = UiService.IsAnyWindowOpen() && !FightOverlayVisible() && !IsMonsterSelectionShowing();
                if (blockedByWindow) { _panning = _rotating = false; _pressedPortrait = null; return; }
                bool inputAllowed = !pointerOverPanel && !PointerOverInteractiveControl();
                if (_firstPersonNow && _freeLookKey.Pressed()) _freeLook = !_freeLook;
                if (!InputService.IsMouseButtonHeld(0)) _panning = false;
                if (!InputService.IsMouseButtonHeld(1)) _rotating = false;
                if (InputService.IsMouseButtonPressed(0)) {
                    bool onPortrait = BeginPortraitPress(pointerOverPanel);
                    _panning = inputAllowed && !onPortrait && !_firstPersonNow &&
                        (ZoomOrbit || Unbounded) && !MarkInputConsume.IsConsumed();
                    if (_panning && !InputService.TryGetMousePosition(out _lastPanPointer)) _panning = false;
                }
                CheckPortraitRelease(pointerOverPanel);
                if (InputService.IsMouseButtonPressed(1))
                    _rotating = inputAllowed && ZoomOrbit && !_firstPersonNow && !MarkInputConsume.IsConsumed();
                // 手动观察期间，方向键只平移观察点，不重新开启自动定位。
                if (_manualCenter && !_firstPersonNow && inputAllowed && GameSettings.KeyControl)
                    PanBoardFromKeyboard();
                if (_rotating && InputService.IsMouseButtonHeld(1)) {
                    if (!_customOrbit) { _mapYaw = _viewYaw; _mapPitch = _viewPitch; _customOrbit = true; }
                    _mapYaw = WrapAngle(_mapYaw + InputService.GetAxis("Mouse X") * Sensitivity);
                    _mapPitch = Clamp(_mapPitch - InputService.GetAxis("Mouse Y") * Sensitivity, 5f, 89.5f);
                }
                if (_panning && InputService.IsMouseButtonHeld(0) &&
                    InputService.TryGetMousePosition(out Vector2 pointer)) {
                    Vector2 delta = pointer - _lastPanPointer;
                    _lastPanPointer = pointer;
                    if (delta.sqrMagnitude > .01f) PanBoard(delta);
                }
                float scroll = inputAllowed && !PointerOverScrollableUi() ? InputService.GetMouseScroll() : 0f;
                if (Math.Abs(scroll) > .001f) {
                    if (_firstPersonNow) _firstPersonFov = Clamp(_firstPersonFov - scroll * ScrollStep, 8f, 120f);
                    else if (ZoomOrbit) _zoomFactor = Clamp(_zoomFactor * (float)Math.Pow(.82f, scroll * ScrollStep / 8f), .06f, 8f);
                }
                if (_firstPersonNow && FirstPerson && inputAllowed && (_freeLook || InputService.IsMouseButtonHeld(0))) {
                    _lookYaw = WrapAngle(_lookYaw + InputService.GetAxis("Mouse X") * Sensitivity);
                    _lookPitch = Clamp(_lookPitch - InputService.GetAxis("Mouse Y") * Sensitivity, -85f, 85f);
                }
            } catch (Exception ex) { Fail(ex); }
        }

        internal void ResetView() {
            ZoomOrbit = Unbounded = FirstPerson = false;
            Release();
        }

        private bool EnsureAcquired() {
            BattleSceneController scene = BattleSceneController.inst;
            Camera camera = scene.mainCamera;
            if (camera == null) { Release(); return false; }
            if (_active && (scene != _ownedScene || camera != _owned)) Release();
            if (_active) return true;
            if (DateTime.UtcNow < _retryAt) return false;
            CinemachineBrain brain = scene.cinemachineBrain;
            if (brain == null || brain.ActiveVirtualCamera == null) return false;
            _ownedScene = scene;
            _owned = camera;
            _ownedBrain = brain;
            _originalMouseControl = GameSettings.MouseControl;
            _originalOrthographic = CameraService.GetOrthographic(camera);
            ResetBoardSettings();
            _orthographic = _originalOrthographic;
            // 不禁用 Brain，不改虚拟相机优先级或 Follow，原版头像点击仍直接驱动原版运镜。
            try {
                _active = true;
                SubscribeCameraUpdated();
                GameSettings.MouseControl = false;
                CaptureNativePose(brain);
                return true;
            } catch (Exception ex) { Fail(ex); return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void SubscribeCameraUpdated() => CinemachineCore.CameraUpdatedEvent.AddListener(OnNativeCameraUpdated);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void UnsubscribeCameraUpdated() => CinemachineCore.CameraUpdatedEvent.RemoveListener(OnNativeCameraUpdated);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void CaptureNativePose(CinemachineBrain brain) {
            // CurrentCameraState 是本帧虚拟相机混合后的输出，而不是上帧 Mod 写过的相机 Transform。
            Cinemachine.CameraState state = brain.CurrentCameraState;
            _nativeEye = state.FinalPosition;
            _nativeRotation = state.FinalOrientation;
            _nativeFov = Clamp(state.Lens.FieldOfView, 5f, 170f);
            _nativeOrthoSize = Math.Max(.12f, state.Lens.OrthographicSize);
            Vector3 forward = _nativeRotation * Vector3.forward;
            float planeY = GameLogicManager.inst.battle?.mapCharacterOffsetHeight ?? 0f;
            float distance = forward.y < -.001f ? (planeY - _nativeEye.y) / forward.y : 30f;
            if (float.IsNaN(distance) || float.IsInfinity(distance) || distance <= .01f) distance = 30f;
            _nativeDistance = distance;
            _nativePivot = _nativeEye + forward * distance;
            if (!_nativePoseValid) _displayPivot = _nativePivot;
            _nativePoseValid = true;
        }

        private void OnNativeCameraUpdated(CinemachineBrain brain) {
            if (!_active || brain != _ownedBrain || _owned == null) return;
            try {
                if (!InBattle || BattleSceneController.inst != _ownedScene) { Release(); return; }
                CaptureNativePose(brain);
                if (FightCombatActive() && _lastViewValid) {
                    // 只写回棋盘 mainCamera，不接管 directorManager 的 PKMainCamera。
                    // Brain 可能在 mainCamera.enabled=false 时继续更新。
                    _fightViewHeld = true;
                    WriteCamera(_owned, _lastViewEye, _lastViewRotation, _lastViewOrtho,
                        _lastViewFov, _lastViewSize);
                    return;
                }
                if (_fightViewHeld) {
                    _fightViewHeld = false;
                    // 自动定位模式从战斗前的观察点平滑接回原版运镜。
                    // 手动平移和第一人称的状态在整个战斗期间保持不变。
                    if (!_manualCenter && !_firstPersonNow) BeginBoardReturn(_displayPivot);
                }
                // 回合切换、原版虚拟相机切换、freeObject 移动均不结束手动观察。
                ApplyPose(_owned);
                if (_firstPersonNow || _customOrbit) UpdateCharacterBillboards();
                else RestoreCharacterBillboards();
            } catch (Exception ex) { Fail(ex); }
        }

        // 角色朝向与恢复逻辑集中在主文件，避免分部文件遗漏造成方法未定义。
        private void UpdateCharacterBillboards() {
            Camera? camera = _owned;
            if (!_active || !GameLogicManager.hasInstance ||
                !SafeTransformAccess.TryCameraTransform(camera, out Transform? cameraTransform) || cameraTransform == null ||
                !SafeTransformAccess.TryRotation(cameraTransform, out Quaternion viewRotation)) return;
            VisitLiveSprites(sprite => {
                if (!_originalRotations.ContainsKey(sprite)) {
                    // 未能保存原朝向时不要修改，避免退出 Mod 后无法恢复。
                    if (!SafeTransformAccess.TryRotation(sprite, out Quaternion before)) return;
                    _originalRotations.Add(sprite, before);
                }
                // Never rotate the gameplay Character root: only its visual child.
                SafeTransformAccess.TrySetRotation(sprite, viewRotation);
            });
        }

        private void RestoreCharacterBillboards() {
            if (_originalRotations.Count == 0) return;
            foreach (var pair in _originalRotations) {
                if (pair.Key != null) SafeTransformAccess.TrySetRotation(pair.Key, pair.Value);
            }
            _originalRotations.Clear();
        }

        private void ForgetCharacterBillboards() => _originalRotations.Clear();

        private static void VisitLiveSprites(Action<Transform> action) {
            if (!GameLogicManager.hasInstance) return;
            BattleLogic? battle = GameLogicManager.inst.battle;
            if (battle == null) return;
            int count = Math.Min(MaxBillboards, battle.PlayerDatas.Count);
            for (int i = 0; i < count; i++) {
                Character? character = battle.PlayerDatas[i]?.CharacterInst;
                if (character == null || !SafeTransformAccess.TryCharacterTransform(character, out Transform? actor) || actor == null ||
                    !SafeTransformAccess.TryFirstChild(actor, out Transform? visual) || visual == null) continue;
                action(visual);
            }
        }

        private void ApplyPose(Camera camera) {
            if (!_nativePoseValid) return;
            if (_firstPersonNow && FirstPerson && FollowFirstPerson()) {
                WriteCamera(camera, _firstPersonEye, ViewRotation(_lookYaw, _lookPitch), false, _firstPersonFov, _nativeOrthoSize);
                return;
            }
            _displayPivot = ResolveBoardPivot(out float heldWeight);
            Quaternion baseRotation = BlendBoardRotation(_nativeRotation, _heldBaseRotation, heldWeight);
            float baseDistance = BlendBoardValue(_nativeDistance, _heldBaseDistance, heldWeight);
            float baseFov = BlendBoardValue(_nativeFov, _heldBaseFov, heldWeight);
            float baseOrthoSize = BlendBoardValue(_nativeOrthoSize, _heldBaseOrthoSize, heldWeight);
            // 保存实际使用的基准参数，连续拖动或过渡途中再拖动均从当前画面接续。
            _boardBaseRotation = baseRotation;
            _boardBaseDistance = baseDistance;
            _boardBaseFov = baseFov;
            _boardBaseOrthoSize = baseOrthoSize;
            _boardBaseValid = true;
            Vector3 forward = baseRotation * Vector3.forward;
            float yaw = (float)(Math.Atan2(forward.x, forward.z) * 180 / Math.PI);
            float pitch = (float)(Math.Asin(Clamp(-forward.y, -1f, 1f)) * 180 / Math.PI);
            if (Math.Abs(forward.y) > .9999f) {
                Vector3 right = baseRotation * Vector3.right;
                yaw = (float)(Math.Atan2(-right.z, right.x) * 180 / Math.PI);
            }
            _viewYaw = _customOrbit ? _mapYaw : yaw;
            _viewPitch = _customOrbit ? _mapPitch : pitch;
            Quaternion rotation = _customOrbit ? ViewRotation(_viewYaw, _viewPitch) : baseRotation;
            bool orthographic = ZoomOrbit ? _orthographic : _originalOrthographic;
            float factor = ZoomOrbit ? _zoomFactor : 1f;
            float nativeHalfHeight = _originalOrthographic ? baseOrthoSize :
                baseDistance * (float)Math.Tan(baseFov * Math.PI / 360);
            float fov = _originalOrthographic && !orthographic
                ? Clamp((float)(2 * Math.Atan(nativeHalfHeight / baseDistance) * 180 / Math.PI), 5f, 170f)
                : baseFov;
            // 正交用尺寸缩放，透视沿视线推进/拉远；观察点始终位于光轴上。
            float distance = orthographic ? baseDistance : baseDistance * factor;
            float far = CameraService.GetFarClipPlane(camera);
            float near = CameraService.GetNearClipPlane(camera);
            if (far > near && !orthographic && factor != 1f)
                distance = Clamp(distance, Math.Max(.1f, near * 2f), Math.Max(near * 2f, far * .8f));
            float size = Clamp(nativeHalfHeight * factor, .12f, 1200f);
            _visibleHalfHeight = orthographic ? size : distance * (float)Math.Tan(fov * Math.PI / 360);
            Vector3 eye = _displayPivot - (rotation * Vector3.forward) * distance;
            WriteCamera(camera, eye, rotation, orthographic, fov, orthographic ? size : baseOrthoSize);
        }

        private void WriteCamera(Camera camera, Vector3 eye, Quaternion rotation, bool ortho, float fov, float size) {
            if (!CameraService.SetOrthographic(camera, ortho) || !CameraService.SetFieldOfView(camera, fov) ||
                !CameraService.SetOrthographicSize(camera, size) || !CameraService.SetPosition(camera, eye) ||
                !CameraService.SetRotation(camera, rotation))
                throw new InvalidOperationException("战斗相机位姿或镜头参数写入失败");
            // 只有完整写入成功才更新快照，避免保存半更新的镜头。
            _lastViewEye = eye;
            _lastViewRotation = rotation;
            _lastViewOrtho = ortho;
            _lastViewFov = fov;
            _lastViewSize = size;
            _lastViewValid = true;
        }

        private static float Clamp(float value, float minimum, float maximum) => Math.Max(minimum, Math.Min(maximum, value));
        private static float WrapAngle(float value) => (value % 360f + 540f) % 360f - 180f;
        // 纯托管 yaw × pitch，避免 Quaternion.Euler 原生入口被裁剪，也不会产生滚转。
        private static Quaternion ViewRotation(float yaw, float pitch) {
            double y = yaw * Math.PI / 360, p = pitch * Math.PI / 360;
            float sy = (float)Math.Sin(y), cy = (float)Math.Cos(y), sp = (float)Math.Sin(p), cp = (float)Math.Cos(p);
            return new Quaternion(cy * sp, sy * cp, -sy * sp, cy * cp);
        }

        private void PanBoard(Vector2 delta) {
            double yaw = _viewYaw * Math.PI / 180;
            Vector3 right = new Vector3((float)Math.Cos(yaw), 0f, -(float)Math.Sin(yaw));
            Vector3 up = new Vector3((float)Math.Sin(yaw), 0f, (float)Math.Cos(yaw));
            float height = 720f;
            try { height = Math.Max(1, RawScreenHeight()); } catch (Exception) { }
            float units = 2f * Math.Max(.12f, _visibleHalfHeight) / height * (PanSpeed / 2f);
            float tilt = Math.Max(.2f, (float)Math.Abs(Math.Sin(_viewPitch * Math.PI / 180)));
            if (!_manualCenter) {
                _manualPivot = _displayPivot;
                RememberBoardBase();
            }
            _manualCenter = true;
            _returnPending = false;
            _returnOffset = Vector3.zero;
            _manualPivot -= (right * delta.x + up * (delta.y / tilt)) * units;
        }
        private void PanBoardFromKeyboard() {
            float x = GameSettings.GetAxis("Horizontal"), y = GameSettings.GetAxis("Vertical");
            if (Math.Abs(x) <= .001f && Math.Abs(y) <= .001f) return;
            float dt;
            try { dt = Clamp(RawDeltaTime(), 0f, .1f); } catch (Exception) { return; }
            double yaw = _viewYaw * Math.PI / 180;
            Vector3 right = new Vector3((float)Math.Cos(yaw), 0f, -(float)Math.Sin(yaw));
            Vector3 forward = new Vector3((float)Math.Sin(yaw), 0f, (float)Math.Cos(yaw));
            _manualPivot += (right * x + forward * y) * (60f * dt * PanSpeed / 2f);
        }
        [MethodImpl(MethodImplOptions.NoInlining)] private static float RawDeltaTime() => Time.deltaTime;
        [MethodImpl(MethodImplOptions.NoInlining)] private static int RawScreenHeight() => Screen.height;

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
        // step=2 已进入开场演出，实际 PK 平台的生命周期还需参考 fightStatus。
        // 此状态仅用于保持棋盘输出和暂停地图输入，不用于释放相机。
        private static bool FightCombatActive() {
            try {
                if (GameLogicManager.hasInstance && GameLogicManager.inst.fight?.fightStatus == true) return true;
                if (!UIManager.hasInstance) return false;
                FightWindow fight = UIManager.inst.Fight;
                return fight != null && fight.isShowing &&
                    fight.contentPane is UIFightWindow pane &&
                    pane.step != null && pane.step.selectedIndex >= 2;
            } catch { return false; }
        }

        private void ResetBoardSettings() {
            _zoomFactor = 1f;
            _customOrbit = false;
            _mapYaw = _mapPitch = 0f;
            _manualCenter = false;
            _returnPending = false;
            _returnStarted = DateTime.MinValue;
            _returnOffset = Vector3.zero;
            _boardBaseValid = false;
            _pressedPortrait = null;
            LeaveFirstPerson();
        }

        private void Fail(Exception ex) {
            if (DateTime.UtcNow >= _warnAt) {
                _warnAt = DateTime.UtcNow.AddSeconds(30);
                SdkLog.Warn("BattleCamera", "战斗相机暂不可用，已交还原版：" + ex.Message);
            }
            _retryAt = DateTime.UtcNow.AddSeconds(5);
            Release();
        }

        internal void Release() {
            // 先停止回调，再恢复镜头，避免卸载后继续写已销毁的相机。
            if (_ownedBrain != null || _active) {
                try { UnsubscribeCameraUpdated(); }
                catch (Exception ex) { SdkLog.Warn("BattleCamera", "移除相机回调失败：" + ex.Message); }
            }
            bool wasActive = _active;
            _active = false;
            try { RestoreCharacterBillboards(); } catch (Exception) { ForgetCharacterBillboards(); }
            if (wasActive) {
                try {
                    if (_owned != null) {
                        CameraService.SetOrthographic(_owned, _originalOrthographic);
                        if (_nativePoseValid) {
                            CameraService.SetFieldOfView(_owned, _nativeFov);
                            CameraService.SetOrthographicSize(_owned, _nativeOrthoSize);
                            CameraService.SetPosition(_owned, _nativeEye);
                            CameraService.SetRotation(_owned, _nativeRotation);
                        }
                    }
                } catch (Exception ex) { SdkLog.Warn("BattleCamera", "恢复镜头失败：" + ex.Message); }
                try { GameSettings.MouseControl = _originalMouseControl; } catch (Exception) { }
            }
            _owned = null; _ownedScene = null; _ownedBrain = null;
            _nativePoseValid = _lastViewValid = _fightViewHeld = false;
            _panning = _rotating = false;
            ResetBoardSettings();
        }

        internal void OnSceneChanged() {
            Release();
            _retryAt = DateTime.MinValue;
            CameraService.InvalidateCaches();
        }
        public void Dispose() => Release();
    }
}
