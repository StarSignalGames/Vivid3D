using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using Vivid3D.UI;

namespace Vivid3D.World
{
    /// <summary>Which wheels of a <see cref="PhysicsType.Vehicle"/> take part in driving or steering.</summary>
    public enum VehicleAxles
    {
        /// <summary>The wheels in the front half of the vehicle (the -Z side: the engine's forward is -Z).</summary>
        Front,
        /// <summary>The wheels in the back half of the vehicle.</summary>
        Rear,
        All,
        None
    }

    /// <summary>
    /// Vehicle settings of a node whose <see cref="GraphNode.PhysicsType"/> is <see cref="PhysicsType.Vehicle"/>.
    ///
    /// A vehicle is set up automatically when Play starts (GameGraph.Vehicle.cs): the node itself becomes the chassis
    /// (a convex hull of every mesh under it EXCEPT the wheels), and every descendant node whose name contains
    /// <see cref="VehicleWheelPivotName"/> (default "Pivot") and has a child whose name contains
    /// <see cref="VehicleWheelName"/> (default "Wheel") is a wheel: the pivot is where the wheel hangs (it moves with the
    /// suspension and turns with the steering), the wheel child is the spinning mesh. The wheel's radius and width come
    /// from that mesh. Forward is -Z, up is +Y, +X is the vehicle's right (the node's own axes); wheel axles run along X.
    ///
    /// Drive it from a script every frame with VehicleThrottle / VehicleSteer / VehicleBrake / VehicleHandBrake; read
    /// VehicleSpeed / VehicleRpm / VehicleGear back.
    /// </summary>
    public partial class GraphNode
    {
        // ---- authoring (saved with the scene; shown when PhysicsType is Vehicle) ----

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Wheel Pivot Name")]
        [Description("A descendant node is a wheel pivot when its name contains this text (and one of its children is the wheel mesh).")]
        public string VehicleWheelPivotName { get; set; } = "Pivot";

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Wheel Mesh Name")]
        [Description("The child of a wheel pivot whose name contains this text is the spinning wheel mesh; its bounds give the wheel's radius and width.")]
        public string VehicleWheelName { get; set; } = "Wheel";

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Driven Wheels")]
        [Description("Which wheels the engine drives: Front, Rear, or All (four wheel drive).")]
        public VehicleAxles VehicleDrive { get; set; } = VehicleAxles.All;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Steered Wheels")]
        [Description("Which wheels turn with the steering input.")]
        public VehicleAxles VehicleSteering { get; set; } = VehicleAxles.Front;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Max Steer Angle")]
        [Description("Degrees the steered wheels turn at full steering input.")]
        [Range(0.0f, 80.0f)]
        public float VehicleMaxSteerAngle { get; set; } = 30f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Engine Torque")]
        [Description("Peak engine torque (Nm). Raise for a heavier vehicle (see Weight).")]
        [Range(10.0f, 5000.0f)]
        public float VehicleEngineTorque { get; set; } = 4500f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Max RPM")]
        [Description("Engine redline. The automatic gearbox shifts up well before it.")]
        [Range(2000.0f, 12000.0f)]
        public float VehicleMaxRpm { get; set; } = 6000f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Automatic Gearbox")]
        [Description("On: the gearbox shifts by itself. Off: the vehicle stays in first gear.")]
        public bool VehicleAutomatic { get; set; } = true;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Brake Torque")]
        [Description("Brake torque per wheel (Nm) at full brake input.")]
        [Range(0.0f, 20000.0f)]
        public float VehicleBrakeTorque { get; set; } = 3000f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Coast Braking")]
        [Description("Brake applied while there is no throttle or brake input (rolling resistance / engine braking), 0 .. 1. Higher stops a coasting vehicle sooner. At a near standstill the vehicle is held with a full brake, so it does not creep down slopes.")]
        [Range(0.0f, 1.0f)]
        public float VehicleCoastBrake { get; set; } = 0.25f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Handbrake Torque")]
        [Description("Handbrake torque (Nm) on the rear wheels at full handbrake input.")]
        [Range(0.0f, 20000.0f)]
        public float VehicleHandBrakeTorque { get; set; } = 4000f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Tyre Grip")]
        [Description("Multiplier on the tyres' friction (1 = Jolt's default road tyre). Grip is what limits how hard a vehicle can accelerate, brake and corner: engine torque does nothing once the wheels spin. Raise it for a lighter, more powerful feel.")]
        [Range(0.2f, 10.0f)]
        public float VehicleGrip { get; set; } = 3f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Suspension Travel")]
        [Description("How far each wheel can move up and down (world units).")]
        [Range(0.02f, 2.0f)]
        public float VehicleSuspensionTravel { get; set; } = 0.3f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Suspension Frequency")]
        [Description("Spring stiffness as a frequency in Hz: higher is stiffer (1 soft, 2 firm, 3+ race car).")]
        [Range(0.3f, 8.0f)]
        public float VehicleSuspensionFrequency { get; set; } = 1.5f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Suspension Damping")]
        [Description("Spring damping ratio: 0 bounces forever, 1 is critically damped.")]
        [Range(0.0f, 2.0f)]
        public float VehicleSuspensionDamping { get; set; } = 0.5f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Anti-roll Stiffness")]
        [Description("Stiffness of the anti-roll bars between the left and right wheels of each axle (0 = none). Reduces body roll in turns.")]
        [Range(0.0f, 20000.0f)]
        public float VehicleAntiRoll { get; set; } = 1000f;

        [ShowInEditor]
        [Category("Vehicle")]
        [DisplayName("Max Tilt Angle")]
        [Description("Degrees of pitch/roll after which the vehicle is stopped from tipping further (180 = it may flip over).")]
        [Range(10.0f, 180.0f)]
        public float VehicleMaxTiltAngle { get; set; } = 180f;

        // ---- runtime (set by scripts / by the physics step; not saved) ----

        /// <summary>-1 (reverse) .. 1 (forward). The vehicle brakes by itself when this reverses its direction of travel.</summary>
        [Browsable(false)]
        public float VehicleThrottle { get; set; }

        /// <summary>-1 (left) .. 1 (right).</summary>
        [Browsable(false)]
        public float VehicleSteer { get; set; }

        /// <summary>0 .. 1.</summary>
        [Browsable(false)]
        public float VehicleBrake { get; set; }

        /// <summary>0 .. 1.</summary>
        [Browsable(false)]
        public float VehicleHandBrake { get; set; }

        /// <summary>Speed along the vehicle's forward direction (world units/s, negative = reversing). Set each physics step.</summary>
        [Browsable(false)]
        public float VehicleSpeed { get; internal set; }

        [Browsable(false)]
        public float VehicleRpm { get; internal set; }

        /// <summary>Current gear: 0 = neutral, 1.. = forward gears, -1 = reverse. Set each physics step.</summary>
        [Browsable(false)]
        public int VehicleGear { get; internal set; }

        /// <summary>True when at least one wheel touches the ground. Set each physics step.</summary>
        [Browsable(false)]
        public bool VehicleGrounded { get; internal set; }

        private static readonly string[] VehicleSettingNames =
        {
            nameof(VehicleWheelPivotName), nameof(VehicleWheelName), nameof(VehicleDrive), nameof(VehicleSteering),
            nameof(VehicleMaxSteerAngle), nameof(VehicleEngineTorque), nameof(VehicleMaxRpm), nameof(VehicleAutomatic),
            nameof(VehicleBrakeTorque), nameof(VehicleCoastBrake), nameof(VehicleGrip), nameof(VehicleHandBrakeTorque), nameof(VehicleSuspensionTravel),
            nameof(VehicleSuspensionFrequency), nameof(VehicleSuspensionDamping), nameof(VehicleAntiRoll),
            nameof(VehicleMaxTiltAngle)
        };

        private static bool IsVehicleSetting(string propertyName) => Array.IndexOf(VehicleSettingNames, propertyName) >= 0;

        /// <summary>Copy the authored vehicle settings from another node (clone / replace).</summary>
        public void CopyVehicleSettingsFrom(GraphNode source)
        {
            VehicleWheelPivotName = source.VehicleWheelPivotName;
            VehicleWheelName = source.VehicleWheelName;
            VehicleDrive = source.VehicleDrive;
            VehicleSteering = source.VehicleSteering;
            VehicleMaxSteerAngle = source.VehicleMaxSteerAngle;
            VehicleEngineTorque = source.VehicleEngineTorque;
            VehicleMaxRpm = source.VehicleMaxRpm;
            VehicleAutomatic = source.VehicleAutomatic;
            VehicleBrakeTorque = source.VehicleBrakeTorque;
            VehicleCoastBrake = source.VehicleCoastBrake;
            VehicleGrip = source.VehicleGrip;
            VehicleHandBrakeTorque = source.VehicleHandBrakeTorque;
            VehicleSuspensionTravel = source.VehicleSuspensionTravel;
            VehicleSuspensionFrequency = source.VehicleSuspensionFrequency;
            VehicleSuspensionDamping = source.VehicleSuspensionDamping;
            VehicleAntiRoll = source.VehicleAntiRoll;
            VehicleMaxTiltAngle = source.VehicleMaxTiltAngle;
        }

        /// <summary>Write the vehicle settings into a scene node's property bag (only for vehicles, so other nodes stay clean).</summary>
        internal void WriteVehicleSettings(IDictionary<string, object> bag)
        {
            if (PhysicsType != PhysicsType.Vehicle)
                return;
            bag[nameof(VehicleWheelPivotName)] = VehicleWheelPivotName;
            bag[nameof(VehicleWheelName)] = VehicleWheelName;
            bag[nameof(VehicleDrive)] = VehicleDrive.ToString();
            bag[nameof(VehicleSteering)] = VehicleSteering.ToString();
            bag[nameof(VehicleMaxSteerAngle)] = VehicleMaxSteerAngle;
            bag[nameof(VehicleEngineTorque)] = VehicleEngineTorque;
            bag[nameof(VehicleMaxRpm)] = VehicleMaxRpm;
            bag[nameof(VehicleAutomatic)] = VehicleAutomatic;
            bag[nameof(VehicleBrakeTorque)] = VehicleBrakeTorque;
            bag[nameof(VehicleCoastBrake)] = VehicleCoastBrake;
            bag[nameof(VehicleGrip)] = VehicleGrip;
            bag[nameof(VehicleHandBrakeTorque)] = VehicleHandBrakeTorque;
            bag[nameof(VehicleSuspensionTravel)] = VehicleSuspensionTravel;
            bag[nameof(VehicleSuspensionFrequency)] = VehicleSuspensionFrequency;
            bag[nameof(VehicleSuspensionDamping)] = VehicleSuspensionDamping;
            bag[nameof(VehicleAntiRoll)] = VehicleAntiRoll;
            bag[nameof(VehicleMaxTiltAngle)] = VehicleMaxTiltAngle;
        }

        /// <summary>Read the vehicle settings back from a scene node's property bag (missing entries keep their defaults).</summary>
        internal void ReadVehicleSettings(IDictionary<string, object> bag)
        {
            if (PhysicsType != PhysicsType.Vehicle)
                return;
            string? S(string name) => bag.TryGetValue(name, out var v) && v != null ? (v is JsonElement je ? (je.ValueKind == JsonValueKind.String ? je.GetString() : je.ToString()) : v.ToString()) : null;
            float F(string name, float def) => float.TryParse(S(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r) ? r : def;
            VehicleAxles A(string name, VehicleAxles def) => Enum.TryParse(S(name), out VehicleAxles r) ? r : def;

            VehicleWheelPivotName = S(nameof(VehicleWheelPivotName)) ?? VehicleWheelPivotName;
            VehicleWheelName = S(nameof(VehicleWheelName)) ?? VehicleWheelName;
            VehicleDrive = A(nameof(VehicleDrive), VehicleDrive);
            VehicleSteering = A(nameof(VehicleSteering), VehicleSteering);
            VehicleMaxSteerAngle = F(nameof(VehicleMaxSteerAngle), VehicleMaxSteerAngle);
            VehicleEngineTorque = F(nameof(VehicleEngineTorque), VehicleEngineTorque);
            VehicleMaxRpm = F(nameof(VehicleMaxRpm), VehicleMaxRpm);
            if (bool.TryParse(S(nameof(VehicleAutomatic)), out bool auto))
                VehicleAutomatic = auto;
            VehicleBrakeTorque = F(nameof(VehicleBrakeTorque), VehicleBrakeTorque);
            VehicleCoastBrake = F(nameof(VehicleCoastBrake), VehicleCoastBrake);
            VehicleGrip = F(nameof(VehicleGrip), VehicleGrip);
            VehicleHandBrakeTorque = F(nameof(VehicleHandBrakeTorque), VehicleHandBrakeTorque);
            VehicleSuspensionTravel = F(nameof(VehicleSuspensionTravel), VehicleSuspensionTravel);
            VehicleSuspensionFrequency = F(nameof(VehicleSuspensionFrequency), VehicleSuspensionFrequency);
            VehicleSuspensionDamping = F(nameof(VehicleSuspensionDamping), VehicleSuspensionDamping);
            VehicleAntiRoll = F(nameof(VehicleAntiRoll), VehicleAntiRoll);
            VehicleMaxTiltAngle = F(nameof(VehicleMaxTiltAngle), VehicleMaxTiltAngle);
        }
    }
}
