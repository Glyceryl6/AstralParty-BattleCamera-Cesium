using System;
using System.Collections.Generic;
using BattleCamera.Framework.Unity;
using Core.Unit;
using GameLogic;
using UnityEngine;

namespace BattleCamera.Features.Battle.CameraExperiments {
    internal sealed partial class BattleCameraControlService {
        private readonly Dictionary<Transform, Quaternion> _originalRotations = new Dictionary<Transform, Quaternion>();
        private const int MaxBillboards = 80;

        private void UpdateCharacterBillboards() {
            Camera? camera = CesiumLoader.SDK.Cameras.CameraService.GetMainCamera();
            if (!_active || !GameLogicManager.hasInstance ||
                !SafeTransformAccess.TryCameraTransform(camera, out Transform cameraTransform) ||
                !SafeTransformAccess.TryRotation(cameraTransform, out Quaternion viewRotation)) return;
            VisitLiveSprites(sprite => {
                if (!_originalRotations.ContainsKey(sprite) &&
                    SafeTransformAccess.TryRotation(sprite, out Quaternion before)) {
                    _originalRotations.Add(sprite, before);
                }
                // Never rotate the gameplay Character root: only its visual child.
                SafeTransformAccess.TrySetRotation(sprite, viewRotation);
            });
        }

        private void RestoreCharacterBillboards() {
            if (_originalRotations.Count == 0) return;
            VisitLiveSprites(sprite => {
                if (_originalRotations.TryGetValue(sprite, out Quaternion before))
                    SafeTransformAccess.TrySetRotation(sprite, before);
            });
            _originalRotations.Clear();
        }

        private void ForgetCharacterBillboards() => _originalRotations.Clear();

        private static void VisitLiveSprites(Action<Transform> action) {
            BattleLogic battle = GameLogicManager.inst.battle;
            if (battle == null) return;
            int count = Math.Min(MaxBillboards, battle.PlayerDatas.Count);
            for (int i = 0; i < count; i++) {
                Character? character = battle.PlayerDatas[i]?.CharacterInst;
                if (character == null || !SafeTransformAccess.TryCharacterTransform(character, out Transform actor) ||
                    !SafeTransformAccess.TryFirstChild(actor, out Transform visual)) continue;
                action(visual);
            }
        }
    }
}
