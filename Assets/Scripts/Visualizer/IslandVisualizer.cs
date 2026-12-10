using System.Collections.Generic;
using CoastalWfc.Tiles;
using CoastalWfc.Wfc;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CoastalWfc.Visualizer
{
    /// <summary>
    /// Interactive 3D Wave Function Collapse island generator & step-by-step visualizer.
    /// Supports both Instant generation and Slow-Motion / Single-Step visualization with:
    /// - Snappy pop-in tile meshes
    /// - Entropy heatmap cubes
    /// - Propagation wave pulses
    /// - Navigable Frontier highlights (Bad North's openSlots trick)
    /// - Contradiction red flashes + automatic snapshot restore
    /// </summary>
    public sealed class IslandVisualizer : MonoBehaviour
    {
        [Header("Materials")]
        public Material DioramaMaterial;
        public Material OverlayMaterial;

        [Header("WFC Settings")]
        public Vector3Int GridSize = new Vector3Int(10, 5, 10);
        public int Seed = 109;
        public CollapseMode CollapseMode = CollapseMode.NavigableFrontier;
        public bool EnableIslandRules = true;

        [Header("Playback & Overlays")]
        public bool InstantMode = false;
        [Range(1f, 120f)]
        public float StepsPerSecond = 26f;
        public bool Paused = false;
        public bool ShowEntropyCubes = true;
        public bool ShowFrontierOverlay = true;
        public bool ShowHud = true;

        [Header("References")]
        public DioramaCameraRig CameraRig;

        public ModuleCatalog Catalog { get; private set; }
        public IslandWfcSolver Solver { get; private set; }

        private Transform _islandRoot;
        private Transform _overlayRoot;
        private Mesh _unitCubeMesh;
        private MaterialPropertyBlock _mpb;

        private GameObject[] _tileObjects;
        private float[] _tilePopTimers;
        private MeshRenderer[] _overlayRenderers;
        private float[] _pulseTimers;
        private float[] _contradictionTimers;
        private readonly List<WfcStepEvent> _stepEvents = new List<WfcStepEvent>(64);

        private float _stepAccumulator;
        private float _lastSolveMs;
        private int _walkableComponents;
        private string _statusMessage = "Ready";

        // Cached sleek glassmorphic HUD styles
        private GUIStyle _panelStyle;
        private GUIStyle _cardStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _subHeaderStyle;
        private GUIStyle _sectionStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _statValueStyle;
        private GUIStyle _statLabelStyle;
        private GUIStyle _badgeGoodStyle;
        private GUIStyle _badgeWarnStyle;
        private GUIStyle _badgeNeutralStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _activeButtonStyle;
        private GUIStyle _primaryButtonStyle;
        private GUIStyle _footerStyle;
        private Texture2D _panelTex;
        private Texture2D _cardTex;
        private Texture2D _btnTex;
        private Texture2D _btnHoverTex;
        private Texture2D _btnActiveTex;
        private Texture2D _btnPrimaryTex;
        private Texture2D _badgeGoodTex;
        private Texture2D _badgeWarnTex;
        private Texture2D _badgeNeutralTex;
        private Texture2D _barBgTex;
        private Texture2D _barFillTex;

        private void Awake()
        {
            EnsureInitialized();
        }

        private void Start()
        {
            StartGeneration(Seed);
        }

        public void EnsureInitialized()
        {
            if (Catalog != null) return;

            Catalog = ModuleCatalog.CreateDefault();
            _mpb = new MaterialPropertyBlock();

            if (DioramaMaterial == null)
            {
                var shader = Shader.Find("CoastalWfc/DioramaLit") ?? Shader.Find("Universal Render Pipeline/Lit");
                DioramaMaterial = new Material(shader);
            }
            if (OverlayMaterial == null)
            {
                var shader = Shader.Find("CoastalWfc/OverlayUnlit") ?? Shader.Find("Universal Render Pipeline/Unlit");
                OverlayMaterial = new Material(shader);
            }

            // Borrow Unity's built-in cube mesh cleanly
            var tempCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _unitCubeMesh = tempCube.GetComponent<MeshFilter>().sharedMesh;
            DestroyImmediate(tempCube);

            RebuildGridContainers();
        }

        public void RebuildGridContainers()
        {
            if (_islandRoot != null) DestroyImmediate(_islandRoot.gameObject);
            if (_overlayRoot != null) DestroyImmediate(_overlayRoot.gameObject);

            _islandRoot = new GameObject("GeneratedIsland").transform;
            _islandRoot.SetParent(transform, false);

            _overlayRoot = new GameObject("WfcOverlays").transform;
            _overlayRoot.SetParent(transform, false);

            Solver = new IslandWfcSolver(Catalog, GridSize)
            {
                Mode = CollapseMode,
                EnableIslandRules = EnableIslandRules,
                BaseSeed = Seed,
            };
            Solver.InitializeAndSnapshot();

            int total = Solver.Cells.Length;
            _tileObjects = new GameObject[total];
            _tilePopTimers = new float[total];
            _overlayRenderers = new MeshRenderer[total];
            _pulseTimers = new float[total];
            _contradictionTimers = new float[total];

            for (int i = 0; i < total; i++)
            {
                Vector3 worldPos = CellToWorld(Solver.Cells[i].Pos);
                var go = new GameObject($"Overlay_{i}");
                go.transform.SetParent(_overlayRoot, false);
                go.transform.position = worldPos + Vector3.up * (CoastalMeshBuilder.TileHeight * 0.5f);
                go.transform.localScale = new Vector3(0.74f, CoastalMeshBuilder.TileHeight * 0.74f, 0.74f);

                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = _unitCubeMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = OverlayMaterial;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.enabled = false;
                _overlayRenderers[i] = mr;
            }
        }

        public Vector3 CellToWorld(Vector3Int pos)
        {
            float ox = (GridSize.x - 1) * 0.5f;
            float oz = (GridSize.z - 1) * 0.5f;
            return new Vector3(pos.x - ox, pos.y * CoastalMeshBuilder.TileHeight, pos.z - oz);
        }

        public void StartGeneration(int seed, bool forceInstant = false)
        {
            EnsureInitialized();
            Seed = seed;

            bool needsReinit = Solver == null || Solver.GridSize != GridSize ||
                               Solver.EnableIslandRules != EnableIslandRules;
            if (needsReinit)
            {
                RebuildGridContainers();
            }

            Solver.Mode = CollapseMode;
            Solver.EnableIslandRules = EnableIslandRules;
            ClearSpawnedTiles();

            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (InstantMode || forceInstant)
            {
                Solver.SolveImmediate(Seed);
                sw.Stop();
                _lastSolveMs = (float)sw.Elapsed.TotalMilliseconds;
                SyncAllCollapsedTiles(instantScale: true);
                _walkableComponents = Solver.CountWalkableComponents();
                _statusMessage = Solver.IsSolved
                    ? $"Solved in {_lastSolveMs:F1} ms ({Solver.CurrentAttempt + 1} attempt{(Solver.CurrentAttempt == 0 ? "" : "s")})"
                    : $"Stopped: {Solver.LastFailReason}";
            }
            else
            {
                Solver.BeginSolve(Seed);
                sw.Stop();
                _lastSolveMs = 0f;
                _walkableComponents = 0;
                _stepAccumulator = 0f;
                SyncAllCollapsedTiles(instantScale: true);
                _statusMessage = $"Solving ({CollapseMode})...";
            }

            RefreshOverlayVisuals();
        }

        /// <summary>
        /// Advances N logical WFC steps immediately (used for Single-Step button and mid-solve screenshots).
        /// </summary>
        public void AdvanceSteps(int count)
        {
            if (Solver == null || Solver.IsSolved) return;

            for (int s = 0; s < count && !Solver.IsSolved; s++)
            {
                Solver.Step(_stepEvents);
                ProcessStepEvents(_stepEvents);
            }

            if (Solver.IsSolved)
            {
                _walkableComponents = Solver.CountWalkableComponents();
                _statusMessage = $"Solved in {Solver.StepsTaken} steps ({Solver.CurrentAttempt + 1} attempt{(Solver.CurrentAttempt == 0 ? "" : "s")})";
            }

            RefreshOverlayVisuals();
        }

        private void ClearSpawnedTiles()
        {
            if (_tileObjects == null) return;
            for (int i = 0; i < _tileObjects.Length; i++)
            {
                if (_tileObjects[i] != null)
                {
                    DestroyImmediate(_tileObjects[i]);
                    _tileObjects[i] = null;
                }
                _tilePopTimers[i] = 0f;
                _pulseTimers[i] = 0f;
                _contradictionTimers[i] = 0f;
            }
        }

        private void SyncAllCollapsedTiles(bool instantScale)
        {
            for (int i = 0; i < Solver.Cells.Length; i++)
            {
                var cell = Solver.Cells[i];
                if (cell.IsCollapsed)
                {
                    SpawnTileVisual(i, cell.CollapsedVariant, instantScale);
                }
                else if (_tileObjects[i] != null)
                {
                    DestroyImmediate(_tileObjects[i]);
                    _tileObjects[i] = null;
                }
            }
        }

        private void SpawnTileVisual(int cellIdx, int variantId, bool instantScale)
        {
            var variant = Catalog.Variants[variantId];
            if (variant.Mesh == null)
            {
                if (_tileObjects[cellIdx] != null)
                {
                    DestroyImmediate(_tileObjects[cellIdx]);
                    _tileObjects[cellIdx] = null;
                }
                return;
            }

            if (_tileObjects[cellIdx] != null) return;

            var cell = Solver.Cells[cellIdx];
            var go = new GameObject($"{variant.DisplayName}_{cell.Pos.x}_{cell.Pos.y}_{cell.Pos.z}");
            go.transform.SetParent(_islandRoot, false);
            go.transform.position = CellToWorld(cell.Pos);
            go.transform.rotation = variant.Rotation;
            go.transform.localScale = instantScale ? Vector3.one : Vector3.one * 0.01f;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = variant.Mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = DioramaMaterial;

            _tileObjects[cellIdx] = go;
            _tilePopTimers[cellIdx] = instantScale ? 1f : 0.001f;
        }

        private void ProcessStepEvents(List<WfcStepEvent> events)
        {
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                switch (ev.Type)
                {
                    case WfcEventType.CellCollapsed:
                    {
                        int idx = Solver.CoordToIndex(ev.CellPos);
                        SpawnTileVisual(idx, ev.VariantId, instantScale: false);
                        break;
                    }
                    case WfcEventType.Propagated:
                    {
                        int idx = Solver.CoordToIndex(ev.CellPos);
                        _pulseTimers[idx] = 0.28f;
                        break;
                    }
                    case WfcEventType.Contradiction:
                    {
                        if (Solver.InBounds(ev.CellPos))
                        {
                            _contradictionTimers[Solver.CoordToIndex(ev.CellPos)] = 0.65f;
                        }
                        _statusMessage = $"Contradiction: {ev.Message} -> Resetting";
                        break;
                    }
                    case WfcEventType.SnapshotRestored:
                    {
                        ClearSpawnedTiles();
                        SyncAllCollapsedTiles(instantScale: true);
                        _statusMessage = $"Snapshot Restored ({ev.Message})";
                        break;
                    }
                    case WfcEventType.Solved:
                    {
                        _walkableComponents = Solver.CountWalkableComponents();
                        _statusMessage = ev.Message;
                        break;
                    }
                }
            }
        }

        private void Update()
        {
            HandleHotkeys();

            if (Solver != null && !Solver.IsSolved && !InstantMode && !Paused)
            {
                _stepAccumulator += StepsPerSecond * Time.deltaTime;
                int stepsToRun = Mathf.FloorToInt(_stepAccumulator);
                if (stepsToRun > 0)
                {
                    _stepAccumulator -= stepsToRun;
                    AdvanceSteps(Mathf.Min(stepsToRun, 16));
                }
            }

            AnimatePopInsAndOverlays();
        }

        private void AnimatePopInsAndOverlays()
        {
            TickVisuals(Time.deltaTime);
        }

        public void TickVisuals(float dt)
        {
            if (_tileObjects == null) return;

            for (int i = 0; i < _tileObjects.Length; i++)
            {
                if (_tileObjects[i] != null && _tilePopTimers[i] > 0f && _tilePopTimers[i] < 1f)
                {
                    _tilePopTimers[i] = Mathf.Min(1f, _tilePopTimers[i] + dt * 6.5f);
                    // Snappy ease-out back pop-in
                    float t = _tilePopTimers[i];
                    float overshoot = 1f + 2.2f * Mathf.Pow(t - 1f, 3f) + 1.2f * Mathf.Pow(t - 1f, 2f);
                    _tileObjects[i].transform.localScale = Vector3.one * Mathf.Max(0.01f, overshoot);
                }

                if (_pulseTimers[i] > 0f) _pulseTimers[i] = Mathf.Max(0f, _pulseTimers[i] - dt);
                if (_contradictionTimers[i] > 0f) _contradictionTimers[i] = Mathf.Max(0f, _contradictionTimers[i] - dt);
            }

            RefreshOverlayVisuals();
        }

        public void RefreshOverlayVisuals()
        {
            if (Solver == null || _overlayRenderers == null) return;

            int maxPoss = Mathf.Max(2, Catalog.Count);

            for (int i = 0; i < Solver.Cells.Length; i++)
            {
                var cell = Solver.Cells[i];
                var mr = _overlayRenderers[i];
                bool show = false;
                Color col = Color.clear;
                float scale = 0.72f;

                if (_contradictionTimers[i] > 0f)
                {
                    show = true;
                    col = new Color(1.0f, 0.20f, 0.18f, 0.78f);
                    scale = 0.96f;
                }
                else if (!cell.IsCollapsed)
                {
                    if (ShowFrontierOverlay && cell.IsInFrontier)
                    {
                        show = true;
                        col = new Color(0.14f, 0.94f, 0.58f, 0.52f);
                        scale = 0.86f;
                    }
                    else if (ShowEntropyCubes && !Solver.IsSolved)
                    {
                        bool interior = cell.Pos.x > 0 && cell.Pos.x < GridSize.x - 1 &&
                                        cell.Pos.z > 0 && cell.Pos.z < GridSize.z - 1;
                        if (interior)
                        {
                            show = true;
                            float norm = Mathf.Clamp01((float)cell.PossibleCount / (maxPoss * 0.45f));
                            col = Color.Lerp(
                                new Color(1.0f, 0.64f, 0.16f, 0.28f),
                                new Color(0.24f, 0.70f, 0.98f, 0.07f),
                                norm);
                            scale = Mathf.Lerp(0.76f, 0.36f, norm);

                            if (_pulseTimers[i] > 0f)
                            {
                                col = Color.Lerp(col, new Color(1f, 0.94f, 0.55f, 0.62f), _pulseTimers[i] / 0.28f);
                                scale *= 1.12f;
                            }
                        }
                    }
                }

                mr.enabled = show;
                if (show)
                {
                    mr.transform.localScale = new Vector3(scale, CoastalMeshBuilder.TileHeight * scale, scale);
                    _mpb.SetColor("_BaseColor", col);
                    mr.SetPropertyBlock(_mpb);
                }
            }
        }

        private void HandleHotkeys()
        {
            var kb = Keyboard.current;
            if (kb == null) return;

            if (kb.spaceKey.wasPressedThisFrame) StartGeneration(Seed + 1);
            if (kb.rKey.wasPressedThisFrame) StartGeneration(Seed);
            if (kb.mKey.wasPressedThisFrame)
            {
                CollapseMode = CollapseMode == CollapseMode.NavigableFrontier
                    ? CollapseMode.NaiveEntropy
                    : CollapseMode.NavigableFrontier;
                StartGeneration(Seed);
            }
            if (kb.iKey.wasPressedThisFrame)
            {
                EnableIslandRules = !EnableIslandRules;
                StartGeneration(Seed);
            }
            if (kb.pKey.wasPressedThisFrame) Paused = !Paused;
            if (kb.nKey.wasPressedThisFrame)
            {
                Paused = true;
                InstantMode = false;
                AdvanceSteps(1);
            }
            if (kb.eKey.wasPressedThisFrame) ShowEntropyCubes = !ShowEntropyCubes;
            if (kb.fKey.wasPressedThisFrame) ShowFrontierOverlay = !ShowFrontierOverlay;
            if (kb.hKey.wasPressedThisFrame) ShowHud = !ShowHud;
            if (kb.tKey.wasPressedThisFrame && CameraRig != null)
            {
                CameraRig.AutoTurntable = !CameraRig.AutoTurntable;
            }
        }

        private void EnsureGuiStyles()
        {
            if (_panelStyle != null) return;

            _panelTex       = MakeRoundedTex(32, 32, 10, new Color(0.06f, 0.09f, 0.14f, 0.88f), new Color(1f, 1f, 1f, 0.14f));
            _cardTex        = MakeRoundedTex(24, 24,  7, new Color(0.10f, 0.14f, 0.21f, 0.85f), new Color(1f, 1f, 1f, 0.08f));
            _btnTex         = MakeRoundedTex(24, 24,  7, new Color(0.14f, 0.19f, 0.27f, 0.94f), new Color(1f, 1f, 1f, 0.10f));
            _btnHoverTex    = MakeRoundedTex(24, 24,  7, new Color(0.20f, 0.27f, 0.38f, 0.96f), new Color(1f, 1f, 1f, 0.22f));
            _btnActiveTex   = MakeRoundedTex(24, 24,  7, new Color(0.09f, 0.56f, 0.54f, 0.96f), new Color(0.45f, 0.95f, 0.88f, 0.45f));
            _btnPrimaryTex  = MakeRoundedTex(24, 24,  7, new Color(0.86f, 0.39f, 0.22f, 0.96f), new Color(1f, 0.78f, 0.62f, 0.45f));
            _badgeGoodTex   = MakeRoundedTex(20, 20,  6, new Color(0.09f, 0.44f, 0.30f, 0.92f), new Color(0.32f, 0.92f, 0.62f, 0.45f));
            _badgeWarnTex   = MakeRoundedTex(20, 20,  6, new Color(0.56f, 0.16f, 0.18f, 0.92f), new Color(1.00f, 0.45f, 0.42f, 0.45f));
            _badgeNeutralTex= MakeRoundedTex(20, 20,  6, new Color(0.16f, 0.23f, 0.34f, 0.90f), new Color(0.55f, 0.76f, 0.96f, 0.35f));
            _barBgTex       = MakeRoundedTex(16, 16,  4, new Color(0.04f, 0.06f, 0.10f, 0.90f), new Color(1f, 1f, 1f, 0.08f));
            _barFillTex     = MakeRoundedTex(16, 16,  4, new Color(0.14f, 0.76f, 0.68f, 1.00f), new Color(0.40f, 0.96f, 0.86f, 0.50f));

            var border10 = new RectOffset(10, 10, 10, 10);
            var border7  = new RectOffset(7, 7, 7, 7);

            _panelStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _panelTex },
                border = border10,
                padding = new RectOffset(16, 16, 14, 14),
            };
            _cardStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _cardTex },
                border = border7,
                padding = new RectOffset(10, 10, 8, 8),
            };
            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.97f, 0.96f, 0.92f) },
            };
            _subHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                normal = { textColor = new Color(0.62f, 0.73f, 0.84f) },
            };
            _sectionStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.52f, 0.65f, 0.78f) },
            };
            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                normal = { textColor = new Color(0.86f, 0.91f, 0.96f) },
            };
            _statValueStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(0.98f, 0.98f, 0.96f) },
            };
            _statLabelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(0.58f, 0.70f, 0.82f) },
            };
            _badgeGoodStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { background = _badgeGoodTex, textColor = new Color(0.84f, 1.0f, 0.92f) },
                border = new RectOffset(6, 6, 6, 6),
                padding = new RectOffset(8, 8, 4, 4),
            };
            _badgeWarnStyle = new GUIStyle(_badgeGoodStyle)
            {
                normal = { background = _badgeWarnTex, textColor = new Color(1.0f, 0.88f, 0.88f) },
            };
            _badgeNeutralStyle = new GUIStyle(_badgeGoodStyle)
            {
                normal = { background = _badgeNeutralTex, textColor = new Color(0.86f, 0.94f, 1.0f) },
            };
            _buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnTex, textColor = new Color(0.90f, 0.94f, 0.98f) },
                hover = { background = _btnHoverTex, textColor = Color.white },
                active = { background = _btnActiveTex, textColor = Color.white },
                border = border7,
                padding = new RectOffset(8, 8, 7, 7),
                margin = new RectOffset(3, 3, 2, 2),
            };
            _activeButtonStyle = new GUIStyle(_buttonStyle)
            {
                normal = { background = _btnActiveTex, textColor = Color.white },
                hover  = { background = _btnActiveTex, textColor = Color.white },
            };
            _primaryButtonStyle = new GUIStyle(_buttonStyle)
            {
                normal = { background = _btnPrimaryTex, textColor = Color.white },
                hover  = { background = _btnPrimaryTex, textColor = Color.white },
            };
            _footerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleCenter,
                normal = { background = _panelTex, textColor = new Color(0.76f, 0.84f, 0.92f) },
                border = border10,
                padding = new RectOffset(14, 14, 6, 6),
            };
        }

        private static Texture2D MakeRoundedTex(int w, int h, int radius, Color fill, Color border)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float dx = Mathf.Max(0f, Mathf.Max(radius - x - 0.5f, x - (w - 1 - radius) + 0.5f));
                    float dy = Mathf.Max(0f, Mathf.Max(radius - y - 0.5f, y - (h - 1 - radius) + 0.5f));
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);

                    Color px;
                    if (dist > radius + 0.5f)
                        px = Color.clear;
                    else if (dist > radius - 1.1f || x == 0 || y == 0 || x == w - 1 || y == h - 1)
                        px = border;
                    else
                        px = fill;

                    tex.SetPixel(x, y, px);
                }
            }
            tex.Apply();
            return tex;
        }

        private void OnGUI()
        {
            if (!ShowHud || Solver == null) return;
            EnsureGuiStyles();

            // ---- 1. Left Control Dock (Sleek Floating Glass Panel) ----
            float panelH = InstantMode ? 410f : 478f;
            GUILayout.BeginArea(new Rect(20, 20, 316, panelH), _panelStyle);

            GUILayout.Label("COASTAL WFC ISLANDS", _headerStyle);
            GUILayout.Label("3D Wave Function Collapse  •  Unity 6 URP", _subHeaderStyle);
            GUILayout.Space(8);

            // Live status pill + progress bar
            GUIStyle badgeStyle = !Solver.IsSolved
                ? _badgeNeutralStyle
                : (_walkableComponents <= 1 ? _badgeGoodStyle : _badgeWarnStyle);
            string badgeText = !Solver.IsSolved
                ? $"SOLVING  •  STEP {Solver.StepsTaken}"
                : (_walkableComponents <= 1
                    ? $"CONNECTED ISLAND  •  {_statusMessage.ToUpperInvariant()}"
                    : $"DISCONNECTED ({_walkableComponents} REGIONS)");
            GUILayout.Label(badgeText, badgeStyle);

            GUILayout.Space(6);
            Rect barRect = GUILayoutUtility.GetRect(100, 8, GUILayout.ExpandWidth(true));
            GUI.DrawTexture(barRect, _barBgTex);
            float progress = Solver.Cells.Length > 0 ? (float)Solver.CollapsedCount / Solver.Cells.Length : 0f;
            GUI.DrawTexture(new Rect(barRect.x, barRect.y, barRect.width * Mathf.Clamp01(progress), barRect.height), _barFillTex);

            GUILayout.Space(10);
            GUILayout.Label("GENERATION", _sectionStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Generate New (Space)", _primaryButtonStyle))
                StartGeneration(Seed + 1);
            if (GUILayout.Button("Replay (R)", _buttonStyle, GUILayout.Width(94)))
                StartGeneration(Seed);
            GUILayout.EndHorizontal();

            GUILayout.Space(8);
            GUILayout.Label("COLLAPSE STRATEGY (M)", _sectionStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Navigable Frontier",
                    CollapseMode == CollapseMode.NavigableFrontier ? _activeButtonStyle : _buttonStyle))
            {
                CollapseMode = CollapseMode.NavigableFrontier;
                StartGeneration(Seed);
            }
            if (GUILayout.Button("Naive Entropy",
                    CollapseMode == CollapseMode.NaiveEntropy ? _activeButtonStyle : _buttonStyle))
            {
                CollapseMode = CollapseMode.NaiveEntropy;
                StartGeneration(Seed);
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button($"Island Rules: {(EnableIslandRules ? "ON" : "OFF")} (I)",
                    EnableIslandRules ? _activeButtonStyle : _buttonStyle))
            {
                EnableIslandRules = !EnableIslandRules;
                StartGeneration(Seed);
            }
            if (GUILayout.Button(InstantMode ? "Instant" : "Animated",
                    InstantMode ? _activeButtonStyle : _buttonStyle, GUILayout.Width(98)))
            {
                InstantMode = !InstantMode;
                StartGeneration(Seed);
            }
            GUILayout.EndHorizontal();

            if (!InstantMode)
            {
                GUILayout.Space(8);
                GUILayout.BeginVertical(_cardStyle);
                GUILayout.Label($"PLAYBACK SPEED  •  {StepsPerSecond:F0} STEPS/SEC", _sectionStyle);
                StepsPerSecond = GUILayout.HorizontalSlider(StepsPerSecond, 2f, 100f);
                GUILayout.Space(2);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(Paused ? "Resume (P)" : "Pause (P)", _buttonStyle))
                    Paused = !Paused;
                if (GUILayout.Button("Step +1 (N)", _buttonStyle))
                {
                    Paused = true;
                    AdvanceSteps(1);
                }
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }

            GUILayout.Space(8);
            GUILayout.Label("ISLAND GRID SIZE", _sectionStyle);
            GUILayout.BeginHorizontal();
            DrawSizeButton("8×4×8", new Vector3Int(8, 4, 8));
            DrawSizeButton("10×5×10", new Vector3Int(10, 5, 10));
            DrawSizeButton("12×6×12", new Vector3Int(12, 6, 12));
            GUILayout.EndHorizontal();

            GUILayout.Space(8);
            GUILayout.Label("VISUALIZER OVERLAYS", _sectionStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Entropy (E)", ShowEntropyCubes ? _activeButtonStyle : _buttonStyle))
                ShowEntropyCubes = !ShowEntropyCubes;
            if (GUILayout.Button("Frontier (F)", ShowFrontierOverlay ? _activeButtonStyle : _buttonStyle))
                ShowFrontierOverlay = !ShowFrontierOverlay;
            if (GUILayout.Button("Orbit (T)", (CameraRig != null && CameraRig.AutoTurntable) ? _activeButtonStyle : _buttonStyle, GUILayout.Width(74)))
            {
                if (CameraRig != null) CameraRig.AutoTurntable = !CameraRig.AutoTurntable;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndArea();

            // ---- 2. Top-Right Live Telemetry Strip ----
            float statsW = 476f;
            GUILayout.BeginArea(new Rect(Screen.width - statsW - 20, 20, statsW, 68), _panelStyle);
            GUILayout.BeginHorizontal();
            DrawStatCell("SEED", $"#{Seed}");
            DrawStatCell("RETRIES", Solver.ContradictionCount.ToString());
            DrawStatCell("WALKABLE", Solver.WalkableCount.ToString());
            DrawStatCell("COTTAGES", Solver.GetPlacedCount(ModuleKind.Cottage).ToString());
            DrawStatCell("STAIRS", Solver.GetPlacedCount(ModuleKind.StoneStairs).ToString());
            DrawStatCell("REGIONS", Solver.IsSolved ? _walkableComponents.ToString() : "...");
            GUILayout.EndHorizontal();
            GUILayout.EndArea();

            // ---- 3. Bottom-Center Compact Hotkey Hint Pill ----
            float hintW = 540f;
            GUI.Label(
                new Rect((Screen.width - hintW) * 0.5f, Screen.height - 44, hintW, 28),
                "Space: New Seed   •   M: Frontier / Naive   •   I: Rules   •   RMB: Orbit   •   Scroll: Zoom   •   H: Hide UI",
                _footerStyle);
        }

        private void DrawStatCell(string label, string value)
        {
            GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
            GUILayout.Label(value, _statValueStyle);
            GUILayout.Label(label, _statLabelStyle);
            GUILayout.EndVertical();
        }

        private void DrawSizeButton(string label, Vector3Int size)
        {
            bool active = GridSize == size;
            if (GUILayout.Button(label, active ? _activeButtonStyle : _buttonStyle))
            {
                GridSize = size;
                if (CameraRig != null)
                {
                    CameraRig.SetFraming(new Vector3(0f, size.y * 0.28f, 0f), CameraRig.Yaw, 34f, size.x * 1.45f);
                }
                StartGeneration(Seed);
            }
        }
    }
}
