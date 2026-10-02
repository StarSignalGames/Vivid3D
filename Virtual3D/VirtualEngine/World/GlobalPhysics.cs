using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>Backend used by <see cref="ScenePickSystem"/> for mesh / physics picks.</summary>
    public enum ScenePickBackend
    {
        /// <summary>Vulkan compute BVH (scene_pick.comp) — works in editor without Play.</summary>
        VulkanCompute = 0,
        /// <summary>Jolt NarrowPhaseQuery against play-mode physics bodies — no GPU compute.</summary>
        Jolt = 1
    }

    /// <summary>
    /// Session-wide physics / pick toggles. Edited by Tools → Physics (properties editor).
    /// Persists for the editor process across Play/Stop; not saved to the project file.
    /// </summary>
    public sealed class GlobalPhysics
    {
        /// <summary>Mutable singleton bound by the Physics properties window.</summary>
        public static GlobalPhysics Current { get; } = new();

        private bool _simulationEnabled = true;
        private bool _raycastsEnabled = true;
        private ScenePickBackend _pickBackend = ScenePickBackend.Jolt;

        [ShowInEditor]
        [Category("Simulation")]
        [DisplayName("Physics Simulation")]
        [Description("When off, Jolt PhysicsSystem.Update is skipped while Playing (bodies freeze). Stays off across Play/Stop until turned back on.")]
        public bool SimulationEnabled
        {
            get => _simulationEnabled;
            set => _simulationEnabled = value;
        }

        [ShowInEditor]
        [Category("Raycasts")]
        [DisplayName("Raycasts")]
        [Description("When off, ScenePickSystem returns miss immediately — no mesh picks run (interaction aim, editor click, carry clamps, particles, etc.).")]
        public bool RaycastsEnabled
        {
            get => _raycastsEnabled;
            set => _raycastsEnabled = value;
        }

        [ShowInEditor]
        [Category("Raycasts")]
        [DisplayName("Pick Backend")]
        [Description("Gameplay picks only (aim, carry, LOS). Jolt = NarrowPhaseQuery against physics bodies (Play). VulkanCompute = GPU mesh tris. Editor viewport clicks always use Vulkan mesh pick (many Jolt shapes are not TriMesh).")]
        public ScenePickBackend PickBackend
        {
            get => _pickBackend;
            set => _pickBackend = value;
        }
    }
}
