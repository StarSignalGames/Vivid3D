using System;
using System.Reflection;
using Vivid3D.Core;
using Vivid3D.Draw;
using VirtualEngine.Resonance;
using ResonanceLang.Ast;
using ResonanceLang.Gpu;

namespace Vivid3D.World
{
    /// <summary>
    /// Procedural cloud layer for planets. A Vulkan compute shader paints a seamless, random cloud map once
    /// (<see cref="Generate"/>): an equirectangular RGBA8 texture whose alpha is the cloud density (0..1) and whose
    /// RGB is a soft self-shading brightness. The map is a function of the 3D direction on the sphere, so it has no
    /// seam and no pole pinching.
    ///
    /// Rotation costs nothing on the GPU: the cloud material (CloudMat) scrolls the map's U coordinate by its
    /// CloudRotation (in turns), so a script only has to advance one number per frame (<see cref="SetFloat"/>).
    /// The cloud sphere is a second, slightly larger alpha-blended sphere around the planet (see WorldBase.rl).
    ///
    /// Script use: <c>mut tex = PlanetClouds.Generate(seed, 2048)</c> (null = no GPU yet, try again later),
    /// <c>PlanetClouds.SetTexture(mat, "CloudMap", tex)</c>, <c>PlanetClouds.SetFloat(mat, "CloudRotation", t)</c>.
    /// </summary>
    public static class PlanetClouds
    {
        public const int DefaultWidth = 2048;

        private const string ComputeSource = @"#version 450
layout(local_size_x = 256) in;
layout(std430, binding = 0) buffer CloudOut { uint outPix[]; };
layout(push_constant) uniform Params { uint W; uint H; uint seed; uint pad; } pc;

const float PI = 3.14159265359;

uint hash3(uvec3 p, uint s) {
    uint h = p.x * 0x8da6b343u ^ p.y * 0xd8163841u ^ p.z * 0xcb1ab31fu ^ s * 0x9e3779b9u;
    h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16;
    return h;
}
float rnd(ivec3 i, uint s) { return float(hash3(uvec3(i + 4096), s) & 0xffffffu) / 16777215.0; }

float vnoise(vec3 p, uint s) {
    ivec3 i = ivec3(floor(p));
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float n000 = rnd(i + ivec3(0,0,0), s), n100 = rnd(i + ivec3(1,0,0), s);
    float n010 = rnd(i + ivec3(0,1,0), s), n110 = rnd(i + ivec3(1,1,0), s);
    float n001 = rnd(i + ivec3(0,0,1), s), n101 = rnd(i + ivec3(1,0,1), s);
    float n011 = rnd(i + ivec3(0,1,1), s), n111 = rnd(i + ivec3(1,1,1), s);
    return mix(mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y),
               mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y), u.z);
}

float fbm(vec3 p, int oct, uint s) {
    float a = 0.5, sum = 0.0, norm = 0.0;
    for (int i = 0; i < oct; i++) {
        sum += a * vnoise(p, s + uint(i) * 101u);
        norm += a;
        p = p * 2.03 + vec3(17.1, 9.2, 5.7);
        a *= 0.5;
    }
    return sum / norm;
}

// Cloud density (0..1) at a unit direction.
float density(vec3 d, uint s) {
    vec3 o = vec3(float(s & 255u), float((s >> 8) & 255u), float((s >> 16) & 255u)) * 0.37;
    // domain warp: swirls the large shapes so they do not read as plain noise
    vec3 w = vec3(fbm(d * 2.0 + o, 3, s), fbm(d * 2.0 + o + 31.7, 3, s + 7u), fbm(d * 2.0 + o + 63.3, 3, s + 13u)) - 0.5;
    vec3 p = d * 2.6 + o + w * 1.6;
    float big = fbm(p, 5, s + 3u);
    float detail = fbm(p * 4.0 + 11.0, 4, s + 5u);
    float v = big * 0.72 + detail * 0.28;
    // cloud belts: a little more cover near the equator and mid latitudes
    float belt = 0.5 + 0.5 * cos(d.y * 7.0);
    v += (belt - 0.5) * 0.10;
    // fbm clusters around 0.5: stretch it so the cover control in the material has room to work
    return clamp((v - 0.5) * 1.75 + 0.5, 0.0, 1.0);
}

void main() {
    uint idx = gl_GlobalInvocationID.x;
    if (idx >= pc.W * pc.H) return;
    uint x = idx % pc.W;
    uint y = idx / pc.W;
    float lon = (float(x) + 0.5) / float(pc.W) * 2.0 * PI;
    float lat = ((float(y) + 0.5) / float(pc.H) - 0.5) * PI;
    vec3 d = vec3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon));

    float dn = density(d, pc.seed);
    // self shading: thicker cloud is a little darker at its core, thin edges catch the light
    float shade = mix(1.0, 0.72, smoothstep(0.45, 1.0, dn));
    uint a = uint(clamp(dn, 0.0, 1.0) * 255.0 + 0.5);
    uint c = uint(clamp(shade, 0.0, 1.0) * 255.0 + 0.5);
    outPix[idx] = c | (c << 8) | (c << 16) | (a << 24);
}
";

        // True when any sampled pixel has a non-zero density (an all-zero map means the GPU result has not arrived).
        private static bool HasClouds(byte[] rgba)
        {
            for (int i = 3; i < rgba.Length; i += 4 * 61)
                if (rgba[i] != 0)
                    return true;
            return false;
        }

        /// <summary>A stable cloud seed (1..65535) from a name, so every planet gets its own sky that never changes between runs.</summary>
        public static float SeedFor(string? name)
        {
            uint h = 2166136261u;
            foreach (char c in name ?? "")
                h = (h ^ c) * 16777619u;
            return 1f + (h % 65535u);
        }

        /// <summary>Why the last <see cref="Generate"/> returned null.</summary>
        public static string LastError { get; private set; } = "";

        /// <summary>
        /// Runs the compute shader and returns the cloud map (width x width/2, RGBA8), or null when the Vulkan device is
        /// not up yet or the shader failed (see <see cref="LastError"/>); callers retry later. Safe to call from a
        /// script's OnInit/OnUpdate. The result belongs to the caller (Dispose it when no longer wanted).
        /// </summary>
        public static Tex2D? Generate(float seed, float widthPx)
        {
            int width = (int)widthPx;
            if (width < 64) width = DefaultWidth;
            if (width > 8192) width = 8192;
            int height = width / 2;
            int count = width * height;

            try
            {
                byte[] pixels = new byte[count * 4];
                var blob = new RlGpuBufferBlob("CloudOut", RlGpuBufferAccess.Write, "uint", pixels, count, 4);
                byte[] push = new byte[16];
                BitConverter.GetBytes((uint)width).CopyTo(push, 0);
                BitConverter.GetBytes((uint)height).CopyTo(push, 4);
                BitConverter.GetBytes((uint)(int)MathF.Round(seed)).CopyTo(push, 8);

                var req = new RlGpuDispatchRequest
                {
                    // One dispatcher slot per (seed, size): its first call is synchronous and a later async result can
                    // only ever be the same sky, never another planet's.
                    ClassName = $"PlanetCloudGen_{(uint)(int)MathF.Round(seed)}_{width}",
                    GlslSource = ComputeSource,
                    Count = count,
                    Buffers = new[] { blob },
                    PushConstants = push,
                };
                if (!RlGpuVulkanDispatch.TryDispatch(req))
                {
                    LastError = "Vulkan compute not available yet";
                    return null;
                }

                // TryDispatch only waits for its result on the first call of a (class, size) pair; every later call is
                // asynchronous and hands back the PREVIOUS dispatch's data (empty for a second planet). Dispatch again
                // until the buffer really holds clouds: the second call collects the first one's result.
                for (int attempt = 0; attempt < 3 && !HasClouds(blob.Data); attempt++)
                {
                    if (!RlGpuVulkanDispatch.TryDispatch(req))
                    {
                        LastError = "Vulkan compute not available yet";
                        return null;
                    }
                }
                if (!HasClouds(blob.Data))
                {
                    LastError = "compute returned no data";
                    return null;
                }
                var tex = new Tex2D(width, height, blob.Data);
                tex.GenerateMipmaps = true;
                LastError = "";
                return tex;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                EngineDiagnostics.Print($"[PlanetClouds] generate failed: {ex.Message}");
                return null;
            }
        }

        // ------------------------------------------------------------------ material helpers (RL cannot name the
        // generated material subclass, so these go through reflection)

        /// <summary>Sets a float [GraphVariable] property of a user material (e.g. CloudRotation). False when missing.</summary>
        public static bool SetFloat(UserMaterial? mat, string name, float value)
        {
            if (mat == null) return false;
            var p = mat.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (p == null || !p.CanWrite || p.PropertyType != typeof(float)) return false;
            p.SetValue(mat, value);
            return true;
        }

        /// <summary>Sets a vec3 [GraphVariable] property of a user material.</summary>
        public static bool SetVec3(UserMaterial? mat, string name, float x, float y, float z)
        {
            if (mat == null) return false;
            var p = mat.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (p == null || !p.CanWrite || p.PropertyType != typeof(OpenTK.Mathematics.Vector3)) return false;
            p.SetValue(mat, new OpenTK.Mathematics.Vector3(x, y, z));
            return true;
        }

        /// <summary>Binds a texture to a user material's sampler (e.g. "CloudMap").</summary>
        public static void SetTexture(UserMaterial? mat, string name, Tex2D? tex)
        {
            if (mat == null || tex == null) return;
            mat.Textures[name] = tex;
        }
    }
}
