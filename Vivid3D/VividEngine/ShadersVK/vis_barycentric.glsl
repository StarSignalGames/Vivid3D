// Perspective-correct barycentrics for a visibility-buffer shade pass.
// This is the DAIS formula (Deferred Attribute Interpolation Shading) with the
// gradient fix from James McLaren and Stephen Hill, May 2022:
// https://filmicworlds.com/blog/visibility-buffer-rendering-with-material-graphs/
// Clip positions are projection * view-space position. pixelNdc is Y-up, the
// same space as clip.xy / clip.w. Window Y grows downward, so ddy is negated.

struct BarycentricDeriv {
    vec3 lambda;
    vec3 ddx;
    vec3 ddy;
};

BarycentricDeriv BaryFallback()
{
    BarycentricDeriv r;
    r.lambda = vec3(1.0 / 3.0);
    r.ddx = vec3(0.0);
    r.ddy = vec3(0.0);
    return r;
}

bool BaryFinite(vec3 v)
{
    return !isnan(v.x) && !isnan(v.y) && !isnan(v.z)
        && !isinf(v.x) && !isinf(v.y) && !isinf(v.z);
}

BarycentricDeriv CalcFullBary(vec4 pt0, vec4 pt1, vec4 pt2, vec2 pixelNdc, vec2 winSize)
{
    if (abs(pt0.w) < 1e-8 || abs(pt1.w) < 1e-8 || abs(pt2.w) < 1e-8)
        return BaryFallback();

    BarycentricDeriv ret;
    vec3 invW = 1.0 / vec3(pt0.w, pt1.w, pt2.w);
    vec2 ndc0 = pt0.xy * invW.x;
    vec2 ndc1 = pt1.xy * invW.y;
    vec2 ndc2 = pt2.xy * invW.z;

    // HLSL float2x2(row0, row1). Do not build a GLSL mat2 here: its constructor
    // takes columns, and the determinant would flip.
    vec2 row0 = ndc2 - ndc1;
    vec2 row1 = ndc0 - ndc1;
    float det = row0.x * row1.y - row0.y * row1.x;
    if (abs(det) < 1e-18)
        return BaryFallback();
    float invDet = 1.0 / det;

    ret.ddx = vec3(ndc1.y - ndc2.y, ndc2.y - ndc0.y, ndc0.y - ndc1.y) * invDet * invW;
    ret.ddy = vec3(ndc2.x - ndc1.x, ndc0.x - ndc2.x, ndc1.x - ndc0.x) * invDet * invW;
    float ddxSum = ret.ddx.x + ret.ddx.y + ret.ddx.z;
    float ddySum = ret.ddy.x + ret.ddy.y + ret.ddy.z;

    vec2 deltaVec = pixelNdc - ndc0;
    float interpInvW = invW.x + deltaVec.x * ddxSum + deltaVec.y * ddySum;
    if (abs(interpInvW) < 1e-18)
        return BaryFallback();
    float interpW = 1.0 / interpInvW;

    ret.lambda.x = interpW * (invW.x + deltaVec.x * ret.ddx.x + deltaVec.y * ret.ddy.x);
    ret.lambda.y = interpW * (deltaVec.x * ret.ddx.y + deltaVec.y * ret.ddy.y);
    ret.lambda.z = interpW * (deltaVec.x * ret.ddx.z + deltaVec.y * ret.ddy.z);
    if (!BaryFinite(ret.lambda))
        return BaryFallback();

    float sx = 2.0 / max(winSize.x, 1.0);
    float sy = 2.0 / max(winSize.y, 1.0);
    ret.ddx *= sx;
    ret.ddy *= sy;
    ddxSum *= sx;
    ddySum *= sy;
    ret.ddy = -ret.ddy;
    ddySum = -ddySum;

    float denomX = interpInvW + ddxSum;
    float denomY = interpInvW + ddySum;
    if (abs(denomX) < 1e-18 || abs(denomY) < 1e-18) {
        ret.ddx = vec3(0.0);
        ret.ddy = vec3(0.0);
        return ret;
    }

    float interpWddx = 1.0 / denomX;
    float interpWddy = 1.0 / denomY;
    ret.ddx = interpWddx * (ret.lambda * interpInvW + ret.ddx) - ret.lambda;
    ret.ddy = interpWddy * (ret.lambda * interpInvW + ret.ddy) - ret.lambda;
    if (!BaryFinite(ret.ddx) || !BaryFinite(ret.ddy)) {
        ret.ddx = vec3(0.0);
        ret.ddy = vec3(0.0);
    }
    return ret;
}

// A visibility sample can land a fraction of a pixel off the triangle it names.
// Extrapolating past that edge is what turned the cable black.
vec3 ClampBary(vec3 b)
{
    b = max(b, vec3(0.0));
    float s = b.x + b.y + b.z;
    return s > 1e-8 ? b / s : vec3(1.0 / 3.0);
}

bool BaryInside(vec3 b)
{
    return b.x >= -0.02 && b.y >= -0.02 && b.z >= -0.02
        && b.x <= 1.02 && b.y <= 1.02 && b.z <= 1.02;
}

// Closest point on a 2D triangle, as affine barycentrics. Ericson, RTCD 5.1.5.
vec3 ClosestAffine(vec2 p, vec2 a, vec2 b, vec2 c)
{
    vec2 ab = b - a;
    vec2 ac = c - a;
    vec2 ap = p - a;
    float d1 = dot(ab, ap);
    float d2 = dot(ac, ap);
    if (d1 <= 0.0 && d2 <= 0.0)
        return vec3(1.0, 0.0, 0.0);

    vec2 bp = p - b;
    float d3 = dot(ab, bp);
    float d4 = dot(ac, bp);
    if (d3 >= 0.0 && d4 <= d3)
        return vec3(0.0, 1.0, 0.0);

    float vc = d1 * d4 - d3 * d2;
    if (vc <= 0.0 && d1 >= 0.0 && d3 <= 0.0) {
        float v = d1 / (d1 - d3);
        return vec3(1.0 - v, v, 0.0);
    }

    vec2 cp = p - c;
    float d5 = dot(ab, cp);
    float d6 = dot(ac, cp);
    if (d6 >= 0.0 && d5 <= d6)
        return vec3(0.0, 0.0, 1.0);

    float vb = d5 * d2 - d1 * d6;
    if (vb <= 0.0 && d2 >= 0.0 && d6 <= 0.0) {
        float w = d2 / (d2 - d6);
        return vec3(1.0 - w, 0.0, w);
    }

    float va = d3 * d6 - d5 * d4;
    if (va <= 0.0 && (d4 - d3) >= 0.0 && (d5 - d6) >= 0.0) {
        float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
        return vec3(0.0, 1.0 - w, w);
    }

    float denom = va + vb + vc;
    if (abs(denom) < 1e-12)
        return vec3(1.0 / 3.0);
    float inv = 1.0 / denom;
    return vec3(va * inv, vb * inv, vc * inv);
}

vec3 PerspectiveFromAffine(vec3 affine, vec3 invW)
{
    vec3 ip = affine * invW;
    float s = ip.x + ip.y + ip.z;
    if (abs(s) < 1e-12)
        return vec3(1.0 / 3.0);
    return ip / s;
}

// A grazing triangle reports weights far outside the facet even though the
// pixel is sitting on it. Clamping those weights smears UVs along the wrong
// edge. Snap to the closest screen point, then put perspective back.
vec3 BaryOnTriangle(vec4 c0, vec4 c1, vec4 c2, vec2 pixelNdc, vec3 raw)
{
    if (BaryInside(raw))
        return ClampBary(raw);
    if (abs(c0.w) < 1e-8 || abs(c1.w) < 1e-8 || abs(c2.w) < 1e-8)
        return ClampBary(raw);
    vec3 affine = ClosestAffine(pixelNdc, c0.xy / c0.w, c1.xy / c1.w, c2.xy / c2.w);
    return PerspectiveFromAffine(affine, vec3(1.0 / c0.w, 1.0 / c1.w, 1.0 / c2.w));
}

bool GradOk(vec2 g)
{
    float s = dot(g, g);
    return s >= 1e-18 && s <= 4.0
        && !isnan(g.x) && !isnan(g.y) && !isinf(g.x) && !isinf(g.y);
}

// Vulkan standard sample locations (upper-left of the pixel, Y down).
// The visibility id belongs to one of these samples. The pixel center is a
// different point, and on a cable a pixel wide it is not even on the triangle.
vec2 MsaaSampleOffset(int sampleId, int sampleCount)
{
    vec2 p = vec2(0.5);
    if (sampleCount == 2) {
        p = sampleId == 0 ? vec2(0.75, 0.75) : vec2(0.25, 0.25);
    } else if (sampleCount == 4) {
        if (sampleId == 0) p = vec2(0.375, 0.125);
        else if (sampleId == 1) p = vec2(0.875, 0.375);
        else if (sampleId == 2) p = vec2(0.125, 0.625);
        else p = vec2(0.625, 0.875);
    } else if (sampleCount >= 8) {
        if (sampleId == 0) p = vec2(0.5625, 0.3125);
        else if (sampleId == 1) p = vec2(0.4375, 0.6875);
        else if (sampleId == 2) p = vec2(0.8125, 0.5625);
        else if (sampleId == 3) p = vec2(0.3125, 0.1875);
        else if (sampleId == 4) p = vec2(0.1875, 0.8125);
        else if (sampleId == 5) p = vec2(0.0625, 0.4375);
        else if (sampleId == 6) p = vec2(0.6875, 0.9375);
        else p = vec2(0.9375, 0.0625);
    }
    return p - vec2(0.5);
}
