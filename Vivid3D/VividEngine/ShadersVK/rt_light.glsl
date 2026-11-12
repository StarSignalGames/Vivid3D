// Shared RTLight layout + math constants for deferred / shadows (no froxel code).

#ifndef RT_LIGHT_GLSL
#define RT_LIGHT_GLSL

const float PI = 3.14159265359;

// Must match RTLight struct in C# (layout sequential). Type: 0=Point, 1=Directional, 2=Spot
struct RTLight {
    mat4  ShadowView;
    mat4  ShadowProj;
    vec3  Position;
    float Intensity;
    vec3  Color;
    float Range;
    vec3  Direction;
    int   Type;
    float InnerAngle;   // cos(inner cone) — degrees converted on CPU upload
    float OuterAngle;   // cos(outer cone)
    int   ShadowMapIdx;
    int   IsVolumetric;
    int   HasSpecular;
    float ShadowTexelSizeX;  // 1.0 / shadow_map_width  (offset 196)
    float ShadowTexelSizeY;  // 1.0 / shadow_map_height (offset 200)
    int   Pad2;
    float SourceRadius;      // world units — PCSS / contact-hardening (offset 208)
    float _padRadius0;
    float _padRadius1;
    float _padRadius2;
};

// L_world: unit vector from sample position toward the light.
// innerCos/outerCos are cos(cone angles) uploaded from CPU (not degrees).
float spotConeAttenuation(vec3 L_world, vec3 lightDirection, float innerCos, float outerCos) {
    float cosAngle = dot(-L_world, lightDirection);
    return clamp((cosAngle - outerCos) / max(innerCos - outerCos, 0.001), 0.0, 1.0);
}

#endif
