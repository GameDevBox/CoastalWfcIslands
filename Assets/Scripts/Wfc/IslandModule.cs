using System;
using System.Collections.Generic;
using CoastalWfc.Tiles;
using UnityEngine;

namespace CoastalWfc.Wfc
{
    public enum ModuleKind
    {
        Air,
        Ocean,
        SolidRock,
        GrassFlat,
        Cottage,
        TreeGrove,
        Watchtower,
        CliffWallStraight,
        CliffWallOuter,
        CliffWallInner,
        CliffCapStraight,
        CliffCapOuter,
        CliffCapInner,
        TerraceCliffStraight,
        TerraceCliffOuter,
        TerraceCliffInner,
        StoneStairs,
        BeachStraight,
        BeachOuter,
        BeachInner,
    }

    public sealed class ModulePrototype
    {
        public ModuleKind Kind;
        public string Name;
        public int BottomMask;
        public int TopMask;
        public float Weight;
        public int RotationCount; // 1 for rotationally symmetric tiles, 4 for directional tiles
        public bool IsWalkable;
        public bool IsHouse;
        public bool IsBeach;
        public bool IsStairs;
        public bool IsLandmark;
        public bool IsEmpty;
        public bool SeaLayerOnly;
        public bool AboveSeaOnly;
        public bool RequiresWalkableConnection; // Like Bad North's forcedNavigability
        public bool[] BaseNavigableDirs;        // Length 6 (N, E, S, W, Up, Down)
        public Func<Mesh> BuildMesh;
    }

    /// <summary>
    /// A single oriented variant (base prototype + 0/90/180/270 deg Y rotation) used directly by the WFC solver.
    /// </summary>
    public sealed class ModuleVariant
    {
        public int Id;
        public ModulePrototype Prototype;
        public int RotationSteps; // 0..3 clockwise around +Y
        public int BottomMask;
        public int TopMask;
        public float Weight;
        public bool[] NavigableDirs; // Rotated 6-direction navigability flags
        public Mesh Mesh;

        public string DisplayName => Prototype.RotationCount == 1
            ? Prototype.Name
            : $"{Prototype.Name}_R{RotationSteps * 90}";

        public Quaternion Rotation => Quaternion.Euler(0f, RotationSteps * 90f, 0f);
    }

    /// <summary>
    /// Builds all coastal diorama modules, auto-expands Y-rotations, and precomputes the exact
    /// 6-direction compatibility tables used by AC-4 constraint propagation.
    /// </summary>
    public sealed class ModuleCatalog
    {
        public readonly List<ModuleVariant> Variants = new List<ModuleVariant>();
        public readonly Dictionary<ModuleKind, Mesh> Meshes = new Dictionary<ModuleKind, Mesh>();

        // Compatible[variantId][dir] = array of neighbor variantIds allowed in direction `dir`.
        public int[][][] Compatible { get; private set; }
        public bool[,,] CanConnectMatrix { get; private set; }

        public int AirVariantId { get; private set; }
        public int OceanVariantId { get; private set; }
        public int Count => Variants.Count;

        public static ModuleCatalog CreateDefault()
        {
            var catalog = new ModuleCatalog();
            catalog.BuildAll();
            return catalog;
        }

        private void BuildAll()
        {
            var prototypes = DefinePrototypes();

            foreach (var proto in prototypes)
            {
                Mesh mesh = proto.BuildMesh != null ? proto.BuildMesh() : null;
                Meshes[proto.Kind] = mesh;

                for (int r = 0; r < proto.RotationCount; r++)
                {
                    var nav = new bool[WfcDirection.Count];
                    for (int d = 0; d < WfcDirection.Count; d++)
                    {
                        if (proto.BaseNavigableDirs[d])
                        {
                            nav[WfcDirection.RotateDirCW(d, r)] = true;
                        }
                    }

                    var variant = new ModuleVariant
                    {
                        Id = Variants.Count,
                        Prototype = proto,
                        RotationSteps = r,
                        BottomMask = WfcDirection.RotateMaskCW(proto.BottomMask, r),
                        TopMask = WfcDirection.RotateMaskCW(proto.TopMask, r),
                        Weight = proto.Weight / proto.RotationCount,
                        NavigableDirs = nav,
                        Mesh = mesh,
                    };

                    if (proto.Kind == ModuleKind.Air) AirVariantId = variant.Id;
                    if (proto.Kind == ModuleKind.Ocean) OceanVariantId = variant.Id;
                    Variants.Add(variant);
                }
            }

            PrecomputeCompatibility();
        }

        private void PrecomputeCompatibility()
        {
            int n = Variants.Count;
            Compatible = new int[n][][];
            CanConnectMatrix = new bool[n, WfcDirection.Count, n];

            for (int a = 0; a < n; a++)
            {
                Compatible[a] = new int[WfcDirection.Count][];
                for (int dir = 0; dir < WfcDirection.Count; dir++)
                {
                    var list = new List<int>();
                    for (int b = 0; b < n; b++)
                    {
                        if (CanConnect(Variants[a], dir, Variants[b]))
                        {
                            list.Add(b);
                            CanConnectMatrix[a, dir, b] = true;
                        }
                    }
                    Compatible[a][dir] = list.ToArray();
                }
            }
        }

        /// <summary>
        /// Exact 3D socket compatibility rule:
        /// - Horizontal faces match all 4 shared corners (bottom-left, bottom-right, top-left, top-right).
        /// - Vertical faces match the 4-bit horizontal corner mask plus coastal/stair structural guards.
        /// </summary>
        public static bool CanConnect(ModuleVariant a, int dir, ModuleVariant b)
        {
            // Horizontal directions (North, East, South, West)
            if (dir < 4)
            {
                // Sea layer (y == 0) vs above-sea (y >= 1) segregation
                if (a.Prototype.SeaLayerOnly && b.Prototype.AboveSeaOnly) return false;
                if (b.Prototype.SeaLayerOnly && a.Prototype.AboveSeaOnly) return false;

                int opp = WfcDirection.Opposite[dir];
                int aL = WfcDirection.FaceLeftCorner[dir];
                int aR = WfcDirection.FaceRightCorner[dir];
                int bL = WfcDirection.FaceLeftCorner[opp];
                int bR = WfcDirection.FaceRightCorner[opp];

                // Looking out from A: A's Left touches B's Right, and A's Right touches B's Left.
                bool botMatch = WfcDirection.HasBit(a.BottomMask, aL) == WfcDirection.HasBit(b.BottomMask, bR)
                             && WfcDirection.HasBit(a.BottomMask, aR) == WfcDirection.HasBit(b.BottomMask, bL);
                bool topMatch = WfcDirection.HasBit(a.TopMask, aL) == WfcDirection.HasBit(b.TopMask, bR)
                             && WfcDirection.HasBit(a.TopMask, aR) == WfcDirection.HasBit(b.TopMask, bL);

                if (!botMatch || !topMatch) return false;

                // Keep staircases clean: don't place two stairs directly touching horizontally
                if (a.Prototype.IsStairs && b.Prototype.IsStairs) return false;

                // Keep cottages / watchtowers from having another cottage/tower directly pressed wall-to-wall
                if ((a.Prototype.IsHouse || a.Prototype.IsLandmark) &&
                    (b.Prototype.IsHouse || b.Prototype.IsLandmark))
                    return false;

                return true;
            }

            // Vertical directions: normalize so `lower` is below `upper`
            ModuleVariant lower = dir == WfcDirection.Up ? a : b;
            ModuleVariant upper = dir == WfcDirection.Up ? b : a;

            // Upper cannot be a sea-layer-only tile (Ocean / Beach)
            if (upper.Prototype.SeaLayerOnly) return false;
            // Lower cannot be Air directly underneath non-Air (no floating islands!)
            if (lower.Prototype.Kind == ModuleKind.Air && upper.Prototype.Kind != ModuleKind.Air) return false;
            // Ocean can only have Air above it
            if (lower.Prototype.Kind == ModuleKind.Ocean && upper.Prototype.Kind != ModuleKind.Air) return false;

            // Exact 4-corner structural support check
            if (lower.TopMask != upper.BottomMask) return false;

            // Beaches must open up into grass cliff caps (never sheer cliff walls overhanging sand!)
            if (lower.Prototype.IsBeach && upper.TopMask != WfcDirection.MaskEmpty) return false;

            // StoneStairs must ALWAYS open onto a walkable CliffCapStraight at y+1 (never blocked by another wall!)
            if (lower.Prototype.IsStairs && upper.Prototype.Kind != ModuleKind.CliffCapStraight) return false;

            return true;
        }

        private static List<ModulePrototype> DefinePrototypes()
        {
            return new List<ModulePrototype>
            {
                // ---- Empty / Water ----
                new ModulePrototype
                {
                    Kind = ModuleKind.Air, Name = "Air",
                    BottomMask = WfcDirection.MaskEmpty, TopMask = WfcDirection.MaskEmpty,
                    Weight = 3.2f, RotationCount = 1, IsEmpty = true, AboveSeaOnly = true,
                    BaseNavigableDirs = Nav(),
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.Ocean, Name = "Ocean",
                    BottomMask = WfcDirection.MaskEmpty, TopMask = WfcDirection.MaskEmpty,
                    Weight = 2.6f, RotationCount = 1, IsEmpty = true, SeaLayerOnly = true,
                    BaseNavigableDirs = Nav(),
                },

                // ---- Solid Structural Rock ----
                new ModulePrototype
                {
                    Kind = ModuleKind.SolidRock, Name = "SolidRock",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskFull,
                    Weight = 2.8f, RotationCount = 1,
                    BaseNavigableDirs = Nav(),
                    BuildMesh = CoastalMeshBuilder.BuildSolidRock,
                },

                // ---- Walkable Plateau Tops (bottom = 1111, top = 0000) ----
                new ModulePrototype
                {
                    Kind = ModuleKind.GrassFlat, Name = "GrassFlat",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskEmpty,
                    Weight = 3.2f, RotationCount = 1, IsWalkable = true, AboveSeaOnly = true,
                    BaseNavigableDirs = Nav(n: true, e: true, s: true, w: true),
                    BuildMesh = CoastalMeshBuilder.BuildGrassFlat,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.Cottage, Name = "Cottage",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskEmpty,
                    Weight = 2.4f, RotationCount = 4, IsWalkable = true, IsHouse = true,
                    AboveSeaOnly = true, RequiresWalkableConnection = true,
                    BaseNavigableDirs = Nav(n: true, e: true, s: true, w: true),
                    BuildMesh = CoastalMeshBuilder.BuildCottage,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.TreeGrove, Name = "TreeGrove",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskEmpty,
                    Weight = 3.8f, RotationCount = 4, IsWalkable = true, AboveSeaOnly = true,
                    BaseNavigableDirs = Nav(n: true, e: true, s: true, w: true),
                    BuildMesh = CoastalMeshBuilder.BuildTreeGrove,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.Watchtower, Name = "Watchtower",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskEmpty,
                    Weight = 1.6f, RotationCount = 4, IsWalkable = true, IsLandmark = true,
                    AboveSeaOnly = true, RequiresWalkableConnection = true,
                    BaseNavigableDirs = Nav(n: true, e: true, s: true, w: true),
                    BuildMesh = CoastalMeshBuilder.BuildWatchtower,
                },

                // ---- Sheer Cliff Walls (y >= 0, bottom == top) ----
                new ModulePrototype
                {
                    Kind = ModuleKind.CliffWallStraight, Name = "CliffWallStraight",
                    BottomMask = WfcDirection.MaskStraight, TopMask = WfcDirection.MaskStraight,
                    Weight = 2.0f, RotationCount = 4,
                    BaseNavigableDirs = Nav(),
                    BuildMesh = CoastalMeshBuilder.BuildCliffWallStraight,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.CliffWallOuter, Name = "CliffWallOuter",
                    BottomMask = WfcDirection.MaskOuter, TopMask = WfcDirection.MaskOuter,
                    Weight = 1.8f, RotationCount = 4,
                    BaseNavigableDirs = Nav(),
                    BuildMesh = CoastalMeshBuilder.BuildCliffWallOuter,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.CliffWallInner, Name = "CliffWallInner",
                    BottomMask = WfcDirection.MaskInner, TopMask = WfcDirection.MaskInner,
                    Weight = 1.5f, RotationCount = 4,
                    BaseNavigableDirs = Nav(),
                    BuildMesh = CoastalMeshBuilder.BuildCliffWallInner,
                },

                // ---- Walkable Cliff Rim Caps (y >= 1, top = 0000) ----
                new ModulePrototype
                {
                    Kind = ModuleKind.CliffCapStraight, Name = "CliffCapStraight",
                    BottomMask = WfcDirection.MaskStraight, TopMask = WfcDirection.MaskEmpty,
                    Weight = 2.8f, RotationCount = 4, IsWalkable = true, AboveSeaOnly = true,
                    // North half is solid grass (connects N, E, W, and Down onto stairs!)
                    BaseNavigableDirs = Nav(n: true, e: true, w: true, down: true),
                    BuildMesh = CoastalMeshBuilder.BuildCliffCapStraight,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.CliffCapOuter, Name = "CliffCapOuter",
                    BottomMask = WfcDirection.MaskOuter, TopMask = WfcDirection.MaskEmpty,
                    Weight = 2.2f, RotationCount = 4, IsWalkable = true, AboveSeaOnly = true,
                    BaseNavigableDirs = Nav(n: true, w: true),
                    BuildMesh = CoastalMeshBuilder.BuildCliffCapOuter,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.CliffCapInner, Name = "CliffCapInner",
                    BottomMask = WfcDirection.MaskInner, TopMask = WfcDirection.MaskEmpty,
                    Weight = 2.0f, RotationCount = 4, IsWalkable = true, AboveSeaOnly = true,
                    BaseNavigableDirs = Nav(n: true, e: true, s: true, w: true),
                    BuildMesh = CoastalMeshBuilder.BuildCliffCapInner,
                },

                // ---- Terraced Cliff Risers (y >= 1, bottom = 1111, rises to next tier) ----
                new ModulePrototype
                {
                    Kind = ModuleKind.TerraceCliffStraight, Name = "TerraceCliffStraight",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskStraight,
                    Weight = 2.0f, RotationCount = 4, IsWalkable = true, AboveSeaOnly = true,
                    // South half is walkable grass terrace (connects S, E, W)
                    BaseNavigableDirs = Nav(e: true, s: true, w: true),
                    BuildMesh = CoastalMeshBuilder.BuildTerraceCliffStraight,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.TerraceCliffOuter, Name = "TerraceCliffOuter",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskOuter,
                    Weight = 1.9f, RotationCount = 4, IsWalkable = true, AboveSeaOnly = true,
                    BaseNavigableDirs = Nav(e: true, s: true),
                    BuildMesh = CoastalMeshBuilder.BuildTerraceCliffOuter,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.TerraceCliffInner, Name = "TerraceCliffInner",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskInner,
                    Weight = 1.4f, RotationCount = 4, IsWalkable = true, AboveSeaOnly = true,
                    BaseNavigableDirs = Nav(e: true, s: true),
                    BuildMesh = CoastalMeshBuilder.BuildTerraceCliffInner,
                },

                // ---- Stone Staircase (Bridges tier y <-> y+1!) ----
                new ModulePrototype
                {
                    Kind = ModuleKind.StoneStairs, Name = "StoneStairs",
                    BottomMask = WfcDirection.MaskFull, TopMask = WfcDirection.MaskStraight,
                    Weight = 3.2f, RotationCount = 4, IsWalkable = true, IsStairs = true,
                    AboveSeaOnly = true, RequiresWalkableConnection = true,
                    // Enter from South (-Z), climb Up (+Y) to CliffCapStraight landing!
                    BaseNavigableDirs = Nav(s: true, up: true),
                    BuildMesh = CoastalMeshBuilder.BuildStoneStairs,
                },

                // ---- Golden Sandy Beaches (y == 0 only) ----
                new ModulePrototype
                {
                    Kind = ModuleKind.BeachStraight, Name = "BeachStraight",
                    BottomMask = WfcDirection.MaskStraight, TopMask = WfcDirection.MaskStraight,
                    Weight = 2.4f, RotationCount = 4, IsBeach = true, SeaLayerOnly = true,
                    BaseNavigableDirs = Nav(),
                    BuildMesh = CoastalMeshBuilder.BuildBeachStraight,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.BeachOuter, Name = "BeachOuter",
                    BottomMask = WfcDirection.MaskOuter, TopMask = WfcDirection.MaskOuter,
                    Weight = 1.6f, RotationCount = 4, IsBeach = true, SeaLayerOnly = true,
                    BaseNavigableDirs = Nav(),
                    BuildMesh = CoastalMeshBuilder.BuildBeachOuter,
                },
                new ModulePrototype
                {
                    Kind = ModuleKind.BeachInner, Name = "BeachInner",
                    BottomMask = WfcDirection.MaskInner, TopMask = WfcDirection.MaskInner,
                    Weight = 1.4f, RotationCount = 4, IsBeach = true, SeaLayerOnly = true,
                    BaseNavigableDirs = Nav(),
                    BuildMesh = CoastalMeshBuilder.BuildBeachInner,
                },
            };
        }

        private static bool[] Nav(bool n = false, bool e = false, bool s = false, bool w = false, bool up = false, bool down = false)
        {
            return new[] { n, e, s, w, up, down };
        }
    }
}
