using OpenTK.Mathematics;
using System.Collections.Generic;
using Virtual3D.Draw;
using Virtual3D.UI;
using System;
using System.ComponentModel;
using Virtual3D.Core;
using System.Text.Json;
using System.IO;

namespace Virtual3D.World
{
    public class Particle
    {
        public Vector2 Position;
        public Vector2 PrevPosition;
        public Vector2 Velocity;
        public float Life; // Current life in seconds
        public float MaxLife; // Max life in seconds
        public Vector4 Color;
        public Vector4 BirthColor;
        public Vector4 DeathColor;
        public float Size;
        public float StartSize;
        public float EndSize;
        public float Z;
        public float PrevZ;
        public float ZVelocity;
        public Vector2 WorldDelta;
        public float ZDelta;
        public float Age;
        public int TextureIndex;

        // Custom segment data for lightning/trails
        public Vector2 P0;
        public float P0Z;
        public bool UseP0;
        
        public bool IsDead => Life <= 0;
    }

    public enum EmitterMode
    {
        Once,
        Loop
    }


    public enum EmissionShape
    {
        Directional,
        Radial,
        Random
    }

    public enum ParticleRenderMode
    {
        Billboard,
        Streak
    }

    public abstract class ParticleEmitter : GameObject
    {
        public List<Particle> Particles = new List<Particle>();

        [Category("Emission")]
        [Description("Number of particles spawned per emission burst.")]
        [Range(1.0f, 100.0f)]
        public float EmissionCount { get; set; } = 5.0f; // Particles per emission
        
        [Category("Emission")]
        [Description("Delay in seconds between emission bursts (0 = every frame).")]
        [Range(0.0f, 5.0f)]
        public float EmissionRate { get; set; } = 1.0f; // Seconds between emissions (0 = every frame)
        
        [Category("Emission")]
        public EmissionShape Shape { get; set; } = EmissionShape.Random;
        
        [Category("Emission")]
        public float DirectionSpan { get; set; } = 0.0f; // Degrees +/- from WorldRotation
        
        [Category("Movement")]
        [Description("Minimum starting speed for particles.")]
        [Range(0.0f, 1000.0f)]
        public float MinSpeed { get; set; } = 50.0f;
        
        [Category("Movement")]
        [Description("Maximum starting speed for particles.")]
        [Range(0.0f, 1000.0f)]
        public float MaxSpeed { get; set; } = 100.0f;

        [Category("Movement")]
        public float MinZSpeed { get; set; } = 0.0f;

        [Category("Movement")]
        public float MaxZSpeed { get; set; } = 0.0f;

        [Category("Movement")]
        [Description("Downward gravity acceleration for particles.")]
        [Range(-2000.0f, 2000.0f)]
        public float ZGravity { get; set; } = 400.0f;

        [Category("Movement")]
        public float Restitution { get; set; } = 0.5f;

        [Category("Movement")]
        public bool CollisionsEnabled { get; set; } = false;

        [Category("Movement")]
        public float CollisionHeight { get; set; } = 64.0f;

        [Category("Movement")]
        public float ZScaleAmount { get; set; } = 0.0f;

        [Category("Particle")]
        public float StreakFactor { get; set; } = 1.0f;

        [Category("Particle")]
        public bool UseSolidColorStreaks { get; set; } = false;
        
        [Category("Particle")]
        public List<string> TexturePaths { get; set; } = new List<string>();

        [Browsable(false)]
        public List<Tex2D> RuntimeTextures { get; private set; } = new List<Tex2D>();
        
        private string _lastPathsKey = "";
        
        [Category("Particle")]
        public ParticleRenderMode RenderMode { get; set; } = ParticleRenderMode.Billboard;

        protected static Random _rnd = new Random();

        [Category("State")]
        public EmitterMode Mode { get; set; } = EmitterMode.Loop;
        
        private float _emissionTimer;
        private bool _hasEmittedOnce;
        
        // Properties for customization
        [Category("Particle")]
        [Description("Seconds before a particle is destroyed.")]
        [Range(0.1f, 10.0f)]
        public float ParticleLife { get; set; } = 2.0f;
        
        [Category("Emission")]
        public float EmissionDuration { get; set; } = 1.0f; // Seconds to emit in 'Once' mode

        [Category("State")]
        public bool ActivateOnPlay { get; set; } = true;
        
        [Category("Movement")]
        public Vector2 Gravity { get; set; } = new Vector2(0, 0);

        [Category("State")]
        public bool IsPlaying { get; set; } = false;

        [Browsable(false)]
        public int PlayCount { get; private set; } = 0;

        [Category("State")]
        public bool AutoDestroyWhenFinished { get; set; } = true;

        [Category("Collision Response")]
        public string? CollisionFXPath 
        { 
            get => _collisionFXPath; 
            set 
            {
                if (_collisionFXPath != value)
                {
                    _collisionFXPath = value;
                    if (!string.IsNullOrEmpty(_collisionFXPath)) LoadCollisionFX(_collisionFXPath);
                    else _collisionFXTemplate = null;
                }
            } 
        }
        private string? _collisionFXPath;

        [Category("Collision Response")]
        public bool AlignToCollisionNormal { get; set; } = true;

        private ParticleEmitter? _collisionFXTemplate;

        public void LoadCollisionFX(string relativePath)
        {
            try
            {
                string fullPath = Path.IsPathRooted(relativePath) ? relativePath : Path.Combine(ProjectInfo.CurrentProjectPath, relativePath);
                if (File.Exists(fullPath))
                {
                    string json = File.ReadAllText(fullPath);
                    _collisionFXTemplate = ParticleFXSerializer.Load(json);
                    if (_collisionFXTemplate != null)
                    {
                        PrepareTemplate(_collisionFXTemplate);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ParticleEmitter] Failed to load Collision FX {relativePath}: {ex.Message}");
            }
        }

        private void PrepareTemplate(ParticleEmitter e)
        {
            e.IsPlaying = false;
            e.Particles.Clear();
            foreach (var child in e.Children)
            {
                if (child is ParticleEmitter ce) PrepareTemplate(ce);
            }
        }

        [Category("Serialization")]
        public string? PFXPath 
        { 
            get => _pfxPath; 
            set 
            {
                if (_pfxPath != value)
                {
                    _pfxPath = value;
                    if (!string.IsNullOrEmpty(_pfxPath)) LoadPFX(_pfxPath);
                }
            } 
        }
        public static ParticleEmitter? CreateFromPFX(string relativePath)
        {
            try
            {
                string fullPath = Path.IsPathRooted(relativePath) ? relativePath : Path.Combine(ProjectInfo.CurrentProjectPath, relativePath);
                if (File.Exists(fullPath))
                {
                    string json = File.ReadAllText(fullPath);
                    var emitter = ParticleFXSerializer.Load(json);
                    if (emitter != null)
                    {
                        emitter.PFXPath = relativePath;
                        return emitter;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ParticleEmitter] Failed to create from PFX {relativePath}: {ex.Message}");
            }
            return null;
        }

        private string? _pfxPath;

        public void LoadPFX(string relativePath)
        {
            try
            {
                string fullPath = Path.IsPathRooted(relativePath) ? relativePath : Path.Combine(ProjectInfo.CurrentProjectPath, relativePath);
                if (File.Exists(fullPath))
                {
                    string json = File.ReadAllText(fullPath);
                    var pfx = JsonSerializer.Deserialize<ParticleFXSerializer.PFXData>(json);
                    if (pfx != null)
                    {
                        // We don't want to change the Name if it's already set in the map, 
                        // but PFX might have its own name. For soft-ref, map name usually wins or they match.
                        ParticleFXSerializer.ApplyEmitterData(this, pfx.Root);
                        _pfxPath = relativePath; // Ensure it stays as the relative path
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ParticleEmitter] Failed to load PFX {relativePath}: {ex.Message}");
            }
        }

        [Category("State")]
        public bool IgnoreAutoDestroy { get; set; } = false;

        [Category("Color")]
        public Vector4 StartColor { get; set; } = Vector4.One;
        [Category("Color")]
        public Vector4 StartColor2 { get; set; } = Vector4.One;
        [Category("Color")]
        public Vector4 EndColor { get; set; } = new Vector4(1, 1, 1, 0); 
        [Category("Color")]
        public Vector4 EndColor2 { get; set; } = new Vector4(1, 1, 1, 0); 

        [Category("Size")]
        [Description("Particle size at emission.")]
        [Range(1.0f, 256.0f)]
        public float StartSize { get; set; } = 16.0f;
        [Category("Size")]
        [Description("Particle size at end of life.")]
        [Range(1.0f, 256.0f)]
        public float EndSize { get; set; } = 16.0f;
        [Category("Size")]
        [Description("Random variation in starting size (0-1 multiplier).")]
        [Range(0.0f, 1.0f)]
        public float SizeVariation { get; set; } = 0.0f; // 0.0 to 1.0 multiplier variation

        protected Particle CreateDefaultParticle(float angle)
        {
            float v = 1.0f + (float)(_rnd.NextDouble() * 2.0 - 1.0) * SizeVariation;
            var p = new Particle
            {
                Position = WorldPosition,
                Velocity = Vector2.Zero,
                Life = ParticleLife,
                MaxLife = ParticleLife,
                Age = 0,
                BirthColor = StartColor,
                DeathColor = EndColor,
                StartSize = StartSize * v,
                EndSize = EndSize * v,
                TextureIndex = (RuntimeTextures.Count > 0) ? _rnd.Next(RuntimeTextures.Count) : 0
            };
            p.Color = p.BirthColor;
            p.Size = p.StartSize;
            return p;
        }

        public virtual void OnInit()
        {
            if (_collisionFXTemplate == null && !string.IsNullOrEmpty(CollisionFXPath))
            {
                LoadCollisionFX(CollisionFXPath);
            }

            Reset();
            EngineDiagnostics.LogVerbose($"[ParticleEmitter] OnInit: {Name} (ActivateOnPlay: {ActivateOnPlay}, Mode: {Virtual3D.Core.ProjectInfo.CurrentRunMode})");
            
            bool shouldPlay = ActivateOnPlay;
            
            Virtual3D.World.GameObject? p = Parent;
            while (p != null)
            {
                if (p is ParticleEmitter pe && pe.ActivateOnPlay)
                {
                    shouldPlay = true;
                    break;
                }
                p = p.Parent;
            }

            if (shouldPlay && Virtual3D.Core.ProjectInfo.CurrentRunMode == Virtual3D.Core.RunMode.Playing)
            {
                IsPlaying = true;
            }

            EngineDiagnostics.LogVerbose($"[ParticleEmitter] OnInit: {Name} (ActivateOnPlay: {ActivateOnPlay}, Mode: {Virtual3D.Core.ProjectInfo.CurrentRunMode})");
        }

        public virtual void Reset()
        {
            _hasEmittedOnce = false;
            _emissionTimer = EmissionRate; // Trigger immediate emission
            _runningTimer = 0;
            PlayCount = 0;
            Particles.Clear();
        }

        public override void Update(float dt)
        {
            UpdateParticles(dt);
            base.Update(dt);
        }

        private float _runningTimer;

        public virtual void UpdateParticles(float dt)
        {
            // Sync RuntimeTextures
            bool needsSync = RuntimeTextures.Count != TexturePaths.Count;
            if (!needsSync)
            {
                for (int i = 0; i < TexturePaths.Count; i++)
                {
                    // Basic change detection: if we had a list, check if path changed.
                    // Since it's easier to just rebuild if anything might have changed.
                }
                // Actually, let's just use a simple hash or string compare of the whole list for now if it's dirty.
                // Or better yet, just clear and reload if we are in the editor and it's small.
            }

            // Let's use a simpler approach: track the last sync paths as a joined string.
            string currentPathsKey = string.Join("|", TexturePaths);
            if (_lastPathsKey != currentPathsKey)
            {
                _lastPathsKey = currentPathsKey;
                RuntimeTextures.Clear();

                foreach (var path in TexturePaths)
                {
                    var tex = Virtual3D.Core.ResourceManager.LoadTexture(path);
                    if (tex != null) RuntimeTextures.Add(tex);
                }
            }

            _runningTimer += dt;
            _emissionTimer += dt;
            
            int spawnCount = 0;

            if (IsPlaying)
            {
                bool canEmit = true;
                if (Mode == EmitterMode.Once)
                {
                    if (EmissionRate <= 0)
                    {
                        if (!_hasEmittedOnce)
                        {
                            spawnCount = (int)EmissionCount;
                            _hasEmittedOnce = true;
                            PlayCount++;
                            IsPlaying = false;
                        }
                        canEmit = false;
                    }
                    else
                    {
                        if (_runningTimer < EmissionDuration) { canEmit = true; }
                        else 
                        { 
                            canEmit = false;
                            PlayCount++;
                            IsPlaying = false; 
                        }
                    }
                }

                if (canEmit)
                {
                    if (EmissionRate <= 0)
                    {
                        spawnCount = (int)EmissionCount;
                    }
                    else
                    {
                        while (_emissionTimer >= EmissionRate)
                        {
                            spawnCount += (int)EmissionCount;
                            _emissionTimer -= EmissionRate;
                            if (Mode == EmitterMode.Once) break; 
                        }
                    }
                }
            }

            if (spawnCount > 0)
            {
                for (int i = 0; i < spawnCount; i++)
                {
                    float angle = 0;
                    if (Shape == EmissionShape.Random)
                    {
                        angle = (float)(_rnd.NextDouble() * Math.PI * 2.0);
                    }
                    else if (Shape == EmissionShape.Radial)
                    {
                        angle = (float)((Math.PI * 2.0 / spawnCount) * i);
                    }
                    else if (Shape == EmissionShape.Directional)
                    {
                        float baseAngle = MathHelper.DegreesToRadians(WorldDirection);
                        float span = MathHelper.DegreesToRadians(DirectionSpan);
                        angle = baseAngle + (float)((_rnd.NextDouble() * 2.0 - 1.0) * span);
                    }
                    
                    Emit(angle);
                }
            }

            // --- BATCH RAYCAST PREPARATION ---
            int count = Particles.Count;
            Vector2[] starts = new Vector2[count];
            Vector2[] ends = new Vector2[count];
            GameMap.RayCastResult?[] results = new GameMap.RayCastResult?[count];
            bool[] needsRaycast = new bool[count];
            var map = Virtual3D.Core.GameManager.CurrentMap;

            for (int i = 0; i < count; i++)
            {
                var p = Particles[i];
                if (CollisionsEnabled && p.Z < CollisionHeight && map != null)
                {
                    starts[i] = p.Position;
                    ends[i] = p.Position + p.Velocity * dt;
                    needsRaycast[i] = true;
                }
            }

            if (map != null)
            {
                map.BatchRaycast(starts, ends, results);
            }

            for (int i = Particles.Count - 1; i >= 0; i--)
            {
                var p = Particles[i];
                p.PrevPosition = p.Position;
                p.PrevZ = p.Z;
                p.Life -= dt;
                if (p.IsDead)
                {
                    Particles.RemoveAt(i);
                    continue;
                }
                
                p.Velocity += Gravity * dt;
                
                // --- Collision ---
                Vector2 nextPos = p.Position + p.Velocity * dt;
                
                if (needsRaycast[i] && results[i] != null)
                {
                    var res = results[i]!;
                    Vector2 hitNormal = res.HitNormal;
                    
                    // Manual reflection: V' = V - 2 * (V . N) * N
                    float dotVal = p.Velocity.X * hitNormal.X + p.Velocity.Y * hitNormal.Y;
                    p.Velocity = (p.Velocity - 2.0f * dotVal * hitNormal) * Restitution;
                    nextPos = res.HitPoint + hitNormal * 0.1f; // Push out slightly
                    
                    SpawnCollisionFX(nextPos, hitNormal);
                }

                // Store deltas before final position update
                float prevZVal = p.Z;
                Vector2 prevPosVal = p.Position;
                
                p.Position = nextPos;
                p.Age += dt;
                
                // Update Z (Height) velocity first, then apply to Z
                p.ZVelocity -= ZGravity * dt;
                p.Z += p.ZVelocity * dt;

                p.WorldDelta = p.Position - prevPosVal;
                p.ZDelta = p.Z - prevZVal;

                // Update color based on life
                float t = 1.0f - (p.Life / p.MaxLife);
                p.Color = Vector4.Lerp(p.BirthColor, p.DeathColor, t);
                
                // Update size based on life
                p.Size = p.StartSize + (p.EndSize - p.StartSize) * t; 

                // Ground Collision (Bounce)
                if (p.Z <= 0)
                {
                    p.Z = 0;
                    if (Math.Abs(p.ZVelocity) > 10.0f) // Only bounce if moving fast enough
                    {
                        p.ZVelocity = -p.ZVelocity * Restitution;
                    }
                    else
                    {
                        p.ZVelocity = 0;
                    }
                }
            }
        }

        public abstract void Emit(float angle);
        
        public virtual bool IsFinished => !IgnoreAutoDestroy && Mode == EmitterMode.Once && _hasEmittedOnce && Particles.Count == 0; 

        private static Tex2D? _fxIcon;

        public override void RenderEditor(Draw2D renderer, GameCamera camera, Vector2 viewCenter, float iconSize, bool isSelected)
        {
            if (IsEditorTransient) return;

            if (_fxIcon == null)
            {
                string iconPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor/fxnode.png");
                if (System.IO.File.Exists(iconPath)) _fxIcon = new Tex2D(iconPath);
            }

            Vector2 relPos = (WorldPosition - camera.Position) * camera.Scale;
            Vector2 screenPos = viewCenter + Virtual3D.Core.GameMaths.RotateVec2(relPos, camera.Rotation);

            float size = iconSize;
            if (_fxIcon != null)
            {
                renderer.DrawRect(screenPos - new Vector2(size * 0.5f), new Vector2(size), isSelected ? new Vector4(1, 1, 0, 1) : Vector4.One, _fxIcon);
            }
            else
            {
                // Fallback icon
                Vector4 color = isSelected ? new Vector4(1, 1, 0, 1) : new Vector4(1, 0.5f, 0, 1); // Orange for FX
                renderer.DrawRect(screenPos - new Vector2(size * 0.4f), new Vector2(size * 0.8f), color * 0.8f, null);
                renderer.DrawRectOutline(screenPos - new Vector2(size * 0.4f), new Vector2(size * 0.8f), color, 1.5f);
            }
        
            if (isSelected)
            {
                renderer.DrawRectOutline(screenPos - new Vector2(size * 0.5f), new Vector2(size), new Vector4(1, 1, 0, 1), 2.0f);
            }
        }

        protected void SpawnCollisionFX(Vector2 pos, Vector2 normal)
        {
            if (_collisionFXTemplate == null) return;

            try
            {
                string json = ParticleFXSerializer.Save(_collisionFXTemplate);
                var spawn = ParticleFXSerializer.Load(json);
                if (spawn != null)
                {
                    spawn.IsEditorTransient = true;
                    spawn.OnInit();

                    spawn.Position = pos;
                    if (AlignToCollisionNormal && normal.LengthSquared > 0)
                    {
                        spawn.Rotation = MathHelper.RadiansToDegrees((float)Math.Atan2(normal.Y, normal.X));
                    }

                    spawn.IsPlaying = true;
                    spawn.AutoDestroyWhenFinished = true;

                    if (Virtual3D.Core.GameManager.CurrentMap != null)
                    {
                        var currentMap = Virtual3D.Core.GameManager.CurrentMap;
                        currentMap.ParticleEmitters.Add(spawn);
                        currentMap.GameTimeObjects.Add(spawn);
                        EngineDiagnostics.LogVerbose($"[ParticleEmitter] Spawned Collision FX: {spawn.Name} at {spawn.Position}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ParticleEmitter] Failed to spawn collision FX: {ex.Message}");
            }
        }

        public virtual void Render(Draw2D renderer, GameCamera camera, Vector2 viewportOffset, Vector2 viewportSize)
        {
            // Calculate screen position center
            Vector2 viewCenter = viewportOffset + viewportSize * 0.5f;

            foreach (var p in Particles)
            {
                float sizeMult = 1.0f + p.Z * ZScaleAmount;
                float screenSize = p.Size * sizeMult * camera.Scale;
                
                Tex2D? tex = (p.TextureIndex >= 0 && p.TextureIndex < RuntimeTextures.Count) ? RuntimeTextures[p.TextureIndex] : null;
                
                if (RenderMode == ParticleRenderMode.Streak && p.Age > 0.01f)
                {
                    // Current head position
                    Vector2 relPos = (p.Position - camera.Position) * camera.Scale;
                    Vector2 head2D = viewCenter + Virtual3D.Core.GameMaths.RotateVec2(relPos, camera.Rotation);
                    Vector2 head = new Vector2(head2D.X, head2D.Y - p.Z * camera.Scale);

                    // Project the PURE VELOCITY into screen space for a STABLE streak
                    // We use a fixed duration (e.g. 0.016s) to ensure the length doesn't flicker
                    // if the frame-rate (dt) fluctuates.
                    Vector2 stableWorldDelta = p.Velocity * 0.016f * StreakFactor;
                    float stableZDelta = p.ZVelocity * 0.016f * StreakFactor;

                    Vector2 relDelta = stableWorldDelta * camera.Scale;
                    Vector2 screenDelta2D = Virtual3D.Core.GameMaths.RotateVec2(relDelta, camera.Rotation);
                    
                    Vector2 tail = head - new Vector2(screenDelta2D.X, screenDelta2D.Y - stableZDelta * camera.Scale);

                    float tailSizeMult = 1.0f + (p.Z - stableZDelta) * ZScaleAmount;
                    float tailScreenSize = p.Size * tailSizeMult * camera.Scale;

                    Tex2D? drawTex = UseSolidColorStreaks ? null : tex;
                    renderer.DrawStreak(tail, head, tailScreenSize, screenSize, p.Color, drawTex);
                }
                else
                {
                    // Regular billboard
                    Vector2 relPos = (p.Position - camera.Position) * camera.Scale;
                    Vector2 screenPos2D = viewCenter + Virtual3D.Core.GameMaths.RotateVec2(relPos, camera.Rotation);
                    Vector2 screenPos = new Vector2(screenPos2D.X, screenPos2D.Y - p.Z * camera.Scale);
                    renderer.DrawRect(screenPos - new Vector2(screenSize * 0.5f), new Vector2(screenSize), p.Color, tex);
                }
            }

        }
    }
    
    // Moved to EnergyBurstEmitter.cs

    public class Standard2DEmitter : ParticleEmitter
    {
        private static Random _random = new Random();

        public Standard2DEmitter()
        {
            TexturePaths.Add("game/fx/particle.png");
        }

        public override void Emit(float angle)
        {
            Vector2 dir = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
            float speed = MinSpeed + (float)(_random.NextDouble() * (MaxSpeed - MinSpeed));
            float v = 1.0f + (float)(_random.NextDouble() * 2.0 - 1.0) * SizeVariation;
            float cBias = (float)_random.NextDouble();
            var p = new Particle
            {
                Position = WorldPosition,
                PrevPosition = WorldPosition,
                PrevZ = 0,
                Velocity = dir * speed,
                Life = ParticleLife,
                MaxLife = ParticleLife,
                BirthColor = Vector4.Lerp(StartColor, StartColor2, cBias),
                DeathColor = Vector4.Lerp(EndColor, EndColor2, cBias),
                StartSize = StartSize * v,
                EndSize = EndSize * v,
                Z = 0,
                ZVelocity = MinZSpeed + (float)(_random.NextDouble() * (MaxZSpeed - MinZSpeed)),
                TextureIndex = (TexturePaths.Count > 0) ? _random.Next(TexturePaths.Count) : 0
            };
            p.Color = p.BirthColor;
            p.Size = p.StartSize;
            Particles.Add(p);
        }
    }
}
