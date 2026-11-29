using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

// Multi-algorithm pathfinder (A*, Dijkstra, Greedy Best-First, Moving Target Adaptive A*, D* Lite) over RoadGraphNodes
public class AStarPathfinder : MonoBehaviour
{
    public enum SearchAlgorithm
    {
        AStar = 0,
        Dijkstra = 1,
        GreedyBestFirst = 2,
        MovingTargetAdaptiveAStar = 4,
        DStarLite = 5
    }

    public WFCCityGenerator city;
    public Transform target;
    public float moveSpeed = 3.5f;
    public float repathRate = 0.5f;
    public bool faceMovementDirection = true;
    public float turnSpeed = 10f;
    public bool isPaused = false;

    [Header("Search Algorithm Settings")]
    public SearchAlgorithm algorithm = SearchAlgorithm.AStar;
    [Tooltip("Whether this agent logs its search metrics to SearchStatsDebugger.")]
    public bool recordStats = true;

    public List<RoadGraphNode> currentPath = new List<RoadGraphNode>();

    // Metrics populated on every FindPath call (independent of SearchStatsDebugger)
    public double LastSearchTimeMs { get; private set; }
    public int LastNodesExpanded { get; private set; }
    public int LastPathLength { get; private set; }
    public float LastPathCost { get; private set; }

    private readonly Stopwatch _searchTimer = new Stopwatch();
    private int pathIndex = 0;
    private float timer = 0f;

    // Graph change tracking so cached tables reset automatically if the city is regenerated
    private int _cachedGraphNodeCount = -1;
    private RoadGraphNode _cachedFirstNode = null;
    private SearchAlgorithm _lastAlgorithm = SearchAlgorithm.AStar;

    // Moving Target Adaptive A* (MTA* / GAA*) persistent state
    private Dictionary<RoadGraphNode, float> _mtaHeuristic = new Dictionary<RoadGraphNode, float>();
    private RoadGraphNode _mtaLastGoal = null;

    // D* Lite persistent state
    private Dictionary<RoadGraphNode, float> _dStarG = new Dictionary<RoadGraphNode, float>();
    private Dictionary<RoadGraphNode, float> _dStarRhs = new Dictionary<RoadGraphNode, float>();
    private Dictionary<RoadGraphNode, Vector2> _dStarOpen = new Dictionary<RoadGraphNode, Vector2>();
    private RoadGraphNode _dStarStart = null;
    private RoadGraphNode _dStarLastStart = null;
    private RoadGraphNode _dStarGoal = null;
    private float _dStarKm = 0f;
    private bool _dStarInitialized = false;

    void Start()
    {
        if (city == null)
        {
            city = FindFirstObjectByType<WFCCityGenerator>();
        }
        _lastAlgorithm = algorithm;
    }

    void Update()
    {
        if (isPaused || city == null || city.allRoadNodes.Count == 0 || target == null)
            return;

        CheckForGraphOrAlgorithmChange();

        timer += Time.deltaTime;
        if (timer >= repathRate)
        {
            timer = 0f;

            // Start search from the waypoint we are currently walking toward (if we have one)
            // so we don't snap backward to the node behind us mid-tile
            RoadGraphNode startNode = (currentPath != null && pathIndex < currentPath.Count && currentPath[pathIndex] != null)
                ? currentPath[pathIndex]
                : city.GetClosestNode(transform.position);

            RoadGraphNode goalNode = city.GetClosestNode(target.position);
            currentPath = FindPath(startNode, goalNode);
            pathIndex = 0;
        }

        // Move toward current waypoint node in path
        if (currentPath != null && pathIndex < currentPath.Count)
        {
            RoadGraphNode targetNode = currentPath[pathIndex];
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
                pathIndex++;
            }
        }
    }

    // Clears cached path & incremental search tables when city regenerates or algorithm changes
    public void ResetSearchState()
    {
        currentPath.Clear();
        pathIndex = 0;
        timer = repathRate; // Trigger immediate repath on next Update

        _mtaHeuristic.Clear();
        _mtaLastGoal = null;

        _dStarG.Clear();
        _dStarRhs.Clear();
        _dStarOpen.Clear();
        _dStarStart = null;
        _dStarLastStart = null;
        _dStarGoal = null;
        _dStarKm = 0f;
        _dStarInitialized = false;
    }

    void CheckForGraphOrAlgorithmChange()
    {
        RoadGraphNode firstNode = city.allRoadNodes.Count > 0 ? city.allRoadNodes[0] : null;
        if (_cachedGraphNodeCount != city.allRoadNodes.Count || _cachedFirstNode != firstNode || _lastAlgorithm != algorithm)
        {
            _cachedGraphNodeCount = city.allRoadNodes.Count;
            _cachedFirstNode = firstNode;
            _lastAlgorithm = algorithm;
            ResetSearchState();
            if (SearchStatsDebugger.Instance != null && recordStats)
            {
                SearchStatsDebugger.Instance.ResetSearchStats();
            }
        }
    }

    public List<RoadGraphNode> FindPath(RoadGraphNode start, RoadGraphNode goal)
    {
        if (start == null || goal == null) return new List<RoadGraphNode>();

        if (algorithm == SearchAlgorithm.DStarLite)
        {
            return FindPathDStarLite(start, goal);
        }

        return FindPathBestFirst(start, goal);
    }

    // Handles A*, Dijkstra, Greedy Best-First, and Moving Target Adaptive A* (MTA*)
    List<RoadGraphNode> FindPathBestFirst(RoadGraphNode start, RoadGraphNode goal)
    {
        if (recordStats && SearchStatsDebugger.Instance != null)
            SearchStatsDebugger.Instance.StartSearchTimer();
        _searchTimer.Restart();

        // Moving Target Adaptive A* (MTA* / GAA*): shift learned heuristics when the target moves to maintain consistency
        if (algorithm == SearchAlgorithm.MovingTargetAdaptiveAStar)
        {
            if (_mtaLastGoal != null && _mtaLastGoal != goal)
            {
                float goalShift = GetBaseHeuristic(_mtaLastGoal, goal);
                List<RoadGraphNode> keys = new List<RoadGraphNode>(_mtaHeuristic.Keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    RoadGraphNode node = keys[i];
                    if (node == null) continue;
                    float baseH = GetBaseHeuristic(node, goal);
                    _mtaHeuristic[node] = Mathf.Max(baseH, _mtaHeuristic[node] - goalShift);
                }
            }
            _mtaLastGoal = goal;
        }

        List<RoadGraphNode> openList = new List<RoadGraphNode> { start };
        HashSet<RoadGraphNode> closedList = new HashSet<RoadGraphNode>();

        Dictionary<RoadGraphNode, RoadGraphNode> cameFrom = new Dictionary<RoadGraphNode, RoadGraphNode>();
        Dictionary<RoadGraphNode, float> gCost = new Dictionary<RoadGraphNode, float>();
        Dictionary<RoadGraphNode, float> fCost = new Dictionary<RoadGraphNode, float>();

        gCost[start] = 0f;
        fCost[start] = EvaluateFCost(start, 0f, goal);

        while (openList.Count > 0)
        {
            // Sort openList by fCost, tie-breaking toward higher gCost
            openList.Sort((a, b) =>
            {
                int cmp = fCost[a].CompareTo(fCost[b]);
                if (cmp != 0) return cmp;
                return gCost[b].CompareTo(gCost[a]);
            });

            RoadGraphNode current = openList[0];

            if (current == goal)
            {
                // Adaptive A* heuristic learning step: H(s) = max(H(s), g(goal) - g(s)) for all expanded nodes
                if (algorithm == SearchAlgorithm.MovingTargetAdaptiveAStar)
                {
                    float goalG = gCost[goal];
                    foreach (RoadGraphNode expanded in closedList)
                    {
                        float learned = goalG - gCost[expanded];
                        float prev = GetAdaptiveHeuristic(expanded, goal);
                        _mtaHeuristic[expanded] = Mathf.Max(prev, learned);
                    }
                }

                List<RoadGraphNode> finalPath = ReconstructPath(cameFrom, current);
                _searchTimer.Stop();
                RecordLocalMetrics(_searchTimer.Elapsed.TotalMilliseconds, closedList.Count, finalPath);
                if (recordStats && SearchStatsDebugger.Instance != null)
                    SearchStatsDebugger.Instance.StopSearchTimer(GetAlgorithmLabel(), closedList.Count, finalPath.Count);
                return finalPath;
            }

            openList.RemoveAt(0);
            closedList.Add(current);

            // Traverse connected road graph neighbors
            foreach (RoadGraphNode neighbor in current.neighbors)
            {
                if (neighbor == null || closedList.Contains(neighbor))
                    continue;

                float newG = gCost[current] + Vector3.Distance(current.WorldPosition, neighbor.WorldPosition);
                if (!gCost.ContainsKey(neighbor) || newG < gCost[neighbor])
                {
                    cameFrom[neighbor] = current;
                    gCost[neighbor] = newG;
                    fCost[neighbor] = EvaluateFCost(neighbor, newG, goal);

                    if (!openList.Contains(neighbor))
                    {
                        openList.Add(neighbor);
                    }
                }
            }
        }

        _searchTimer.Stop();
        RecordLocalMetrics(_searchTimer.Elapsed.TotalMilliseconds, closedList.Count, null);
        if (recordStats && SearchStatsDebugger.Instance != null)
            SearchStatsDebugger.Instance.StopSearchTimer($"{GetAlgorithmLabel()} (No Path)", closedList.Count, 0);

        return new List<RoadGraphNode>();
    }

    float EvaluateFCost(RoadGraphNode node, float g, RoadGraphNode goal)
    {
        switch (algorithm)
        {
            case SearchAlgorithm.Dijkstra:
                return g;
            case SearchAlgorithm.GreedyBestFirst:
                return GetBaseHeuristic(node, goal);
            case SearchAlgorithm.MovingTargetAdaptiveAStar:
                return g + GetAdaptiveHeuristic(node, goal);
            case SearchAlgorithm.AStar:
            default:
                return g + GetBaseHeuristic(node, goal);
        }
    }

    float GetAdaptiveHeuristic(RoadGraphNode node, RoadGraphNode goal)
    {
        float baseH = GetBaseHeuristic(node, goal);
        if (_mtaHeuristic.TryGetValue(node, out float cachedH))
            return Mathf.Max(baseH, cachedH);
        return baseH;
    }

    // --- D* Lite Implementation ---

    List<RoadGraphNode> FindPathDStarLite(RoadGraphNode start, RoadGraphNode goal)
    {
        if (recordStats && SearchStatsDebugger.Instance != null)
            SearchStatsDebugger.Instance.StartSearchTimer();
        _searchTimer.Restart();

        if (!_dStarInitialized || _dStarGoal != goal)
        {
            _dStarInitialized = true;
            _dStarGoal = goal;
            _dStarStart = start;
            _dStarLastStart = start;
            _dStarKm = 0f;

            _dStarG.Clear();
            _dStarRhs.Clear();
            _dStarOpen.Clear();

            _dStarRhs[goal] = 0f;
            _dStarOpen[goal] = DStarCalculateKey(goal);
        }
        else
        {
            if (_dStarLastStart != null && _dStarLastStart != start)
            {
                _dStarKm += GetBaseHeuristic(_dStarLastStart, start);
                _dStarLastStart = start;
            }
            _dStarStart = start;
        }

        int nodesExpanded = DStarComputeShortestPath();

        if (float.IsPositiveInfinity(GetDStarG(start)) && float.IsPositiveInfinity(GetDStarRhs(start)))
        {
            _searchTimer.Stop();
            RecordLocalMetrics(_searchTimer.Elapsed.TotalMilliseconds, nodesExpanded, null);
            if (recordStats && SearchStatsDebugger.Instance != null)
                SearchStatsDebugger.Instance.StopSearchTimer("D* Lite (No Path)", nodesExpanded, 0);
            return new List<RoadGraphNode>();
        }

        // Reconstruct path by following steepest g-cost descent from start to goal
        List<RoadGraphNode> path = new List<RoadGraphNode> { start };
        HashSet<RoadGraphNode> visitedInPath = new HashSet<RoadGraphNode> { start };
        RoadGraphNode curr = start;
        int maxSteps = Mathf.Max(city != null ? city.allRoadNodes.Count + 1 : 500, _dStarG.Count + 1);

        while (curr != goal && path.Count < maxSteps)
        {
            RoadGraphNode bestNext = null;
            float bestCost = float.PositiveInfinity;

            foreach (RoadGraphNode neighbor in curr.neighbors)
            {
                if (neighbor == null) continue;
                float gNext = GetDStarG(neighbor);
                if (float.IsPositiveInfinity(gNext)) continue;

                float stepCost = Vector3.Distance(curr.WorldPosition, neighbor.WorldPosition) + gNext;
                if (stepCost < bestCost)
                {
                    bestCost = stepCost;
                    bestNext = neighbor;
                }
            }

            if (bestNext == null || visitedInPath.Contains(bestNext))
                break;

            visitedInPath.Add(bestNext);
            path.Add(bestNext);
            curr = bestNext;
        }

        _searchTimer.Stop();
        RecordLocalMetrics(_searchTimer.Elapsed.TotalMilliseconds, nodesExpanded, path);
        if (recordStats && SearchStatsDebugger.Instance != null)
            SearchStatsDebugger.Instance.StopSearchTimer(GetAlgorithmLabel(), nodesExpanded, path.Count);

        return path;
    }

    int DStarComputeShortestPath()
    {
        int expanded = 0;

        while (_dStarOpen.Count > 0)
        {
            RoadGraphNode u = GetTopDStarNode(out Vector2 kOld);
            Vector2 kStart = DStarCalculateKey(_dStarStart);

            if (CompareDStarKeys(kOld, kStart) >= 0 &&
                Mathf.Approximately(GetDStarRhs(_dStarStart), GetDStarG(_dStarStart)) &&
                !float.IsPositiveInfinity(GetDStarG(_dStarStart)))
            {
                break;
            }

            _dStarOpen.Remove(u);
            Vector2 kNew = DStarCalculateKey(u);
            float gU = GetDStarG(u);
            float rhsU = GetDStarRhs(u);

            if (CompareDStarKeys(kOld, kNew) < 0)
            {
                _dStarOpen[u] = kNew;
            }
            else if (gU > rhsU)
            {
                _dStarG[u] = rhsU;
                expanded++;
                foreach (RoadGraphNode pred in u.neighbors)
                {
                    if (pred != null)
                        DStarUpdateVertex(pred);
                }
            }
            else
            {
                _dStarG[u] = float.PositiveInfinity;
                expanded++;
                DStarUpdateVertex(u);
                foreach (RoadGraphNode pred in u.neighbors)
                {
                    if (pred != null)
                        DStarUpdateVertex(pred);
                }
            }
        }

        return expanded;
    }

    void DStarUpdateVertex(RoadGraphNode u)
    {
        if (u != _dStarGoal)
        {
            float minRhs = float.PositiveInfinity;
            foreach (RoadGraphNode succ in u.neighbors)
            {
                if (succ == null) continue;
                float gSucc = GetDStarG(succ);
                if (float.IsPositiveInfinity(gSucc)) continue;

                float candidate = Vector3.Distance(u.WorldPosition, succ.WorldPosition) + gSucc;
                if (candidate < minRhs)
                    minRhs = candidate;
            }
            _dStarRhs[u] = minRhs;
        }

        if (_dStarOpen.ContainsKey(u))
            _dStarOpen.Remove(u);

        float g = GetDStarG(u);
        float rhs = GetDStarRhs(u);
        if (g != rhs && !Mathf.Approximately(g, rhs))
        {
            _dStarOpen[u] = DStarCalculateKey(u);
        }
    }

    Vector2 DStarCalculateKey(RoadGraphNode s)
    {
        float minVal = Mathf.Min(GetDStarG(s), GetDStarRhs(s));
        if (float.IsPositiveInfinity(minVal))
            return new Vector2(float.PositiveInfinity, float.PositiveInfinity);

        float h = _dStarStart != null ? GetBaseHeuristic(_dStarStart, s) : 0f;
        return new Vector2(minVal + h + _dStarKm, minVal);
    }

    RoadGraphNode GetTopDStarNode(out Vector2 bestKey)
    {
        RoadGraphNode bestNode = null;
        bestKey = new Vector2(float.PositiveInfinity, float.PositiveInfinity);

        foreach (KeyValuePair<RoadGraphNode, Vector2> kvp in _dStarOpen)
        {
            if (bestNode == null || CompareDStarKeys(kvp.Value, bestKey) < 0)
            {
                bestNode = kvp.Key;
                bestKey = kvp.Value;
            }
        }
        return bestNode;
    }

    int CompareDStarKeys(Vector2 a, Vector2 b)
    {
        if (Mathf.Abs(a.x - b.x) > 0.0001f)
            return a.x.CompareTo(b.x);
        return a.y.CompareTo(b.y);
    }

    float GetDStarG(RoadGraphNode n)
    {
        if (n != null && _dStarG.TryGetValue(n, out float val))
            return val;
        return float.PositiveInfinity;
    }

    float GetDStarRhs(RoadGraphNode n)
    {
        if (n != null && _dStarRhs.TryGetValue(n, out float val))
            return val;
        return float.PositiveInfinity;
    }

    // --- Shared Helpers ---

    float GetBaseHeuristic(RoadGraphNode a, RoadGraphNode b)
    {
        return Mathf.Abs(a.WorldPosition.x - b.WorldPosition.x) + Mathf.Abs(a.WorldPosition.z - b.WorldPosition.z);
    }

    public string GetAlgorithmLabel()
    {
        switch (algorithm)
        {
            case SearchAlgorithm.Dijkstra:
                return "Dijkstra (UCS)";
            case SearchAlgorithm.GreedyBestFirst:
                return "Greedy Best-First";
            case SearchAlgorithm.MovingTargetAdaptiveAStar:
                return "MTA* (Adaptive A*)";
            case SearchAlgorithm.DStarLite:
                return "D* Lite";
            case SearchAlgorithm.AStar:
            default:
                return "A*";
        }
    }

    void RecordLocalMetrics(double elapsedMs, int nodesExpanded, List<RoadGraphNode> path)
    {
        LastSearchTimeMs = elapsedMs;
        LastNodesExpanded = nodesExpanded;
        LastPathLength = path != null ? path.Count : 0;
        LastPathCost = ComputePathCost(path);
    }

    public static float ComputePathCost(List<RoadGraphNode> path)
    {
        if (path == null || path.Count < 2) return 0f;
        float cost = 0f;
        for (int i = 0; i < path.Count - 1; i++)
        {
            if (path[i] != null && path[i + 1] != null)
            {
                cost += Vector3.Distance(path[i].WorldPosition, path[i + 1].WorldPosition);
            }
        }
        return cost;
    }

    List<RoadGraphNode> ReconstructPath(Dictionary<RoadGraphNode, RoadGraphNode> cameFrom, RoadGraphNode current)
    {
        List<RoadGraphNode> path = new List<RoadGraphNode> { current };
        while (cameFrom.ContainsKey(current))
        {
            current = cameFrom[current];
            path.Add(current);
        }
        path.Reverse();
        return path;
    }

    void OnDrawGizmos()
    {
        if (currentPath == null) return;
        Gizmos.color = Color.red;
        for (int i = 0; i < currentPath.Count - 1; i++)
        {
            if (currentPath[i] != null && currentPath[i + 1] != null)
            {
                Vector3 a = currentPath[i].WorldPosition + Vector3.up * 0.5f;
                Vector3 b = currentPath[i + 1].WorldPosition + Vector3.up * 0.5f;
                Gizmos.DrawLine(a, b);
            }
        }
    }
}
