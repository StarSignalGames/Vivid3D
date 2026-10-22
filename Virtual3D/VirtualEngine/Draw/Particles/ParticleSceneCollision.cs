using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.World;

namespace Virtual3D.Draw.Particles
{
    /// <summary>
    /// CPU bridge: after Vulkan particle sim (previous frame), OpenCL/CPU mesh raycasts
    /// update billboard Position/Velocity for scene collision (smoke stick/slide, bounce).
    /// </summary>
    public static class ParticleSceneCollision
    {
        public const int DefaultRayBudget = 4096;
        private const float MinCastLength = 1e-4f;
        private const float PushEpsilon = 0.002f;

        private static bool _meshesPreloaded;
        private static GameGraph? _preloadedGraph;

        private struct CollideEmitterInfo
        {
            public float Radius;
            public float Size;
            public float Mode;
            public float Param;
        }

        /// <summary>
        /// Collide alive quads from CollideWithScene emitters against scene meshes.
        /// Call once per frame before recording the next particle compute pass.
        /// </summary>
        public static int Apply(
            ParticleSystemManager particles,
            GameGraph? graph,
            float dt,
            int rayBudget = DefaultRayBudget)
        {
            if (particles == null)
                return 0;
            if (graph == null)
                return 0;
            if (dt <= 0f || rayBudget <= 0)
                return 0;

            bool hasCollideEmitters = particles.HasCollidingEmittersConfigured();
            if (!hasCollideEmitters)
                return 0;

            if (!particles.TryGetCollidingParticleSnapshot(out var snapshot))
                return 0;

            EnsureMeshesPreloaded(graph);

            var byEmitter = new Dictionary<uint, CollideEmitterInfo>(16);
            var snap = particles.Emitters.SnapshotSpan();
            for (int i = 0; i < snap.Length; i++)
            {
                var emitter = snap[i];
                if (emitter is not QuadParticleEmitter quad || !quad.CollideWithScene)
                    continue;

                float mode = quad.CollisionResponse == ParticleCollisionResponse.Bounce ? 2f : 1f;
                float param = mode >= 1.5f
                    ? Math.Clamp(quad.CollisionRestitution, 0f, 1f)
                    : Math.Clamp(quad.CollisionFriction, 0f, 1f);

                byEmitter[emitter.EmitterId] = new CollideEmitterInfo
                {
                    Radius = Math.Max(0.001f, quad.CollisionRadius),
                    Size = Math.Max(0.01f, quad.Size),
                    Mode = mode,
                    Param = param,
                };
            }

            if (byEmitter.Count == 0)
                return 0;

            int capacity = Math.Min(rayBudget, snapshot.Count);
            var starts = new Vector3[capacity];
            var ends = new Vector3[capacity];
            var particleIndices = new int[capacity];
            var modes = new float[capacity];
            var paramsArr = new float[capacity];
            var radii = new float[capacity];
            int rayCount = 0;

            int stride = 1;
            if (snapshot.Count > capacity)
                stride = (snapshot.Count + capacity - 1) / capacity;

            unsafe
            {
                for (int i = 0; i < snapshot.Count && rayCount < capacity; i += stride)
                {
                    int pIdx = (int)snapshot.AliveIndices[i];
                    ref GpuParticle p = ref snapshot.Particles[pIdx];
                    if ((p.TypeFlags & ParticleTypeFlags.Quad) == 0)
                        continue;
                    if ((p.TypeFlags & ParticleTypeFlags.Alive) == 0)
                        continue;

                    float collideMode = p.Extra.Y;
                    float collideParam = Math.Clamp(p.Extra.Z, 0f, 1f);
                    float radius = 0.05f;
                    float size = Math.Max(0.05f, p.Size);

                    if (byEmitter.TryGetValue(p.EmitterId, out var info))
                    {
                        if (collideMode < 0.5f)
                            collideMode = info.Mode;
                        collideParam = info.Param;
                        radius = info.Radius;
                        size = info.Size;
                    }
                    else if (collideMode < 0.5f)
                    {
                        continue;
                    }

                    Vector3 pos = p.Position.Xyz;
                    Vector3 vel = p.Velocity.Xyz;

                    Vector3 delta = vel * dt;
                    float travel = delta.Length;
                    float minTravel = Math.Max(radius, size * 0.5f);
                    if (travel < minTravel)
                    {
                        if (vel.LengthSquared < 1e-8f)
                            delta = new Vector3(0f, minTravel, 0f);
                        else
                            delta = Vector3.Normalize(vel) * minTravel;
                        travel = delta.Length;
                    }

                    float castLen = travel + radius;
                    Vector3 dir = delta / travel;
                    starts[rayCount] = pos - dir * radius;
                    ends[rayCount] = pos + dir * castLen;
                    particleIndices[rayCount] = pIdx;
                    modes[rayCount] = collideMode;
                    paramsArr[rayCount] = collideParam;
                    radii[rayCount] = radius;
                    rayCount++;
                }

                if (rayCount == 0)
                    return 0;

                if (rayCount < starts.Length)
                {
                    Array.Resize(ref starts, rayCount);
                    Array.Resize(ref ends, rayCount);
                }

                RayCastHit[] hits = graph.RayCastBatch(starts, ends);
                int resolved = 0;

                for (int i = 0; i < rayCount; i++)
                {
                    ref RayCastHit hit = ref hits[i];
                    if (!hit.Hit)
                        continue;

                    ref GpuParticle p = ref snapshot.Particles[particleIndices[i]];
                    Vector3 n = hit.Normal;
                    if (n.LengthSquared < 1e-8f)
                    {
                        Vector3 castDir = ends[i] - starts[i];
                        if (castDir.LengthSquared > 1e-8f)
                            n = -Vector3.Normalize(castDir);
                        else
                            n = -Vector3.UnitY;
                    }
                    else
                    {
                        n = n.Normalized();
                    }

                    float collideMode = modes[i];
                    float param = paramsArr[i];
                    float radius = radii[i];

                    p.Position = new Vector4(hit.Position + n * (radius + PushEpsilon), p.Position.W);
                    if (p.Extra.Y < 0.5f)
                        p.Extra = new Vector4(p.Extra.X, collideMode, param, p.Extra.W);

                    Vector3 vel = p.Velocity.Xyz;

                    if (collideMode >= 1.5f)
                    {
                        float vn = Vector3.Dot(vel, n);
                        if (vn < 0f)
                            vel = (vel - 2f * vn * n) * param;
                    }
                    else
                    {
                        float vn = Vector3.Dot(vel, n);
                        if (vn < 0f)
                            vel -= n * vn;
                        vel *= Math.Max(0f, 1f - param);
                    }

                    p.Velocity = new Vector4(vel, p.Velocity.W);
                    resolved++;
                }

                return resolved;
            }
        }

        public static void ResetPreload()
        {
            _meshesPreloaded = false;
            _preloadedGraph = null;
        }

        private static void EnsureMeshesPreloaded(GameGraph graph)
        {
            if (_meshesPreloaded && ReferenceEquals(_preloadedGraph, graph))
                return;

            CurrentScene.PreferGpuPicking();
            graph.PreloadGpuPickMeshes();

            _preloadedGraph = graph;
            _meshesPreloaded = true;
        }
    }
}
