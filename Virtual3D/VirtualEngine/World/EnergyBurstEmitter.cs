using OpenTK.Mathematics;
using System.Collections.Generic;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace Virtual3D.World
{
    public class EnergyBurstEmitter : ParticleEmitter
    {
        private class BoltState
        {
            public int TargetSegments;
            public int SegmentsEmitted;
            public Vector2 LastPos;
            public float LastZ;
            public float Timer;
            public float CurrentAngle;
            public float InitialAngle;
        }

        private List<BoltState> _activeBolts = new List<BoltState>();

        [Category("Lightning")]
        public int MaxSegments { get; set; } = 5;
        [Category("Lightning")]
        public float SegmentLengthMin { get; set; } = 20f;
        [Category("Lightning")]
        public float SegmentLengthMax { get; set; } = 40f;
        [Category("Lightning")]
        public float SegmentSpread { get; set; } = 45f;
        [Category("Lightning")]
        public float SegmentDelayMin { get; set; } = 0.05f;
        [Category("Lightning")]
        public float SegmentDelayMax { get; set; } = 0.15f;

        public EnergyBurstEmitter()
        {
            RenderMode = ParticleRenderMode.Streak;
            // Default lightning-like colors
            StartColor = new Vector4(0.8f, 0.9f, 1.0f, 1.0f);
            EndColor = new Vector4(0.4f, 0.6f, 1.0f, 0.0f);
        }

        public override void UpdateParticles(float dt)
        {
            base.UpdateParticles(dt);

            // Manage bolt growth
            for (int i = _activeBolts.Count - 1; i >= 0; i--)
            {
                var bolt = _activeBolts[i];
                bolt.Timer -= dt;

                if (bolt.Timer <= 0 && bolt.SegmentsEmitted < bolt.TargetSegments)
                {
                    GrowBolt(bolt);
                    bolt.Timer = SegmentDelayMin + (float)(_rnd.NextDouble() * (SegmentDelayMax - SegmentDelayMin));
                }

                if (bolt.SegmentsEmitted >= bolt.TargetSegments)
                {
                    _activeBolts.RemoveAt(i);
                }
            }
        }

        private void StartNewBolt(float angle)
        {
            var bolt = new BoltState
            {
                TargetSegments = MaxSegments,
                SegmentsEmitted = 0,
                LastPos = WorldPosition,
                CurrentAngle = angle,
                InitialAngle = angle,
                LastZ = 0,
                Timer = 0
            };
            
            _activeBolts.Add(bolt);
            // First segment (0 to 1) instantly
            GrowBolt(bolt);
        }

        private void GrowBolt(BoltState bolt)
        {
            float spread = MathHelper.DegreesToRadians(SegmentSpread);
            bolt.CurrentAngle += (float)((_rnd.NextDouble() * 2.0 - 1.0) * spread);

            // If in Directional mode, don't let the bolt wander TOO far from its initial direction
            if (Shape == EmissionShape.Directional)
            {
                float maxDeviation = MathHelper.DegreesToRadians(DirectionSpan + 10); // Allow some wiggle room
                float diff = bolt.CurrentAngle - bolt.InitialAngle;
                // Normalize diff to -PI to PI
                while (diff > Math.PI) diff -= (float)Math.PI * 2;
                while (diff < -Math.PI) diff += (float)Math.PI * 2;

                if (Math.Abs(diff) > maxDeviation)
                {
                    bolt.CurrentAngle = bolt.InitialAngle + Math.Sign(diff) * maxDeviation;
                }
            }
            
            float length = SegmentLengthMin + (float)(_rnd.NextDouble() * (SegmentLengthMax - SegmentLengthMin));
            
            Vector2 dir = new Vector2((float)Math.Cos(bolt.CurrentAngle), (float)Math.Sin(bolt.CurrentAngle));
            Vector2 nextPos = bolt.LastPos + dir * length;
            float nextZ = bolt.LastZ;

            // Collision check
            if (CollisionsEnabled && Virtual3D.Core.GameManager.CurrentMap != null)
            {
                var map = Virtual3D.Core.GameManager.CurrentMap;
                var hit = map.Raycast(bolt.LastPos, nextPos);
                if (hit != null)
                {
                    nextPos = hit.HitPoint;
                    
                    // Reflect direction
                    Vector2 normal = hit.HitNormal;
                    Vector2 incident = dir;
                    float dot = Vector2.Dot(incident, normal);
                    Vector2 reflection = incident - 2 * dot * normal;
                    bolt.CurrentAngle = (float)Math.Atan2(reflection.Y, reflection.X);

                    // Trigger collision effect
                    SpawnCollisionFX(nextPos, normal);
                }
            }

            // Apply size variation
            float v = 1.0f + (float)(_rnd.NextDouble() * 2.0 - 1.0) * SizeVariation;

            // Spawn the segment particle
            var p = new Particle
            {
                Position = nextPos,
                P0 = bolt.LastPos,
                P0Z = bolt.LastZ,
                UseP0 = true,
                Z = nextZ,
                Velocity = Vector2.Zero,
                Age = 0.1f, // Show immediately
                Life = ParticleLife,
                MaxLife = ParticleLife,
                BirthColor = StartColor,
                DeathColor = EndColor,
                StartSize = StartSize * v,
                EndSize = EndSize * v,
                TextureIndex = (TexturePaths.Count > 0) ? _rnd.Next(TexturePaths.Count) : 0
            };
            p.Color = p.BirthColor;
            p.Size = p.StartSize;
            Particles.Add(p);

            bolt.LastPos = nextPos;
            bolt.LastZ = nextZ;
            bolt.SegmentsEmitted++;
        }

        public override void Emit(float angle)
        {
            StartNewBolt(angle);
        }

        public override void Render(Draw2D renderer, GameCamera camera, Vector2 viewportOffset, Vector2 viewportSize)
        {
            Vector2 viewCenter = viewportOffset + viewportSize * 0.5f;

            foreach (var p in Particles)
            {
                // Current head position
                Vector2 relHead = (p.Position - camera.Position) * camera.Scale;
                Vector2 head2D = viewCenter + Virtual3D.Core.GameMaths.RotateVec2(relHead, camera.Rotation);
                Vector2 head = new Vector2(head2D.X, head2D.Y - p.Z * camera.Scale);

                // FIXED segment start position (P0)
                Vector2 relTail = (p.P0 - camera.Position) * camera.Scale;
                Vector2 tail2D = viewCenter + Virtual3D.Core.GameMaths.RotateVec2(relTail, camera.Rotation);
                Vector2 tail = new Vector2(tail2D.X, tail2D.Y - p.P0Z * camera.Scale);

                float tailSizeMult = 1.0f + p.P0Z * ZScaleAmount;
                float tailScreenSize = p.Size * tailSizeMult * camera.Scale;
                
                float headSizeMult = 1.0f + p.Z * ZScaleAmount;
                float screenSize = p.Size * headSizeMult * camera.Scale;

                Tex2D? tex = (p.TextureIndex >= 0 && p.TextureIndex < RuntimeTextures.Count) ? RuntimeTextures[p.TextureIndex] : null;
                Tex2D? drawTex = UseSolidColorStreaks ? null : tex;

                renderer.DrawStreak(tail, head, tailScreenSize, screenSize, p.Color, drawTex);
            }
        }
    }
}
