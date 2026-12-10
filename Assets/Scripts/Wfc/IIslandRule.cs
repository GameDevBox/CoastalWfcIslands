using System.Collections.Generic;
using UnityEngine;

namespace CoastalWfc.Wfc
{
    /// <summary>
    /// Pluggable island constraint plugin (inspired by Bad North's SetRule system).
    /// Rules can forbid placements at setup, bias weights dynamically, react when a tile is placed,
    /// or validate the completed island before accepting it.
    /// </summary>
    public interface IIslandRule
    {
        string RuleName { get; }
        bool AllowAtPosition(Vector3Int pos, ModuleVariant variant, Vector3Int gridSize) => true;
        float ModifyWeight(Vector3Int pos, ModuleVariant variant, IslandWfcSolver solver) => 1f;
        bool OnTilePlaced(Vector3Int pos, ModuleVariant variant, IslandWfcSolver solver) => true;
        bool ValidateIsland(IslandWfcSolver solver, out string failReason)
        {
            failReason = null;
            return true;
        }
    }

    /// <summary>
    /// Controls which height bands tiles can inhabit:
    /// - Sea tiles (Ocean, Beach) stay at y == 0.
    /// - Cottages, trees, and watchtowers stay on elevated coastal plateaus.
    /// - Watchtower prefers higher overlooks (y >= 2 when the grid is tall enough).
    /// </summary>
    public sealed class HeightBandRule : IIslandRule
    {
        public string RuleName => "Height Bands";

        public bool AllowAtPosition(Vector3Int pos, ModuleVariant variant, Vector3Int gridSize)
        {
            var proto = variant.Prototype;
            if (proto.SeaLayerOnly && pos.y != 0) return false;
            if (proto.AboveSeaOnly && pos.y == 0) return false;

            // Never slice solid geometry flat against the top ceiling of the grid
            if (pos.y == gridSize.y - 1 && variant.TopMask != WfcDirection.MaskEmpty) return false;

            // Watchtower crowns an elevated terrace when height allows
            if (proto.Kind == ModuleKind.Watchtower && gridSize.y >= 4 && pos.y < 2) return false;

            return true;
        }

        public float ModifyWeight(Vector3Int pos, ModuleVariant variant, IslandWfcSolver solver)
        {
            float cx = (solver.GridSize.x - 1) * 0.5f;
            float cz = (solver.GridSize.z - 1) * 0.5f;
            float dx = (pos.x - cx) / Mathf.Max(1f, cx);
            float dz = (pos.z - cz) / Mathf.Max(1f, cz);
            float radial = Mathf.Sqrt(dx * dx + dz * dz);

            var kind = variant.Prototype.Kind;

            if (kind == ModuleKind.Ocean || kind == ModuleKind.Air)
            {
                return Mathf.Lerp(0.35f, 3.0f, radial);
            }

            if (kind == ModuleKind.SolidRock)
            {
                float heightPenalty = Mathf.Lerp(1.4f, 0.25f, (float)pos.y / Mathf.Max(1, solver.GridSize.y - 2));
                return Mathf.Lerp(1.8f, 0.18f, radial) * heightPenalty;
            }

            // Cluster coastal beaches into sweeping sandy bays instead of alternating cliff-beach-cliff
            if (pos.y == 0 && (variant.Prototype.IsBeach || kind == ModuleKind.CliffWallStraight ||
                               kind == ModuleKind.CliffWallOuter || kind == ModuleKind.CliffWallInner))
            {
                bool nearBeach = false;
                bool nearCliff = false;
                for (int d = 0; d < 4; d++)
                {
                    var nPos = pos + WfcDirection.Offsets[d];
                    if (!solver.InBounds(nPos)) continue;
                    var nCell = solver.GetCell(nPos);
                    if (!nCell.IsCollapsed) continue;
                    var nProto = solver.Catalog.Variants[nCell.CollapsedVariant].Prototype;
                    if (nProto.IsBeach) nearBeach = true;
                    else if (nProto.Kind == ModuleKind.CliffWallStraight ||
                             nProto.Kind == ModuleKind.CliffWallOuter ||
                             nProto.Kind == ModuleKind.CliffWallInner) nearCliff = true;
                }

                if (variant.Prototype.IsBeach)
                {
                    if (nearBeach) return 5.5f;
                    if (nearCliff) return 0.22f;
                }
                else
                {
                    if (nearCliff) return 3.2f;
                    if (nearBeach) return 0.28f;
                }
            }

            return 1f;
        }
    }

    /// <summary>
    /// Caps the maximum count of key village landmarks (e.g. max 1 Watchtower, capped Cottages).
    /// Once the cap is reached, all remaining idle candidates of that kind are banned immediately.
    /// </summary>
    public sealed class MaxCountRule : IIslandRule
    {
        private readonly ModuleKind _kind;
        private readonly int _maxCount;

        public string RuleName => $"Max {_kind} ({_maxCount})";

        public MaxCountRule(ModuleKind kind, int maxCount)
        {
            _kind = kind;
            _maxCount = maxCount;
        }

        public bool OnTilePlaced(Vector3Int pos, ModuleVariant variant, IslandWfcSolver solver)
        {
            if (variant.Prototype.Kind != _kind) return true;
            if (solver.GetPlacedCount(_kind) < _maxCount) return true;

            // Cap hit: prune all remaining uncollapsed candidates of this kind across the grid
            return solver.BanKindEverywhere(_kind);
        }
    }

    /// <summary>
    /// Keeps key features (Cottages, StoneStairs) spaced pleasantly apart so villages look
    /// handcrafted rather than clumped together (inspired by Bad North's NotNextToSelf).
    /// </summary>
    public sealed class SpacingRule : IIslandRule
    {
        private readonly ModuleKind _kind;
        private readonly int _radiusXZ;

        public string RuleName => $"{_kind} Spacing (r={_radiusXZ})";

        public SpacingRule(ModuleKind kind, int radiusXZ)
        {
            _kind = kind;
            _radiusXZ = radiusXZ;
        }

        public bool OnTilePlaced(Vector3Int pos, ModuleVariant variant, IslandWfcSolver solver)
        {
            if (variant.Prototype.Kind != _kind) return true;

            for (int dx = -_radiusXZ; dx <= _radiusXZ; dx++)
            {
                for (int dz = -_radiusXZ; dz <= _radiusXZ; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    var nPos = new Vector3Int(pos.x + dx, pos.y, pos.z + dz);
                    if (!solver.InBounds(nPos)) continue;
                    if (!solver.BanKindInCell(nPos, _kind)) return false;
                }
            }
            return true;
        }
    }

    /// <summary>
    /// Validates final island playability: enough walkable tiles, at least a minimum stretch
    /// of golden sandy beach, and at least one cozy cottage.
    /// </summary>
    public sealed class IslandQualityRule : IIslandRule
    {
        private readonly int _minWalkable;
        private readonly int _minBeaches;
        private readonly int _minCottages;

        public string RuleName => "Island Quality";

        public IslandQualityRule(int minWalkable = 12, int minBeaches = 2, int minCottages = 2)
        {
            _minWalkable = minWalkable;
            _minBeaches = minBeaches;
            _minCottages = minCottages;
        }

        public bool ValidateIsland(IslandWfcSolver solver, out string failReason)
        {
            if (solver.WalkableCount < _minWalkable)
            {
                failReason = $"Island too small ({solver.WalkableCount} < {_minWalkable} walkable tiles)";
                return false;
            }
            if (solver.BeachCount < _minBeaches)
            {
                failReason = $"Not enough beach shoreline ({solver.BeachCount} < {_minBeaches})";
                return false;
            }
            if (solver.GetPlacedCount(ModuleKind.Cottage) < _minCottages)
            {
                failReason = $"Not enough cottages ({solver.GetPlacedCount(ModuleKind.Cottage)} < {_minCottages})";
                return false;
            }
            if (solver.GridSize.y >= 4 && solver.GetPlacedCount(ModuleKind.StoneStairs) < 1)
            {
                failReason = "No multi-tier staircase generated";
                return false;
            }
            int regions = solver.CountWalkableComponents();
            if (regions > 1)
            {
                failReason = $"Disconnected walkable regions ({regions} > 1)";
                return false;
            }
            failReason = null;
            return true;
        }
    }
}
