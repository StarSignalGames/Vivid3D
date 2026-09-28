#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec2 vUV;

layout(push_constant) uniform Constants {
    mat4 view;
    mat4 proj;
    vec3 lightPos;
    float farPlane;
    int lightType;
    float faceX;
    float faceY;
    float faceZ;
} push;

void main() {
    if (push.lightType == 0) {
        vec3 toFrag = vWorldPos - push.lightPos;
        float dist = length(toFrag);
        float ndist = dist / max(push.farPlane, 0.001);
        // A ceiling corner pulled across a side face writes a near depth over the
        // whole face. Drop fragments whose real position is outside this face;
        // the clipper owns edges that cross the near plane.
        vec4 clip = push.proj * push.view * vec4(vWorldPos, 1.0);
        if (clip.w <= 1e-4)
            discard;
        vec2 ndc = clip.xy / clip.w;
        if (abs(ndc.x) > 1.01 || abs(ndc.y) > 1.01)
            discard;
        vec3 faceDir = vec3(push.faceX, push.faceY, push.faceZ);
        if (dot(faceDir, faceDir) > 0.5 && dist > 1e-4) {
            vec3 nd = toFrag / dist;
            float along = abs(dot(nd, faceDir));
            float major = max(abs(nd.x), max(abs(nd.y), abs(nd.z)));
            if (along + 1e-3 < major)
                discard;
        }
        // Uncapped slope at a cube edge pushes depth to 1 and punches a bright ring.
        float slope = min(max(abs(dFdx(ndist)), abs(dFdy(ndist))), 0.01);
        gl_FragDepth = min(ndist + slope + 1e-4, 1.0);
    } else {
        vec4 clip = push.proj * push.view * vec4(vWorldPos, 1.0);
        float depth = clip.z / max(clip.w, 0.00001);
        // Writing gl_FragDepth disables rasterizer depth bias. One texel of slope
        // keeps a coplanar road from shadowing itself; that acne swims as the
        // camera moves and the reconstructed hit slides along the asphalt.
        float slope = max(abs(dFdx(depth)), abs(dFdy(depth)));
        gl_FragDepth = min(depth + slope + 2e-5, 1.0);
    }
}
