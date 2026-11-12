#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec2 vUV;
layout(location = 0) out vec4 oHeight;

// GPU Rainfall / Remember Me: the collision texture stores world altitude
// (and a screen-space normal). Depth test picks the closest surface while
// looking down, which is the highest roof/ground in that XZ column.
void main()
{
    vec3 dx = dFdx(vWorldPos);
    vec3 dy = dFdy(vWorldPos);
    vec3 n = cross(dx, dy);
    float n2 = dot(n, n);
    n = n2 > 1e-20 ? n * inversesqrt(n2) : vec3(0.0, 1.0, 0.0);
    if (n.y < 0.0)
        n = -n;
    oHeight = vec4(vWorldPos.y, n * 0.5 + 0.5);
}
