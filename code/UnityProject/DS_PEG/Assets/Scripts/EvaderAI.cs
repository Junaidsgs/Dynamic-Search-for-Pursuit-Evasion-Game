using System.Collections.Generic;
using UnityEngine;

// Intelligent Evader controller operating on WFCCityGenerator's RoadGraphNode network.
// Supports 4 selectable strategies:
//   - ShortestPathBaseline : standard A* to Goal (ignores Pursuer)
//   - ThreatAwareAStar     : danger-weighted A* that detours around Pursuer's road-distance threat zone
//   - VoronoiFlee          : dual-BFS Voronoi territory control favoring safe high-degree junctions
//   - MinimaxAlphaBeta     : depth-limited adversarial lookahead over alternating (Evader, Pursuer) moves
public class EvaderAI : MonoBehaviour
{
    public enum EvaderStrategy
    {
        ShortestPathBaseline = 0,
        ThreatAwareAStar = 1,
        VoronoiFlee = 2,
        MinimaxAlphaBeta = 3
    }

    [Header("References")]
    public WFCCityGenerator city;
    public Transform pursuer;
    public Transform goal;

    [Header("Strategy & Movement")]
    public EvaderStrategy strategy = EvaderStrategy.ThreatAwareAStar;
    [Min(0.1f)] public float moveSpeed = 3.5f;
    [Min(0.05f)] public float repathRate = 0.25f;
    public bool faceMovementDirection = true;
    public float turnSpeed = 10f;
    public bool isPaused = false;

    [Header("Threat-Aware A* Settings")]
    [Tooltip("Road-hop radius around Pursuer that incurs danger cost.")]
    [Min(1)] public int threatRadius = 6;
    [Tooltip("Road-hop distance from Pursuer treated as near-impassable unless trapped.")]
    [Min(0)] public int hardAvoidRadius = 1;
    [Tooltip("Maximum penalty added to road nodes inside the Pursuer threat zone.")]
    [Min(0f)] public float threatWeight = 30f;

    [Header("Voronoi Flee Settings")]
    [Tooltip("Weight on Pursuer hop distance (larger = flee farther away).")]
    public float voronoiDistWeight = 2.0f;
    [Tooltip("Weight on Voronoi safety margin (d_P - d_E).")]
    public float voronoiMarginWeight = 2.5f;
    [Tooltip("Weight on junction degree (prefers T/X intersections with multiple exits).")]
    public float voronoiDegreeWeight = 1.5f;
    [Tooltip("Weight pulling toward Goal (0 = pure survival flee, >0 = cautious hybrid toward Goal).")]
    [Min(0f)] public float voronoiGoalWeight = 1.0f;

    [Header("Minimax Alpha-Beta Settings")]
    [Tooltip("Search depth in plies (4 = 2 moves each, 6 = 3 moves each).")]
    [Range(2, 8)] public int minimaxDepth = 6;
    [Tooltip("Weight on Pursuer road distance in leaf evaluation.")]
    public float minimaxPursuerWeight = 3.0f;
    [Tooltip("Weight on Goal road distance in leaf evaluation (0 = pure survival).")]
    [Min(0f)] public float minimaxGoalWeight = 2.0f;
    [Tooltip("Bonus for ending on intersections with more escape branches.")]
    public float minimaxDegreeWeight = 0.6f;

    [Header("Anti-Oscillation & Commitment")]
    [Tooltip("Extra cost/penalty for immediately U-turning to the previous node when forward paths are safe.")]
    [Min(0f)] public float backtrackPenalty = 6.0f;
    [Tooltip("Penalty per recent visit to discourage pacing back and forth on the same street segment.")]
    [Min(0f)] public float revisitPenalty = 3.0f;
    [Tooltip("How many recently visited nodes to remember for anti-oscillation.")]
    [Range(0, 16)] public int recentMemorySize = 6;
    [Tooltip("Minimum score/cost improvement margin required before abandoning a safe committed route.")]
    [Range(0f, 0.5f)] public float routeSwitchHysteresis = 0.15f;

    [Header("Debug & Gizmos")]
    public bool showPathGizmo = true;
    public bool showThreatHeatmapGizmo = true;
    public List<RoadGraphNode> currentPath = new List<RoadGraphNode>();

    // Runtime state
    private int _pathIndex = 0;
    private float _timer = 0f;
    private int _cachedGraphNodeCount = -1;
    private RoadGraphNode _cachedFirstNode = null;
    private EvaderStrategy _lastStrategy = EvaderStrategy.ThreatAwareAStar;

    // Anti-oscillation history & route commitment
    private RoadGraphNode _lastArrivedNode = null;
    private RoadGraphNode _previousNode = null;
    private Queue<RoadGraphNode> _recentNodes = new Queue<RoadGraphNode>();
    private RoadGraphNode _committedFleeTarget = null;

    // Cached road-graph data for fast lookups & Minimax O(1) distance queries
    private Dictionary<RoadGraphNode, int> _nodeToIndex = new Dictionary<RoadGraphNode, int>();
    private List<RoadGraphNode> _indexedNodes = new List<RoadGraphNode>();
    private int[,] _allPairsDist;
    private bool _allPairsBuilt = false;

    // Latest Pursuer BFS distance map (also used for Gizmo heatmap)
    private Dictionary<RoadGraphNode, int> _lastPursuerDist = new Dictionary<RoadGraphNode, int>();

    void Awake()
    {
        // Prevent legacy AStarPathfinder on the same Evader GameObject from fighting over movement
        AStarPathfinder legacyPathfinder = GetComponent<AStarPathfinder>();
        if (legacyPathfinder != null && legacyPathfinder.enabled)
        {
            legacyPathfinder.enabled = false;
        }
    }

    void Start()
    {
        AutoResolveReferences();
        _lastStrategy = strategy;
        _timer = repathRate;
    }

    void Update()
    {
        if (isPaused)
            return;

        if (city == null || city.allRoadNodes.Count == 0)
            return;

        AutoResolveReferences();
        CheckForGraphOrStrategyChange();

        _timer += Time.deltaTime;
        if (_timer >= repathRate)
        {
            _timer = 0f;

            RoadGraphNode startNode = (currentPath != null && _pathIndex < currentPath.Count && currentPath[_pathIndex] != null)
                ? currentPath[_pathIndex]
                : city.GetClosestNode(transform.position);

            RoadGraphNode pursuerNode = pursuer != null ? city.GetClosestNode(pursuer.position) : null;
            RoadGraphNode goalNode = goal != null ? city.GetClosestNode(goal.position) : null;

            List<RoadGraphNode> newPath = PlanPath(startNode, pursuerNode, goalNode);

            // Hysteresis for Threat-Aware A*: stick to the current safe route unless the new route is meaningfully better
            if (strategy == EvaderStrategy.ThreatAwareAStar &&
                ShouldKeepExistingThreatPath(startNode, goalNode, newPath))
            {
                // Keep walking existing currentPath without flip-flopping
            }
            else
            {
                currentPath = newPath;
                _pathIndex = 0;

                // If startNode is our current waypoint and we already have a next node, avoid pausing on startNode
                if (currentPath.Count > 1 && Vector3.Distance(
                        new Vector3(transform.position.x, 0f, transform.position.z),
                        new Vector3(currentPath[0].WorldPosition.x, 0f, currentPath[0].WorldPosition.z)) < 0.2f)
                {
                    _pathIndex = 1;
                }
            }
        }

        MoveAlongCurrentPath();
    }

    public void ResetEvaderState()
    {
        currentPath.Clear();
        _pathIndex = 0;
        _timer = repathRate;
        _lastPursuerDist.Clear();
        _allPairsBuilt = false;
        _lastArrivedNode = null;
        _previousNode = null;
        _recentNodes.Clear();
        _committedFleeTarget = null;
    }

    public string GetStrategyLabel()
    {
        switch (strategy)
        {
            case EvaderStrategy.ShortestPathBaseline:
                return "Baseline (Shortest Path)";
            case EvaderStrategy.ThreatAwareAStar:
                return "Threat-Aware A*";
            case EvaderStrategy.VoronoiFlee:
                return "Voronoi Safety Flee";
            case EvaderStrategy.MinimaxAlphaBeta:
                return $"Minimax Alpha-Beta (d={minimaxDepth})";
            default:
                return strategy.ToString();
        }
    }

    // Main planning entry point — also callable directly by benchmark or simulation scripts
    public List<RoadGraphNode> PlanPath(RoadGraphNode evaderNode, RoadGraphNode pursuerNode, RoadGraphNode goalNode)
    {
        if (evaderNode == null)
            return new List<RoadGraphNode>();

        // Update Pursuer BFS distance field for threat awareness & Gizmos
        _lastPursuerDist = pursuerNode != null
            ? ComputeHopDistances(pursuerNode)
            : new Dictionary<RoadGraphNode, int>();

        switch (strategy)
        {
            case EvaderStrategy.ShortestPathBaseline:
                return goalNode != null
                    ? FindWeightedAStarPath(evaderNode, goalNode, null)
                    : new List<RoadGraphNode> { evaderNode };

            case EvaderStrategy.ThreatAwareAStar:
                if (goalNode == null)
                    return PlanVoronoiFleePath(evaderNode, pursuerNode, null);
                return FindWeightedAStarPath(evaderNode, goalNode, _lastPursuerDist);

            case EvaderStrategy.VoronoiFlee:
                return PlanVoronoiFleePath(evaderNode, pursuerNode, goalNode);

            case EvaderStrategy.MinimaxAlphaBeta:
                return PlanMinimaxPath(evaderNode, pursuerNode, goalNode);

            default:
                return new List<RoadGraphNode> { evaderNode };
        }
    }

    // --- Strategy 1: Threat-Aware A* (and Baseline A* when pursuerDist is null) ---

    List<RoadGraphNode> FindWeightedAStarPath(
        RoadGraphNode start,
        RoadGraphNode goal,
        Dictionary<RoadGraphNode, int> pursuerDist)
    {
        if (start == goal)
            return new List<RoadGraphNode> { start };

        List<RoadGraphNode> openList = new List<RoadGraphNode> { start };
        HashSet<RoadGraphNode> closedList = new HashSet<RoadGraphNode>();
        Dictionary<RoadGraphNode, RoadGraphNode> cameFrom = new Dictionary<RoadGraphNode, RoadGraphNode>();
        Dictionary<RoadGraphNode, float> gCost = new Dictionary<RoadGraphNode, float> { [start] = 0f };
        Dictionary<RoadGraphNode, float> fCost = new Dictionary<RoadGraphNode, float> { [start] = GetManhattan(start, goal) };

        while (openList.Count > 0)
        {
            openList.Sort((a, b) =>
            {
                int cmp = fCost[a].CompareTo(fCost[b]);
                if (cmp != 0) return cmp;
                return gCost[b].CompareTo(gCost[a]);
            });

            RoadGraphNode current = openList[0];
            if (current == goal)
            {
                return ReconstructPath(cameFrom, current);
            }

            openList.RemoveAt(0);
            closedList.Add(current);

            foreach (RoadGraphNode neighbor in current.neighbors)
            {
                if (neighbor == null || closedList.Contains(neighbor))
                    continue;

                float edgeCost = Vector3.Distance(current.WorldPosition, neighbor.WorldPosition);
                if (pursuerDist != null)
                {
                    edgeCost += ComputeThreatPenalty(neighbor, pursuerDist);

                    // Anti-oscillation: discourage immediate U-turns and pacing on recently visited nodes,
                    // while keeping the penalty far below hardAvoidRadius (+1000) so emergency U-turns still work.
                    if (current == start && neighbor == _previousNode && backtrackPenalty > 0f)
                    {
                        edgeCost += backtrackPenalty;
                    }
                    if (revisitPenalty > 0f)
                    {
                        int visits = CountRecentVisits(neighbor);
                        if (visits > 0)
                            edgeCost += revisitPenalty * visits;
                    }
                }

                float tentativeG = gCost[current] + edgeCost;
                if (!gCost.ContainsKey(neighbor) || tentativeG < gCost[neighbor])
                {
                    cameFrom[neighbor] = current;
                    gCost[neighbor] = tentativeG;
                    fCost[neighbor] = tentativeG + GetManhattan(neighbor, goal);

                    if (!openList.Contains(neighbor))
                        openList.Add(neighbor);
                }
            }
        }

        return new List<RoadGraphNode> { start };
    }

    float ComputeThreatPenalty(RoadGraphNode node, Dictionary<RoadGraphNode, int> pursuerDist)
    {
        if (!pursuerDist.TryGetValue(node, out int hops))
            return 0f;

        if (hops <= hardAvoidRadius)
        {
            // Heavily penalize stepping onto or directly adjacent to the Pursuer,
            // while still keeping a finite cost in case the Evader is completely cornered.
            return 1000f + (hardAvoidRadius - hops) * 500f;
        }

        if (hops <= threatRadius)
        {
            float normalized = 1f - (float)hops / (threatRadius + 1f);
            return threatWeight * normalized * normalized;
        }

        return 0f;
    }

    // --- Strategy 2: Voronoi / Safety-Margin Fleeing ---

    List<RoadGraphNode> PlanVoronoiFleePath(
        RoadGraphNode evaderNode,
        RoadGraphNode pursuerNode,
        RoadGraphNode goalNode)
    {
        Dictionary<RoadGraphNode, int> evaderDist = ComputeHopDistances(evaderNode, out Dictionary<RoadGraphNode, RoadGraphNode> evaderParent);
        Dictionary<RoadGraphNode, int> goalDist = (goalNode != null && voronoiGoalWeight > 0f)
            ? ComputeHopDistances(goalNode)
            : null;

        // If Goal is strictly inside our safe Voronoi territory and very close, take it directly
        if (goalNode != null && voronoiGoalWeight > 0f && evaderDist.TryGetValue(goalNode, out int eGoal))
        {
            int pGoal = _lastPursuerDist.TryGetValue(goalNode, out int pg) ? pg : int.MaxValue;
            if (eGoal < pGoal && eGoal <= 2)
            {
                _committedFleeTarget = goalNode;
                return ReconstructPath(evaderParent, goalNode);
            }
        }

        // Clear committed target once reached or no longer safely ahead of Pursuer
        if (_committedFleeTarget != null)
        {
            bool reached = _committedFleeTarget == evaderNode;
            bool unreachable = !evaderDist.TryGetValue(_committedFleeTarget, out int cDE);
            int cDP = _lastPursuerDist.TryGetValue(_committedFleeTarget, out int cdpVal) ? cdpVal : 999;
            RoadGraphNode firstStepCommitted = unreachable ? null : GetFirstStep(evaderParent, evaderNode, _committedFleeTarget);
            int firstStepDP = (firstStepCommitted != null && _lastPursuerDist.TryGetValue(firstStepCommitted, out int fsdp)) ? fsdp : 999;

            if (reached || unreachable || cDE >= cDP || cDP <= hardAvoidRadius + 1 || firstStepDP <= hardAvoidRadius)
            {
                _committedFleeTarget = null;
            }
        }

        RoadGraphNode bestSafeNode = null;
        float bestSafeScore = float.NegativeInfinity;

        RoadGraphNode bestFallbackNode = evaderNode;
        float bestFallbackScore = float.NegativeInfinity;

        float committedScore = float.NegativeInfinity;

        foreach (KeyValuePair<RoadGraphNode, int> kvp in evaderDist)
        {
            RoadGraphNode node = kvp.Key;
            int dE = kvp.Value;
            if (node == null || node == evaderNode) continue;

            int dP = _lastPursuerDist.TryGetValue(node, out int pVal) ? pVal : 999;
            int margin = dP - dE;
            int degree = node.neighbors.Count;

            float score = voronoiDistWeight * dP
                        + voronoiMarginWeight * margin
                        + voronoiDegreeWeight * degree;

            if (goalDist != null && goalDist.TryGetValue(node, out int dG))
            {
                score -= voronoiGoalWeight * dG;
            }

            // Anti-oscillation: penalize revisiting recent tiles or immediately U-turning
            if (revisitPenalty > 0f)
            {
                score -= revisitPenalty * CountRecentVisits(node);
            }

            RoadGraphNode firstStep = GetFirstStep(evaderParent, evaderNode, node);
            if (firstStep != null && firstStep == _previousNode && backtrackPenalty > 0f)
            {
                score -= backtrackPenalty;
            }

            if (node == _committedFleeTarget)
            {
                committedScore = score;
            }

            // Nodes with dE < dP belong to the Evader's safe Voronoi territory
            if (dE < dP && dP > hardAvoidRadius)
            {
                if (score > bestSafeScore)
                {
                    bestSafeScore = score;
                    bestSafeNode = node;
                }
            }

            if (score > bestFallbackScore)
            {
                bestFallbackScore = score;
                bestFallbackNode = node;
            }
        }

        // Hysteresis: stick with committed flee target unless a new target is decisively better
        RoadGraphNode chosenTarget;
        if (_committedFleeTarget != null && !float.IsNegativeInfinity(committedScore) &&
            bestSafeScore <= committedScore + Mathf.Max(2.5f, Mathf.Abs(committedScore) * routeSwitchHysteresis))
        {
            chosenTarget = _committedFleeTarget;
        }
        else
        {
            chosenTarget = bestSafeNode != null ? bestSafeNode : bestFallbackNode;
            _committedFleeTarget = chosenTarget;
        }

        if (chosenTarget == null || chosenTarget == evaderNode)
            return new List<RoadGraphNode> { evaderNode };

        return ReconstructPath(evaderParent, chosenTarget);
    }

    // --- Strategy 3: Adversarial Minimax with Alpha-Beta Pruning ---

    List<RoadGraphNode> PlanMinimaxPath(
        RoadGraphNode evaderNode,
        RoadGraphNode pursuerNode,
        RoadGraphNode goalNode)
    {
        if (pursuerNode == null)
        {
            return goalNode != null
                ? FindWeightedAStarPath(evaderNode, goalNode, null)
                : new List<RoadGraphNode> { evaderNode };
        }

        EnsureAllPairsDistances();
        if (!_nodeToIndex.TryGetValue(evaderNode, out int eIdx) ||
            !_nodeToIndex.TryGetValue(pursuerNode, out int pIdx))
        {
            return PlanVoronoiFleePath(evaderNode, pursuerNode, goalNode);
        }

        int gIdx = (goalNode != null && _nodeToIndex.TryGetValue(goalNode, out int gi)) ? gi : -1;

        if (eIdx == gIdx)
            return new List<RoadGraphNode> { evaderNode };

        int bestNextIdx = eIdx;
        float bestAdjustedVal = float.NegativeInfinity;

        List<RoadGraphNode> moves = GetOrderedMoves(evaderNode, pIdx, gIdx, maximizeForEvader: true);
        for (int i = 0; i < moves.Count; i++)
        {
            RoadGraphNode candidate = moves[i];
            if (candidate == null || !_nodeToIndex.TryGetValue(candidate, out int nextE))
                continue;

            // Evaluate each of the 2-4 root neighbors with full bounds so anti-oscillation tie-breakers stay exact
            float rawVal = AlphaBeta(nextE, pIdx, gIdx, minimaxDepth - 1, float.NegativeInfinity, float.PositiveInfinity, isEvaderTurn: false);

            // Apply anti-oscillation bias (far smaller than capture +/-10000 so emergency U-turns are never blocked)
            float adjustedVal = rawVal;
            if (candidate == _previousNode && backtrackPenalty > 0f)
            {
                adjustedVal -= backtrackPenalty * 0.6f;
            }
            if (revisitPenalty > 0f)
            {
                int visits = CountRecentVisits(candidate);
                if (visits > 0)
                    adjustedVal -= revisitPenalty * 0.5f * visits;
            }

            if (adjustedVal > bestAdjustedVal)
            {
                bestAdjustedVal = adjustedVal;
                bestNextIdx = nextE;
            }
        }

        List<RoadGraphNode> result = new List<RoadGraphNode> { evaderNode };
        if (bestNextIdx != eIdx)
        {
            result.Add(_indexedNodes[bestNextIdx]);
        }
        return result;
    }

    float AlphaBeta(int eIdx, int pIdx, int gIdx, int depth, float alpha, float beta, bool isEvaderTurn)
    {
        // Terminal conditions
        if (eIdx == pIdx)
            return -10000f - depth * 50f; // Caught: prefer delaying capture (smaller depth remaining = later capture)

        if (gIdx >= 0 && eIdx == gIdx)
            return 10000f + depth * 50f; // Escaped: prefer reaching Goal sooner

        if (depth <= 0)
            return EvaluateMinimaxState(eIdx, pIdx, gIdx);

        if (isEvaderTurn)
        {
            float value = float.NegativeInfinity;
            List<RoadGraphNode> moves = GetOrderedMoves(_indexedNodes[eIdx], pIdx, gIdx, maximizeForEvader: true);

            for (int i = 0; i < moves.Count; i++)
            {
                RoadGraphNode nextNode = moves[i];
                if (nextNode == null || !_nodeToIndex.TryGetValue(nextNode, out int nextE))
                    continue;

                float childVal = AlphaBeta(nextE, pIdx, gIdx, depth - 1, alpha, beta, isEvaderTurn: false);
                if (childVal > value) value = childVal;
                if (value > alpha) alpha = value;
                if (alpha >= beta) break; // Beta cutoff
            }

            return float.IsNegativeInfinity(value) ? EvaluateMinimaxState(eIdx, pIdx, gIdx) : value;
        }
        else
        {
            float value = float.PositiveInfinity;
            List<RoadGraphNode> moves = GetOrderedMoves(_indexedNodes[pIdx], eIdx, gIdx, maximizeForEvader: false);

            for (int i = 0; i < moves.Count; i++)
            {
                RoadGraphNode nextNode = moves[i];
                if (nextNode == null || !_nodeToIndex.TryGetValue(nextNode, out int nextP))
                    continue;

                float childVal = AlphaBeta(eIdx, nextP, gIdx, depth - 1, alpha, beta, isEvaderTurn: true);
                if (childVal < value) value = childVal;
                if (value < beta) beta = value;
                if (alpha >= beta) break; // Alpha cutoff
            }

            return float.IsPositiveInfinity(value) ? EvaluateMinimaxState(eIdx, pIdx, gIdx) : value;
        }
    }

    float EvaluateMinimaxState(int eIdx, int pIdx, int gIdx)
    {
        int distToPursuer = _allPairsDist[eIdx, pIdx];
        if (distToPursuer >= int.MaxValue / 4) distToPursuer = 50;

        float score = minimaxPursuerWeight * distToPursuer
                    + minimaxDegreeWeight * _indexedNodes[eIdx].neighbors.Count;

        if (gIdx >= 0 && minimaxGoalWeight > 0f)
        {
            int distToGoal = _allPairsDist[eIdx, gIdx];
            if (distToGoal >= int.MaxValue / 4) distToGoal = 50;
            score -= minimaxGoalWeight * distToGoal;
        }

        // Extra urgency penalty when Pursuer is within 2 hops
        if (distToPursuer <= 2)
        {
            score -= (3 - distToPursuer) * 8f;
        }

        return score;
    }

    // Move ordering dramatically increases Alpha-Beta pruning efficiency
    List<RoadGraphNode> GetOrderedMoves(RoadGraphNode fromNode, int otherIdx, int goalIdx, bool maximizeForEvader)
    {
        List<RoadGraphNode> moves = new List<RoadGraphNode>(fromNode.neighbors.Count);
        for (int i = 0; i < fromNode.neighbors.Count; i++)
        {
            RoadGraphNode nb = fromNode.neighbors[i];
            if (nb != null && _nodeToIndex.ContainsKey(nb))
                moves.Add(nb);
        }

        moves.Sort((a, b) =>
        {
            int idxA = _nodeToIndex[a];
            int idxB = _nodeToIndex[b];

            if (maximizeForEvader)
            {
                // Order best Evader moves first: farther from Pursuer, closer to Goal
                float scoreA = minimaxPursuerWeight * _allPairsDist[idxA, otherIdx]
                             - (goalIdx >= 0 ? minimaxGoalWeight * _allPairsDist[idxA, goalIdx] : 0f);
                float scoreB = minimaxPursuerWeight * _allPairsDist[idxB, otherIdx]
                             - (goalIdx >= 0 ? minimaxGoalWeight * _allPairsDist[idxB, goalIdx] : 0f);
                return scoreB.CompareTo(scoreA);
            }
            else
            {
                // Order best Pursuer moves first: closer to Evader
                return _allPairsDist[idxA, otherIdx].CompareTo(_allPairsDist[idxB, otherIdx]);
            }
        });

        return moves;
    }

    void EnsureAllPairsDistances()
    {
        if (_allPairsBuilt || city == null || city.allRoadNodes.Count == 0)
            return;

        _nodeToIndex.Clear();
        _indexedNodes.Clear();

        foreach (RoadGraphNode node in city.allRoadNodes)
        {
            if (node == null || _nodeToIndex.ContainsKey(node)) continue;
            _nodeToIndex[node] = _indexedNodes.Count;
            _indexedNodes.Add(node);
        }

        int n = _indexedNodes.Count;
        _allPairsDist = new int[n, n];
        int inf = int.MaxValue / 2;

        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                _allPairsDist[i, j] = (i == j) ? 0 : inf;

        Queue<int> queue = new Queue<int>(n);
        for (int src = 0; src < n; src++)
        {
            queue.Clear();
            queue.Enqueue(src);

            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                int nextDist = _allPairsDist[src, u] + 1;
                List<RoadGraphNode> neighbors = _indexedNodes[u].neighbors;

                for (int k = 0; k < neighbors.Count; k++)
                {
                    RoadGraphNode nb = neighbors[k];
                    if (nb == null || !_nodeToIndex.TryGetValue(nb, out int v)) continue;

                    if (_allPairsDist[src, v] == inf)
                    {
                        _allPairsDist[src, v] = nextDist;
                        queue.Enqueue(v);
                    }
                }
            }
        }

        _allPairsBuilt = true;
    }

    // --- Movement & Shared Graph Helpers ---

    void MoveAlongCurrentPath()
    {
        if (currentPath == null || _pathIndex >= currentPath.Count)
            return;

        RoadGraphNode targetNode = currentPath[_pathIndex];
        if (targetNode == null) return;

        Vector3 waypoint = targetNode.WorldPosition;
        waypoint.y = transform.position.y;

        Vector3 delta = waypoint - transform.position;
        if (faceMovementDirection && delta.sqrMagnitude > 0.001f)
        {
            Quaternion targetRot = Quaternion.LookRotation(delta.normalized, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, turnSpeed * Time.deltaTime);
        }

        transform.position = Vector3.MoveTowards(transform.position, waypoint, moveSpeed * Time.deltaTime);

        if (Vector3.Distance(transform.position, waypoint) < 0.15f)
        {
            RecordArrivedNode(targetNode);
            _pathIndex++;
        }
    }

    void RecordArrivedNode(RoadGraphNode arrived)
    {
        if (arrived == null || arrived == _lastArrivedNode)
            return;

        _previousNode = _lastArrivedNode;
        _lastArrivedNode = arrived;

        if (recentMemorySize > 0)
        {
            _recentNodes.Enqueue(arrived);
            while (_recentNodes.Count > recentMemorySize)
            {
                _recentNodes.Dequeue();
            }
        }
    }

    int CountRecentVisits(RoadGraphNode node)
    {
        if (node == null || _recentNodes.Count == 0) return 0;
        int count = 0;
        foreach (RoadGraphNode recent in _recentNodes)
        {
            if (recent == node) count++;
        }
        return count;
    }

    bool ShouldKeepExistingThreatPath(RoadGraphNode startNode, RoadGraphNode goalNode, List<RoadGraphNode> candidatePath)
    {
        if (routeSwitchHysteresis <= 0f || currentPath == null || _pathIndex >= currentPath.Count || goalNode == null)
            return false;

        if (currentPath[_pathIndex] != startNode || currentPath[currentPath.Count - 1] != goalNode)
            return false;

        if (candidatePath == null || candidatePath.Count < 2)
            return false;

        // Abort existing path immediately if Pursuer entered its hard-avoid zone
        for (int i = _pathIndex; i < currentPath.Count; i++)
        {
            RoadGraphNode n = currentPath[i];
            if (n == null) return false;
            if (_lastPursuerDist.TryGetValue(n, out int hops) && hops <= hardAvoidRadius)
                return false;
        }

        float existingCost = EvaluateThreatPathCost(currentPath, _pathIndex);
        float newCost = EvaluateThreatPathCost(candidatePath, 0);

        return existingCost <= newCost * (1f + routeSwitchHysteresis);
    }

    float EvaluateThreatPathCost(List<RoadGraphNode> path, int startIdx)
    {
        float total = 0f;
        for (int i = startIdx; i < path.Count - 1; i++)
        {
            RoadGraphNode a = path[i];
            RoadGraphNode b = path[i + 1];
            if (a == null || b == null) return float.PositiveInfinity;
            total += Vector3.Distance(a.WorldPosition, b.WorldPosition);
            total += ComputeThreatPenalty(b, _lastPursuerDist);
        }
        return total;
    }

    static RoadGraphNode GetFirstStep(Dictionary<RoadGraphNode, RoadGraphNode> cameFrom, RoadGraphNode start, RoadGraphNode target)
    {
        RoadGraphNode curr = target;
        int guard = 0;
        while (curr != null && cameFrom.TryGetValue(curr, out RoadGraphNode prev) && guard++ < 2000)
        {
            if (prev == start)
                return curr;
            curr = prev;
        }
        return null;
    }

    void AutoResolveReferences()
    {
        if (city == null)
            city = FindFirstObjectByType<WFCCityGenerator>();

        if (pursuer == null)
        {
            if (city != null && city.pursuer != null)
                pursuer = city.pursuer;
            else
            {
                GameObject p = GameObject.Find("Pursuer");
                if (p != null) pursuer = p.transform;
            }
        }

        if (goal == null)
        {
            if (city != null && city.goal != null)
                goal = city.goal;
            else
            {
                GameObject g = GameObject.Find("Goal");
                if (g != null) goal = g.transform;
            }
        }
    }

    void CheckForGraphOrStrategyChange()
    {
        RoadGraphNode firstNode = city.allRoadNodes.Count > 0 ? city.allRoadNodes[0] : null;
        if (_cachedGraphNodeCount != city.allRoadNodes.Count || _cachedFirstNode != firstNode || _lastStrategy != strategy)
        {
            _cachedGraphNodeCount = city.allRoadNodes.Count;
            _cachedFirstNode = firstNode;
            _lastStrategy = strategy;
            ResetEvaderState();
        }
    }

    Dictionary<RoadGraphNode, int> ComputeHopDistances(RoadGraphNode source)
    {
        return ComputeHopDistances(source, out _);
    }

    Dictionary<RoadGraphNode, int> ComputeHopDistances(
        RoadGraphNode source,
        out Dictionary<RoadGraphNode, RoadGraphNode> cameFrom)
    {
        Dictionary<RoadGraphNode, int> dist = new Dictionary<RoadGraphNode, int>();
        cameFrom = new Dictionary<RoadGraphNode, RoadGraphNode>();
        if (source == null) return dist;

        Queue<RoadGraphNode> queue = new Queue<RoadGraphNode>();
        dist[source] = 0;
        queue.Enqueue(source);

        while (queue.Count > 0)
        {
            RoadGraphNode curr = queue.Dequeue();
            int nextD = dist[curr] + 1;

            foreach (RoadGraphNode neighbor in curr.neighbors)
            {
                if (neighbor != null && !dist.ContainsKey(neighbor))
                {
                    dist[neighbor] = nextD;
                    cameFrom[neighbor] = curr;
                    queue.Enqueue(neighbor);
                }
            }
        }

        return dist;
    }

    static float GetManhattan(RoadGraphNode a, RoadGraphNode b)
    {
        return Mathf.Abs(a.WorldPosition.x - b.WorldPosition.x) + Mathf.Abs(a.WorldPosition.z - b.WorldPosition.z);
    }

    static List<RoadGraphNode> ReconstructPath(Dictionary<RoadGraphNode, RoadGraphNode> cameFrom, RoadGraphNode current)
    {
        List<RoadGraphNode> path = new List<RoadGraphNode> { current };
        while (cameFrom.TryGetValue(current, out RoadGraphNode prev))
        {
            current = prev;
            path.Add(current);
        }
        path.Reverse();
        return path;
    }

    void OnDrawGizmos()
    {
        if (showThreatHeatmapGizmo && _lastPursuerDist != null && _lastPursuerDist.Count > 0)
        {
            foreach (KeyValuePair<RoadGraphNode, int> kvp in _lastPursuerDist)
            {
                if (kvp.Key == null || kvp.Value > threatRadius) continue;

                float t = 1f - (float)kvp.Value / (threatRadius + 1f);
                Gizmos.color = Color.Lerp(new Color(1f, 0.9f, 0f, 0.35f), new Color(1f, 0.1f, 0.1f, 0.85f), t);
                Gizmos.DrawSphere(kvp.Key.WorldPosition + Vector3.up * 0.35f, 0.25f + 0.15f * t);
            }
        }

        if (showPathGizmo && currentPath != null && currentPath.Count > 1)
        {
            Gizmos.color = Color.green;
            for (int i = 0; i < currentPath.Count - 1; i++)
            {
                if (currentPath[i] != null && currentPath[i + 1] != null)
                {
                    Vector3 a = currentPath[i].WorldPosition + Vector3.up * 0.65f;
                    Vector3 b = currentPath[i + 1].WorldPosition + Vector3.up * 0.65f;
                    Gizmos.DrawLine(a, b);
                }
            }
        }
    }
}
