#version 450

layout (location = 0) noperspective out vec3 vRayDir;

layout(push_constant) uniform Constants {
    mat4 uProjection;
    mat4 uView;
    vec2 uResolution;
    int uFroxelGridZ;
    int uEnvironmentMode;
    vec3 uEnvironmentColor;
    float uEnvironmentColorPad;
    vec3 uSunDir;
    float uSunDiscIntensity;
    vec3 uMoonDir;
    float uMoonDiscIntensity;
    vec3 uMoonTint;
    float uMoonPhase;
    float uNightFactor;
    float uStarSeed;
    float uMsaaSamples;
    float uPad1;
    float uNearPlane;
    float uFarPlane;
} push;

void main()
{
    // One triangle covering clip space. A projected cube still goes fully black when a
    // vertex lands on the camera plane (clip w ≈ 0) and the clipper drops the face.
    // All three verts have w = 1 and z/w = 1 (far, matches the depth clear).
    vec2 ndc = vec2(float((gl_VertexIndex << 1) & 2), float(gl_VertexIndex & 2));
    ndc = ndc * 2.0 - 1.0;
    gl_Position = vec4(ndc, 1.0, 1.0);

    // uProjection diagonal is the fov scale (same element either matrix layout).
    // uView is a camera basis uploaded so GLSL columns are right, up, view-+Z.
    // transpose(view) is not that basis once the camera pitches — the ray hits the
    // ground and the atmosphere returns black for the whole sky.
    float sx = push.uProjection[0][0];
    float sy = push.uProjection[1][1];
    float invX = abs(sx) > 1e-8 ? 1.0 / sx : 0.0;
    float invY = abs(sy) > 1e-8 ? 1.0 / sy : 0.0;
    vec3 dirView = vec3(ndc.x * invX, ndc.y * invY, -1.0);
    vRayDir = mat3(push.uView) * dirView;
}
