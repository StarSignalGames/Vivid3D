using System;
using System.Collections.Generic;
using System.Reflection;
using OpenTK.Mathematics;

namespace Vivid3D.World
{
    /// <summary>
    /// Replaces the natural (free-fly) movement / rotation of the S3DEditor scene-view camera.
    /// Derive from this in project C# code (e.g. <c>Code/Overloads/MyOverload.cs</c>); when a project
    /// has any, a drop-down appears on the editor toolbar ("Normal" + one entry per overload).
    ///
    /// While an overload is active the editor does no WASD fly, RMB look, MMB pan, Ctrl+RMB orbit or
    /// wheel dolly of its own; instead <see cref="OnUpdate"/> runs every frame and edits
    /// <see cref="Position"/>, <see cref="Yaw"/> and <see cref="Pitch"/>, which the editor applies to the
    /// editor camera. Before each update the three are refreshed from the real camera, so anything else
    /// that moves it (scene load, play/stop restore) is picked up.
    /// Overloads only run in edit mode; play mode uses the game's own camera.
    /// </summary>
    public abstract class CameraOverload
    {
        /// <summary>Name shown in the toolbar drop-down. Defaults to the class name minus "Overload".</summary>
        public virtual string DisplayName
        {
            get
            {
                string n = GetType().Name;
                if (n.Length > "Overload".Length && n.EndsWith("Overload", StringComparison.Ordinal))
                    n = n.Substring(0, n.Length - "Overload".Length);
                return n;
            }
        }

        /// <summary>Editor camera world position (parentless camera: local == world).</summary>
        public Vector3 Position;

        /// <summary>Rotation about world Y in radians. Rotation = RotationX(Pitch) * RotationY(Yaw).</summary>
        public float Yaw;

        /// <summary>Rotation about X in radians; -PI/2 looks straight down.</summary>
        public float Pitch;

        /// <summary>
        /// Vertical field of view (degrees) forced on the editor camera while this overload is active; null
        /// leaves the camera's own FOV alone. The previous FOV is restored when switching away.
        /// </summary>
        public virtual float? FieldOfView => null;

        /// <summary>Far clip distance forced on the editor camera while this overload is active; null leaves it alone. Restored on switching away.</summary>
        public virtual float? FarPlane => null;

        /// <summary>Called when the overload is selected. Position/Yaw/Pitch hold the current pose; change them to snap the camera.</summary>
        public virtual void OnActivate() { }

        /// <summary>Called when the user switches back to Normal or to another overload.</summary>
        public virtual void OnDeactivate() { }

        /// <summary>
        /// Per-frame update. <paramref name="inputEnabled"/> is false while the user is typing in a text
        /// field or holding Ctrl (editor shortcuts) — ignore keyboard input then.
        /// </summary>
        public abstract void OnUpdate(float dt, bool inputEnabled);

        /// <summary>Mouse wheel over the scene view. Return true if consumed.</summary>
        public virtual bool OnMouseWheel(float delta) => false;

        /// <summary>Instantiate every concrete <see cref="CameraOverload"/> in <paramref name="assembly"/>, sorted by name.</summary>
        public static List<CameraOverload> Discover(Assembly? assembly)
        {
            var result = new List<CameraOverload>();
            if (assembly == null)
                return result;

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex)
            {
                var ok = new List<Type>();
                foreach (var t in ex.Types)
                    if (t != null) ok.Add(t);
                types = ok.ToArray();
            }

            foreach (var type in types)
            {
                if (type.IsAbstract || !typeof(CameraOverload).IsAssignableFrom(type))
                    continue;
                if (type.GetConstructor(Type.EmptyTypes) == null)
                    continue;
                try
                {
                    if (Activator.CreateInstance(type) is CameraOverload o)
                        result.Add(o);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CameraOverload] Failed to create {type.Name}: {ex.Message}");
                }
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }
    }
}
