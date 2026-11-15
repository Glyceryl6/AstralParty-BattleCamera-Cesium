using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace BattleCamera.Framework.Unity {
    /// <summary>
    /// Only for Transform operations not exposed by Cesium CameraService.
    /// The raw ECalls must never be inlined into the catch layer: JIT failure
    /// happens before entering an ordinary try block in HybridCLR.
    /// </summary>
    internal static class SafeTransformAccess {
        [MethodImpl(MethodImplOptions.NoInlining)]
        // Some trimmed UnityEngine.CoreModule reference sets omit Component.transform.
        // The ordinary non-generic GetComponent(Type) entrypoint is available
        // on both Camera and Core.Unit.Character without that property.
        private static Transform? RawTransform(Component value) {
            if (value == null) return null;
            Component transformComponent = value.GetComponent(typeof(Transform));
            return transformComponent as Transform;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Vector3 RawPosition(Transform value) => value.position;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Quaternion RawRotation(Transform value) => value.rotation;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RawChildCount(Transform value) => value.childCount;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Transform RawChild(Transform value, int index) => value.GetChild(index);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawSetRotation(Transform value, Quaternion rotation) => value.rotation = rotation;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RawSetPosition(Transform value, Vector3 position) => value.position = position;

        internal static bool TryTransform(Component component, out Transform? result) {
            result = null;
            try { result = component == null ? null : RawTransform(component); return result != null; }
            catch (Exception) { return false; }
        }

        internal static bool TryCameraTransform(Camera? camera, out Transform? result) =>
            TryTransform((Component)camera, out result);

        internal static bool TryCharacterTransform(Core.Unit.Character character, out Transform? result) =>
            TryTransform(character, out result);

        internal static bool TryPosition(Transform transform, out Vector3 value) {
            value = default;
            try { if (transform == null) return false; value = RawPosition(transform); return true; }
            catch (Exception) { return false; }
        }

        internal static bool TryRotation(Transform transform, out Quaternion value) {
            value = Quaternion.identity;
            try { if (transform == null) return false; value = RawRotation(transform); return true; }
            catch (Exception) { return false; }
        }

        internal static bool TryFirstChild(Transform transform, out Transform? result) {
            result = null;
            try { if (transform == null || RawChildCount(transform) <= 0) return false;
                result = RawChild(transform, 0); return result != null; }
            catch (Exception) { return false; }
        }

        internal static bool TrySetPosition(Transform transform, Vector3 position) {
            try { if (transform == null) return false; RawSetPosition(transform, position); return true; }
            catch (Exception) { return false; }
        }

        internal static bool TrySetRotation(Transform transform, Quaternion rotation) {
            try { if (transform == null) return false; RawSetRotation(transform, rotation); return true; }
            catch (Exception) { return false; }
        }
    }
}
