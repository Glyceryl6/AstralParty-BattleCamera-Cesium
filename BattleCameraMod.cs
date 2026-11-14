using AstralProbe.Features.Battle.CameraExperiments;
using AstralProbe.Features.Battle.CameraExperiments.Configuration;
using BattleCamera.Framework.Settings;
using CesiumLoader.SDK.Mods;
using CesiumLoader.SDK.UserInterface;
using UI;
using UnityEngine.SceneManagement;
using BattleCameraControlService = BattleCamera.Features.Battle.CameraExperiments.BattleCameraControlService;

namespace BattleCamera {
    /// <summary>常驻战斗相机，仅快捷键通过原版按键设置保存。</summary>
    public sealed class BattleCameraMod : ModBase {
        private readonly BattleCameraConfiguration _keys = new BattleCameraConfiguration();
        private BattleCameraControlService? _camera;
        private NativeHotkeyGroup? _hotkeys;
        private BattleCameraPanel? _panel;

        public override string Name => "BattleCamera";
        public override string Version => "0.2.1";
        public override string Description => "战斗相机：常驻镜头控制、游戏内控制面板、原版快捷键设置";

        public override void OnLoad() => Log.Info("战斗相机已加载");

        public override void OnInitialize() {
            _camera = new BattleCameraControlService {
                Enabled = true,
                ZoomOrbit = true,
                Unbounded = true,
                FirstPerson = true
            };
            if (Config != null) {
                BattleCameraConfiguration.RegisterDefaults(Config);
                BattleCameraHotkeys.Register(Config, (_, _) => RefreshHotkeys());
                Config.SaveIfDirty();
            }
            _hotkeys = new NativeHotkeyGroup();
            _panel = new BattleCameraPanel {
                ReadSwitch = index => _camera?.GetOption(index) ?? false,
                OnSwitch = (index, enabled) => _camera?.SetOption(index, enabled),
                ReadValue = index => _camera?.GetParameter(index) ?? 0f,
                OnAdjust = (index, change) => _camera?.ChangeParameter(index, change),
                OnAction = index => _camera?.PanelAction(index),
                OnReset = () => _camera?.Release()
            };
            RefreshHotkeys();
        }

        // The only persistent settings are the five key assignments.
        public override void OnConfigChanged() => RefreshHotkeys();

        private void RefreshHotkeys() {
            if (_camera == null) return;
            if (Config != null) _keys.Reload(Config);
            _camera.Configure(_keys.FirstPersonShortcut, _keys.FreeLookShortcut,
                _keys.ResetShortcut, _keys.FocusSelfShortcut, _keys.FocusMonsterShortcut);
        }

        public override void OnUpdate() {
            _hotkeys?.Tick();
            bool panelVisible = _camera?.InBattle == true && UIManager.hasInstance &&
                !(UIManager.inst.Fight?.isShowing ?? false) && !UiService.IsAnyWindowOpen();
            _panel?.Tick(panelVisible);
            if (_hotkeys?.Capturing != true) _camera?.Tick(_panel?.ContainsPointer == true);
        }

        public override void OnSceneLoaded(Scene scene, LoadSceneMode mode) => ClearScene();
        public override void OnSceneUnloaded(Scene scene) => ClearScene();
        private void ClearScene() {
            _camera?.OnSceneChanged();
            _hotkeys?.OnSceneChanged();
            _panel?.Clear();
        }

        public override void OnUnload() {
            if (Config != null) NativeHotkeyRegistry.UnregisterConfig(Config);
            _hotkeys?.Dispose();
            _hotkeys = null;
            _panel?.Dispose();
            _panel = null;
            _camera?.Dispose();
            _camera = null;
        }
    }
}
