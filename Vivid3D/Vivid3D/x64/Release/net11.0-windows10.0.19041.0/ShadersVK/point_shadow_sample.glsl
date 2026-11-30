#ifndef POINT_SHADOW_SAMPLE_GLSL
#define POINT_SHADOW_SAMPLE_GLSL

// Point-light receiver test shared by deferred, forward, and water.
// Shading normals are quantized in view space, so a bias built from N·L
// flips whole surfaces when the camera moves a few pixels.

/// Depth far for traditional point cubemaps — must match VulkanRasterManager
/// CreatePerspectiveFieldOfView(..., light.Range * 1.5) and ShadowPushConstants.FarPlane.
float SoftShadowPointCubeFar(float range)
{
    return max(range, 0.01) * 1.5;
}

float PointShadowBias(vec3 lightToReceiver, float receiverDistance, float invResolution, float userBiasWorld) {
    // Distance-scaled bias is mandatory — a tiny authored ShadowBias (e.g. 0.0015)
    // used to *replace* this and self-shadowed far walls into flickering soft blobs.
    float elev = abs(lightToReceiver.y) / max(receiverDistance, 1e-4);
    float texel = max(receiverDistance * invResolution, 0.0008);
    float bias = texel * 1.0;
    if (elev < 0.2)
        bias += (0.2 - elev) * texel * 0.5;
    bias = max(bias, texel * 1.25);
    if (userBiasWorld > 1e-6)
        bias = max(bias, userBiasWorld);
    return min(bias, 0.05);
}

float PointShadowBias(vec3 lightToReceiver, float receiverDistance, float invResolution) {
    return PointShadowBias(lightToReceiver, receiverDistance, invResolution, 0.0);
}

// Keep the fetch off the clipped cube-face edge. A sample that sits on the
// 45-degree seam swaps faces as the reconstructed position jitters.
vec3 PointShadowFaceDir(vec3 dir, float invResolution) {
    vec3 ad = abs(dir);
    float major = ad.x;
    int axis = 0;
    if (ad.y > major) { major = ad.y; axis = 1; }
    if (ad.z > major) { major = ad.z; axis = 2; }
    vec3 face = dir / max(major, 1e-6);
    float limit = 1.0 - 2.0 * max(invResolution, 1.0 / 8192.0);
    if (axis != 0) face.x = clamp(face.x, -limit, limit);
    if (axis != 1) face.y = clamp(face.y, -limit, limit);
    if (axis != 2) face.z = clamp(face.z, -limit, limit);
    return normalize(face);
}

#endif
