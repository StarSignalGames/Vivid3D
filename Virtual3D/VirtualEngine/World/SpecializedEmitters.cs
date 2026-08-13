using System;
using System.Collections.Generic;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    /// <summary>
    /// Particles orbit the emitter center and can be pulled inward or pushed outward.
    /// </summary>
    public class VortexEmitter : ParticleEmitter
    {
        [Category("Vortex")]
        public float OrbitSpeed { get; set; } = 4.0f;
        [Category("Vortex")]
        public float PullForce { get; set; } = 20.0f;
        [Category("Vortex")]
        public float InitialRadius { get; set; } = 50.0f;

        public VortexEmitter()
        {
            // Default vortex look: magical blue/purple
            StartColor = new Vector4(0.5f, 0.2f, 1.0f, 1.0f);
            EndColor = new Vector4(0.2f, 0.8f, 1.0f, 0.0f);
            ParticleLife = 3.0f;
            EmissionRate = 20;
        }

        public override void Emit(float angle)
        {
            // Spawn at a radius
            float rAngle = (float)(_rnd.NextDouble() * Math.PI * 2.0);
            Vector2 offset = new Vector2((float)Math.Cos(rAngle), (float)Math.Sin(rAngle)) * InitialRadius;
            
            var p = CreateDefaultParticle(angle);
            p.Position = WorldPosition + offset;
            // Initial tangential velocity
            Vector2 tangent = new Vector2(-offset.Y, offset.X);
            p.Velocity = tangent * OrbitSpeed;
            
            Particles.Add(p);
        }

        public override void UpdateParticles(float dt)
        {
            base.UpdateParticles(dt);

            Vector2 center = WorldPosition;
            for (int i = 0; i < Particles.Count; i++)
            {
                var p = Particles[i];
                Vector2 toCenter = center - p.Position;
                float distSq = toCenter.LengthSquared;
                if (distSq < 1.0f) continue;

                float dist = (float)Math.Sqrt(distSq);
                Vector2 dir = toCenter / dist;

                // 1. Pull towards center
                p.Velocity += dir * PullForce * dt;

                // 2. Orbital force (Perpendicular to radius)
                Vector2 tangent = new Vector2(-dir.Y, dir.X);
                p.Velocity += tangent * OrbitSpeed * 10.0f * dt;

                Particles[i] = p;
            }
        }
    }

    /// <summary>
    /// Spawns a synchronized burst of particles in an expanding ring.
    /// </summary>
    public class ShockwaveEmitter : ParticleEmitter
    {
        [Category("Shockwave")]
        public int RingParticleCount { get; set; } = 32;
        [Category("Shockwave")]
        public float ExpansionSpeed { get; set; } = 200.0f;

        public ShockwaveEmitter()
        {
            RenderMode = ParticleRenderMode.Streak;
            StreakFactor = 2.0f;
            ParticleLife = 0.5f;
            StartSize = 8.0f;
            EndSize = 24.0f;
            StartColor = new Vector4(1, 1, 1, 1);
            EndColor = new Vector4(1, 1, 1, 0);
            UseSolidColorStreaks = true;
        }

        public override void Emit(float angle)
        {
            // We ignore standard auto-emission count and spawn a full ring on each 'Emit' trigger
            for (int i = 0; i < RingParticleCount; i++)
            {
                float rAngle = (float)(i * Math.PI * 2.0 / RingParticleCount);
                Vector2 dir = new Vector2((float)Math.Cos(rAngle), (float)Math.Sin(rAngle));
                
                var p = CreateDefaultParticle(rAngle);
                p.Velocity = dir * ExpansionSpeed;
                Particles.Add(p);
            }
        }
    }

    /// <summary>
    /// Advanced fire with rising heat force and horizontal turbulence.
    /// </summary>
    public class AdvancedFireEmitter : ParticleEmitter
    {
        [Category("Fire")]
        public float HeatForce { get; set; } = 60.0f;
        [Category("Fire")]
        public float Turbulence { get; set; } = 30.0f;

        public AdvancedFireEmitter()
        {
            StartColor = new Vector4(1.0f, 0.8f, 0.2f, 1.0f);
            EndColor = new Vector4(1.0f, 0.1f, 0.0f, 0.0f);
            ParticleLife = 1.5f;
            StartSize = 16.0f;
            EndSize = 4.0f;
            Gravity = new Vector2(0, 0); // We handle custom rising force
        }

        public override void UpdateParticles(float dt)
        {
            base.UpdateParticles(dt);

            for (int i = 0; i < Particles.Count; i++)
            {
                var p = Particles[i];
                
                // Rising heat (Upward acceleration)
                p.Velocity.Y -= HeatForce * dt;

                // Horizontal Turbulence
                float noise = (float)(_rnd.NextDouble() * 2.0 - 1.0);
                p.Velocity.X += noise * Turbulence * dt;

                Particles[i] = p;
            }
        }

        public override void Emit(float angle)
        {
            var p = CreateDefaultParticle(angle);
            // Add some initial upward velocity
            p.Velocity = new Vector2((float)((_rnd.NextDouble() * 2.0 - 1.0) * Turbulence), -HeatForce * 0.5f);
            Particles.Add(p);
        }
    }

    /// <summary>
    /// Leaves segmented trails behind as the emitter moves.
    /// </summary>
    public class TrailEmitter : ParticleEmitter
    {
        [Category("Trail")]
        public float MinDistance { get; set; } = 10.0f;
        
        private Vector2 _lastEmitPos;
        private float _lastEmitZ;

        public TrailEmitter()
        {
            RenderMode = ParticleRenderMode.Streak;
            StartColor = new Vector4(1, 1, 1, 0.5f);
            EndColor = new Vector4(1, 1, 1, 0);
            ParticleLife = 1.0f;
            _lastEmitPos = WorldPosition;
        }

        public override void UpdateParticles(float dt)
        {
            base.UpdateParticles(dt);

            float distSq = (WorldPosition - _lastEmitPos).LengthSquared;
            if (distSq > MinDistance * MinDistance)
            {
                SpawnTrailSegment();
                _lastEmitPos = WorldPosition;
                _lastEmitZ = 0; // Assuming 2D for now, can extend to Z
            }
        }

        private void SpawnTrailSegment()
        {
            var p = new Particle
            {
                Position = WorldPosition,
                P0 = _lastEmitPos,
                P0Z = _lastEmitZ,
                UseP0 = true,
                Z = 0,
                Velocity = Vector2.Zero,
                Age = 0.1f,
                Life = ParticleLife,
                MaxLife = ParticleLife,
                BirthColor = StartColor,
                DeathColor = EndColor,
                StartSize = StartSize,
                EndSize = EndSize,
                TextureIndex = (TexturePaths.Count > 0) ? _rnd.Next(TexturePaths.Count) : 0
            };
            p.Color = p.BirthColor;
            p.Size = p.StartSize;
            Particles.Add(p);
        }

        public override void Emit(float angle)
        {
            // Auto-emission is usually disabled or produces small filler particles.
            // Main trail is motion-based.
        }
    }
}
