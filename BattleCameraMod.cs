using AstralProbe.Features.Battle.CameraExperiments;
using AstralProbe.Features.Battle.CameraExperiments.Configuration;
using BattleCamera.Framework.Settings;
using CesiumLoader.SDK.Mods;
using UnityEngine.SceneManagement;
using BattleCameraControlService = BattleCamera.Features.Battle.CameraExperiments.BattleCameraControlService;

namespace BattleCamera {
    /// <summary>常驻战斗相机，仅快捷键通过原版按键设置保存。</summary>
    public sealed class BattleCameraMod : ModBase {
        private readonly BattleCameraConfiguration _keys = new BattleCameraConfiguration();
        private BattleCameraControlService? _camera;
        private NativeHotkeyGroup? _hotkeys;

        public override string Name => "BattleCamera";
        public override string Version => "0.2.0";
        public override string Description => "战斗相机：常驻镜头控制，原版按键设置";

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
            if (_hotkeys?.Capturing != true) _camera?.Tick();
        }

        public override void OnSceneLoaded(Scene scene, LoadSceneMode mode) => ClearScene();
        public override void OnSceneUnloaded(Scene scene) => ClearScene();
        private void ClearScene() {
            _camera?.OnSceneChanged();
            _hotkeys?.OnSceneChanged();
        }

        public override void OnUnload() {
            if (Config != null) NativeHotkeyRegistry.UnregisterConfig(Config);
            _hotkeys?.Dispose();
            _hotkeys = null;
            _camera?.Dispose();
            _camera = null;
        }
    }
}
