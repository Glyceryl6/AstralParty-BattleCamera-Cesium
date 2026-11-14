using System;
using System.Collections.Generic;
using BattleCamera.Framework.Settings;
using CesiumLoader.SDK.Configuration;

namespace AstralProbe.Features.Battle.CameraExperiments.Configuration {
    /// <summary>
    /// 战斗相机按键的唯一声明表。新增按键只需在此增加一行，
    /// 原版设置分组、配置默认值和修改后通知均会自动处理。
    /// </summary>
    internal static class BattleCameraHotkeys {
        internal static readonly IReadOnlyList<HotkeyDefinition> Rows = new[] {
            new HotkeyDefinition("battle.camera.firstPersonShortcut", "切换第一人称", "None"),
            new HotkeyDefinition("battle.camera.freeLookShortcut", "第一人称自由环顾", "None"),
            new HotkeyDefinition("battle.camera.resetShortcut", "恢复战斗镜头", "F1"),
            new HotkeyDefinition("battle.camera.focusSelfShortcut", "定位自己的角色", "None"),
            new HotkeyDefinition("battle.camera.focusMonsterShortcut", "定位下一个怪物", "None")
        };

        internal static void RegisterDefaults(ModConfig config) {
            foreach (HotkeyDefinition row in Rows) {
                config.SetDefault(row.Key, row.Default, ConfigDoc.All(row.Label));
            }
        }

        internal static void Register(ModConfig config, Action<string, string> onChanged) {
            NativeHotkeyRegistry.Register(
                "battle-camera", "战斗相机 · 镜头控制", 40, config, Rows, onChanged);
        }
    }
}
