using BattleCamera.Features.Battle.CameraExperiments;
using BattleCamera.Features.Battle.CameraExperiments.Configuration;
using BattleCamera.Framework.Settings;
using CesiumLoader.SDK.Mods;
using CesiumLoader.SDK.UserInterface;
using UI;
using UnityEngine.SceneManagement;
using System.Reflection;
using BattleCameraControlService = BattleCamera.Features.Battle.CameraExperiments.BattleCameraControlService;

namespace BattleCamera {
    /// <summary>常驻战斗相机，仅快捷键通过原版按键设置保存。</summary>
    public sealed class BattleCameraMod : ModBase {
        private readonly BattleCameraConfiguration _keys = new BattleCameraConfiguration();
        private BattleCameraControlService? _camera;
        private NativeHotkeyGroup? _hotkeys;
        private BattleCameraPanel? _panel;
        // Use the existing chat widget without forcing UIManager to create one.
        private static readonly FieldInfo? CachedExpression = typeof(UIManager).GetField(
            "_cachedExpressionWindow", BindingFlags.Instance | BindingFlags.NonPublic);

        public override string Name => "BattleCamera";
        public override string Version => "0.2.14";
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
                OnReset = () => _camera?.ResetView()
            };
            RefreshHotkeys();
        }

        // The only persistent setting is the native free-look shortcut (F6).
        public override void OnConfigChanged() => RefreshHotkeys();

        private void RefreshHotkeys() {
            if (_camera == null) return;
            if (Config != null) _keys.Reload(Config);
            _camera.Configure(_keys.FreeLookShortcut);
        }

        public override void OnUpdate() {
            _hotkeys?.Tick();
            bool panelVisible = _camera?.InBattle == true && UIManager.hasInstance &&
                !(UIManager.inst.Fight?.isShowing ?? false) && !UiService.IsAnyWindowOpen();
            bool expressionExpanded = IsNativeExpressionListExpanded();
            _panel?.Tick(panelVisible, expressionExpanded);
            if (_hotkeys?.Capturing != true)
                _camera?.Tick(expressionExpanded || _panel?.ContainsPointer == true);
        }

        private static bool IsNativeExpressionListExpanded() {
            if (!UIManager.hasInstance || CachedExpression == null) return false;
            try {
                ExpressionWindow? window = CachedExpression.GetValue(UIManager.inst) as ExpressionWindow;
                if (window == null || !window.isShowing ||
                    !(window.contentPane is UIExpressionWindow ui)) return false;
                return (ui.com_Interact_PC != null && ui.com_Interact_PC.visible &&
                        ui.com_Interact_PC.style?.selectedIndex > 0) ||
                       (ui.com_Interact_Mobile != null && ui.com_Interact_Mobile.visible &&
                        ui.com_Interact_Mobile.style?.selectedIndex > 0);
            } catch { return false; }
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
