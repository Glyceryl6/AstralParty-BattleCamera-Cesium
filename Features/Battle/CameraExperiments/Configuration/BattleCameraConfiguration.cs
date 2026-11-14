using CesiumLoader.SDK.Configuration;

namespace BattleCamera.Features.Battle.CameraExperiments.Configuration {
    /// <summary>Only F6 free-look is configurable; all other controls are native or in the panel.</summary>
    internal sealed class BattleCameraConfiguration {
        internal string FreeLookShortcut { get; private set; } = "F6";

        internal static void RegisterDefaults(ModConfig config) => BattleCameraHotkeys.RegisterDefaults(config);

        internal void Reload(ModConfig config) {
            FreeLookShortcut = config.GetString("battle.camera.freeLookShortcut", "F6");
        }
    }
}
