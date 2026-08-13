using OpenTK.Mathematics;
using System;

namespace VirtualEditor.Gizmos
{
    public static class GizmoSnap
    {
        public static float SnapScalar(float value, float step)
        {
            if (step <= 0f) return value;
            return MathF.Round(value / step) * step;
        }

        public static float SnapRotationRadians(float radians, float stepDegrees)
        {
            if (stepDegrees <= 0f) return radians;
            float stepRad = MathHelper.DegreesToRadians(stepDegrees);
            return MathF.Round(radians / stepRad) * stepRad;
        }

        public static Vector3 SnapAxisDelta(Vector3 delta, Vector3 axis, float step)
        {
            if (step <= 0f) return delta;
            float t = Vector3.Dot(delta, axis);
            t = SnapScalar(t, step);
            return axis * t;
        }

        public static Vector3 SnapPlaneDelta(Vector3 delta, Vector3 axisU, Vector3 axisV, float step)
        {
            if (step <= 0f) return delta;
            float u = SnapScalar(Vector3.Dot(delta, axisU), step);
            float v = SnapScalar(Vector3.Dot(delta, axisV), step);
            return axisU * u + axisV * v;
        }

        public static void GetRotationArcBasis(
            Vector3 rotationAxis,
            Vector3 cameraPosition,
            Vector3 gizmoCenter,
            out Vector3 basisU,
            out Vector3 basisV)
        {
            Vector3 camToGizmo = gizmoCenter - cameraPosition;
            if (camToGizmo.LengthSquared < 1e-6f) camToGizmo = -Vector3.UnitZ;
            camToGizmo = camToGizmo.Normalized();

            basisU = camToGizmo - rotationAxis * Vector3.Dot(rotationAxis, camToGizmo);
            if (basisU.LengthSquared < 1e-4f)
            {
                basisU = Vector3.Cross(rotationAxis, Vector3.UnitX);
                if (basisU.LengthSquared < 1e-4f)
                    basisU = Vector3.Cross(rotationAxis, Vector3.UnitY);
            }
            basisU = basisU.Normalized();
            basisV = Vector3.Cross(rotationAxis, basisU).Normalized();
        }
    }
}
