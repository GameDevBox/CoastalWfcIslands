using System;
using System.Collections.Generic;
using UnityEngine;

namespace CoastalWfc.Wfc
{
    public enum CollapseMode
    {
        /// <summary>Standard textbook WFC: always pick the lowest-entropy uncollapsed cell.</summary>
        NaiveEntropy = 0,
        /// <summary>Bad North's signature trick: seed a cottage and expand along walkable open frontier cells.</summary>
        NavigableFrontier = 1,
    }

    public enum WfcEventType
    {
        CellCollapsed,
        Propagated,
        FrontierExpanded,
        Contradiction,
        SnapshotRestored,
        Solved,
    }

    public readonly struct WfcStepEvent
    {
        public readonly WfcEventType Type;
        public readonly Vector3Int CellPos;
        public readonly int VariantId;
        public readonly string Message;

        public WfcStepEvent(WfcEventType type, Vector3Int pos, int variantId = -1, string message = null)
        {
            Type = type;
            CellPos = pos;
            VariantId = variantId;
            Message = message;
        }
    }

    /// <summary>
    /// Clean, modular 3D Wave Function Collapse solver inspired by Bad North's MultiWave:
    /// - O(1) AC-4 incremental propagation using per-direction support counters.
    /// - Fast boundary setup + snapshot/restore on contradictions.
    /// - Toggleable Navigable Frontier expansion (Bad North's openSlots trick) vs. Naive Entropy WFC.
    /// - Pluggable IIslandRule constraints.
    /// </summary>
    public sealed class IslandWfcSolver
    {
        public sealed class Cell
        {
            public readonly Vector3Int Pos;
            public readonly int Index;
            public readonly bool[] Possible;
            public readonly int[,] SupportCount; // [dir 0..5, variantId]

            public int PossibleCount;
            public int CollapsedVariant = -1;
            public bool IsCollapsed => CollapsedVariant >= 0;

            // Navigability state (mirrors Bad North's Slot.Navigability)
            public bool IsInFrontier;
            public bool IsReachable;

            // Saved post-boundary snapshot for fast contradiction resets
            private readonly bool[] _savedPossible;
            private readonly int[,] _savedSupportCount;
            private int _savedPossibleCount;
            private int _savedCollapsedVariant;

            public Cell(Vector3Int pos, int index, int variantCount)
            {
                Pos = pos;
                Index = index;
                Possible = new bool[variantCount];
                SupportCount = new int[WfcDirection.Count, variantCount];
                _savedPossible = new bool[variantCount];
                _savedSupportCount = new int[WfcDirection.Count, variantCount];
            }

            public void SaveSnapshot()
            {
                Array.Copy(Possible, _savedPossible, Possible.Length);
                Array.Copy(SupportCount, _savedSupportCount, SupportCount.Length);
                _savedPossibleCount = PossibleCount;
                _savedCollapsedVariant = CollapsedVariant;
            }

            public void RestoreSnapshot()
            {
                Array.Copy(_savedPossible, Possible, Possible.Length);
                Array.Copy(_savedSupportCount, SupportCount, SupportCount.Length);
                PossibleCount = _savedPossibleCount;
                CollapsedVariant = _savedCollapsedVariant;
                IsInFrontier = false;
                IsReachable = false;
            }
        }

        public readonly ModuleCatalog Catalog;
        public readonly Vector3Int GridSize;
        public readonly Cell[] Cells;
        public readonly List<IIslandRule> Rules = new List<IIslandRule>();

        public CollapseMode Mode = CollapseMode.NavigableFrontier;
        public bool EnableIslandRules = true;
        public int BaseSeed = 109;
        public int MaxRetries = 120;

        // Live solver stats
        public int CurrentAttempt { get; private set; }
        public int ContradictionCount { get; private set; }
        public int StepsTaken { get; private set; }
        public int CollapsedCount { get; private set; }
        public int WalkableCount { get; private set; }
        public int BeachCount { get; private set; }
        public bool IsSolved { get; private set; }
        public string LastFailReason { get; private set; }

        private readonly int[] _placedByKind = new int[Enum.GetValues(typeof(ModuleKind)).Length];
        private readonly Queue<(int cellIdx, int bannedVariant)> _propQueue = new Queue<(int, int)>();
        private readonly List<int> _frontierCells = new List<int>();
        private readonly HashSet<int> _frontierSet = new HashSet<int>();
        private System.Random _rng;
        private int _savedCollapsedCount;
        private bool _hasSnapshot;
        private bool _navigatingPhase;
        private float _shapePhaseA;
        private float _shapePhaseB;
        private float _shapeRadius;
        private float _shapeSquashX;
        private float _shapeSquashZ;

        public IReadOnlyList<int> FrontierCells => _frontierCells;

        public IslandWfcSolver(ModuleCatalog catalog, Vector3Int gridSize)
        {
            Catalog = catalog;
            GridSize = gridSize;
            int total = gridSize.x * gridSize.y * gridSize.z;
            Cells = new Cell[total];

            int idx = 0;
            for (int y = 0; y < gridSize.y; y++)
            for (int z = 0; z < gridSize.z; z++)
            for (int x = 0; x < gridSize.x; x++)
            {
                Cells[idx] = new Cell(new Vector3Int(x, y, z), idx, catalog.Count);
                idx++;
            }

            ConfigureDefaultRules();
        }

        public void ConfigureDefaultRules()
        {
            Rules.Clear();
            int area = GridSize.x * GridSize.z;
            int maxCottages = Mathf.Clamp(area / 18, 3, 7);
            int minWalkable = Mathf.Clamp(area / 5, 10, 26);

            Rules.Add(new HeightBandRule());
            Rules.Add(new MaxCountRule(ModuleKind.Watchtower, 1));
            Rules.Add(new MaxCountRule(ModuleKind.Cottage, maxCottages));
            Rules.Add(new SpacingRule(ModuleKind.Cottage, 1));
            Rules.Add(new SpacingRule(ModuleKind.StoneStairs, 1));
            Rules.Add(new IslandQualityRule(minWalkable: minWalkable, minBeaches: 2, minCottages: 2));
        }

        public bool InBounds(Vector3Int p) =>
            p.x >= 0 && p.x < GridSize.x &&
            p.y >= 0 && p.y < GridSize.y &&
            p.z >= 0 && p.z < GridSize.z;

        public int CoordToIndex(Vector3Int p) =>
            p.x + p.z * GridSize.x + p.y * GridSize.x * GridSize.z;

        public Cell GetCell(Vector3Int p) => Cells[CoordToIndex(p)];

        public int GetPlacedCount(ModuleKind kind) => _placedByKind[(int)kind];

        /// <summary>
        /// Sets up full superposition, computes AC-4 support counts, enforces ocean/air perimeter
        /// boundaries and static height bounds, propagates once, and snapshots the clean starting state.
        /// </summary>
        public bool InitializeAndSnapshot()
        {
            int n = Catalog.Count;
            _propQueue.Clear();
            CollapsedCount = 0;
            WalkableCount = 0;
            BeachCount = 0;
            Array.Clear(_placedByKind, 0, _placedByKind.Length);

            // 1. Start every cell in full superposition (all variants possible)
            for (int i = 0; i < Cells.Length; i++)
            {
                Cell cell = Cells[i];
                cell.PossibleCount = n;
                cell.CollapsedVariant = -1;
                cell.IsInFrontier = false;
                cell.IsReachable = false;
                for (int v = 0; v < n; v++)
                {
                    cell.Possible[v] = true;
                }
            }

            // 2. Initialize AC-4 support counters: how many compatible variants exist in each neighbor
            for (int i = 0; i < Cells.Length; i++)
            {
                Cell cell = Cells[i];
                for (int dir = 0; dir < WfcDirection.Count; dir++)
                {
                    Vector3Int nPos = cell.Pos + WfcDirection.Offsets[dir];
                    bool hasNeighbor = InBounds(nPos);
                    for (int v = 0; v < n; v++)
                    {
                        cell.SupportCount[dir, v] = hasNeighbor ? Catalog.Compatible[v][dir].Length : 1;
                    }
                }
            }

            // 3. Apply boundary constraints + static rule restrictions (ocean ring, sky ring, height bands)
            for (int i = 0; i < Cells.Length; i++)
            {
                Cell cell = Cells[i];
                bool isPerimeterXZ = cell.Pos.x == 0 || cell.Pos.x == GridSize.x - 1 ||
                                     cell.Pos.z == 0 || cell.Pos.z == GridSize.z - 1;

                for (int v = 0; v < n; v++)
                {
                    if (!cell.Possible[v]) continue;
                    var variant = Catalog.Variants[v];

                    bool allowed = true;

                    // Outer ocean/air frame guarantees islands stay self-contained
                    if (isPerimeterXZ)
                    {
                        if (cell.Pos.y == 0 && variant.Id != Catalog.OceanVariantId) allowed = false;
                        if (cell.Pos.y > 0 && variant.Id != Catalog.AirVariantId) allowed = false;
                    }

                    // Structural height safety (always required even when extra island rules are toggled off)
                    if (variant.Prototype.SeaLayerOnly && cell.Pos.y != 0) allowed = false;
                    if (variant.Prototype.AboveSeaOnly && cell.Pos.y == 0) allowed = false;
                    if (cell.Pos.y == GridSize.y - 1 && variant.TopMask != WfcDirection.MaskEmpty) allowed = false;

                    // Optional island rules
                    if (allowed && EnableIslandRules)
                    {
                        for (int r = 0; r < Rules.Count; r++)
                        {
                            if (!Rules[r].AllowAtPosition(cell.Pos, variant, GridSize))
                            {
                                allowed = false;
                                break;
                            }
                        }
                    }

                    if (!allowed)
                    {
                        if (!BanVariant(cell, v)) return false;
                    }
                }
            }

            // 4. Propagate initial boundary bans across the whole grid and lock forced single-option cells
            if (!Propagate(out _)) return false;

            bool lockedAny = true;
            while (lockedAny)
            {
                lockedAny = false;
                for (int i = 0; i < Cells.Length; i++)
                {
                    Cell cell = Cells[i];
                    if (!cell.IsCollapsed && cell.PossibleCount == 1)
                    {
                        int sole = FindSoleVariant(cell);
                        if (sole < 0 || !FinalizeCollapsedCell(cell, sole, null)) return false;
                        lockedAny = true;
                    }
                }
                if (lockedAny && !Propagate(out _)) return false;
            }

            // 5. Save snapshot so future contradiction resets take microseconds
            for (int i = 0; i < Cells.Length; i++)
            {
                Cells[i].SaveSnapshot();
            }
            _savedCollapsedCount = CollapsedCount;
            _hasSnapshot = true;
            return true;
        }

        public void BeginSolve(int seed)
        {
            BaseSeed = seed;
            CurrentAttempt = 0;
            ContradictionCount = 0;
            StepsTaken = 0;
            IsSolved = false;
            LastFailReason = null;

            if (!_hasSnapshot)
            {
                InitializeAndSnapshot();
            }
            ResetForAttempt(0);
        }

        private void ResetForAttempt(int attempt)
        {
            CurrentAttempt = attempt;
            _rng = new System.Random(unchecked(BaseSeed * 73856093 ^ (attempt * 19349663 + 17)));
            _propQueue.Clear();
            _frontierCells.Clear();
            _frontierSet.Clear();
            Array.Clear(_placedByKind, 0, _placedByKind.Length);
            WalkableCount = 0;
            BeachCount = 0;

            for (int i = 0; i < Cells.Length; i++)
            {
                Cells[i].RestoreSnapshot();
                if (Cells[i].IsCollapsed)
                {
                    RecordPlacedMetrics(Cells[i].CollapsedVariant);
                }
            }

            CollapsedCount = _savedCollapsedCount;
            _navigatingPhase = (Mode == CollapseMode.NavigableFrontier);
            _seededStart = false;

            // Give each seed a unique organic coastal silhouette (elliptical squash + 2 headland lobes)
            _shapePhaseA = (float)(_rng.NextDouble() * Math.PI * 2.0);
            _shapePhaseB = (float)(_rng.NextDouble() * Math.PI * 2.0);
            _shapeRadius = 0.62f + (float)_rng.NextDouble() * 0.14f;
            _shapeSquashX = 0.85f + (float)_rng.NextDouble() * 0.30f;
            _shapeSquashZ = 0.85f + (float)_rng.NextDouble() * 0.30f;
        }

        private bool _seededStart;

        /// <summary>
        /// Organic silhouette distance: < 1.0 is inside the island core, > 1.0 prefers coastal cliff caps.
        /// </summary>
        private float GetOrganicRadial(Vector3Int pos)
        {
            float cx = (GridSize.x - 1) * 0.5f;
            float cz = (GridSize.z - 1) * 0.5f;
            float dx = (pos.x - cx) / Mathf.Max(1f, cx * _shapeSquashX);
            float dz = (pos.z - cz) / Mathf.Max(1f, cz * _shapeSquashZ);
            float angle = Mathf.Atan2(dz, dx);
            float lobe = 1f + 0.18f * Mathf.Sin(angle * 2f + _shapePhaseA)
                            + 0.12f * Mathf.Cos(angle * 3f + _shapePhaseB);
            return Mathf.Sqrt(dx * dx + dz * dz) / Mathf.Max(0.25f, _shapeRadius * lobe);
        }

        /// <summary>
        /// Runs the full solver immediately (great for instant generation & stress tests).
        /// </summary>
        public bool SolveImmediate(int seed)
        {
            BeginSolve(seed);
            var stepBuffer = new List<WfcStepEvent>(8);
            int maxTotalSteps = Cells.Length * (MaxRetries + 2) * 3;
            int guard = 0;
            while (!IsSolved && CurrentAttempt <= MaxRetries && guard < maxTotalSteps)
            {
                Step(stepBuffer);
                guard++;
            }
            return IsSolved;
        }

        /// <summary>
        /// Advances the WFC solver by one logical decision (collapse + propagate, or contradiction reset).
        /// Emits step events so the live Unity visualizer can animate every beat.
        /// </summary>
        public bool Step(List<WfcStepEvent> events)
        {
            events.Clear();
            if (IsSolved) return true;

            StepsTaken++;

            // 1. Choose next cell & variant to collapse
            int chosenCellIdx;
            int chosenVariantId;

            if (_navigatingPhase)
            {
                if (!_seededStart)
                {
                    _seededStart = true;
                    if (!TryPickSeedCottage(out chosenCellIdx, out chosenVariantId))
                    {
                        // Fallback if no cottage can be seeded on this grid size
                        _navigatingPhase = false;
                        return Step(events);
                    }
                }
                else if (TryPickFrontierMove(out chosenCellIdx, out chosenVariantId))
                {
                    // Expand the connected walkable island frontier!
                }
                else
                {
                    // Frontier finished expanding -> switch to Phase C (fill cliffs, ocean, sky)
                    _navigatingPhase = false;

                    // Bad North's forcedNavigability trick: ban stranded cottages/watchtowers outside the connected island!
                    if (!PruneUnreachableLandmarks())
                    {
                        return HandleContradiction(Vector3Int.zero, "Unreachable landmark prune contradiction", events);
                    }
                    return Step(events);
                }
            }
            else
            {
                if (!TryPickLowestEntropyCell(out chosenCellIdx))
                {
                    // Every cell is collapsed! Validate final island quality rules.
                    if (EnableIslandRules && Mode == CollapseMode.NavigableFrontier && !ValidateFinalIsland(out string reason))
                    {
                        return HandleContradiction(Vector3Int.zero, reason, events);
                    }

                    IsSolved = true;
                    events.Add(new WfcStepEvent(WfcEventType.Solved, Vector3Int.zero, -1,
                        $"Solved in {CurrentAttempt + 1} attempt(s), {StepsTaken} steps"));
                    return true;
                }

                chosenVariantId = PickWeightedVariant(Cells[chosenCellIdx]);
                if (chosenVariantId < 0)
                {
                    return HandleContradiction(Cells[chosenCellIdx].Pos, "Zero valid variants", events);
                }
            }

            // 2. Collapse chosen cell & propagate constraints
            Cell target = Cells[chosenCellIdx];
            if (!CollapseCell(target, chosenVariantId, events))
            {
                return HandleContradiction(target.Pos, "Constraint contradiction during collapse", events);
            }

            if (!Propagate(out Vector3Int contraPos, events))
            {
                return HandleContradiction(contraPos, "Constraint contradiction during propagation", events);
            }

            // Check if that propagation finished the whole grid
            if (CollapsedCount >= Cells.Length)
            {
                if (EnableIslandRules && Mode == CollapseMode.NavigableFrontier && !ValidateFinalIsland(out string reason))
                {
                    return HandleContradiction(Vector3Int.zero, reason, events);
                }

                IsSolved = true;
                events.Add(new WfcStepEvent(WfcEventType.Solved, target.Pos, chosenVariantId,
                    $"Solved in {CurrentAttempt + 1} attempt(s)"));
            }

            return true;
        }

        private bool HandleContradiction(Vector3Int pos, string reason, List<WfcStepEvent> events)
        {
            ContradictionCount++;
            LastFailReason = reason;
            events.Add(new WfcStepEvent(WfcEventType.Contradiction, pos, -1, reason));

            int nextAttempt = CurrentAttempt + 1;
            if (nextAttempt > MaxRetries)
            {
                CurrentAttempt = nextAttempt;
                return false;
            }

            ResetForAttempt(nextAttempt);
            events.Add(new WfcStepEvent(WfcEventType.SnapshotRestored, pos, -1, $"Retry #{CurrentAttempt + 1}"));
            return false;
        }

        private bool TryPickSeedCottage(out int cellIdx, out int variantId)
        {
            cellIdx = -1;
            variantId = -1;
            float bestScore = float.MinValue;

            int cx = GridSize.x / 2;
            int cz = GridSize.z / 2;
            // Start on the primary coastal plateau (y == 1) so beaches & stairs grow outward and upward cleanly
            int targetY = 1;

            for (int i = 0; i < Cells.Length; i++)
            {
                Cell cell = Cells[i];
                if (cell.IsCollapsed || cell.Pos.y != targetY) continue;

                int dist = Mathf.Abs(cell.Pos.x - cx) + Mathf.Abs(cell.Pos.z - cz);
                if (dist > 2) continue;

                for (int v = 0; v < Catalog.Count; v++)
                {
                    if (!cell.Possible[v]) continue;
                    var proto = Catalog.Variants[v].Prototype;
                    if (!proto.IsHouse && proto.Kind != ModuleKind.GrassFlat) continue;

                    float score = (proto.IsHouse ? 10f : 2f)
                                - dist * 1.4f
                                + (float)_rng.NextDouble() * 4.0f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        cellIdx = i;
                        variantId = v;
                    }
                }
            }

            if (cellIdx >= 0)
            {
                Cells[cellIdx].IsReachable = true;
            }
            return cellIdx >= 0;
        }

        private bool TryPickFrontierMove(out int bestCellIdx, out int bestVariantId)
        {
            bestCellIdx = -1;
            bestVariantId = -1;

            // Prune already collapsed cells from the frontier list
            for (int i = _frontierCells.Count - 1; i >= 0; i--)
            {
                int idx = _frontierCells[i];
                if (Cells[idx].IsCollapsed)
                {
                    Cells[idx].IsInFrontier = false;
                    _frontierSet.Remove(idx);
                    _frontierCells.RemoveAt(i);
                }
            }

            if (_frontierCells.Count == 0) return false;

            int desiredCottages = Mathf.Clamp((GridSize.x * GridSize.z) / 22, 3, 6);
            bool wantMoreCottages = GetPlacedCount(ModuleKind.Cottage) < desiredCottages;
            bool wantWatchtower = GetPlacedCount(ModuleKind.Watchtower) == 0;
            int targetStairs = Mathf.Clamp(GridSize.y - 2, 1, 4);
            bool wantStairs = GetPlacedCount(ModuleKind.StoneStairs) < targetStairs;

            // Step 1: Pick the best frontier cell (lowest entropy, prioritizing upper tiers & organic growth)
            float bestCellScore = float.MinValue;
            for (int f = 0; f < _frontierCells.Count; f++)
            {
                Cell cell = Cells[_frontierCells[f]];
                bool hasWalkableOption = false;
                for (int v = 0; v < Catalog.Count; v++)
                {
                    if (cell.Possible[v] && Catalog.Variants[v].Prototype.IsWalkable &&
                        ConnectsToReachableNeighbor(cell, Catalog.Variants[v]))
                    {
                        hasWalkableOption = true;
                        break;
                    }
                }
                if (!hasWalkableOption) continue;

                // Prioritize tighter cells + elevated plateaus so stairs expand into full upper terraces
                float score = (12f / Mathf.Max(1, cell.PossibleCount))
                            + cell.Pos.y * 2.5f
                            + (float)_rng.NextDouble() * 3.0f;

                if (score > bestCellScore)
                {
                    bestCellScore = score;
                    bestCellIdx = cell.Index;
                }
            }

            if (bestCellIdx < 0) return false;

            // Step 2: Weighted random selection among valid navigable variants inside the chosen cell
            Cell chosenCell = Cells[bestCellIdx];
            float organicR = GetOrganicRadial(chosenCell.Pos);
            // Upper tiers taper inward like natural conical/stepped volcanic & limestone islands
            float tierAdjustedR = organicR + (chosenCell.Pos.y - 1) * 0.28f;

            float totalWeight = 0f;
            Span<float> weights = stackalloc float[Catalog.Count];

            for (int v = 0; v < Catalog.Count; v++)
            {
                weights[v] = 0f;
                if (!chosenCell.Possible[v]) continue;
                ModuleVariant variant = Catalog.Variants[v];
                if (!variant.Prototype.IsWalkable) continue;
                if (!ConnectsToReachableNeighbor(chosenCell, variant)) continue;

                var kind = variant.Prototype.Kind;
                float w = GetEffectiveWeight(chosenCell.Pos, variant);

                bool isRimCap = kind == ModuleKind.CliffCapStraight ||
                                kind == ModuleKind.CliffCapOuter ||
                                kind == ModuleKind.CliffCapInner;
                bool isTerrace = kind == ModuleKind.TerraceCliffStraight ||
                                 kind == ModuleKind.TerraceCliffOuter ||
                                 kind == ModuleKind.TerraceCliffInner;

                // Sculpt organic coastline: wrap rim caps naturally once we reach the silhouette edge!
                if (tierAdjustedR >= 0.88f)
                {
                    if (isRimCap) w *= 9.5f;
                    else if (kind == ModuleKind.GrassFlat || kind == ModuleKind.TreeGrove) w *= 0.18f;
                    else if (variant.Prototype.IsHouse || variant.Prototype.IsStairs || isTerrace) w *= 0.08f;
                }
                else
                {
                    // Inside the island core: rich mix of trees, cottages, watchtower, and climbing stairs!
                    if (isRimCap) w *= 0.22f;
                    if (variant.Prototype.IsHouse && wantMoreCottages && WalkableCount >= 3) w *= 4.0f;
                    if (variant.Prototype.IsLandmark && wantWatchtower && chosenCell.Pos.y >= 2) w *= 14.0f;
                    if (variant.Prototype.IsStairs && wantStairs && chosenCell.Pos.y < GridSize.y - 2 && tierAdjustedR < 0.72f)
                        w *= 9.5f;
                    if (isTerrace)
                    {
                        // Avoid spawning isolated terrace pillars — let stairs drive multi-tier plateaus!
                        bool nearUpperPlatform = HasCollapsedUpperSupportNeighbor(chosenCell.Pos);
                        w *= nearUpperPlatform ? 2.4f : 0.08f;
                    }
                    if (kind == ModuleKind.TreeGrove) w *= 1.65f;
                }

                weights[v] = w;
                totalWeight += w;
            }

            if (totalWeight <= 0f) return false;

            float pick = (float)_rng.NextDouble() * totalWeight;
            float accum = 0f;
            for (int v = 0; v < Catalog.Count; v++)
            {
                if (weights[v] <= 0f) continue;
                bestVariantId = v;
                accum += weights[v];
                if (pick <= accum) break;
            }

            return bestVariantId >= 0;
        }

        private bool HasCollapsedUpperSupportNeighbor(Vector3Int pos)
        {
            for (int d = 0; d < 4; d++)
            {
                var nPos = pos + WfcDirection.Offsets[d];
                if (!InBounds(nPos)) continue;
                var nCell = GetCell(nPos);
                if (!nCell.IsCollapsed) continue;
                if (Catalog.Variants[nCell.CollapsedVariant].TopMask != WfcDirection.MaskEmpty)
                    return true;
            }
            return false;
        }

        private bool ConnectsToReachableNeighbor(Cell cell, ModuleVariant candidate)
        {
            for (int dir = 0; dir < WfcDirection.Count; dir++)
            {
                if (!candidate.NavigableDirs[dir]) continue;
                Vector3Int nPos = cell.Pos + WfcDirection.Offsets[dir];
                if (!InBounds(nPos)) continue;
                Cell neighbor = GetCell(nPos);
                if (!neighbor.IsCollapsed || !neighbor.IsReachable) continue;

                ModuleVariant nVar = Catalog.Variants[neighbor.CollapsedVariant];
                if (nVar.NavigableDirs[WfcDirection.Opposite[dir]])
                {
                    return true;
                }
            }
            return false;
        }

        private bool PruneUnreachableLandmarks()
        {
            for (int i = 0; i < Cells.Length; i++)
            {
                Cell cell = Cells[i];
                if (cell.IsCollapsed || cell.IsReachable) continue;
                for (int v = 0; v < Catalog.Count; v++)
                {
                    if (cell.Possible[v] && Catalog.Variants[v].Prototype.RequiresWalkableConnection)
                    {
                        if (!BanVariant(cell, v)) return false;
                    }
                }
            }
            return Propagate(out _);
        }

        private bool TryPickLowestEntropyCell(out int bestIdx)
        {
            bestIdx = -1;
            float bestEntropy = float.MaxValue;

            for (int i = 0; i < Cells.Length; i++)
            {
                Cell cell = Cells[i];
                if (cell.IsCollapsed) continue;
                if (cell.PossibleCount <= 0)
                {
                    bestIdx = i;
                    return true;
                }

                // Shannon-like jittered entropy so ties break randomly
                float entropy = cell.PossibleCount + (float)_rng.NextDouble() * 0.05f;
                if (entropy < bestEntropy)
                {
                    bestEntropy = entropy;
                    bestIdx = i;
                }
            }

            return bestIdx >= 0;
        }

        private int PickWeightedVariant(Cell cell)
        {
            float totalWeight = 0f;
            for (int v = 0; v < Catalog.Count; v++)
            {
                if (!cell.Possible[v]) continue;
                totalWeight += GetEffectiveWeight(cell.Pos, Catalog.Variants[v]);
            }
            if (totalWeight <= 0f) return -1;

            float pick = (float)_rng.NextDouble() * totalWeight;
            float accum = 0f;
            int lastValid = -1;
            for (int v = 0; v < Catalog.Count; v++)
            {
                if (!cell.Possible[v]) continue;
                lastValid = v;
                accum += GetEffectiveWeight(cell.Pos, Catalog.Variants[v]);
                if (pick <= accum) return v;
            }
            return lastValid;
        }

        private float GetEffectiveWeight(Vector3Int pos, ModuleVariant variant)
        {
            float w = variant.Weight;
            if (EnableIslandRules)
            {
                for (int i = 0; i < Rules.Count; i++)
                {
                    w *= Rules[i].ModifyWeight(pos, variant, this);
                }
            }
            return Mathf.Max(0.001f, w);
        }

        private bool CollapseCell(Cell cell, int chosenVariant, List<WfcStepEvent> events)
        {
            for (int v = 0; v < Catalog.Count; v++)
            {
                if (v == chosenVariant || !cell.Possible[v]) continue;
                if (!BanVariant(cell, v)) return false;
            }

            return FinalizeCollapsedCell(cell, chosenVariant, events);
        }

        private bool FinalizeCollapsedCell(Cell cell, int variantId, List<WfcStepEvent> events)
        {
            if (cell.IsCollapsed) return cell.CollapsedVariant == variantId;

            cell.CollapsedVariant = variantId;
            CollapsedCount++;
            RecordPlacedMetrics(variantId);

            ModuleVariant variant = Catalog.Variants[variantId];
            events?.Add(new WfcStepEvent(WfcEventType.CellCollapsed, cell.Pos, variantId));

            // Expand navigable frontier if this tile is connected to our walkable island
            if (_navigatingPhase && variant.Prototype.IsWalkable)
            {
                if (cell.IsReachable || ConnectsToReachableNeighbor(cell, variant))
                {
                    cell.IsReachable = true;
                    for (int dir = 0; dir < WfcDirection.Count; dir++)
                    {
                        if (!variant.NavigableDirs[dir]) continue;
                        Vector3Int nPos = cell.Pos + WfcDirection.Offsets[dir];
                        if (!InBounds(nPos)) continue;
                        Cell neighbor = GetCell(nPos);
                        if (!neighbor.IsCollapsed && _frontierSet.Add(neighbor.Index))
                        {
                            neighbor.IsInFrontier = true;
                            _frontierCells.Add(neighbor.Index);
                            events?.Add(new WfcStepEvent(WfcEventType.FrontierExpanded, nPos));
                        }
                    }
                }
            }

            // Trigger pluggable OnTilePlaced rules (spacing, max count, etc.)
            if (EnableIslandRules)
            {
                for (int r = 0; r < Rules.Count; r++)
                {
                    if (!Rules[r].OnTilePlaced(cell.Pos, variant, this))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private void RecordPlacedMetrics(int variantId)
        {
            var proto = Catalog.Variants[variantId].Prototype;
            _placedByKind[(int)proto.Kind]++;
            if (proto.IsWalkable) WalkableCount++;
            if (proto.IsBeach) BeachCount++;
        }

        public bool BanVariant(Cell cell, int variantId)
        {
            if (!cell.Possible[variantId]) return true;

            cell.Possible[variantId] = false;
            cell.PossibleCount--;
            _propQueue.Enqueue((cell.Index, variantId));

            return cell.PossibleCount > 0;
        }

        public bool BanKindInCell(Vector3Int pos, ModuleKind kind)
        {
            Cell cell = GetCell(pos);
            if (cell.IsCollapsed) return true;
            for (int v = 0; v < Catalog.Count; v++)
            {
                if (cell.Possible[v] && Catalog.Variants[v].Prototype.Kind == kind)
                {
                    if (!BanVariant(cell, v)) return false;
                }
            }
            return true;
        }

        public bool BanKindEverywhere(ModuleKind kind)
        {
            for (int i = 0; i < Cells.Length; i++)
            {
                Cell cell = Cells[i];
                if (cell.IsCollapsed) continue;
                for (int v = 0; v < Catalog.Count; v++)
                {
                    if (cell.Possible[v] && Catalog.Variants[v].Prototype.Kind == kind)
                    {
                        if (!BanVariant(cell, v)) return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// AC-4 incremental constraint propagation:
        /// Whenever variant `banned` is removed from `cell`, decrement the support counter of every
        /// compatible variant in each neighbor. If any neighbor variant's support hits 0, ban it too!
        /// </summary>
        private bool Propagate(out Vector3Int contradictionPos, List<WfcStepEvent> events = null)
        {
            contradictionPos = Vector3Int.zero;

            while (_propQueue.Count > 0)
            {
                var (cellIdx, bannedVariant) = _propQueue.Dequeue();
                Cell cell = Cells[cellIdx];

                for (int dir = 0; dir < WfcDirection.Count; dir++)
                {
                    Vector3Int nPos = cell.Pos + WfcDirection.Offsets[dir];
                    if (!InBounds(nPos)) continue;

                    Cell neighbor = GetCell(nPos);
                    int oppDir = WfcDirection.Opposite[dir];
                    int[] compat = Catalog.Compatible[bannedVariant][dir];

                    for (int k = 0; k < compat.Length; k++)
                    {
                        int nVar = compat[k];
                        if (!neighbor.Possible[nVar]) continue;

                        neighbor.SupportCount[oppDir, nVar]--;
                        if (neighbor.SupportCount[oppDir, nVar] == 0)
                        {
                            if (!BanVariant(neighbor, nVar))
                            {
                                contradictionPos = neighbor.Pos;
                                return false;
                            }
                            events?.Add(new WfcStepEvent(WfcEventType.Propagated, neighbor.Pos));
                        }
                    }

                    // Auto-collapse cells that narrowed down to a single valid tile!
                    if (!neighbor.IsCollapsed && neighbor.PossibleCount == 1)
                    {
                        int sole = FindSoleVariant(neighbor);
                        if (sole < 0 || !FinalizeCollapsedCell(neighbor, sole, events))
                        {
                            contradictionPos = neighbor.Pos;
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        private int FindSoleVariant(Cell cell)
        {
            for (int v = 0; v < Catalog.Count; v++)
            {
                if (cell.Possible[v]) return v;
            }
            return -1;
        }

        private bool ValidateFinalIsland(out string failReason)
        {
            for (int i = 0; i < Rules.Count; i++)
            {
                if (!Rules[i].ValidateIsland(this, out failReason))
                {
                    return false;
                }
            }
            failReason = null;
            return true;
        }

        /// <summary>
        /// Computes how many disconnected walkable components exist on the finished island
        /// (used in our HUD & video A/B test to prove Navigable Frontier = 100% connected!).
        /// </summary>
        public int CountWalkableComponents()
        {
            bool[] visited = new bool[Cells.Length];
            var queue = new Queue<int>();
            int components = 0;

            for (int i = 0; i < Cells.Length; i++)
            {
                Cell start = Cells[i];
                if (visited[i] || !start.IsCollapsed) continue;
                var startVar = Catalog.Variants[start.CollapsedVariant];
                if (!startVar.Prototype.IsWalkable) continue;

                components++;
                visited[i] = true;
                queue.Enqueue(i);

                while (queue.Count > 0)
                {
                    int curIdx = queue.Dequeue();
                    Cell cur = Cells[curIdx];
                    var curVar = Catalog.Variants[cur.CollapsedVariant];

                    for (int dir = 0; dir < WfcDirection.Count; dir++)
                    {
                        if (!curVar.NavigableDirs[dir]) continue;
                        Vector3Int nPos = cur.Pos + WfcDirection.Offsets[dir];
                        if (!InBounds(nPos)) continue;
                        int nIdx = CoordToIndex(nPos);
                        if (visited[nIdx]) continue;

                        Cell neighbor = Cells[nIdx];
                        if (!neighbor.IsCollapsed) continue;
                        var nVar = Catalog.Variants[neighbor.CollapsedVariant];
                        if (!nVar.Prototype.IsWalkable) continue;
                        if (!nVar.NavigableDirs[WfcDirection.Opposite[dir]]) continue;

                        visited[nIdx] = true;
                        queue.Enqueue(nIdx);
                    }
                }
            }

            return components;
        }
    }
}
