using CesiumLoader.SDK.Manifests;
using CesiumLoader.SDK.Mods;

namespace BattleCamera {
    public static class ModEntry {
        public static void Main() {
            SdkManifest.ExportSidecar();
            ModBase.Run(new BattleCameraMod(), tag: "BattleCamera");
        }
    }
}
