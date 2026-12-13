using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ElectroForge.Core
{
    /// <summary>Isolated, grid-aligned move or copy. Only Commit returns a model to the caller.</summary>
    public sealed class BlockTransform
    {
        private readonly BlockAssembly draft;
        private readonly List<BlockInstance> parts;
        private readonly List<BlockConstraint> internalJoints;
        private readonly HashSet<string> occupied;
        public bool IsCopy { get; private set; }
        public IEnumerable<BlockInstance> Parts { get { return parts; } }
        public int X { get { return parts.Min(b => b.X); } }
        public int Y { get { return parts.Min(b => b.Y); } }
        public int Z { get { return parts.Min(b => b.Z); } }
        public int Width { get { return parts.Max(b => b.X + BlockAssembly.EffectiveSize(b)[0]) - X; } }
        public int Depth { get { return parts.Max(b => b.Y + BlockAssembly.EffectiveSize(b)[1]) - Y; } }
        public bool Overlaps { get { return parts.SelectMany(BlockAssembly.Cells).Any(occupied.Contains); } }

        public BlockTransform(BlockAssembly original, IEnumerable<string> ids, bool duplicate)
        {
            if (original == null || ids == null) throw new ArgumentNullException();
            original.Validate();
            var selected = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            draft = original.Copy();
            IsCopy = duplicate;
            parts = draft.Instances.Where(b => selected.Contains(b.Id)).ToList();
            if (parts.Count != selected.Count || parts.Count == 0)
                throw new InvalidDataException("请先选中要编辑的积木。");
            if (duplicate && draft.Instances.Count + parts.Count > 2048)
                throw new InvalidDataException("复制后将超过 2048 块积木。");
            occupied = new HashSet<string>(draft.Instances.Where(b => duplicate || !selected.Contains(b.Id)).SelectMany(BlockAssembly.Cells));
            internalJoints = (draft.Constraints ?? new List<BlockConstraint>())
                .Where(j => selected.Contains(j.ParentBlockId) && selected.Contains(j.ChildBlockId)).ToList();
            if (!duplicate) return;

            // All references within the clone use fresh IDs. External links stay on the original.
            var clone = original.Copy();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            parts = clone.Instances.Where(b => selected.Contains(b.Id)).ToList();
            foreach (var part in parts)
            {
                var id = Guid.NewGuid().ToString("D");
                map.Add(part.Id, id);
                part.Id = id;
                part.Designator = null;
                draft.Instances.Add(part);
            }
            foreach (var wire in clone.Wires ?? new List<BlockWire>())
            {
                if (!selected.Contains(wire.FromBlockId) || !selected.Contains(wire.ToBlockId)) continue;
                wire.Id = Guid.NewGuid().ToString("D");
                wire.FromBlockId = map[wire.FromBlockId];
                wire.ToBlockId = map[wire.ToBlockId];
                draft.Wires.Add(wire);
            }
            foreach (var binding in clone.Inputs ?? new List<BlockInput>())
            {
                if (!selected.Contains(binding.BlockId)) continue;
                binding.BlockId = map[binding.BlockId];
                draft.Inputs.Add(binding);
            }
            internalJoints.Clear();
            foreach (var joint in clone.Constraints ?? new List<BlockConstraint>())
            {
                if (!selected.Contains(joint.ParentBlockId) || !selected.Contains(joint.ChildBlockId)) continue;
                joint.Id = Guid.NewGuid().ToString("D");
                joint.ParentBlockId = map[joint.ParentBlockId];
                joint.ChildBlockId = map[joint.ChildBlockId];
                draft.Constraints.Add(joint);
                internalJoints.Add(joint);
            }
        }

        public void MoveTo(int x, int y, int z)
        {
            var dx = (long)x - X; var dy = (long)y - Y; var dz = (long)z - Z;
            if (parts.Any(b => Math.Abs(b.X + dx) > 100000 || Math.Abs(b.Y + dy) > 100000 || Math.Abs(b.Z + dz) > 100000))
                throw new InvalidDataException("积木位置超出编辑范围。");
            foreach (var b in parts)
            {
                b.X = (int)(b.X + dx); b.Y = (int)(b.Y + dy); b.Z = (int)(b.Z + dz);
            }
        }

        public void Rotate(bool pitch)
        {
            // Rotate occupied cell intervals around the selection's lower corner, keeping the minimum fixed.
            int x0 = X, y0 = Y, z0 = Z, w = Width, d = Depth;
            foreach (var b in parts)
            {
                int x = b.X - x0;
                var size = BlockAssembly.EffectiveSize(b);
                if (pitch)
                {
                    b.X = x0 + b.Z - z0;
                    b.Z = z0 + w - x - size[0];
                    b.Orient = BlockOrientation.RotatePitch(b.Orient);
                }
                else
                {
                    b.X = x0 + d - (b.Y - y0) - size[1];
                    b.Y = y0 + x;
                    b.Orient = BlockOrientation.RotateYaw(b.Orient);
                }
            }
            foreach (var joint in internalJoints)
            {
                double x = joint.AxisX;
                if (pitch) { joint.AxisX = joint.AxisZ; joint.AxisZ = -x; }
                else { joint.AxisX = -joint.AxisY; joint.AxisY = x; }
            }
        }

        public BlockAssembly Commit()
        {
            if (Overlaps) throw new InvalidDataException("目标位置与其他积木重叠，请移动预览后再确认。");
            draft.Validate();
            draft.LastSimulation = null;
            return draft.Copy();
        }
    }
}
