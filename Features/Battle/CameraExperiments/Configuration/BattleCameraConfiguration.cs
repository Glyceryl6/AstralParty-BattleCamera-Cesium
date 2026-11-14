using CesiumLoader.SDK.Configuration;

namespace AstralProbe.Features.Battle.CameraExperiments.Configuration {
    /// <summary>Only persistent camera options are key bindings; camera itself is always on.</summary>
    internal sealed class BattleCameraConfiguration {
        internal string FirstPersonShortcut { get; private set; } = "None";
        internal string FreeLookShortcut { get; private set; } = "None";
        internal string ResetShortcut { get; private set; } = "F1";
        internal string FocusSelfShortcut { get; private set; } = "None";
        internal string FocusMonsterShortcut { get; private set; } = "None";

        internal static void RegisterDefaults(ModConfig config) => BattleCameraHotkeys.RegisterDefaults(config);

        internal void Reload(ModConfig config) {
            FirstPersonShortcut = config.GetString("battle.camera.firstPersonShortcut", "None");
            FreeLookShortcut = config.GetString("battle.camera.freeLookShortcut", "None");
            ResetShortcut = config.GetString("battle.camera.resetShortcut", "F1");
            FocusSelfShortcut = config.GetString("battle.camera.focusSelfShortcut", "None");
            FocusMonsterShortcut = config.GetString("battle.camera.focusMonsterShortcut", "None");
        }
    }
}
