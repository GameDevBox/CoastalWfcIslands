using System;
using System.Diagnostics;
using System.IO;
using CoastalWfc.Tiles;
using CoastalWfc.Visualizer;
using CoastalWfc.Wfc;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace CoastalWfc.Editor
{
    public static class CoastalSceneBuilder
    {
        private const string ScenePath = "Assets/Scenes/CoastalIslandDemo.unity";
        private const string MatDir = "Assets/Materials";

        [MenuItem("Coastal WFC/1. Build Demo Scene")]
        public static void BuildDemoScene()
        {
            Directory.CreateDirectory(MatDir);
            AssetDatabase.Refresh();

            var dioramaMat = CreateOrLoadMaterial($"{MatDir}/CoastalDiorama.mat", "CoastalWfc/DioramaLit");
            var oceanMat = CreateOrLoadMaterial($"{MatDir}/CoastalOcean.mat", "CoastalWfc/StylizedOcean");
            var overlayMat = CreateOrLoadMaterial($"{MatDir}/WfcOverlay.mat", "CoastalWfc/OverlayUnlit");

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Warm coastal sky & distance fog
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.68f, 0.85f, 0.98f);
            RenderSettings.ambientEquatorColor = new Color(0.84f, 0.87f, 0.84f);
            RenderSettings.ambientGroundColor = new Color(0.62f, 0.56f, 0.48f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(0.75f, 0.89f, 0.97f);
            RenderSettings.fogStartDistance = 26f;
            RenderSettings.fogEndDistance = 75f;

            // Main sunlit directional light
            var lightGo = new GameObject("SunLight");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color(1.0f, 0.96f, 0.88f);
            light.intensity = 1.35f;
            light.shadows = LightShadows.Soft;
            light.shadowStrength = 0.72f;
            lightGo.transform.rotation = Quaternion.Euler(46f, -38f, 0f);

            // Stylized Ocean Plane sitting right at sea level
            var oceanGo = GameObject.CreatePrimitive(PrimitiveType.Plane);
            oceanGo.name = "CoastalOcean";
            oceanGo.transform.position = new Vector3(0f, 0.09f, 0f);
            oceanGo.transform.localScale = new Vector3(14f, 1f, 14f);
            var oceanMr = oceanGo.GetComponent<MeshRenderer>();
            oceanMr.sharedMaterial = oceanMat;
            oceanMr.shadowCastingMode = ShadowCastingMode.Off;
            UnityEngine.Object.DestroyImmediate(oceanGo.GetComponent<Collider>());

            // Camera + Orbit Rig
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.73f, 0.88f, 0.97f);
            cam.fieldOfView = 34f;
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 150f;
            camGo.AddComponent<AudioListener>();

            var rig = camGo.AddComponent<DioramaCameraRig>();
            rig.SetFraming(new Vector3(0f, 1.25f, 0f), 38f, 34f, 14.8f);

            // WFC Island Generator & Visualizer
            var genGo = new GameObject("CoastalWfcGenerator");
            var vis = genGo.AddComponent<IslandVisualizer>();
            vis.DioramaMaterial = dioramaMat;
            vis.OverlayMaterial = overlayMat;
            vis.CameraRig = rig;
            vis.GridSize = new Vector3Int(10, 5, 10);
            vis.Seed = 109;
            vis.CollapseMode = CollapseMode.NavigableFrontier;
            vis.EnableIslandRules = true;
            vis.InstantMode = false;
            vis.StepsPerSecond = 26f;

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.SaveAssets();
            Debug.Log($"[CoastalWfc] Built demo scene at {ScenePath}");
        }

        [MenuItem("Coastal WFC/2. Run 50-Seed Solver Benchmark")]
        public static void RunSolverBenchmark()
        {
            var catalog = ModuleCatalog.CreateDefault();
            Debug.Log($"[CoastalWfc] Catalog built: {catalog.Count} oriented variants.");

            RunModeBenchmark(catalog, CollapseMode.NavigableFrontier, enableRules: true, gridSize: new Vector3Int(10, 5, 10), trials: 50);
            RunModeBenchmark(catalog, CollapseMode.NaiveEntropy, enableRules: false, gridSize: new Vector3Int(10, 5, 10), trials: 50);
        }

        private static void RunModeBenchmark(ModuleCatalog catalog, CollapseMode mode, bool enableRules, Vector3Int gridSize, int trials)
        {
            var solver = new IslandWfcSolver(catalog, gridSize)
            {
                Mode = mode,
                EnableIslandRules = enableRules,
            };
            bool initOk = solver.InitializeAndSnapshot();
            if (!initOk)
            {
                Debug.LogError($"[CoastalWfc] InitializeAndSnapshot failed for {mode}!");
                return;
            }

            int solved = 0;
            int totalRetries = 0;
            int totalWalkable = 0;
            int totalCottages = 0;
            int totalBeaches = 0;
            int totalStairs = 0;
            int totalComponents = 0;
            int singleComponentCount = 0;
            string sampleFail = null;
            var sw = Stopwatch.StartNew();

            for (int i = 0; i < trials; i++)
            {
                int seed = 100 + i;
                if (solver.SolveImmediate(seed))
                {
                    solved++;
                    totalRetries += solver.ContradictionCount;
                    totalWalkable += solver.WalkableCount;
                    totalCottages += solver.GetPlacedCount(ModuleKind.Cottage);
                    totalBeaches += solver.BeachCount;
                    totalStairs += solver.GetPlacedCount(ModuleKind.StoneStairs);
                    int comp = solver.CountWalkableComponents();
                    totalComponents += comp;
                    if (comp == 1) singleComponentCount++;
                }
                else if (sampleFail == null)
                {
                    sampleFail = $"seed={seed}: {solver.LastFailReason} (attempts={solver.CurrentAttempt}, steps={solver.StepsTaken})";
                }
            }

            sw.Stop();
            float avgMs = (float)sw.Elapsed.TotalMilliseconds / trials;
            float div = Mathf.Max(1, solved);
            Debug.Log(
                $"[CoastalWfc BENCHMARK] Mode={mode} Rules={enableRules} Grid={gridSize}: " +
                $"Solved={solved}/{trials} | AvgTime={avgMs:F2}ms | AvgRetries={totalRetries / div:F2} | " +
                $"AvgWalkable={totalWalkable / div:F1} | AvgCottages={totalCottages / div:F2} | " +
                $"AvgBeaches={totalBeaches / div:F2} | AvgStairs={totalStairs / div:F2} | " +
                $"SingleConnectedRegion={singleComponentCount}/{solved} (AvgRegions={totalComponents / div:F2})" +
                (sampleFail != null ? $" | SampleFail=({sampleFail})" : ""));
        }

        /// <summary>
        /// Headless CLI entrypoint: builds the scene, runs the 50-seed benchmark, and renders
        /// verification screenshots of Frontier, Naive, and Mid-Solve states!
        /// </summary>
        public static void BuildVerifyAndCapture()
        {
            BuildDemoScene();
            RunSolverBenchmark();

            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "footage", "verify"));
            Directory.CreateDirectory(outDir);

            var vis = UnityEngine.Object.FindFirstObjectByType<IslandVisualizer>();
            var cam = Camera.main;
            vis.ShowHud = false;

            // 1. Hero Frontier Island (Seed 104)
            vis.CollapseMode = CollapseMode.NavigableFrontier;
            vis.EnableIslandRules = true;
            vis.ShowEntropyCubes = false;
            vis.ShowFrontierOverlay = false;
            vis.StartGeneration(104, forceInstant: true);
            RenderCameraToPng(cam, Path.Combine(outDir, "preview_frontier_104.png"), 1280, 720);

            // 2. Hero Frontier Island (Seed 109)
            vis.StartGeneration(109, forceInstant: true);
            RenderCameraToPng(cam, Path.Combine(outDir, "preview_frontier_109.png"), 1280, 720);

            // 3. Naive Entropy WFC Comparison (Seed 104, Rules OFF)
            vis.CollapseMode = CollapseMode.NaiveEntropy;
            vis.EnableIslandRules = false;
            vis.StartGeneration(104, forceInstant: true);
            RenderCameraToPng(cam, Path.Combine(outDir, "preview_naive_104.png"), 1280, 720);

            // 4. Mid-Solve Animated Visualizer (Entropy Cubes + Navigable Frontier!)
            vis.CollapseMode = CollapseMode.NavigableFrontier;
            vis.EnableIslandRules = true;
            vis.InstantMode = false;
            vis.ShowEntropyCubes = true;
            vis.ShowFrontierOverlay = true;
            vis.StartGeneration(104, forceInstant: false);
            vis.AdvanceSteps(16);
            // Force tiles spawned so far to full scale for crisp screenshot
            for (int i = 0; i < vis.transform.childCount; i++)
            {
                var child = vis.transform.GetChild(i);
                if (child.name == "GeneratedIsland")
                {
                    for (int j = 0; j < child.childCount; j++)
                        child.GetChild(j).localScale = Vector3.one;
                }
            }
            RenderCameraToPng(cam, Path.Combine(outDir, "preview_midsolve_overlay.png"), 1280, 720);

            // Restore clean saved scene state (no leftover runtime objects)
            BuildDemoScene();
            Debug.Log($"[CoastalWfc] Saved verification screenshots to {outDir}");
        }

        private static void RenderCameraToPng(Camera cam, string filePath, int width, int height)
        {
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            rt.antiAliasing = 4;
            cam.targetTexture = rt;
            cam.Render();

            RenderTexture.active = rt;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();

            cam.targetTexture = null;
            RenderTexture.active = null;
            UnityEngine.Object.DestroyImmediate(rt);

            File.WriteAllBytes(filePath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static Material CreateOrLoadMaterial(string path, string shaderName)
        {
            var shader = Shader.Find(shaderName);
            if (shader == null)
            {
                Debug.LogWarning($"[CoastalWfc] Shader '{shaderName}' not found, falling back to URP/Lit.");
                shader = Shader.Find("Universal Render Pipeline/Lit");
            }

            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
                EditorUtility.SetDirty(mat);
            }
            return mat;
        }
    }
}
