using UnityEngine;

namespace CoastalWfc.Wfc
{
    /// <summary>
    /// Six cardinal directions for our 3D voxel grid plus 4-bit corner-mask rotation helpers.
    /// Corner bit layout (clockwise when viewed from +Y):
    ///   Bit 0 (1): NW (-X, +Z)
    ///   Bit 1 (2): NE (+X, +Z)
    ///   Bit 2 (4): SE (+X, -Z)
    ///   Bit 3 (8): SW (-X, -Z)
    /// </summary>
    public static class WfcDirection
    {
        public const int North = 0; // +Z
        public const int East  = 1; // +X
        public const int South = 2; // -Z
        public const int West  = 3; // -X
        public const int Up    = 4; // +Y
        public const int Down  = 5; // -Y
        public const int Count = 6;

        public static readonly Vector3Int[] Offsets =
        {
            new Vector3Int( 0,  0,  1), // North
            new Vector3Int( 1,  0,  0), // East
            new Vector3Int( 0,  0, -1), // South
            new Vector3Int(-1,  0,  0), // West
            new Vector3Int( 0,  1,  0), // Up
            new Vector3Int( 0, -1,  0), // Down
        };

        public static readonly int[] Opposite = { South, West, North, East, Down, Up };

        // Left and right corner bit indices when standing inside the cell looking out face dir (0..3).
        public static readonly int[] FaceLeftCorner  = { 0, 1, 2, 3 }; // N:NW, E:NE, S:SE, W:SW
        public static readonly int[] FaceRightCorner = { 1, 2, 3, 0 }; // N:NE, E:SE, S:SW, W:NW

        // Corner bitmasks
        public const int MaskEmpty    = 0b0000;
        public const int MaskFull     = 0b1111;
        public const int MaskStraight = 0b0011; // NW + NE (North half solid)
        public const int MaskOuter    = 0b0001; // NW only
        public const int MaskInner    = 0b1011; // NW + NE + SW (SE open)

        /// <summary>Rotates a 4-bit horizontal corner mask clockwise by 90*steps degrees around +Y.</summary>
        public static int RotateMaskCW(int mask, int steps)
        {
            steps = ((steps % 4) + 4) % 4;
            int m = mask & 0xF;
            for (int i = 0; i < steps; i++)
            {
                m = ((m << 1) & 0xF) | ((m >> 3) & 1);
            }
            return m;
        }

        /// <summary>Rotates a horizontal direction (0..3) clockwise by 90*steps degrees around +Y.</summary>
        public static int RotateDirCW(int dir, int steps)
        {
            if (dir >= 4) return dir;
            return (dir + ((steps % 4) + 4)) % 4;
        }

        public static bool HasBit(int mask, int bit) => (mask & (1 << bit)) != 0;
    }
}
