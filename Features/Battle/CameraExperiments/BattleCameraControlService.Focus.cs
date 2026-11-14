using BattleCamera.Framework.Unity;
using Core.Unit;
using GameLogic;
using UnityEngine;

namespace BattleCamera.Features.Battle.CameraExperiments {
    internal sealed partial class BattleCameraControlService {
        private void FocusSelf() {
            if (!GameLogicManager.hasInstance) return;
            BattlePlayerData? self = GameLogicManager.inst.battle?.GetSelfPlayerData();
            if (self?.CharacterInst != null) FocusCharacter(self.CharacterInst);
        }

        private void FocusNextMonster() {
            if (!GameLogicManager.hasInstance) return;
            BattleLogic battle = GameLogicManager.inst.battle;
            if (battle == null) return;
            int count = battle.PlayerDatas.Count;
            if (count <= 0) return;
            for (int n = 0; n < count; n++) {
                _monsterIndex = (_monsterIndex + 1) % count;
                BattlePlayerData player = battle.PlayerDatas[_monsterIndex];
                if (player?.characterType != CharacterType.Monster || player.CharacterInst == null ||
                    player.Property?.HP.Value <= 0) continue;
                FocusCharacter(player.CharacterInst);
                break;
            }
        }

        private void FocusCharacter(Character character) {
            if (!SafeTransformAccess.TryTransform(character, out Transform transform) ||
                !SafeTransformAccess.TryPosition(transform, out Vector3 point)) return;
            _pivot = point + new Vector3(0f, FirstPerson && _firstPersonNow ? EyeHeight : 3f, 0f);
        }

        private void FollowFirstPerson() {
            if (!GameLogicManager.hasInstance) return;
            BattlePlayerData? self = GameLogicManager.inst.battle?.GetSelfPlayerData();
            if (self?.CharacterInst == null) return;
            if (!SafeTransformAccess.TryTransform(self.CharacterInst, out Transform transform) ||
                !SafeTransformAccess.TryPosition(transform, out Vector3 location)) return;
            _pivot = location + new Vector3(0f, EyeHeight, 0f);
            _distance = 0f;
        }
    }
}
