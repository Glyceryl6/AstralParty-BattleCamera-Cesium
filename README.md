# BattleCamera · 战斗相机 0.2.0

独立 CesiumLoader 小 MOD。安装后在战斗地图中始终启用，**没有功能配置开关或相机控制面板**。

在游戏原版按键设置中修改五个快捷键：第一人称、自由环顾、恢复镜头、定位自己、定位下一个怪物；`config.json` 仅保存这五个按键。

旧版安装 ID `AstralProbeBattleCamera` **不会自动卸载**；升级前请移除对应旧 DLL 及旧模组目录，避免加载两套相机。

源码仍沿用旧项目的 `AstralProbe.Features.Battle.CameraExperiments` 包结构，MOD ID 和程序集均改成 `BattleCamera`。需引用 CesiumLoader SDK 和游戏的匹配版本程序集后编译。
