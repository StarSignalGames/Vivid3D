#version 450
#extension GL_EXT_nonuniform_qualifier : require
// Bindless 2D fragment. Plain quads: texture * colour.
// Rounded fills (ShapeRadiusV >= 0): corner cut from rounded_rect.frag.
// Rounded outlines (BorderWidthV > 0): border ring from rounded_rect.frag (same SDF and edges).
layout (location = 0) out vec4 FragColor;

layout (location = 0) in vec2 TexCoord;
layout (location = 1) in vec4 Color;
layout (location = 2) flat in uint TexIndex;
layout (location = 3) flat in vec2 ShapeSizeV;
layout (location = 4) flat in float ShapeRadiusV;
layout (location = 5) flat in vec4 BorderColorV;
layout (location = 6) flat in float BorderWidthV;

layout(set = 0, binding = 0) uniform sampler2D uTextures[];

layout(push_constant) uniform PushConstants {
    mat4 projection;
    float outputMode;
    float paperWhite;
    float uiBrightness;
    float contentHdr;
} push;

vec3 SrgbToLinear(vec3 c) {
    bvec3 cutoff = lessThanEqual(c, vec3(0.04045));
    vec3 higher = pow((c + 0.055) / 1.055, vec3(2.4));
    vec3 lower = c / 12.92;
    return mix(higher, lower, cutoff);
}

vec3 Rec709ToRec2020(vec3 c) {
    const mat3 m = mat3(
        0.6274040, 0.0690970, 0.0163916,
        0.3292820, 0.9195400, 0.0880132,
        0.0433136, 0.0113612, 0.8955950
    );
    return m * c;
}

vec3 LinearToPq(vec3 L) {
    const float m1 = 2610.0 / 4096.0 / 4.0;
    const float m2 = 2523.0 / 4096.0 * 128.0;
    const float c1 = 3424.0 / 4096.0;
    const float c2 = 2413.0 / 4096.0 * 32.0;
    const float c3 = 2392.0 / 4096.0 * 32.0;
    vec3 Lp = pow(max(L, vec3(0.0)), vec3(m1));
    return pow((c1 + c2 * Lp) / (1.0 + c3 * Lp), vec3(m2));
}

float roundedRectSDF(vec2 p, vec2 b, float r)
{
    vec2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

void main()
{
    vec4 c = texture(uTextures[nonuniformEXT(TexIndex)], TexCoord) * Color;

    if (ShapeRadiusV <= -2.0)
    {
        // Chamfer box: rectangle with its bottom-right corner cut by 'cut' pixels (encoded as -2 - cut in
        // ShapeRadiusV). Convex, so the signed distance is the largest distance to the five half-planes.
        // Border ring and inner fill use the same edges as rounded outlines.
        float cut = -ShapeRadiusV - 2.0;
        vec2 p = TexCoord * ShapeSizeV;                  // origin top-left, y down
        float W = ShapeSizeV.x;
        float H = ShapeSizeV.y;
        float s2 = 0.70710678;
        float d = max(max(-p.x, -p.y), max(p.x - W, p.y - H));
        d = max(d, ((p.x + p.y) - (W + H - cut)) * s2);
        if (BorderWidthV > 0.0)
        {
            // The edge ring is centred on the outline, as the stroke version draws it.
            float t = BorderWidthV;
            float borderAlpha = smoothstep(1.0, -1.0, abs(d) - t * 0.5);
            float innerFillAlpha = smoothstep(1.0, -1.0, d + t * 0.5);
            vec4 res = mix(vec4(BorderColorV.rgb, 0.0), BorderColorV, borderAlpha);
            res = mix(res, c, innerFillAlpha * c.a);
            c = res;
        }
        else
        {
            c = vec4(c.rgb, c.a * smoothstep(1.0, -1.0, d));
        }
        if (c.a < 0.001) discard;
    }
    else if (ShapeRadiusV >= 0.0)
    {
        vec2 p = (TexCoord - 0.5) * ShapeSizeV;
        vec2 b = ShapeSizeV * 0.5;
        float d = roundedRectSDF(p, b - 1.0, ShapeRadiusV);
        if (BorderWidthV > 0.0)
        {
            float t = BorderWidthV;
            float borderDist = abs(d + t * 0.5) - t * 0.5;
            float borderAlpha = smoothstep(1.0, -1.0, borderDist);
            float innerFillAlpha = smoothstep(1.0, -1.0, d + t);
            vec4 res = mix(vec4(BorderColorV.rgb, 0.0), BorderColorV, borderAlpha);
            res = mix(res, c, innerFillAlpha * c.a);
            c = res;
        }
        else
        {
            float fillAlpha = smoothstep(1.0, -1.0, d);
            c = vec4(c.rgb, c.a * fillAlpha);
        }
        if (c.a < 0.001) discard;
    }

    int mode = int(push.outputMode + 0.5);

    if (push.contentHdr > 0.5 || mode == 0) {
        FragColor = c;
        return;
    }

    vec3 lin = SrgbToLinear(max(c.rgb, vec3(0.0)));
    float paper = max(push.paperWhite, 80.0);
    float uiScale = clamp(push.uiBrightness, 0.25, 1.5);
    float nitsScale = (paper / 80.0) * uiScale;

    if (mode == 1) {
        FragColor = vec4(lin * nitsScale, c.a);
    } else {
        lin = Rec709ToRec2020(lin * paper * uiScale);
        FragColor = vec4(LinearToPq(lin / 10000.0), c.a);
    }
}