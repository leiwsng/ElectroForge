using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    /// <summary>
    /// Milestone 4.1: Renderer-agnostic composite 3D geometric primitive for a Forge3D block subpart.
    /// Coordinates are in SI meters relative to the unrotated block AABB center (+X forward, +Y left, +Z up).
    /// Zero WPF/Helix dependencies so Desktop or web/GL viewers can render identical engineering details.
    /// </summary>
    [DataContract]
    public sealed class BlockVisualPrimitive
    {
        [DataMember(Name = "role", Order = 1)] public string Role { get; set; }
        [DataMember(Name = "partGroup", Order = 2)] public string PartGroup { get; set; }
        [DataMember(Name = "shape", Order = 3)] public string Shape { get; set; }
        [DataMember(Name = "offsetMeters", Order = 4)] public double[] OffsetMeters { get; set; }
        [DataMember(Name = "sizeMeters", Order = 5)] public double[] SizeMeters { get; set; }
        [DataMember(Name = "axis", EmitDefaultValue = false, Order = 6)] public double[] Axis { get; set; }
        [DataMember(Name = "pitchDegrees", EmitDefaultValue = false, Order = 7)] public double PitchDegrees { get; set; }
        [DataMember(Name = "rgba", Order = 8)] public string Rgba { get; set; }
        [DataMember(Name = "materialHint", Order = 9)] public string MaterialHint { get; set; }
    }

    [DataContract]
    public sealed class BlockVisualSpec
    {
        [DataMember(Name = "blockType", Order = 1)] public string BlockType { get; set; }
        [DataMember(Name = "displayName", Order = 2)] public string DisplayName { get; set; }
        [DataMember(Name = "category", Order = 3)] public string Category { get; set; }
        [DataMember(Name = "kind", Order = 4)] public string Kind { get; set; }
        [DataMember(Name = "boundsMeters", Order = 5)] public double[] BoundsMeters { get; set; }
        [DataMember(Name = "hasAsymmetricSpinMarker", Order = 6)] public bool HasAsymmetricSpinMarker { get; set; }
        [DataMember(Name = "hasMovableSubpart", Order = 7)] public bool HasMovableSubpart { get; set; }
        [DataMember(Name = "primitives", Order = 8)] public List<BlockVisualPrimitive> Primitives { get; set; }
    }

    public static class BlockVisualCatalog
    {
        public static List<BlockVisualSpec> DescribeAll(double gridMeters = BlockAssembly.DefaultGrid)
        {
            return BlockCatalog.All.Select(d => Describe(d.Type, 0.0, gridMeters)).ToList();
        }

        /// <summary>
        /// Builds composite SI geometric primitives for a catalog block.
        /// actuationState:
        /// - switch_toggle: &lt;= 0 means OFF (-25 deg), &gt; 0 means ON (+25 deg)
        /// - hinge_servo: [-1, +1] maps to [-90 deg, +90 deg] output horn deflection
        /// - linear_actuator: [0, +1] maps to [0, 0.06 m] rod extension along +X
        /// </summary>
        public static BlockVisualSpec Describe(string blockType, double actuationState = 0.0, double gridMeters = BlockAssembly.DefaultGrid)
        {
            var def = BlockCatalog.Get(blockType);
            var g = gridMeters > 0 ? gridMeters : BlockAssembly.DefaultGrid;
            var lx = def.SizeX * g;
            var ly = def.SizeY * g;
            var lz = def.SizeZ * g;
            var prims = new List<BlockVisualPrimitive>();
            var spinMarker = false;
            var movable = false;

            var t = def.Type.ToLowerInvariant();
            if (t == "wheel_65" || t == "wheel_90" || t == "wheel_hub_65")
            {
                spinMarker = true;
                movable = true;
                var is90 = t == "wheel_90";
                var hasMotorHousing = t != "wheel_hub_65";
                var r = def.RadiusMeters;
                var w = def.WidthMeters;

                // 1. Dark rubber outer tire
                prims.Add(Cyl("tire", "rotor", 0, 0, 0, r, w, 0, 1, 0,
                    is90 ? "0.12 0.14 0.17 1" : "0.17 0.19 0.23 1", "rubber"));

                // 2. Bright machined / molded inner hub
                prims.Add(Cyl("hub", "rotor", 0, 0, 0, r * 0.58, w + 0.0012, 0, 1, 0,
                    is90 ? "0.78 0.82 0.88 1" : "0.92 0.94 0.96 1", "brushed_metal"));

                // 3. Asymmetric spoke bar + rim index dot so 60fps wheel rotation is clearly visible
                prims.Add(Box("spoke_marker", "rotor", r * 0.26, 0, 0,
                    r * 0.48, w + 0.0020, r * 0.13, "0.95 0.52 0.12 1", "paint_accent"));
                prims.Add(Cyl("rim_index_dot", "rotor", 0, 0, r * 0.42,
                    r * 0.09, w + 0.0022, 0, 1, 0, "0.96 0.26 0.20 1", "paint_accent"));

                // 4. Asymmetric circumferential tread lugs
                prims.Add(Box("tread_lug", "rotor", r - 0.0015, 0, 0,
                    0.0035, w * 0.92, 0.0045, "0.28 0.31 0.36 1", "rubber"));
                prims.Add(Box("tread_lug", "rotor", 0, 0, r - 0.0015,
                    0.0045, w * 0.92, 0.0035, "0.28 0.31 0.36 1", "rubber"));
                prims.Add(Box("tread_lug", "rotor", -(r - 0.0015), 0, 0,
                    0.0035, w * 0.92, 0.0045, "0.28 0.31 0.36 1", "rubber"));

                // 5. Side-mounted motor body (only for integrated motor-wheels)
                if (hasMotorHousing)
                {
                    if (is90)
                    {
                        prims.Add(Cyl("motor_housing", "static", -0.008, -w * 0.32, 0,
                            0.021, 0.032, 0, 1, 0, "0.70 0.74 0.80 1", "brushed_metal"));
                    }
                    else
                    {
                        prims.Add(Box("motor_housing", "static", -0.012, -w * 0.35, 0,
                            0.036, 0.018, 0.022, "0.93 0.76 0.14 1", "plastic_yellow"));
                    }
                }
                else
                {
                    // Center steel axle bore collar on independent wheel
                    prims.Add(Cyl("axle_bore", "rotor", 0, 0, 0, 0.0055, w + 0.003, 0, 1, 0, "0.35 0.38 0.44 1", "brushed_metal"));
                }
            }
            else if (t == "caster_wheel")
            {
                spinMarker = true;
                movable = true;
                var r = def.RadiusMeters;
                var w = def.WidthMeters;
                prims.Add(Box("caster_top_plate", "static", 0, 0, lz * 0.5 - 0.0025,
                    lx * 0.85, ly * 0.85, 0.005, "0.66 0.70 0.76 1", "brushed_metal"));
                prims.Add(Box("caster_fork", "static", 0, 0, lz * 0.15,
                    r * 0.9, w + 0.008, lz * 0.55, "0.56 0.60 0.66 1", "brushed_metal"));
                prims.Add(Cyl("tire", "rotor", 0, 0, 0, r, w, 0, 1, 0, "0.30 0.34 0.40 1", "rubber"));
                prims.Add(Box("spoke_marker", "rotor", r * 0.35, 0, 0,
                    r * 0.45, w + 0.0015, 0.004, "0.92 0.78 0.22 1", "paint_accent"));
            }
            else if (t == "battery_3s" || t == "battery_2s")
            {
                var is3s = t == "battery_3s";
                prims.Add(Box("body", "static", 0, 0, -0.001,
                    lx * 0.96, ly * 0.94, lz * 0.86, def.Rgba, "heatshrink_pvc"));
                // Cell contour ribs
                var cells = is3s ? 3 : 2;
                for (var c = 0; c < cells; c++)
                {
                    var cy = cells == 1 ? 0 : (-ly * 0.30 + (ly * 0.60) * c / (cells - 1.0));
                    prims.Add(Cyl("cell_core", "static", 0, cy, -0.001,
                        Math.Min(lz * 0.40, ly / (cells * 2.1)), lx * 0.90, 1, 0, 0,
                        is3s ? "0.18 0.42 0.84 1" : "0.26 0.50 0.88 1", "heatshrink_pvc"));
                }
                // Red + and black - terminal posts on top +Z
                prims.Add(Cyl("terminal_pos", "static", lx * 0.34, ly * 0.24, lz * 0.46,
                    0.0028, 0.0055, 0, 0, 1, "0.90 0.18 0.16 1", "copper_red"));
                prims.Add(Cyl("terminal_neg", "static", lx * 0.34, -ly * 0.24, lz * 0.46,
                    0.0028, 0.0055, 0, 0, 1, "0.13 0.14 0.16 1", "terminal_black"));
            }
            else if (t == "beam_2020" || t == "beam_2020_short")
            {
                prims.Add(Box("body", "static", 0, 0, 0, lx, ly * 0.96, lz * 0.96, def.Rgba, "anodized_alu"));
                // 4 longitudinal T-slot grooves along +-Y and +-Z faces
                prims.Add(Box("slot_groove", "static", 0, 0, lz * 0.48, lx * 0.98, 0.0055, 0.0018, "0.30 0.34 0.39 1", "slot_dark"));
                prims.Add(Box("slot_groove", "static", 0, 0, -lz * 0.48, lx * 0.98, 0.0055, 0.0018, "0.30 0.34 0.39 1", "slot_dark"));
                prims.Add(Box("slot_groove", "static", 0, ly * 0.48, 0, lx * 0.98, 0.0018, 0.0055, "0.30 0.34 0.39 1", "slot_dark"));
                prims.Add(Box("slot_groove", "static", 0, -ly * 0.48, 0, lx * 0.98, 0.0018, 0.0055, "0.30 0.34 0.39 1", "slot_dark"));
                // End-face center bore indicator
                prims.Add(Cyl("bore_end", "static", 0, 0, 0, 0.0025, lx + 0.0008, 1, 0, 0, "0.24 0.27 0.31 1", "slot_dark"));
            }
            else if (t == "plate_100" || t == "cube_alu")
            {
                prims.Add(Box("body", "static", 0, 0, 0, lx * 0.98, ly * 0.98, lz * 0.94, def.Rgba, "anodized_alu"));
                prims.Add(Box("chamfer_rim", "static", 0, 0, 0, lx, ly, lz * 0.60, "0.64 0.69 0.75 1", "brushed_metal"));
                prims.Add(Cyl("center_bore", "static", 0, 0, 0, 0.0024, lz + 0.0006, 0, 0, 1, "0.28 0.31 0.36 1", "slot_dark"));
            }
            else if (t == "switch_toggle")
            {
                movable = true;
                var leverAngle = actuationState > 0 ? 25.0 : -25.0;
                prims.Add(Box("body", "static", 0, 0, -lz * 0.16,
                    lx * 0.84, ly * 0.76, lz * 0.62, def.Rgba, "plastic_red"));
                prims.Add(Cyl("switch_collar", "static", 0, 0, lz * 0.18,
                    0.0036, 0.004, 0, 0, 1, "0.78 0.81 0.86 1", "brushed_metal"));
                var lever = Cyl("switch_lever", "lever", 0, 0, lz * 0.38,
                    0.0018, 0.011, 0, 0, 1, "0.88 0.90 0.94 1", "brushed_metal");
                lever.PitchDegrees = leverAngle;
                prims.Add(lever);
            }
            else if (t == "hinge_servo")
            {
                movable = true;
                var hornDeg = Math.Max(-1.0, Math.Min(1.0, actuationState)) * 90.0;
                prims.Add(Box("body", "static", 0, 0, -lz * 0.08,
                    lx * 0.92, ly * 0.96, lz * 0.78, "0.18 0.20 0.24 1", "plastic_dark"));
                prims.Add(Box("mounting_flange", "static", 0, 0, lz * 0.10,
                    lx * 1.0, ly * 0.96, 0.003, "0.24 0.27 0.32 1", "plastic_dark"));
                prims.Add(Cyl("output_spline", "static", lx * 0.22, 0, lz * 0.34,
                    0.0035, 0.005, 0, 1, 0, "0.82 0.72 0.28 1", "brass"));
                var horn = Box("servo_horn", "horn", lx * 0.22, ly * 0.52, lz * 0.34,
                    0.026, 0.003, 0.007, "0.94 0.95 0.97 1", "plastic_white");
                horn.PitchDegrees = hornDeg;
                prims.Add(horn);
            }
            else if (t == "bench_motor")
            {
                spinMarker = movable = true;
                prims.Add(Cyl("motor_can", "static", 0, -0.002, 0, 0.008, 0.012, 0, 1, 0, "0.38 0.47 0.52 1", "brushed_metal"));
                prims.Add(Cyl("rotor_face", "rotor", 0, 0.006, 0, 0.007, 0.003, 0, 1, 0, "0.18 0.22 0.28 1", "anodized_alu"));
                prims.Add(Cyl("output_shaft", "rotor", 0, 0.008, 0, 0.0016, 0.004, 0, 1, 0, "0.86 0.76 0.32 1", "brass"));
                prims.Add(Box("spin_index", "rotor", 0.004, 0.008, 0, 0.005, 0.001, 0.0015, "1 0.45 0.10 1", "paint_accent"));
            }
            else if (t == "stepper_motor")
            {
                spinMarker = true;
                movable = true;
                // NEMA-17 style square black stator body + silver aluminum endcaps + brass D-shaft + index flag
                prims.Add(Box("stator_body", "static", 0, 0, 0, lx * 0.92, ly * 0.64, lz * 0.92, "0.14 0.16 0.20 1", "anodized_alu"));
                prims.Add(Box("front_flange", "static", 0, ly * 0.36, 0, lx * 0.96, ly * 0.16, lz * 0.96, "0.74 0.78 0.84 1", "brushed_metal"));
                prims.Add(Box("rear_cap", "static", 0, -ly * 0.36, 0, lx * 0.94, ly * 0.14, lz * 0.94, "0.68 0.72 0.78 1", "brushed_metal"));
                prims.Add(Cyl("pilot_boss", "rotor", 0, ly * 0.46, 0, Math.Min(lx, lz) * 0.26, 0.004, 0, 1, 0, "0.80 0.84 0.88 1", "brushed_metal"));
                prims.Add(Cyl("output_shaft", "rotor", 0, ly * 0.54, 0, 0.0028, 0.014, 0, 1, 0, "0.86 0.76 0.32 1", "brass"));
                prims.Add(Box("step_index_arm", "rotor", lx * 0.22, ly * 0.58, 0, lx * 0.44, 0.003, 0.005, "0.94 0.34 0.18 1", "paint_accent"));
            }
            else if (t == "linear_actuator")
            {
                movable = true;
                var stroke = Math.Max(0.0, Math.Min(1.0, actuationState)) * 0.06;
                prims.Add(Cyl("actuator_barrel", "static", -lx * 0.06, 0, 0,
                    lz * 0.42, lx * 0.84, 1, 0, 0, def.Rgba, "anodized_alu"));
                prims.Add(Box("gearbox_base", "static", -lx * 0.36, 0, -lz * 0.10,
                    lx * 0.24, ly * 0.92, lz * 0.88, "0.24 0.27 0.32 1", "brushed_metal"));
                prims.Add(Cyl("actuator_rod", "rod", lx * 0.22 + stroke * 0.5, 0, 0,
                    lz * 0.20, lx * 0.48 + stroke, 1, 0, 0, "0.88 0.91 0.95 1", "brushed_metal"));
            }
            else if (t == "dc_motor_tt")
            {
                prims.Add(Box("gearbox_shell", "static", -0.004, 0, 0, lx * 0.76, ly * 0.88, lz * 0.92, "0.93 0.76 0.14 1", "plastic_yellow"));
                prims.Add(Cyl("motor_can", "static", lx * 0.30, 0, 0, lz * 0.40, lx * 0.32, 1, 0, 0, "0.74 0.78 0.84 1", "brushed_metal"));
                prims.Add(Cyl("output_shaft", "static", -lx * 0.20, 0, 0, 0.0035, ly * 1.18, 0, 1, 0, "0.90 0.92 0.96 1", "brushed_metal"));
            }
            else if (t == "shaft_steel")
            {
                prims.Add(Cyl("shaft_rod", "static", 0, 0, 0, 0.004, ly * 1.04, 0, 1, 0, "0.74 0.78 0.84 1", "brushed_metal"));
                prims.Add(Cyl("shaft_collar", "static", 0, 0, 0, 0.0065, ly * 0.32, 0, 1, 0, "0.42 0.46 0.52 1", "brushed_metal"));
            }
            else if (t == "bearing_608")
            {
                prims.Add(Box("pillow_block", "static", 0, 0, 0, lx * 0.88, ly * 0.65, lz * 0.88, "0.52 0.57 0.64 1", "brushed_metal"));
                prims.Add(Cyl("outer_race", "static", 0, 0, 0, 0.0095, ly * 0.80, 0, 1, 0, "0.76 0.80 0.86 1", "brushed_metal"));
                prims.Add(Cyl("inner_bore", "static", 0, 0, 0, 0.0045, ly * 0.86, 0, 1, 0, "0.22 0.24 0.28 1", "slot_dark"));
            }
            else if (t == "gear_spur")
            {
                spinMarker = true;
                movable = true;
                var r = def.RadiusMeters;
                var w = def.WidthMeters;
                prims.Add(Cyl("gear_disc", "rotor", 0, 0, 0, r, w, 0, 1, 0, "0.82 0.67 0.28 1", "brushed_metal"));
                prims.Add(Cyl("gear_hub", "rotor", 0, 0, 0, r * 0.42, w + 0.003, 0, 1, 0, "0.56 0.58 0.62 1", "brushed_metal"));
                prims.Add(Box("tooth_marker", "rotor", r * 0.55, 0, 0, r * 0.85, w + 0.002, 0.003, "0.94 0.36 0.16 1", "paint_accent"));
            }
            else if (t == "spring_damper")
            {
                movable = true;
                prims.Add(Cyl("damper_rod", "rod", 0, 0, 0, 0.003, lz * 0.92, 0, 0, 1, "0.78 0.82 0.86 1", "brushed_metal"));
                prims.Add(Cyl("coil_1", "static", 0, 0, -lz * 0.26, 0.0075, 0.004, 0, 0, 1, "0.84 0.34 0.20 1", "paint_accent"));
                prims.Add(Cyl("coil_2", "static", 0, 0, 0, 0.0075, 0.004, 0, 0, 1, "0.84 0.34 0.20 1", "paint_accent"));
                prims.Add(Cyl("coil_3", "static", 0, 0, lz * 0.26, 0.0075, 0.004, 0, 0, 1, "0.84 0.34 0.20 1", "paint_accent"));
            }
            else if (t == "linear_rail")
            {
                movable = true;
                prims.Add(Box("rail_bar", "static", 0, 0, -lz * 0.22, lx * 0.96, ly * 0.48, lz * 0.36, "0.62 0.66 0.72 1", "brushed_metal"));
                prims.Add(Box("rail_carriage", "rod", 0, 0, lz * 0.18, lx * 0.30, ly * 0.88, lz * 0.44, "0.18 0.46 0.72 1", "anodized_alu"));
            }
            else if (t == "bench_resistor")
            {
                prims.Add(Box("pcb_base", "static", 0, 0, -lz * 0.34, lx * 0.94, ly * 0.86, 0.003, "0.12 0.46 0.30 1", "pcb_board"));
                prims.Add(Cyl("resistor_body", "static", 0, 0, 0.001, 0.0048, lx * 0.62, 1, 0, 0, "0.82 0.68 0.46 1", "ceramic"));
                prims.Add(Cyl("band_1", "static", -lx * 0.14, 0, 0.001, 0.0051, 0.0022, 1, 0, 0, "0.56 0.24 0.12 1", "paint_accent"));
                prims.Add(Cyl("band_2", "static", 0, 0, 0.001, 0.0051, 0.0022, 1, 0, 0, "0.12 0.12 0.14 1", "paint_accent"));
                prims.Add(Cyl("band_3", "static", lx * 0.14, 0, 0.001, 0.0051, 0.0022, 1, 0, 0, "0.88 0.20 0.18 1", "paint_accent"));
            }
            else if (t == "bench_capacitor")
            {
                prims.Add(Box("pcb_base", "static", 0, 0, -lz * 0.34, lx * 0.90, ly * 0.90, 0.003, "0.12 0.46 0.30 1", "pcb_board"));
                prims.Add(Cyl("cap_can", "static", 0, 0, 0.001, 0.0068, lz * 0.72, 0, 0, 1, "0.14 0.44 0.78 1", "anodized_alu"));
                prims.Add(Cyl("cap_top", "static", 0, 0, lz * 0.38, 0.0064, 0.0012, 0, 0, 1, "0.84 0.88 0.92 1", "brushed_metal"));
            }
            else if (t == "bench_inductor")
            {
                prims.Add(Box("pcb_base", "static", 0, 0, -lz * 0.34, lx * 0.90, ly * 0.90, 0.003, "0.12 0.46 0.30 1", "pcb_board"));
                prims.Add(Cyl("ferrite_core", "static", 0, 0, 0.001, 0.0042, lz * 0.68, 0, 0, 1, "0.24 0.26 0.30 1", "slot_dark"));
                prims.Add(Cyl("copper_coil", "static", 0, 0, 0.001, 0.0072, lz * 0.46, 0, 0, 1, "0.80 0.46 0.20 1", "brass"));
            }
            else if (t == "bench_diode")
            {
                prims.Add(Box("pcb_base", "static", 0, 0, -lz * 0.34, lx * 0.90, ly * 0.90, 0.003, "0.12 0.46 0.30 1", "pcb_board"));
                prims.Add(Cyl("diode_body", "static", 0, 0, 0.001, 0.0055, lz * 0.56, 0, 0, 1, "0.90 0.22 0.18 1", "paint_accent"));
                prims.Add(Cyl("cathode_ring", "static", 0, 0, lz * 0.22, 0.0057, 0.0022, 0, 0, 1, "0.88 0.90 0.94 1", "brushed_metal"));
            }
            else if (t == "bench_source")
            {
                prims.Add(Box("psu_case", "static", 0, 0, 0, lx * 0.94, ly * 0.92, lz * 0.88, "0.16 0.36 0.68 1", "anodized_alu"));
                prims.Add(Box("psu_screen", "static", 0, 0, lz * 0.45, lx * 0.62, ly * 0.44, 0.0015, "0.08 0.14 0.20 1", "slot_dark"));
                prims.Add(Cyl("terminal_pos", "static", lx * 0.32, ly * 0.30, lz * 0.48, 0.003, 0.004, 0, 0, 1, "0.90 0.20 0.18 1", "paint_accent"));
                prims.Add(Cyl("terminal_neg", "static", -lx * 0.32, ly * 0.30, lz * 0.48, 0.003, 0.004, 0, 0, 1, "0.14 0.16 0.20 1", "rubber"));
            }
            else if (t == "power_mosfet")
            {
                prims.Add(Box("pcb_base", "static", 0, 0, -lz * 0.34, lx * 0.90, ly * 0.90, 0.003, "0.12 0.44 0.32 1", "pcb_board"));
                prims.Add(Box("mosfet_pkg", "static", 0, 0, 0.001, lx * 0.54, ly * 0.34, lz * 0.60, "0.14 0.16 0.20 1", "ic_epoxy"));
                prims.Add(Box("heatsink_tab", "static", 0, -ly * 0.20, lz * 0.12, lx * 0.58, 0.0022, lz * 0.72, "0.78 0.82 0.88 1", "brushed_metal"));
            }
            else if (t == "driver_hbridge")
            {
                prims.Add(Box("pcb_substrate", "static", 0, 0, -lz * 0.28, lx * 0.96, ly * 0.96, 0.0035, "0.14 0.32 0.56 1", "pcb_board"));
                prims.Add(Box("heatsink_fin", "static", 0, 0, 0.002, lx * 0.56, ly * 0.42, lz * 0.55, "0.20 0.22 0.26 1", "anodized_alu"));
                prims.Add(Box("screw_term", "static", 0, ly * 0.36, 0.001, lx * 0.82, 0.005, 0.007, "0.12 0.56 0.84 1", "abs_plastic"));
            }
            else if (t == "fuse_breaker")
            {
                prims.Add(Box("fuse_holder", "static", 0, 0, -lz * 0.28, lx * 0.92, ly * 0.72, 0.004, "0.22 0.24 0.28 1", "abs_plastic"));
                prims.Add(Cyl("glass_tube", "static", 0, 0, 0.002, 0.0042, lx * 0.68, 1, 0, 0, "0.90 0.56 0.20 1", "paint_accent"));
                prims.Add(Cyl("cap_in", "static", -lx * 0.32, 0, 0.002, 0.0046, 0.0035, 1, 0, 0, "0.82 0.85 0.90 1", "brushed_metal"));
                prims.Add(Cyl("cap_out", "static", lx * 0.32, 0, 0.002, 0.0046, 0.0035, 1, 0, 0, "0.82 0.85 0.90 1", "brushed_metal"));
            }
            else if (t == "sensor_bumper" || t == "sensor_limit")
            {
                prims.Add(Box("switch_body", "static", -lx * 0.08, 0, 0, lx * 0.72, ly * 0.68, lz * 0.74, def.Rgba, "abs_plastic"));
                prims.Add(Box("actuator_lever", "static", lx * 0.34, 0, 0, lx * 0.26, ly * 0.58, 0.003, "0.86 0.88 0.92 1", "brushed_metal"));
                prims.Add(Cyl("plunger_pin", "static", lx * 0.24, 0, 0, 0.0024, 0.004, 1, 0, 0, "0.92 0.22 0.18 1", "paint_accent"));
            }
            else if (t == "sensor_distance")
            {
                prims.Add(Box("pcb_board", "static", -lx * 0.18, 0, 0, 0.004, ly * 0.94, lz * 0.82, "0.12 0.46 0.68 1", "pcb_board"));
                prims.Add(Cyl("tx_transducer", "static", lx * 0.14, -ly * 0.24, 0, 0.0068, lx * 0.48, 1, 0, 0, "0.78 0.82 0.88 1", "brushed_metal"));
                prims.Add(Cyl("rx_transducer", "static", lx * 0.14, ly * 0.24, 0, 0.0068, lx * 0.48, 1, 0, 0, "0.78 0.82 0.88 1", "brushed_metal"));
            }
            else if (t == "sensor_photo")
            {
                prims.Add(Box("pcb_base", "static", 0, 0, -lz * 0.30, lx * 0.88, ly * 0.88, 0.003, "0.12 0.46 0.30 1", "pcb_board"));
                prims.Add(Cyl("ldr_cell", "static", 0, 0, 0.002, 0.0056, 0.004, 0, 0, 1, "0.92 0.78 0.20 1", "ceramic"));
                prims.Add(Box("ldr_trace", "static", 0, 0, 0.0042, 0.007, 0.002, 0.001, "0.82 0.24 0.14 1", "paint_accent"));
            }
            else if (def.Kind == "electrical")
            {
                // driver_tb6612, mcu_board, sensor_imu
                prims.Add(Box("pcb_substrate", "static", 0, 0, -lz * 0.25,
                    lx * 0.96, ly * 0.96, 0.0032, def.Rgba, "pcb_board"));
                prims.Add(Box("ic_chip", "static", 0, 0, -lz * 0.05,
                    lx * 0.42, ly * 0.42, 0.0035, "0.14 0.15 0.18 1", "ic_epoxy"));
                prims.Add(Box("pin_header", "static", 0, ly * 0.38, 0.001,
                    lx * 0.80, 0.003, 0.006, "0.85 0.74 0.24 1", "brass"));
            }
            else
            {
                // bracket_l, ballast_500g, and any future structural blocks
                prims.Add(Box("body", "static", 0, 0, 0, lx * 0.96, ly * 0.96, lz * 0.96, def.Rgba, "brushed_metal"));
                prims.Add(Box("detail_accent", "static", 0, 0, lz * 0.46, lx * 0.70, ly * 0.70, 0.002, "0.50 0.54 0.60 1", "slot_dark"));
            }

            return new BlockVisualSpec
            {
                BlockType = def.Type,
                DisplayName = def.Name,
                Category = def.Category,
                Kind = def.Kind,
                BoundsMeters = new[] { lx, ly, lz },
                HasAsymmetricSpinMarker = spinMarker,
                HasMovableSubpart = movable,
                Primitives = prims
            };
        }

        private static BlockVisualPrimitive Box(string role, string group, double ox, double oy, double oz,
            double sx, double sy, double sz, string rgba, string material)
        {
            return new BlockVisualPrimitive
            {
                Role = role,
                PartGroup = group,
                Shape = "box",
                OffsetMeters = new[] { ox, oy, oz },
                SizeMeters = new[] { sx, sy, sz },
                Rgba = rgba,
                MaterialHint = material
            };
        }

        private static BlockVisualPrimitive Cyl(string role, string group, double ox, double oy, double oz,
            double radius, double length, double ax, double ay, double az, string rgba, string material)
        {
            return new BlockVisualPrimitive
            {
                Role = role,
                PartGroup = group,
                Shape = "cylinder",
                OffsetMeters = new[] { ox, oy, oz },
                SizeMeters = new[] { radius, length, 0.0 },
                Axis = new[] { ax, ay, az },
                Rgba = rgba,
                MaterialHint = material
            };
        }
    }
}
