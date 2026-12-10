using System.Collections.Generic;
using UnityEngine;

namespace CoastalWfc.Tiles
{
    /// <summary>
    /// Procedural low-poly coastal diorama mesh generator.
    /// Every mesh lives in local cell bounds X,Z in [-0.5, +0.5], Y in [0, TileHeight].
    /// Corner bit convention (clockwise from NW):
    ///   Bit 0 (1): NW (-0.5, +0.5)
    ///   Bit 1 (2): NE (+0.5, +0.5)
    ///   Bit 2 (4): SE (+0.5, -0.5)
    ///   Bit 3 (8): SW (-0.5, -0.5)
    /// All canonical asymmetric shapes orient their solid side toward North (+Z) / NW:
    ///   Straight (0b0011 = 3): NW + NE solid (North half solid, South half open)
    ///   Outer    (0b0001 = 1): NW solid only (rounded promontory)
    ///   Inner    (0b1011 = 11): NW + NE + SW solid, SE open (sheltered cove)
    /// </summary>
    public static class CoastalMeshBuilder
    {
        public const float TileHeight = 0.85f;
        private const float GrassCapThickness = 0.13f;
        private const float GrassLipOverhang = 0.035f;

        // Warm Mediterranean coastal diorama palette (rich saturation so sunlit faces stay lush & readable)
        private static readonly Color SandstoneTop   = new Color(0.84f, 0.65f, 0.44f);
        private static readonly Color SandstoneMid   = new Color(0.75f, 0.54f, 0.35f);
        private static readonly Color SandstoneBase  = new Color(0.60f, 0.41f, 0.27f);
        private static readonly Color GrassTop       = new Color(0.28f, 0.63f, 0.25f);
        private static readonly Color GrassTopWarm   = new Color(0.34f, 0.68f, 0.28f);
        private static readonly Color GrassSide      = new Color(0.20f, 0.47f, 0.19f);
        private static readonly Color SandDry        = new Color(0.92f, 0.80f, 0.52f);
        private static readonly Color SandWet        = new Color(0.82f, 0.67f, 0.40f);
        private static readonly Color FoamWhite      = new Color(0.91f, 0.98f, 0.99f);
        private static readonly Color StoneLight     = new Color(0.84f, 0.80f, 0.73f);
        private static readonly Color StoneDark      = new Color(0.68f, 0.64f, 0.57f);
        private static readonly Color PlasterWall    = new Color(0.95f, 0.92f, 0.86f);
        private static readonly Color PlasterShade   = new Color(0.84f, 0.80f, 0.74f);
        private static readonly Color Terracotta     = new Color(0.83f, 0.33f, 0.20f);
        private static readonly Color TerracottaDark = new Color(0.68f, 0.24f, 0.14f);
        private static readonly Color WoodDoor       = new Color(0.42f, 0.26f, 0.15f);
        private static readonly Color WindowGlow     = new Color(0.99f, 0.84f, 0.45f);
        private static readonly Color TreeDark       = new Color(0.14f, 0.41f, 0.24f);
        private static readonly Color TreeLight      = new Color(0.22f, 0.54f, 0.29f);
        private static readonly Color TrunkBrown     = new Color(0.42f, 0.28f, 0.17f);

        private sealed class MeshBuffer
        {
            public readonly List<Vector3> Verts = new List<Vector3>();
            public readonly List<int> Tris = new List<int>();
            public readonly List<Color> Colors = new List<Color>();

            public void AddTri(Vector3 a, Vector3 b, Vector3 c, Color col)
            {
                int i = Verts.Count;
                Verts.Add(a);
                Verts.Add(b);
                Verts.Add(c);
                Colors.Add(col);
                Colors.Add(col);
                Colors.Add(col);
                Tris.Add(i);
                Tris.Add(i + 1);
                Tris.Add(i + 2);
            }

            public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col)
            {
                AddTri(a, b, c, col);
                AddTri(a, c, d, col);
            }

            public void AddBox(Vector3 center, Vector3 size, Color topCol, Color sideCol, Color bottomCol)
            {
                Vector3 h = size * 0.5f;
                Vector3 p000 = center + new Vector3(-h.x, -h.y, -h.z);
                Vector3 p100 = center + new Vector3( h.x, -h.y, -h.z);
                Vector3 p101 = center + new Vector3( h.x, -h.y,  h.z);
                Vector3 p001 = center + new Vector3(-h.x, -h.y,  h.z);
                Vector3 p010 = center + new Vector3(-h.x,  h.y, -h.z);
                Vector3 p110 = center + new Vector3( h.x,  h.y, -h.z);
                Vector3 p111 = center + new Vector3( h.x,  h.y,  h.z);
                Vector3 p011 = center + new Vector3(-h.x,  h.y,  h.z);

                // Top (+Y)
                AddQuad(p011, p111, p110, p010, topCol);
                // Bottom (-Y)
                AddQuad(p000, p100, p101, p001, bottomCol);
                // North (+Z)
                AddQuad(p101, p111, p011, p001, sideCol);
                // South (-Z)
                AddQuad(p000, p010, p110, p100, sideCol);
                // East (+X)
                AddQuad(p100, p110, p111, p101, sideCol);
                // West (-X)
                AddQuad(p001, p011, p010, p000, sideCol);
            }

            /// <summary>
            /// Extrudes a clockwise 2D XZ polygon from y0 to y1.
            /// Points must be ordered clockwise when viewed from +Y.
            /// </summary>
            public void AddPrism(Vector2[] polyCW, float y0, float y1, Color topCol, Color sideCol, bool capTop = true, bool capBottom = false)
            {
                int n = polyCW.Length;
                if (n < 3) return;

                // Side walls (outward normals for CW polygon viewed from +Y)
                for (int i = 0; i < n; i++)
                {
                    Vector2 p0 = polyCW[i];
                    Vector2 p1 = polyCW[(i + 1) % n];
                    Vector3 b0 = new Vector3(p0.x, y0, p0.y);
                    Vector3 b1 = new Vector3(p1.x, y0, p1.y);
                    Vector3 t1 = new Vector3(p1.x, y1, p1.y);
                    Vector3 t0 = new Vector3(p0.x, y1, p0.y);
                    // Outward facing when viewed from outside CW perimeter: b1 -> t1 -> t0 -> b0
                    AddQuad(b1, t1, t0, b0, sideCol);
                }

                // Fan triangulation for convex/star-shaped polygon caps
                Vector2 center2 = Vector2.zero;
                for (int i = 0; i < n; i++) center2 += polyCW[i];
                center2 /= n;

                if (capTop)
                {
                    Vector3 tc = new Vector3(center2.x, y1, center2.y);
                    for (int i = 0; i < n; i++)
                    {
                        Vector2 p0 = polyCW[i];
                        Vector2 p1 = polyCW[(i + 1) % n];
                        AddTri(tc, new Vector3(p0.x, y1, p0.y), new Vector3(p1.x, y1, p1.y), topCol);
                    }
                }

                if (capBottom)
                {
                    Vector3 bc = new Vector3(center2.x, y0, center2.y);
                    for (int i = 0; i < n; i++)
                    {
                        Vector2 p0 = polyCW[i];
                        Vector2 p1 = polyCW[(i + 1) % n];
                        AddTri(bc, new Vector3(p1.x, y0, p1.y), new Vector3(p0.x, y0, p0.y), sideCol);
                    }
                }
            }

            public void AddCylinder(Vector3 baseCenter, float radiusBottom, float radiusTop, float height, int sides, Color col, bool capTop = true)
            {
                float step = Mathf.PI * 2f / sides;
                for (int i = 0; i < sides; i++)
                {
                    float a0 = i * step;
                    float a1 = (i + 1) * step;
                    Vector3 b0 = baseCenter + new Vector3(Mathf.Cos(a0) * radiusBottom, 0f, Mathf.Sin(a0) * radiusBottom);
                    Vector3 b1 = baseCenter + new Vector3(Mathf.Cos(a1) * radiusBottom, 0f, Mathf.Sin(a1) * radiusBottom);
                    Vector3 t0 = baseCenter + new Vector3(Mathf.Cos(a0) * radiusTop, height, Mathf.Sin(a0) * radiusTop);
                    Vector3 t1 = baseCenter + new Vector3(Mathf.Cos(a1) * radiusTop, height, Mathf.Sin(a1) * radiusTop);
                    AddQuad(b0, t0, t1, b1, col);

                    if (capTop && radiusTop > 0.001f)
                    {
                        AddTri(baseCenter + Vector3.up * height, t1, t0, col);
                    }
                }
            }

            public void AddCone(Vector3 baseCenter, float radius, float height, int sides, Color col)
            {
                float step = Mathf.PI * 2f / sides;
                Vector3 apex = baseCenter + Vector3.up * height;
                for (int i = 0; i < sides; i++)
                {
                    float a0 = i * step;
                    float a1 = (i + 1) * step;
                    Vector3 b0 = baseCenter + new Vector3(Mathf.Cos(a0) * radius, 0f, Mathf.Sin(a0) * radius);
                    Vector3 b1 = baseCenter + new Vector3(Mathf.Cos(a1) * radius, 0f, Mathf.Sin(a1) * radius);
                    AddTri(b0, apex, b1, col);
                    AddTri(baseCenter, b0, b1, col * 0.85f);
                }
            }

            public Mesh ToMesh(string name)
            {
                var mesh = new Mesh { name = name };
                mesh.SetVertices(Verts);
                mesh.SetTriangles(Tris, 0);
                mesh.SetColors(Colors);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                return mesh;
            }
        }

        // Canonical 2D CW polygons for Marching-Squares masks (exact boundary endpoints at +-0.5)
        private static readonly Vector2[] PolyFull =
        {
            new Vector2(-0.5f,  0.5f),
            new Vector2( 0.5f,  0.5f),
            new Vector2( 0.5f, -0.5f),
            new Vector2(-0.5f, -0.5f),
        };

        // Straight cliff: North half solid (NW + NE)
        private static readonly Vector2[] PolyStraight =
        {
            new Vector2(-0.5f,  0.5f),
            new Vector2( 0.5f,  0.5f),
            new Vector2( 0.5f,  0.0f),
            new Vector2(-0.5f,  0.0f),
        };

        // Outer convex corner: NW corner solid with chamfered curve
        private static readonly Vector2[] PolyOuter =
        {
            new Vector2(-0.5f,  0.5f),
            new Vector2( 0.0f,  0.5f),
            new Vector2(-0.08f, 0.22f),
            new Vector2(-0.22f, 0.08f),
            new Vector2(-0.5f,  0.0f),
        };

        // Inner concave corner: NW + NE + SW solid, SE open with curved cove
        private static readonly Vector2[] PolyInner =
        {
            new Vector2(-0.5f,  0.5f),
            new Vector2( 0.5f,  0.5f),
            new Vector2( 0.5f,  0.0f),
            new Vector2( 0.22f, -0.06f),
            new Vector2( 0.06f, -0.22f),
            new Vector2( 0.0f, -0.5f),
            new Vector2(-0.5f, -0.5f),
        };

        // ---- Public Builders ----

        public static Mesh BuildSolidRock()
        {
            var mb = new MeshBuffer();
            AddStratifiedPrism(mb, PolyFull, 0f, TileHeight, capTop: false);
            return mb.ToMesh("SolidRock");
        }

        public static Mesh BuildGrassFlat()
        {
            var mb = new MeshBuffer();
            mb.AddPrism(PolyFull, 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);
            float y = GrassCapThickness;
            // Subtle stylized grass tufts & small limestone pebbles so plateaus feel hand-crafted
            mb.AddBox(new Vector3(-0.24f, y + 0.02f, 0.18f), new Vector3(0.08f, 0.04f, 0.07f), StoneLight, StoneDark, StoneDark);
            mb.AddCone(new Vector3(0.22f, y, -0.20f), 0.045f, 0.08f, 4, GrassTopWarm);
            mb.AddCone(new Vector3(0.26f, y, -0.15f), 0.035f, 0.06f, 4, TreeLight);
            mb.AddCone(new Vector3(-0.18f, y, -0.24f), 0.04f, 0.07f, 4, GrassTopWarm);
            return mb.ToMesh("GrassFlat");
        }

        public static Mesh BuildCottage()
        {
            var mb = new MeshBuffer();
            // Base grass plateau + stone courtyard pad
            mb.AddPrism(PolyFull, 0f, GrassCapThickness, GrassTopWarm, GrassSide, capTop: true);
            mb.AddBox(new Vector3(0f, GrassCapThickness + 0.025f, -0.04f), new Vector3(0.68f, 0.05f, 0.68f), StoneLight, StoneDark, StoneDark);

            float floorY = GrassCapThickness + 0.05f;
            float wallH = 0.42f;
            float w = 0.54f;
            float d = 0.48f;
            Vector3 houseCenter = new Vector3(0f, floorY + wallH * 0.5f, 0.04f);

            // Whitewashed plaster body
            mb.AddBox(houseCenter, new Vector3(w, wallH, d), PlasterWall, PlasterWall, PlasterShade);

            // Wooden door facing South (-Z)
            mb.AddBox(new Vector3(0f, floorY + 0.13f, 0.04f - d * 0.5f - 0.015f), new Vector3(0.14f, 0.26f, 0.03f), WoodDoor, WoodDoor, WoodDoor);
            // Warm glowing windows on sides and front
            mb.AddBox(new Vector3(-0.16f, floorY + 0.24f, 0.04f - d * 0.5f - 0.012f), new Vector3(0.09f, 0.10f, 0.025f), WindowGlow, WindowGlow, WindowGlow);
            mb.AddBox(new Vector3( 0.16f, floorY + 0.24f, 0.04f - d * 0.5f - 0.012f), new Vector3(0.09f, 0.10f, 0.025f), WindowGlow, WindowGlow, WindowGlow);
            mb.AddBox(new Vector3( w * 0.5f + 0.012f, floorY + 0.24f, 0.04f), new Vector3(0.025f, 0.10f, 0.11f), WindowGlow, WindowGlow, WindowGlow);
            mb.AddBox(new Vector3(-w * 0.5f - 0.012f, floorY + 0.24f, 0.04f), new Vector3(0.025f, 0.10f, 0.11f), WindowGlow, WindowGlow, WindowGlow);

            // Pitched terracotta gable roof
            float roofY = floorY + wallH;
            float ridgeH = 0.28f;
            float rw = w * 0.5f + 0.06f;
            float rd = d * 0.5f + 0.06f;
            float zc = 0.04f;

            Vector3 fl = new Vector3(-rw, roofY, zc - rd);
            Vector3 fr = new Vector3( rw, roofY, zc - rd);
            Vector3 bl = new Vector3(-rw, roofY, zc + rd);
            Vector3 br = new Vector3( rw, roofY, zc + rd);
            Vector3 rl = new Vector3(-rw, roofY + ridgeH, zc);
            Vector3 rr = new Vector3( rw, roofY + ridgeH, zc);

            // Front & back roof slopes
            mb.AddQuad(fl, rl, rr, fr, Terracotta);
            mb.AddQuad(br, rr, rl, bl, TerracottaDark);
            // Gable end triangles
            mb.AddTri(bl, rl, fl, PlasterShade);
            mb.AddTri(fr, rr, br, PlasterWall);
            // Ridge cap beam
            mb.AddBox(new Vector3(0f, roofY + ridgeH + 0.015f, zc), new Vector3(rw * 2.02f, 0.04f, 0.07f), TerracottaDark, TerracottaDark, TerracottaDark);

            // Stone chimney
            mb.AddBox(new Vector3(0.15f, roofY + ridgeH * 0.72f, zc + 0.09f), new Vector3(0.10f, 0.26f, 0.10f), StoneLight, PlasterShade, StoneDark);
            mb.AddBox(new Vector3(0.15f, roofY + ridgeH * 0.72f + 0.14f, zc + 0.09f), new Vector3(0.13f, 0.03f, 0.13f), Terracotta, TerracottaDark, TerracottaDark);

            // Cozy front porch awning + tiny shrub planter beside the door
            mb.AddBox(new Vector3(0f, floorY + 0.30f, 0.04f - d * 0.5f - 0.06f), new Vector3(0.22f, 0.03f, 0.12f), Terracotta, TerracottaDark, WoodDoor);
            mb.AddCone(new Vector3(-0.24f, floorY, 0.04f - d * 0.5f - 0.05f), 0.06f, 0.12f, 5, TreeLight);

            return mb.ToMesh("Cottage");
        }

        public static Mesh BuildTreeGrove()
        {
            var mb = new MeshBuffer();
            mb.AddPrism(PolyFull, 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);
            float y = GrassCapThickness;

            // Tall Mediterranean cypress 1
            AddStylizedCypress(mb, new Vector3(-0.22f, y,  0.18f), 0.11f, 0.62f, TreeDark);
            // Medium cypress 2
            AddStylizedCypress(mb, new Vector3( 0.20f, y, -0.14f), 0.10f, 0.48f, TreeLight);
            // Small coastal pine bush
            AddStylizedCypress(mb, new Vector3( 0.14f, y,  0.22f), 0.12f, 0.34f, TreeDark);

            // Warm coastal boulders
            mb.AddBox(new Vector3(-0.18f, y + 0.05f, -0.22f), new Vector3(0.16f, 0.10f, 0.13f), StoneLight, StoneDark, StoneDark);
            mb.AddBox(new Vector3(-0.07f, y + 0.035f, -0.26f), new Vector3(0.09f, 0.07f, 0.09f), StoneLight, StoneDark, StoneDark);

            return mb.ToMesh("TreeGrove");
        }

        public static Mesh BuildWatchtower()
        {
            var mb = new MeshBuffer();
            mb.AddPrism(PolyFull, 0f, GrassCapThickness, GrassTopWarm, GrassSide, capTop: true);
            float y = GrassCapThickness;

            // Stone foundation plinth
            mb.AddCylinder(new Vector3(0f, y, 0f), 0.36f, 0.32f, 0.18f, 8, StoneLight);
            // Tall tapered whitewashed tower shaft
            mb.AddCylinder(new Vector3(0f, y + 0.18f, 0f), 0.27f, 0.21f, 0.72f, 8, PlasterWall);
            // Terracotta accent band
            mb.AddCylinder(new Vector3(0f, y + 0.62f, 0f), 0.23f, 0.225f, 0.09f, 8, Terracotta);
            // Viewing gallery balcony
            mb.AddCylinder(new Vector3(0f, y + 0.90f, 0f), 0.28f, 0.28f, 0.08f, 8, StoneLight);
            // Warm glowing lantern room
            mb.AddCylinder(new Vector3(0f, y + 0.98f, 0f), 0.17f, 0.17f, 0.19f, 8, WindowGlow);
            // Conical terracotta roof + finial
            mb.AddCone(new Vector3(0f, y + 1.17f, 0f), 0.27f, 0.28f, 8, Terracotta);

            return mb.ToMesh("Watchtower");
        }

        public static Mesh BuildCliffWallStraight()
        {
            var mb = new MeshBuffer();
            AddStratifiedPrism(mb, PolyStraight, 0f, TileHeight, capTop: false);
            return mb.ToMesh("CliffWallStraight");
        }

        public static Mesh BuildCliffWallOuter()
        {
            var mb = new MeshBuffer();
            AddStratifiedPrism(mb, PolyOuter, 0f, TileHeight, capTop: false);
            return mb.ToMesh("CliffWallOuter");
        }

        public static Mesh BuildCliffWallInner()
        {
            var mb = new MeshBuffer();
            AddStratifiedPrism(mb, PolyInner, 0f, TileHeight, capTop: false);
            return mb.ToMesh("CliffWallInner");
        }

        public static Mesh BuildCliffCapStraight()
        {
            var mb = new MeshBuffer();
            mb.AddPrism(ExpandOpenEdgeStraight(PolyStraight, GrassLipOverhang), 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);
            return mb.ToMesh("CliffCapStraight");
        }

        public static Mesh BuildCliffCapOuter()
        {
            var mb = new MeshBuffer();
            mb.AddPrism(PolyOuter, 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);
            return mb.ToMesh("CliffCapOuter");
        }

        public static Mesh BuildCliffCapInner()
        {
            var mb = new MeshBuffer();
            mb.AddPrism(PolyInner, 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);
            return mb.ToMesh("CliffCapInner");
        }

        public static Mesh BuildTerraceCliffStraight()
        {
            var mb = new MeshBuffer();
            // Lower walkable grass terrace across full cell floor
            mb.AddPrism(PolyFull, 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);
            // Sandstone cliff rising on North half
            AddStratifiedPrism(mb, PolyStraight, GrassCapThickness * 0.5f, TileHeight, capTop: false);
            return mb.ToMesh("TerraceCliffStraight");
        }

        public static Mesh BuildTerraceCliffOuter()
        {
            var mb = new MeshBuffer();
            mb.AddPrism(PolyFull, 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);
            AddStratifiedPrism(mb, PolyOuter, GrassCapThickness * 0.5f, TileHeight, capTop: false);
            return mb.ToMesh("TerraceCliffOuter");
        }

        public static Mesh BuildTerraceCliffInner()
        {
            var mb = new MeshBuffer();
            mb.AddPrism(PolyFull, 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);
            AddStratifiedPrism(mb, PolyInner, GrassCapThickness * 0.5f, TileHeight, capTop: false);
            return mb.ToMesh("TerraceCliffInner");
        }

        public static Mesh BuildStoneStairs()
        {
            var mb = new MeshBuffer();
            // Lower grass terrace base
            mb.AddPrism(PolyFull, 0f, GrassCapThickness, GrassTop, GrassSide, capTop: true);

            // Solid cliff cheeks on left & right of North half so x=+-0.5 matches CliffStraight seamlessly
            Vector2[] leftCheek =
            {
                new Vector2(-0.50f, 0.50f),
                new Vector2(-0.30f, 0.50f),
                new Vector2(-0.30f, 0.00f),
                new Vector2(-0.50f, 0.00f),
            };
            Vector2[] rightCheek =
            {
                new Vector2( 0.30f, 0.50f),
                new Vector2( 0.50f, 0.50f),
                new Vector2( 0.50f, 0.00f),
                new Vector2( 0.30f, 0.00f),
            };
            AddStratifiedPrism(mb, leftCheek, GrassCapThickness * 0.5f, TileHeight, capTop: false);
            AddStratifiedPrism(mb, rightCheek, GrassCapThickness * 0.5f, TileHeight, capTop: false);

            // Back retaining core under top landing (z in [0.12, 0.50])
            mb.AddBox(
                new Vector3(0f, TileHeight * 0.5f, 0.31f),
                new Vector3(0.62f, TileHeight, 0.38f),
                StoneLight, SandstoneMid, SandstoneBase);

            // 6 carved stone steps climbing from z = -0.44 (y = GrassCapThickness) to z = +0.16 (y = TileHeight)
            const int stepCount = 6;
            float zStart = -0.44f;
            float zEnd = 0.16f;
            float yStart = GrassCapThickness;
            float yEnd = TileHeight + GrassCapThickness * 0.45f;
            float stepDepth = (zEnd - zStart) / stepCount;

            for (int i = 0; i < stepCount; i++)
            {
                float t = (i + 1f) / stepCount;
                float topY = Mathf.Lerp(yStart, yEnd, t);
                float z0 = zStart + i * stepDepth;
                float zMid = z0 + stepDepth * 0.55f;
                float h = topY;
                Color stepTop = (i % 2 == 0) ? StoneLight : Color.Lerp(StoneLight, StoneDark, 0.22f);
                mb.AddBox(
                    new Vector3(0f, h * 0.5f, zMid),
                    new Vector3(0.58f, h, stepDepth * 1.15f),
                    stepTop, StoneDark, SandstoneBase);
            }

            // Low stone parapet rails flanking the stairs
            mb.AddBox(new Vector3(-0.33f, TileHeight * 0.42f, -0.14f), new Vector3(0.08f, TileHeight * 0.65f, 0.56f), StoneLight, StoneDark, SandstoneBase);
            mb.AddBox(new Vector3( 0.33f, TileHeight * 0.42f, -0.14f), new Vector3(0.08f, TileHeight * 0.65f, 0.56f), StoneLight, StoneDark, SandstoneBase);

            return mb.ToMesh("StoneStairs");
        }

        public static Mesh BuildBeachStraight()
        {
            var mb = new MeshBuffer();
            // Solid North half up to TileHeight (meets island plateau flush)
            AddStratifiedPrism(mb, PolyStraight, 0f, TileHeight, capTop: false);

            // Golden sand ramp sloping smoothly from (z = 0, y = TileHeight) down to (z = -0.48, y = 0.04)
            float yTop = TileHeight;
            float yMid = TileHeight * 0.42f;
            float yLow = 0.04f;

            Vector3 tL = new Vector3(-0.5f, yTop, 0.0f);
            Vector3 tR = new Vector3( 0.5f, yTop, 0.0f);
            Vector3 mL = new Vector3(-0.5f, yMid, -0.26f);
            Vector3 mR = new Vector3( 0.5f, yMid, -0.26f);
            Vector3 bL = new Vector3(-0.5f, yLow, -0.46f);
            Vector3 bR = new Vector3( 0.5f, yLow, -0.46f);

            // Dry upper sand slope
            mb.AddQuad(tL, tR, mR, mL, SandDry);
            // Damp shoreline sand
            mb.AddQuad(mL, mR, bR, bL, SandWet);
            // Subtle shoreline foam lip
            Vector3 fL = new Vector3(-0.5f, 0.05f, -0.50f);
            Vector3 fR = new Vector3( 0.5f, 0.05f, -0.50f);
            mb.AddQuad(bL, bR, fR, fL, FoamWhite);

            // Closed side skirts under the sand slope so abutting a sheer cliff leaves ZERO gap
            Vector3 gL0 = new Vector3(-0.5f, 0f,  0.0f);
            Vector3 gL1 = new Vector3(-0.5f, 0f, -0.46f);
            Vector3 gR0 = new Vector3( 0.5f, 0f,  0.0f);
            Vector3 gR1 = new Vector3( 0.5f, 0f, -0.46f);

            mb.AddTri(gL0, tL, mL, SandstoneMid);
            mb.AddTri(gL0, mL, bL, SandstoneBase);
            mb.AddTri(gL0, bL, gL1, SandstoneBase);

            mb.AddTri(gR0, mR, tR, SandstoneMid);
            mb.AddTri(gR0, bR, mR, SandstoneBase);
            mb.AddTri(gR0, gR1, bR, SandstoneBase);

            return mb.ToMesh("BeachStraight");
        }

        public static Mesh BuildBeachOuter()
        {
            var mb = new MeshBuffer();
            // Rounded NW corner rising to TileHeight, sloping down into a curved sandy point
            AddStratifiedPrism(mb, PolyOuter, 0f, TileHeight, capTop: false);

            // Build radial sandy skirt from PolyOuter open arc out toward SE
            Vector2[] innerArc =
            {
                new Vector2( 0.0f,  0.5f),
                new Vector2(-0.08f, 0.22f),
                new Vector2(-0.22f, 0.08f),
                new Vector2(-0.5f,  0.0f),
            };
            Vector2[] midArc =
            {
                new Vector2( 0.26f,  0.5f),
                new Vector2( 0.14f,  0.14f),
                new Vector2(-0.14f, -0.14f),
                new Vector2(-0.5f,  -0.26f),
            };
            Vector2[] outerArc =
            {
                new Vector2( 0.46f,  0.5f),
                new Vector2( 0.30f,  0.06f),
                new Vector2(-0.06f, -0.30f),
                new Vector2(-0.5f,  -0.46f),
            };

            float yTop = TileHeight;
            float yMid = TileHeight * 0.42f;
            float yLow = 0.04f;

            for (int i = 0; i < innerArc.Length - 1; i++)
            {
                Vector3 a0 = new Vector3(innerArc[i].x, yTop, innerArc[i].y);
                Vector3 a1 = new Vector3(innerArc[i + 1].x, yTop, innerArc[i + 1].y);
                Vector3 b0 = new Vector3(midArc[i].x, yMid, midArc[i].y);
                Vector3 b1 = new Vector3(midArc[i + 1].x, yMid, midArc[i + 1].y);
                Vector3 c0 = new Vector3(outerArc[i].x, yLow, outerArc[i].y);
                Vector3 c1 = new Vector3(outerArc[i + 1].x, yLow, outerArc[i + 1].y);

                mb.AddQuad(a0, b0, b1, a1, SandDry);
                mb.AddQuad(b0, c0, c1, b1, SandWet);
            }

            // Close boundary skirts at z=+0.5 and x=-0.5
            mb.AddTri(new Vector3(0.0f, 0f, 0.5f), new Vector3(0.26f, yMid, 0.5f), new Vector3(0.0f, yTop, 0.5f), SandstoneMid);
            mb.AddTri(new Vector3(0.0f, 0f, 0.5f), new Vector3(0.46f, yLow, 0.5f), new Vector3(0.26f, yMid, 0.5f), SandstoneBase);

            mb.AddTri(new Vector3(-0.5f, 0f, 0.0f), new Vector3(-0.5f, yTop, 0.0f), new Vector3(-0.5f, yMid, -0.26f), SandstoneMid);
            mb.AddTri(new Vector3(-0.5f, 0f, 0.0f), new Vector3(-0.5f, yMid, -0.26f), new Vector3(-0.5f, yLow, -0.46f), SandstoneBase);

            return mb.ToMesh("BeachOuter");
        }

        public static Mesh BuildBeachInner()
        {
            var mb = new MeshBuffer();
            AddStratifiedPrism(mb, PolyInner, 0f, TileHeight, capTop: false);

            // Concave sandy cove sloping into SE water corner
            Vector2[] innerArc =
            {
                new Vector2(0.5f,  0.0f),
                new Vector2(0.22f, -0.06f),
                new Vector2(0.06f, -0.22f),
                new Vector2(0.0f, -0.5f),
            };
            Vector2[] midArc =
            {
                new Vector2(0.5f,  -0.26f),
                new Vector2(0.32f, -0.26f),
                new Vector2(0.26f, -0.32f),
                new Vector2(0.26f, -0.5f),
            };
            Vector2[] outerArc =
            {
                new Vector2(0.5f,  -0.46f),
                new Vector2(0.44f, -0.44f),
                new Vector2(0.44f, -0.44f),
                new Vector2(0.46f, -0.5f),
            };

            float yTop = TileHeight;
            float yMid = TileHeight * 0.42f;
            float yLow = 0.04f;

            for (int i = 0; i < innerArc.Length - 1; i++)
            {
                Vector3 a0 = new Vector3(innerArc[i].x, yTop, innerArc[i].y);
                Vector3 a1 = new Vector3(innerArc[i + 1].x, yTop, innerArc[i + 1].y);
                Vector3 b0 = new Vector3(midArc[i].x, yMid, midArc[i].y);
                Vector3 b1 = new Vector3(midArc[i + 1].x, yMid, midArc[i + 1].y);
                Vector3 c0 = new Vector3(outerArc[i].x, yLow, outerArc[i].y);
                Vector3 c1 = new Vector3(outerArc[i + 1].x, yLow, outerArc[i + 1].y);

                mb.AddQuad(a0, b0, b1, a1, SandDry);
                mb.AddQuad(b0, c0, c1, b1, SandWet);
            }

            // Close skirts at x=+0.5 and z=-0.5
            mb.AddTri(new Vector3(0.5f, 0f, 0.0f), new Vector3(0.5f, yMid, -0.26f), new Vector3(0.5f, yTop, 0.0f), SandstoneMid);
            mb.AddTri(new Vector3(0.5f, 0f, 0.0f), new Vector3(0.5f, yLow, -0.46f), new Vector3(0.5f, yMid, -0.26f), SandstoneBase);

            mb.AddTri(new Vector3(0.0f, 0f, -0.5f), new Vector3(0.0f, yTop, -0.5f), new Vector3(0.26f, yMid, -0.5f), SandstoneMid);
            mb.AddTri(new Vector3(0.0f, 0f, -0.5f), new Vector3(0.26f, yMid, -0.5f), new Vector3(0.46f, yLow, -0.5f), SandstoneBase);

            return mb.ToMesh("BeachInner");
        }

        // ---- Helper Primitives ----

        private static void AddStratifiedPrism(MeshBuffer mb, Vector2[] polyCW, float y0, float y1, bool capTop)
        {
            float band1 = Mathf.Lerp(y0, y1, 0.34f);
            float band2 = Mathf.Lerp(y0, y1, 0.72f);
            mb.AddPrism(polyCW, y0, band1, SandstoneBase, SandstoneBase, capTop: false);
            mb.AddPrism(polyCW, band1, band2, SandstoneMid, SandstoneMid, capTop: false);
            mb.AddPrism(polyCW, band2, y1, SandstoneTop, SandstoneTop, capTop: capTop);
        }

        private static Vector2[] ExpandOpenEdgeStraight(Vector2[] poly, float overhang)
        {
            return new[]
            {
                new Vector2(-0.5f,  0.5f),
                new Vector2( 0.5f,  0.5f),
                new Vector2( 0.5f, -overhang),
                new Vector2(-0.5f, -overhang),
            };
        }

        private static void AddStylizedCypress(MeshBuffer mb, Vector3 basePos, float radius, float height, Color foliageCol)
        {
            float trunkH = height * 0.24f;
            mb.AddCylinder(basePos, radius * 0.26f, radius * 0.20f, trunkH, 5, TrunkBrown, capTop: false);
            mb.AddCone(basePos + Vector3.up * (trunkH * 0.85f), radius, height * 0.55f, 6, foliageCol);
            mb.AddCone(basePos + Vector3.up * (trunkH + height * 0.25f), radius * 0.78f, height * 0.52f, 6, Color.Lerp(foliageCol, GrassTopWarm, 0.22f));
        }
    }
}
