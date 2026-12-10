using System.IO;
using CoastalWfc.Visualizer;
using CoastalWfc.Wfc;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CoastalWfc.Editor
{
    /// <summary>
    /// Deterministic 1920x1080 @ 30fps footage capturer for Motion Canvas compositing.
    /// Captures crisp, anti-aliased frames directly from the Unity URP camera (zero window chrome).
    /// </summary>
    public static class WfcClipCapturer
    {
        private const int Width = 1920;
        private const int Height = 1080;
        private const int Fps = 30;
        private const float Dt = 1f / Fps;

        [MenuItem("Coastal WFC/3. Capture All Video Footage Frames")]
        public static void CaptureAllClips()
        {
            CoastalSceneBuilder.BuildDemoScene();
            EditorSceneManager.OpenScene("Assets/Scenes/CoastalIslandDemo.unity", OpenSceneMode.Single);

            string footageRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "footage", "clips"));
            Directory.CreateDirectory(footageRoot);

            var vis = Object.FindFirstObjectByType<IslandVisualizer>();
            var cam = Camera.main;
            var rig = cam.GetComponent<DioramaCameraRig>();
            vis.ShowHud = false;

            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);

            try
            {
                // 1. HOOK: Live island creation! Rapid pop-in build of Seed 109 (lighthouse), hold/orbit, then 3 quick island builds
                CaptureHookCreating(vis, cam, rig, rt, tex, Path.Combine(footageRoot, "hook_creating"));

                // 2. SLOW-MO VISUALIZER: Entropy cubes + frontier + real contradiction flash & reset!
                int contraSeed = FindSeedWithContradiction(vis, 100, 160);
                CaptureSlowMoWithOverlays(vis, cam, rig, rt, tex, Path.Combine(footageRoot, "slowmo_visualizer"), contraSeed);

                // 3. NAIVE ENTROPY FAILURE: Seed 104 disconnected pillars + stranded cottage
                CaptureTurntableShot(vis, cam, rig, rt, tex, Path.Combine(footageRoot, "naive_failure"),
                    seed: 104, mode: CollapseMode.NaiveEntropy, rules: false, frames: 240, startYaw: 34f, yawSpeed: 18f);

                // 4. FRONTIER GROWTH: Seed 109 growing outward along green walkable frontier + climbing stairs!
                CaptureFrontierGrowth(vis, cam, rig, rt, tex, Path.Combine(footageRoot, "frontier_growth"), seed: 109);

                // 5. RULES OFF vs ON comparison
                CaptureTurntableShot(vis, cam, rig, rt, tex, Path.Combine(footageRoot, "rules_off"),
                    seed: 109, mode: CollapseMode.NavigableFrontier, rules: false, frames: 150, startYaw: 38f, yawSpeed: 14f);
                CaptureTurntableShot(vis, cam, rig, rt, tex, Path.Combine(footageRoot, "rules_on"),
                    seed: 109, mode: CollapseMode.NavigableFrontier, rules: true, frames: 150, startYaw: 38f, yawSpeed: 14f);

                // 6. FINAL SHOWCASE: 5 unique coastal islands cycling cleanly
                CaptureFinalShowcase(vis, cam, rig, rt, tex, Path.Combine(footageRoot, "final_showcase"));
            }
            finally
            {
                cam.targetTexture = null;
                RenderTexture.active = null;
                Object.DestroyImmediate(rt);
                Object.DestroyImmediate(tex);
                // Re-save clean demo scene
                CoastalSceneBuilder.BuildDemoScene();
            }

            Debug.Log($"[CoastalWfc] All footage clips rendered to {footageRoot}");
        }

        private static int FindSeedWithContradiction(IslandVisualizer vis, int startSeed, int endSeed)
        {
            vis.CollapseMode = CollapseMode.NavigableFrontier;
            vis.EnableIslandRules = true;
            vis.EnsureInitialized();
            for (int s = startSeed; s <= endSeed; s++)
            {
                vis.Solver.Mode = CollapseMode.NavigableFrontier;
                vis.Solver.EnableIslandRules = true;
                if (vis.Solver.SolveImmediate(s) && vis.Solver.ContradictionCount >= 1 && vis.Solver.ContradictionCount <= 4)
                {
                    Debug.Log($"[CoastalWfc] Selected contradiction demo seed={s} (retries={vis.Solver.ContradictionCount})");
                    return s;
                }
            }
            return 105;
        }

        private static void CaptureHookCreating(IslandVisualizer vis, Camera cam, DioramaCameraRig rig, RenderTexture rt, Texture2D tex, string dir)
        {
            PrepDir(dir);
            int frame = 0;

            // Part A (0..5.5s = 165 frames): Seed 109 builds live tile-by-tile with crisp emerald frontier & subtle entropy!
            vis.CollapseMode = CollapseMode.NavigableFrontier;
            vis.EnableIslandRules = true;
            vis.InstantMode = false;
            vis.ShowEntropyCubes = false;
            vis.ShowFrontierOverlay = true;
            vis.StartGeneration(109, forceInstant: false);

            float yaw = 24f;
            float stepAccum = 0f;
            for (int i = 0; i < 165; i++)
            {
                if (!vis.Solver.IsSolved)
                {
                    stepAccum += 1.35f; // ~40 steps/sec -> completes around ~3.5s
                    int n = Mathf.FloorToInt(stepAccum);
                    stepAccum -= n;
                    if (n > 0) vis.AdvanceSteps(n);
                }
                else
                {
                    vis.ShowFrontierOverlay = false;
                }
                yaw += 14f * Dt;
                rig.SetFraming(new Vector3(0f, 1.25f, 0f), yaw, 33f, 14.2f);
                vis.TickVisuals(Dt);
                SaveFrame(cam, rt, tex, dir, frame++);
            }

            // Part B (5.5..14.0s = 255 frames): Rapid-fire 3 more islands building live (85 frames each = 2.83s each!)
            int[] extraSeeds = { 102, 114, 119 };
            foreach (int seed in extraSeeds)
            {
                vis.ShowFrontierOverlay = true;
                vis.ShowEntropyCubes = false;
                vis.StartGeneration(seed, forceInstant: false);
                stepAccum = 0f;

                for (int i = 0; i < 85; i++)
                {
                    if (!vis.Solver.IsSolved)
                    {
                        stepAccum += 2.6f; // snappy ~78 steps/sec build!
                        int n = Mathf.FloorToInt(stepAccum);
                        stepAccum -= n;
                        if (n > 0) vis.AdvanceSteps(n);
                    }
                    else
                    {
                        vis.ShowFrontierOverlay = false;
                    }
                    yaw += 16f * Dt;
                    rig.SetFraming(new Vector3(0f, 1.25f, 0f), yaw, 34f, 14.4f);
                    vis.TickVisuals(Dt);
                    SaveFrame(cam, rt, tex, dir, frame++);
                }
            }
        }

        private static void CaptureSlowMoWithOverlays(IslandVisualizer vis, Camera cam, DioramaCameraRig rig, RenderTexture rt, Texture2D tex, string dir, int seed)
        {
            PrepDir(dir);
            vis.CollapseMode = CollapseMode.NavigableFrontier;
            vis.EnableIslandRules = true;
            vis.InstantMode = false;
            vis.ShowEntropyCubes = true;
            vis.ShowFrontierOverlay = true;
            vis.StartGeneration(seed, forceInstant: false);

            float yaw = 32f;
            float stepAccum = 0f;
            for (int frame = 0; frame < 360; frame++)
            {
                if (!vis.Solver.IsSolved)
                {
                    // Start gentle (0.9 steps/frame) then accelerate slightly after 6s so it finishes inside 12s
                    float rate = frame < 180 ? 0.95f : 2.2f;
                    stepAccum += rate;
                    int n = Mathf.FloorToInt(stepAccum);
                    stepAccum -= n;
                    if (n > 0) vis.AdvanceSteps(n);
                }
                else
                {
                    vis.ShowEntropyCubes = false;
                    vis.ShowFrontierOverlay = false;
                }

                yaw += 12f * Dt;
                rig.SetFraming(new Vector3(0f, 1.25f, 0f), yaw, 35f, 14.6f);
                vis.TickVisuals(Dt);
                SaveFrame(cam, rt, tex, dir, frame);
            }
        }

        private static void CaptureFrontierGrowth(IslandVisualizer vis, Camera cam, DioramaCameraRig rig, RenderTexture rt, Texture2D tex, string dir, int seed)
        {
            PrepDir(dir);
            vis.CollapseMode = CollapseMode.NavigableFrontier;
            vis.EnableIslandRules = true;
            vis.InstantMode = false;
            vis.ShowEntropyCubes = false;
            vis.ShowFrontierOverlay = true;
            vis.StartGeneration(seed, forceInstant: false);

            float yaw = 28f;
            float stepAccum = 0f;
            for (int frame = 0; frame < 300; frame++)
            {
                if (!vis.Solver.IsSolved)
                {
                    stepAccum += 0.85f;
                    int n = Mathf.FloorToInt(stepAccum);
                    stepAccum -= n;
                    if (n > 0) vis.AdvanceSteps(n);
                }
                else
                {
                    vis.ShowFrontierOverlay = false;
                }

                yaw += 15f * Dt;
                rig.SetFraming(new Vector3(0f, 1.25f, 0f), yaw, 34f, 14.2f);
                vis.TickVisuals(Dt);
                SaveFrame(cam, rt, tex, dir, frame);
            }
        }

        private static void CaptureTurntableShot(IslandVisualizer vis, Camera cam, DioramaCameraRig rig, RenderTexture rt, Texture2D tex, string dir,
            int seed, CollapseMode mode, bool rules, int frames, float startYaw, float yawSpeed)
        {
            PrepDir(dir);
            vis.CollapseMode = mode;
            vis.EnableIslandRules = rules;
            vis.ShowEntropyCubes = false;
            vis.ShowFrontierOverlay = false;
            vis.StartGeneration(seed, forceInstant: true);

            float yaw = startYaw;
            for (int frame = 0; frame < frames; frame++)
            {
                yaw += yawSpeed * Dt;
                rig.SetFraming(new Vector3(0f, 1.25f, 0f), yaw, 34f, 14.5f);
                vis.TickVisuals(Dt);
                SaveFrame(cam, rt, tex, dir, frame);
            }
        }

        private static void CaptureFinalShowcase(IslandVisualizer vis, Camera cam, DioramaCameraRig rig, RenderTexture rt, Texture2D tex, string dir)
        {
            PrepDir(dir);
            int[] seeds = { 109, 102, 114, 119, 127 };
            int frame = 0;
            float yaw = 30f;

            vis.CollapseMode = CollapseMode.NavigableFrontier;
            vis.EnableIslandRules = true;
            vis.ShowEntropyCubes = false;
            vis.ShowFrontierOverlay = false;

            foreach (int seed in seeds)
            {
                vis.StartGeneration(seed, forceInstant: false);
                float stepAccum = 0f;
                for (int i = 0; i < 72; i++)
                {
                    if (!vis.Solver.IsSolved)
                    {
                        stepAccum += 4.2f; // super snappy pop-in wave!
                        int n = Mathf.FloorToInt(stepAccum);
                        stepAccum -= n;
                        if (n > 0) vis.AdvanceSteps(n);
                    }
                    yaw += 16f * Dt;
                    rig.SetFraming(new Vector3(0f, 1.25f, 0f), yaw, 34f, 14.3f);
                    vis.TickVisuals(Dt);
                    SaveFrame(cam, rt, tex, dir, frame++);
                }
            }
        }

        private static void PrepDir(string dir)
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
        }

        private static void SaveFrame(Camera cam, RenderTexture rt, Texture2D tex, string dir, int frameIdx)
        {
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            tex.Apply();
            File.WriteAllBytes(Path.Combine(dir, $"f_{frameIdx:D4}.png"), tex.EncodeToPNG());
        }
    }
}
