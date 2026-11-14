using System;
using System.Collections.Generic;
using BattleCamera.Framework.Settings;
using CesiumLoader.SDK.Configuration;

namespace BattleCamera.Features.Battle.CameraExperiments.Configuration {
    /// <summary>Only the original F6 first-person free-look shortcut is registered.</summary>
    internal static class BattleCameraHotkeys {
        internal static readonly IReadOnlyList<HotkeyDefinition> Rows = new[] {
            new HotkeyDefinition("battle.camera.freeLookShortcut", "第一人称自由环顾", "F6")
        };

        internal static void RegisterDefaults(ModConfig config) {
            foreach (HotkeyDefinition row in Rows)
                config.SetDefault(row.Key, row.Default, ConfigDoc.All(row.Label));
        }

        internal static void Register(ModConfig config, Action<string, string> onChanged) {
            NativeHotkeyRegistry.Register("battle-camera", "战斗相机", 40, config, Rows, onChanged);
        }
    }
}
