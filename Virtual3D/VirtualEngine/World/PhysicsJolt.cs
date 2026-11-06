using System;
using System.IO;
using System.Runtime.InteropServices;
using JoltPhysicsSharp;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    /// <summary>
    /// JoltFoundation precision selection. Windows ships <c>joltc_double</c>; Linux NuGet
    /// currently only ships single-precision <c>libjoltc.so</c>. Calling
    /// <c>Foundation.Init(doublePrecision: true)</c> without the double native makes
    /// <c>GetRPosition</c> return corrupt values (e.g. Y/Z become 0) — FPS cameras snap
    /// to the origin grid while the capsule is still in the level.
    /// </summary>
    public static class PhysicsJolt
    {
        public static bool DoublePrecision { get; private set; }

        public static bool InitFoundation()
        {
            DoublePrecision = CanUseDoublePrecisionNative();
            bool ok = Foundation.Init(DoublePrecision);
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                $"[Physics] Jolt Foundation.Init(doublePrecision={DoublePrecision}) => {ok}");
            if (DoublePrecision && !ok)
            {
                DoublePrecision = false;
                ok = Foundation.Init(false);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[Physics] Fell back to single precision => {ok}");
            }
            return ok;
        }

        static bool CanUseDoublePrecisionNative()
        {
            // Must LOAD a native and find the double export. Do NOT trust File.Exists alone —
            // the editor OutDir also contains win-x64/joltc_double.dll on Linux, which would
            // falsely enable double mode against single-precision libjoltc.so (Y/Z → 0).
            string baseDir = AppContext.BaseDirectory;
            string[] libs =
            {
                Path.Combine(baseDir, "libjoltc_double.so"),
                Path.Combine(baseDir, "joltc_double.dll"),
                Path.Combine(baseDir, "runtimes", "linux-x64", "native", "libjoltc_double.so"),
                Path.Combine(baseDir, "runtimes", "linux-arm64", "native", "libjoltc_double.so"),
                Path.Combine(baseDir, "runtimes", "win-x64", "native", "joltc_double.dll"),
                Path.Combine(baseDir, "runtimes", "win-arm64", "native", "joltc_double.dll"),
                // Fallback: single lib that might still export *Double (some universal builds).
                Path.Combine(baseDir, "libjoltc.so"),
                Path.Combine(baseDir, "joltc.dll"),
                Path.Combine(baseDir, "runtimes", "linux-x64", "native", "libjoltc.so"),
                Path.Combine(baseDir, "runtimes", "linux-arm64", "native", "libjoltc.so"),
                Path.Combine(baseDir, "runtimes", "win-x64", "native", "joltc.dll"),
                Path.Combine(baseDir, "runtimes", "win-arm64", "native", "joltc.dll"),
            };

            foreach (string path in libs)
            {
                if (!File.Exists(path))
                    continue;
                // Skip foreign-OS binaries sitting in a multi-RID OutDir.
                if (OperatingSystem.IsLinux()
                    && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (OperatingSystem.IsWindows()
                    && path.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!NativeLibrary.TryLoad(path, out IntPtr handle))
                    continue;
                bool hasDouble = NativeLibrary.TryGetExport(
                    handle, "JPH_BodyInterface_GetPositionDouble", out _);
                NativeLibrary.Free(handle);
                if (hasDouble)
                    return true;
            }

            return false;
        }

        public static Vector3 GetBodyPosition(BodyInterface bi, BodyID id)
        {
            if (DoublePrecision)
            {
                RVector3 p = bi.GetRPosition(id);
                return new Vector3((float)p.X, (float)p.Y, (float)p.Z);
            }
            System.Numerics.Vector3 p2 = bi.GetPosition(id);
            return new Vector3(p2.X, p2.Y, p2.Z);
        }

        public static void SetBodyPose(
            BodyInterface bi,
            BodyID id,
            Vector3 worldPosition,
            System.Numerics.Quaternion rotation,
            System.Numerics.Vector3 linearVelocity,
            bool setVelocity)
        {
            if (DoublePrecision)
            {
                var pos = new RVector3(worldPosition.X, worldPosition.Y, worldPosition.Z);
                if (setVelocity)
                    bi.SetRPositionRotationAndVelocity(in id, in pos, in rotation, in linearVelocity, System.Numerics.Vector3.Zero);
                else
                    bi.SetRPositionAndRotation(in id, in pos, in rotation, Activation.Activate);
                return;
            }

            var posF = new System.Numerics.Vector3(worldPosition.X, worldPosition.Y, worldPosition.Z);
            if (setVelocity)
                bi.SetPositionRotationAndVelocity(in id, in posF, in rotation, in linearVelocity, System.Numerics.Vector3.Zero);
            else
                bi.SetPositionAndRotation(in id, in posF, in rotation, Activation.Activate);
        }

        public static BodyCreationSettings CreateBodySettings(
            Shape shape,
            Vector3 worldPosition,
            System.Numerics.Quaternion rotation,
            MotionType motionType,
            ObjectLayer layer)
        {
            if (DoublePrecision)
            {
                var pos = new RVector3(worldPosition.X, worldPosition.Y, worldPosition.Z);
                return new BodyCreationSettings(shape, in pos, rotation, motionType, layer);
            }
            var posF = new System.Numerics.Vector3(worldPosition.X, worldPosition.Y, worldPosition.Z);
            return new BodyCreationSettings(shape, in posF, rotation, motionType, layer);
        }

        public static bool CastRay(
            NarrowPhaseQuery query,
            Vector3 start,
            Vector3 direction,
            out RayCastResult hit,
            BroadPhaseLayerFilter bpFilter,
            ObjectLayerFilter objFilter,
            BodyFilter bodyFilter)
        {
            var dir = new System.Numerics.Vector3(direction.X, direction.Y, direction.Z);
            if (DoublePrecision)
            {
                var origin = new RVector3(start.X, start.Y, start.Z);
                return query.CastRay(in origin, in dir, out hit, bpFilter, objFilter, bodyFilter);
            }

            var originF = new System.Numerics.Vector3(start.X, start.Y, start.Z);
            var ray = new Ray(in originF, in dir);
            return query.CastRay(in ray, out hit, bpFilter, objFilter, bodyFilter);
        }
    }
}
