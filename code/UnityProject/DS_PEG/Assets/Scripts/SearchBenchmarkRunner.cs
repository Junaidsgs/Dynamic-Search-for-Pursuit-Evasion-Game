using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// Automated paired benchmark runner for all 5 search algorithms in AStarPathfinder.
// Generates reproducible WFC road graphs across multiple grid sizes and seeds,
// runs 3 scenarios (static_single_shot, moving_agent, moving_target), and exports CSV files.
public class SearchBenchmarkRunner : MonoBehaviour
{
    [Header("References")]
    public WFCCityGenerator city;

    [Header("Benchmark Grid & Seed Settings")]
    public int[] gridSizes = new int[] { 15, 25, 35 };
    [Min(1)] public int seedsPerGridSize = 15;
    public int baseSeed = 1000;
    [Min(1)] public int staticPairsPerCity = 5;
    [Min(0)] public int benchmarkBorderSize = 1;
    [Min(5)] public int wfcMaxAttempts = 30;

    [Header("Pathfinder & Simulation Settings")]
    [Min(0.1f)] public float agentMoveSpeed = 3.5f;
    [Min(10)] public int maxEpisodeSteps = 250;
    [Tooltip("In moving_target mode, Evader advances 1 road node every N pursuer steps.")]
    [Min(1)] public int evaderMoveInterval = 2;

    [Header("Execution & Output")]
    public bool runOnStart = false;
    public string outputFolder = "Benchmarks";
    public string episodesCsvName = "benchmark_episodes.csv";
    public string stepsCsvName = "benchmark_steps.csv";

    private static readonly AStarPathfinder.SearchAlgorithm[] AllAlgorithms = new AStarPathfinder.SearchAlgorithm[]
    {
        AStarPathfinder.SearchAlgorithm.AStar,
        AStarPathfinder.SearchAlgorithm.Dijkstra,
        AStarPathfinder.SearchAlgorithm.GreedyBestFirst,
        AStarPathfinder.SearchAlgorithm.MovingTargetAdaptiveAStar,
        AStarPathfinder.SearchAlgorithm.DStarLite
    };

    void Start()
    {
        if (runOnStart)
        {
            RunAllBenchmarks();
        }
    }

    [ContextMenu("Run All Benchmarks")]
    public void RunAllBenchmarks()
    {
        if (city == null)
        {
            city = FindFirstObjectByType<WFCCityGenerator>();
        }

        if (city == null)
        {
            Debug.LogError("[SearchBenchmarkRunner] No WFCCityGenerator found in scene.");
            return;
        }

        string dirPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", outputFolder));
        Directory.CreateDirectory(dirPath);

        string episodesPath = Path.Combine(dirPath, episodesCsvName);
        string stepsPath = Path.Combine(dirPath, stepsCsvName);

        StringBuilder episodesCsv = new StringBuilder(1024 * 256);
        StringBuilder stepsCsv = new StringBuilder(1024 * 512);

        episodesCsv.AppendLine(
            "scenario,grid_size,seed,trial_id,road_nodes,algorithm,repath_count," +
            "total_search_time_ms,mean_search_time_ms,first_search_time_ms," +
            "total_nodes_expanded,mean_nodes_expanded,first_nodes_expanded," +
            "initial_path_length,initial_path_cost,total_distance,travel_time_sec," +
            "steps_to_reach,reached_goal");

        stepsCsv.AppendLine(
            "scenario,grid_size,seed,algorithm,step,search_time_ms,nodes_expanded," +
            "path_length,path_cost,goal_moved");

        GameObject runnerObj = new GameObject("__BenchmarkPathfinderTemp");
        runnerObj.hideFlags = HideFlags.HideAndDontSave;
        AStarPathfinder pathfinder = runnerObj.AddComponent<AStarPathfinder>();
        pathfinder.city = city;
        pathfinder.recordStats = false;
        pathfinder.moveSpeed = agentMoveSpeed;

        bool warmedUp = false;
        int totalCitiesTested = 0;
        int totalEpisodesWritten = 0;
        System.Diagnostics.Stopwatch totalWatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            for (int gIdx = 0; gIdx < gridSizes.Length; gIdx++)
            {
                int size = Mathf.Max(8, gridSizes[gIdx]);
                int border = Mathf.Clamp(benchmarkBorderSize, 0, (size - 4) / 2);

                for (int s = 0; s < seedsPerGridSize; s++)
                {
                    int seed = baseSeed + gIdx * 1000 + s;
                    GameObject tempGraphRoot = null;

                    try
                    {
                        List<RoadGraphNode> nodes = city.GenerateBenchmarkRoadGraph(
                            size, size, border, seed, wfcMaxAttempts, out tempGraphRoot);

                        if (nodes == null || nodes.Count < 8)
                        {
                            Debug.LogWarning($"[SearchBenchmarkRunner] Skipping {size}x{size} seed={seed}: too few road nodes ({nodes?.Count ?? 0}).");
                            continue;
                        }

                        totalCitiesTested++;
                        System.Random rng = new System.Random(seed * 7919 + size * 101);

                        // Warm up C# JIT once across all 6 algorithms before collecting timing data
                        if (!warmedUp)
                        {
                            RoadGraphNode wStart = nodes[0];
                            RoadGraphNode wGoal = FindFarthestNode(wStart, nodes);
                            for (int a = 0; a < AllAlgorithms.Length; a++)
                            {
                                pathfinder.algorithm = AllAlgorithms[a];
                                pathfinder.ResetSearchState();
                                pathfinder.FindPath(wStart, wGoal);
                            }
                            warmedUp = true;
                        }

                        // --- Scenario 1: Static Single-Shot Queries ---
                        for (int pairIdx = 0; pairIdx < staticPairsPerCity; pairIdx++)
                        {
                            PickSeparatedPair(nodes, rng, size, out RoadGraphNode startNode, out RoadGraphNode goalNode);
                            int algoOffset = (seed + pairIdx) % AllAlgorithms.Length;

                            for (int k = 0; k < AllAlgorithms.Length; k++)
                            {
                                AStarPathfinder.SearchAlgorithm algo = AllAlgorithms[(k + algoOffset) % AllAlgorithms.Length];
                                pathfinder.algorithm = algo;
                                pathfinder.ResetSearchState();

                                List<RoadGraphNode> path = pathfinder.FindPath(startNode, goalNode);
                                bool reached = path != null && path.Count > 0 && path[path.Count - 1] == goalNode;
                                float pathCost = pathfinder.LastPathCost;
                                float travelTimeSec = pathCost / Mathf.Max(0.01f, agentMoveSpeed);
                                int stepsToReach = path != null && path.Count > 0 ? path.Count - 1 : 0;

                                AppendEpisodeRow(
                                    episodesCsv,
                                    "static_single_shot", size, seed, pairIdx, nodes.Count,
                                    pathfinder.GetAlgorithmLabel(),
                                    1,
                                    pathfinder.LastSearchTimeMs, pathfinder.LastSearchTimeMs, pathfinder.LastSearchTimeMs,
                                    pathfinder.LastNodesExpanded, pathfinder.LastNodesExpanded, pathfinder.LastNodesExpanded,
                                    pathfinder.LastPathLength, pathCost, pathCost, travelTimeSec,
                                    stepsToReach, reached);
                                totalEpisodesWritten++;
                            }
                        }

                        // --- Scenario 2: Moving Agent toward Stationary Goal ---
                        {
                            RoadGraphNode startNode = nodes[rng.Next(nodes.Count)];
                            RoadGraphNode goalNode = FindFarthestNode(startNode, nodes);
                            int algoOffset = (seed + 1) % AllAlgorithms.Length;

                            for (int k = 0; k < AllAlgorithms.Length; k++)
                            {
                                AStarPathfinder.SearchAlgorithm algo = AllAlgorithms[(k + algoOffset) % AllAlgorithms.Length];
                                RunMovingAgentEpisode(
                                    pathfinder, algo, size, seed, nodes.Count,
                                    startNode, goalNode, episodesCsv, stepsCsv);
                                totalEpisodesWritten++;
                            }
                        }

                        // --- Scenario 3: Moving Target Pursuit (Pursuer chases Evader) ---
                        {
                            RoadGraphNode pursuerStart = nodes[rng.Next(nodes.Count)];
                            RoadGraphNode evaderStart = FindFarthestNode(pursuerStart, nodes);
                            List<RoadGraphNode> evaderTrajectory = BuildEvaderTrajectory(evaderStart, nodes, rng, maxEpisodeSteps + 4);
                            int algoOffset = (seed + 2) % AllAlgorithms.Length;

                            for (int k = 0; k < AllAlgorithms.Length; k++)
                            {
                                AStarPathfinder.SearchAlgorithm algo = AllAlgorithms[(k + algoOffset) % AllAlgorithms.Length];
                                RunMovingTargetEpisode(
                                    pathfinder, algo, size, seed, nodes.Count,
                                    pursuerStart, evaderTrajectory, episodesCsv, stepsCsv);
                                totalEpisodesWritten++;
                            }
                        }
                    }
                    finally
                    {
                        if (tempGraphRoot != null)
                        {
                            DestroyImmediate(tempGraphRoot);
                        }
                    }
                }
            }
        }
        finally
        {
            DestroyImmediate(runnerObj);
        }

        File.WriteAllText(episodesPath, episodesCsv.ToString(), Encoding.UTF8);
        File.WriteAllText(stepsPath, stepsCsv.ToString(), Encoding.UTF8);
        totalWatch.Stop();

        Debug.Log(
            $"[SearchBenchmarkRunner] Done in {totalWatch.Elapsed.TotalSeconds:F2}s | " +
            $"Cities: {totalCitiesTested} | Episodes: {totalEpisodesWritten}\n" +
            $"Episodes CSV: {episodesPath}\n" +
            $"Steps CSV:    {stepsPath}");
    }

    void RunMovingAgentEpisode(
        AStarPathfinder pathfinder,
        AStarPathfinder.SearchAlgorithm algo,
        int gridSize,
        int seed,
        int roadNodeCount,
        RoadGraphNode startNode,
        RoadGraphNode goalNode,
        StringBuilder episodesCsv,
        StringBuilder stepsCsv)
    {
        pathfinder.algorithm = algo;
        pathfinder.ResetSearchState();
        string algoLabel = pathfinder.GetAlgorithmLabel();

        RoadGraphNode curr = startNode;
        int step = 0;
        double totalSearchMs = 0.0;
        double firstSearchMs = 0.0;
        int totalExpanded = 0;
        int firstExpanded = 0;
        int initPathLen = 0;
        float initPathCost = 0f;
        float totalDistance = 0f;

        while (curr != goalNode && step < maxEpisodeSteps)
        {
            step++;
            List<RoadGraphNode> path = pathfinder.FindPath(curr, goalNode);

            double searchMs = pathfinder.LastSearchTimeMs;
            int expanded = pathfinder.LastNodesExpanded;
            int pathLen = pathfinder.LastPathLength;
            float pathCost = pathfinder.LastPathCost;

            totalSearchMs += searchMs;
            totalExpanded += expanded;
            if (step == 1)
            {
                firstSearchMs = searchMs;
                firstExpanded = expanded;
                initPathLen = pathLen;
                initPathCost = pathCost;
            }

            AppendStepRow(stepsCsv, "moving_agent", gridSize, seed, algoLabel, step, searchMs, expanded, pathLen, pathCost, false);

            if (path == null || path.Count < 2)
                break;

            RoadGraphNode next = path[1];
            totalDistance += Vector3.Distance(curr.WorldPosition, next.WorldPosition);
            curr = next;
        }

        bool reached = curr == goalNode;
        double meanSearchMs = step > 0 ? totalSearchMs / step : 0.0;
        double meanExpanded = step > 0 ? (double)totalExpanded / step : 0.0;
        float travelTimeSec = totalDistance / Mathf.Max(0.01f, agentMoveSpeed);

        AppendEpisodeRow(
            episodesCsv,
            "moving_agent", gridSize, seed, 0, roadNodeCount, algoLabel,
            step, totalSearchMs, meanSearchMs, firstSearchMs,
            totalExpanded, meanExpanded, firstExpanded,
            initPathLen, initPathCost, totalDistance, travelTimeSec,
            step, reached);
    }

    void RunMovingTargetEpisode(
        AStarPathfinder pathfinder,
        AStarPathfinder.SearchAlgorithm algo,
        int gridSize,
        int seed,
        int roadNodeCount,
        RoadGraphNode pursuerStart,
        List<RoadGraphNode> evaderTrajectory,
        StringBuilder episodesCsv,
        StringBuilder stepsCsv)
    {
        pathfinder.algorithm = algo;
        pathfinder.ResetSearchState();
        string algoLabel = pathfinder.GetAlgorithmLabel();

        RoadGraphNode pursuer = pursuerStart;
        int evaderIdx = 0;
        RoadGraphNode evader = evaderTrajectory[0];
        RoadGraphNode prevEvader = evader;

        int step = 0;
        double totalSearchMs = 0.0;
        double firstSearchMs = 0.0;
        int totalExpanded = 0;
        int firstExpanded = 0;
        int initPathLen = 0;
        float initPathCost = 0f;
        float totalDistance = 0f;
        bool captured = pursuer == evader;
        int moveInterval = Mathf.Max(1, evaderMoveInterval);

        while (!captured && step < maxEpisodeSteps)
        {
            step++;
            bool goalMoved = step > 1 && evader != prevEvader;
            prevEvader = evader;

            List<RoadGraphNode> path = pathfinder.FindPath(pursuer, evader);

            double searchMs = pathfinder.LastSearchTimeMs;
            int expanded = pathfinder.LastNodesExpanded;
            int pathLen = pathfinder.LastPathLength;
            float pathCost = pathfinder.LastPathCost;

            totalSearchMs += searchMs;
            totalExpanded += expanded;
            if (step == 1)
            {
                firstSearchMs = searchMs;
                firstExpanded = expanded;
                initPathLen = pathLen;
                initPathCost = pathCost;
            }

            AppendStepRow(stepsCsv, "moving_target", gridSize, seed, algoLabel, step, searchMs, expanded, pathLen, pathCost, goalMoved);

            if (path == null || path.Count < 2)
                break;

            RoadGraphNode nextPursuer = path[1];
            totalDistance += Vector3.Distance(pursuer.WorldPosition, nextPursuer.WorldPosition);
            pursuer = nextPursuer;

            if (pursuer == evader)
            {
                captured = true;
                break;
            }

            if (step % moveInterval == 0 && evaderIdx + 1 < evaderTrajectory.Count)
            {
                evaderIdx++;
                evader = evaderTrajectory[evaderIdx];
                if (pursuer == evader)
                {
                    captured = true;
                    break;
                }
            }
        }

        double meanSearchMs = step > 0 ? totalSearchMs / step : 0.0;
        double meanExpanded = step > 0 ? (double)totalExpanded / step : 0.0;
        float travelTimeSec = totalDistance / Mathf.Max(0.01f, agentMoveSpeed);

        AppendEpisodeRow(
            episodesCsv,
            "moving_target", gridSize, seed, 0, roadNodeCount, algoLabel,
            step, totalSearchMs, meanSearchMs, firstSearchMs,
            totalExpanded, meanExpanded, firstExpanded,
            initPathLen, initPathCost, totalDistance, travelTimeSec,
            step, captured);
    }

    // --- Deterministic Pair & Trajectory Helpers ---

    void PickSeparatedPair(List<RoadGraphNode> nodes, System.Random rng, int gridSize, out RoadGraphNode start, out RoadGraphNode goal)
    {
        start = nodes[rng.Next(nodes.Count)];
        int minGridDist = Mathf.Max(3, gridSize / 3);

        RoadGraphNode bestGoal = nodes[0];
        int bestDist = -1;

        for (int attempt = 0; attempt < 25; attempt++)
        {
            RoadGraphNode candidate = nodes[rng.Next(nodes.Count)];
            if (candidate == start) continue;

            int manhattan = Mathf.Abs(start.gridPos.x - candidate.gridPos.x) + Mathf.Abs(start.gridPos.y - candidate.gridPos.y);
            if (manhattan >= minGridDist)
            {
                goal = candidate;
                return;
            }

            if (manhattan > bestDist)
            {
                bestDist = manhattan;
                bestGoal = candidate;
            }
        }

        goal = bestGoal != start ? bestGoal : FindFarthestNode(start, nodes);
    }

    RoadGraphNode FindFarthestNode(RoadGraphNode start, List<RoadGraphNode> nodes)
    {
        Queue<RoadGraphNode> queue = new Queue<RoadGraphNode>();
        HashSet<RoadGraphNode> visited = new HashSet<RoadGraphNode> { start };
        queue.Enqueue(start);

        RoadGraphNode farthest = start;
        while (queue.Count > 0)
        {
            RoadGraphNode curr = queue.Dequeue();
            farthest = curr;

            foreach (RoadGraphNode neighbor in curr.neighbors)
            {
                if (neighbor != null && visited.Add(neighbor))
                {
                    queue.Enqueue(neighbor);
                }
            }
        }

        return farthest;
    }

    List<RoadGraphNode> BuildEvaderTrajectory(RoadGraphNode start, List<RoadGraphNode> nodes, System.Random rng, int minSteps)
    {
        List<RoadGraphNode> trajectory = new List<RoadGraphNode> { start };
        RoadGraphNode curr = start;

        while (trajectory.Count < minSteps)
        {
            RoadGraphNode waypoint = nodes[rng.Next(nodes.Count)];
            if (waypoint == curr && nodes.Count > 1)
                waypoint = FindFarthestNode(curr, nodes);

            List<RoadGraphNode> segment = ComputeBfsShortestPath(curr, waypoint);
            if (segment.Count < 2)
                break;

            for (int i = 1; i < segment.Count && trajectory.Count < minSteps; i++)
            {
                trajectory.Add(segment[i]);
            }
            curr = trajectory[trajectory.Count - 1];
        }

        return trajectory;
    }

    List<RoadGraphNode> ComputeBfsShortestPath(RoadGraphNode start, RoadGraphNode goal)
    {
        Queue<RoadGraphNode> queue = new Queue<RoadGraphNode>();
        Dictionary<RoadGraphNode, RoadGraphNode> cameFrom = new Dictionary<RoadGraphNode, RoadGraphNode>();
        HashSet<RoadGraphNode> visited = new HashSet<RoadGraphNode> { start };
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            RoadGraphNode curr = queue.Dequeue();
            if (curr == goal)
            {
                List<RoadGraphNode> path = new List<RoadGraphNode> { curr };
                while (cameFrom.TryGetValue(curr, out RoadGraphNode prev))
                {
                    curr = prev;
                    path.Add(curr);
                }
                path.Reverse();
                return path;
            }

            foreach (RoadGraphNode neighbor in curr.neighbors)
            {
                if (neighbor != null && visited.Add(neighbor))
                {
                    cameFrom[neighbor] = curr;
                    queue.Enqueue(neighbor);
                }
            }
        }

        return new List<RoadGraphNode> { start };
    }

    // --- CSV Formatting Helpers ---

    static void AppendEpisodeRow(
        StringBuilder sb,
        string scenario, int gridSize, int seed, int trialId, int roadNodes, string algorithm,
        int repathCount, double totalSearchMs, double meanSearchMs, double firstSearchMs,
        int totalExpanded, double meanExpanded, int firstExpanded,
        int initPathLen, float initPathCost, float totalDistance, float travelTimeSec,
        int stepsToReach, bool reachedGoal)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        sb.Append(scenario).Append(',')
          .Append(gridSize).Append(',')
          .Append(seed).Append(',')
          .Append(trialId).Append(',')
          .Append(roadNodes).Append(',')
          .Append(EscapeCsv(algorithm)).Append(',')
          .Append(repathCount).Append(',')
          .Append(totalSearchMs.ToString("F6", inv)).Append(',')
          .Append(meanSearchMs.ToString("F6", inv)).Append(',')
          .Append(firstSearchMs.ToString("F6", inv)).Append(',')
          .Append(totalExpanded).Append(',')
          .Append(meanExpanded.ToString("F3", inv)).Append(',')
          .Append(firstExpanded).Append(',')
          .Append(initPathLen).Append(',')
          .Append(initPathCost.ToString("F4", inv)).Append(',')
          .Append(totalDistance.ToString("F4", inv)).Append(',')
          .Append(travelTimeSec.ToString("F4", inv)).Append(',')
          .Append(stepsToReach).Append(',')
          .Append(reachedGoal ? 1 : 0)
          .AppendLine();
    }

    static void AppendStepRow(
        StringBuilder sb,
        string scenario, int gridSize, int seed, string algorithm,
        int step, double searchMs, int expanded, int pathLen, float pathCost, bool goalMoved)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        sb.Append(scenario).Append(',')
          .Append(gridSize).Append(',')
          .Append(seed).Append(',')
          .Append(EscapeCsv(algorithm)).Append(',')
          .Append(step).Append(',')
          .Append(searchMs.ToString("F6", inv)).Append(',')
          .Append(expanded).Append(',')
          .Append(pathLen).Append(',')
          .Append(pathCost.ToString("F4", inv)).Append(',')
          .Append(goalMoved ? 1 : 0)
          .AppendLine();
    }

    static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Contains(",") || value.Contains("\"") || value.Contains("\n"))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}
