using System;
using System.Collections.Generic;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
#endif

// Manages Pursuit-Evasion match rules: capture/escape/timeout detection, fair minimum-distance spawning,
// round resets, win-rate tracking, and a live HUD (positioned top-right so it does not overlap SearchStatsDebugger).
public class PursuitEvasionManager : MonoBehaviour
{
    public enum MatchState
    {
        WaitingForCity = 0,
        Playing = 1,
        PursuerWon = 2,
        EvaderEscaped = 3,
        TimeoutEvaderSurvived = 4
    }

    [Header("References")]
    public WFCCityGenerator city;
    public Transform pursuer;
    public Transform evader;
    public Transform goal;

    [Header("Match Rules")]
    [Min(0.2f)] public float captureDistance = 1.0f;
    [Min(0.2f)] public float goalReachDistance = 1.0f;
    [Tooltip("If false, Goal escape is disabled (pure survival until capture or timeout).")]
    public bool enableGoalEscape = true;
    [Min(5f)] public float maxRoundTime = 45f;

    [Header("Fair Spawning")]
    public bool enforceFairSpawns = true;
    [Min(1)] public int minPursuerEvaderHops = 5;
    [Min(1)] public int minEvaderGoalHops = 5;

    [Header("Round Loop")]
    public bool autoRestartRounds = true;
    [Min(0f)] public float roundEndDelay = 2.0f;
    [Tooltip("Regenerate a fresh WFC city on every new round.")]
    public bool regenerateCityEachRound = false;
    public bool showHUD = true;
    public bool logRoundResults = true;

    [Header("Live Stats (Read-Only)")]
    public MatchState state = MatchState.WaitingForCity;
    public int roundNumber = 0;
    public float roundElapsedTime = 0f;
    public int pursuerWins = 0;
    public int evaderEscapes = 0;
    public int evaderTimeouts = 0;
    public float averageCaptureTime = 0f;
    public float averageEscapeTime = 0f;

    public event Action<MatchState, float> OnRoundEnded;
    public event Action OnRoundStarted;

    private float _endTimer = 0f;
    private float _cumulativeCaptureTime = 0f;
    private float _cumulativeEscapeTime = 0f;
    private AStarPathfinder _pursuerPathfinder;
    private EvaderAI _evaderAI;
    private AStarPathfinder _evaderLegacyPathfinder;

    void Start()
    {
        ResolveReferences();
        // Wait 1 frame if WFCCityGenerator hasn't finished Start() yet
        if (city != null && city.allRoadNodes.Count > 0)
        {
            BeginRound(regenerateCity: false);
        }
    }

    void Update()
    {
        ResolveReferences();

        if (state == MatchState.WaitingForCity)
        {
            if (city != null && city.allRoadNodes.Count > 0)
            {
                BeginRound(regenerateCity: false);
            }
            return;
        }

        // While Game Over overlay is active, let GameOverSceneManager handle restart hotkeys
        if (GameOverSceneManager.Instance != null && GameOverSceneManager.Instance.IsGameOver)
            return;

        // Manual shortcuts: R = restart round on same city, G = regenerate city & restart round
        if (WasRestartPressed())
        {
            BeginRound(regenerateCity: false);
            return;
        }
        if (WasNewCityPressed())
        {
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
            return;
        }

        if (state == MatchState.Playing)
        {
            roundElapsedTime += Time.deltaTime;
            CheckWinConditions();
        }
        else if (autoRestartRounds)
        {
            _endTimer += Time.deltaTime;
            if (_endTimer >= roundEndDelay)
            {
                BeginRound(regenerateCity: regenerateCityEachRound);
            }
        }
    }

    void CheckWinConditions()
    {
        if (pursuer == null || evader == null) return;

        float distPE = HorizontalDistance(pursuer.position, evader.position);
        if (distPE <= captureDistance)
        {
            EndRound(MatchState.PursuerWon);
            return;
        }

        if (enableGoalEscape && goal != null)
        {
            float distEG = HorizontalDistance(evader.position, goal.position);
            if (distEG <= goalReachDistance)
            {
                EndRound(MatchState.EvaderEscaped);
                return;
            }
        }

        if (roundElapsedTime >= maxRoundTime)
        {
            EndRound(MatchState.TimeoutEvaderSurvived);
        }
    }

    void EndRound(MatchState outcome)
    {
        state = outcome;
        _endTimer = 0f;
        SetAgentsPaused(true);

        if (outcome == MatchState.PursuerWon)
        {
            pursuerWins++;
            _cumulativeCaptureTime += roundElapsedTime;
            averageCaptureTime = _cumulativeCaptureTime / pursuerWins;
        }
        else if (outcome == MatchState.EvaderEscaped)
        {
            evaderEscapes++;
            _cumulativeEscapeTime += roundElapsedTime;
            averageEscapeTime = _cumulativeEscapeTime / evaderEscapes;
        }
        else if (outcome == MatchState.TimeoutEvaderSurvived)
        {
            evaderTimeouts++;
        }

        if (logRoundResults)
        {
            string pAlgo = _pursuerPathfinder != null ? _pursuerPathfinder.GetAlgorithmLabel() : "Unknown";
            string eStrat = _evaderAI != null ? _evaderAI.GetStrategyLabel() : "Legacy A*";
            Debug.Log($"[PEG Round {roundNumber}] {outcome} in {roundElapsedTime:F2}s | Pursuer: {pAlgo} vs Evader: {eStrat}");
        }

        OnRoundEnded?.Invoke(outcome, roundElapsedTime);
    }

    [ContextMenu("Start New Round")]
    public void StartNewRound()
    {
        BeginRound(regenerateCity: regenerateCityEachRound);
    }

    [ContextMenu("Reset Match Stats")]
    public void ResetMatchStats()
    {
        roundNumber = 0;
        pursuerWins = 0;
        evaderEscapes = 0;
        evaderTimeouts = 0;
        _cumulativeCaptureTime = 0f;
        _cumulativeEscapeTime = 0f;
        averageCaptureTime = 0f;
        averageEscapeTime = 0f;
    }

    public void BeginRound(bool regenerateCity)
    {
        ResolveReferences();
        if (city == null) return;

        if (regenerateCity)
        {
            city.GenerateCity();
        }

        if (city.allRoadNodes.Count == 0)
        {
            state = MatchState.WaitingForCity;
            return;
        }

        if (enforceFairSpawns)
        {
            PlaceAgentsFairly();
        }

        ResetAgents();
        SetAgentsPaused(false);

        roundNumber++;
        roundElapsedTime = 0f;
        _endTimer = 0f;
        state = MatchState.Playing;
        OnRoundStarted?.Invoke();
    }

    void PlaceAgentsFairly()
    {
        List<RoadGraphNode> mainNodes = city.GetLargestConnectedRoadGroup();
        if (mainNodes == null || mainNodes.Count < 3) return;

        RoadGraphNode bestP = mainNodes[0];
        RoadGraphNode bestE = mainNodes[1];
        RoadGraphNode bestG = mainNodes[2];
        int bestScore = -1;

        for (int attempt = 0; attempt < 40; attempt++)
        {
            RoadGraphNode eNode = mainNodes[UnityEngine.Random.Range(0, mainNodes.Count)];
            Dictionary<RoadGraphNode, int> distFromE = ComputeHopDistances(eNode);

            // Pick a Pursuer node at least minPursuerEvaderHops away from Evader
            RoadGraphNode pNode = PickNodeWithMinHops(mainNodes, distFromE, eNode, null, minPursuerEvaderHops);
            // Pick a Goal node at least minEvaderGoalHops away from Evader (and distinct from Pursuer)
            RoadGraphNode gNode = PickNodeWithMinHops(mainNodes, distFromE, eNode, pNode, minEvaderGoalHops);

            int hopsPE = distFromE.TryGetValue(pNode, out int dpe) ? dpe : 0;
            int hopsEG = distFromE.TryGetValue(gNode, out int deg) ? deg : 0;

            bool satisfies = hopsPE >= minPursuerEvaderHops && hopsEG >= minEvaderGoalHops;
            int score = Mathf.Min(hopsPE, minPursuerEvaderHops) * 10 + Mathf.Min(hopsEG, minEvaderGoalHops) * 10 + hopsPE + hopsEG;

            if (score > bestScore)
            {
                bestScore = score;
                bestP = pNode;
                bestE = eNode;
                bestG = gNode;
            }

            if (satisfies)
                break;
        }

        if (pursuer != null)
            pursuer.position = new Vector3(bestP.WorldPosition.x, pursuer.position.y, bestP.WorldPosition.z);
        if (evader != null)
            evader.position = new Vector3(bestE.WorldPosition.x, evader.position.y, bestE.WorldPosition.z);
        if (goal != null)
            goal.position = new Vector3(bestG.WorldPosition.x, goal.position.y, bestG.WorldPosition.z);
    }

    RoadGraphNode PickNodeWithMinHops(
        List<RoadGraphNode> nodes,
        Dictionary<RoadGraphNode, int> distFromSource,
        RoadGraphNode excludeA,
        RoadGraphNode excludeB,
        int minHops)
    {
        List<RoadGraphNode> valid = new List<RoadGraphNode>();
        RoadGraphNode farthest = nodes[0];
        int maxDist = -1;

        for (int i = 0; i < nodes.Count; i++)
        {
            RoadGraphNode n = nodes[i];
            if (n == null || n == excludeA || n == excludeB) continue;

            int d = distFromSource.TryGetValue(n, out int val) ? val : 0;
            if (d > maxDist)
            {
                maxDist = d;
                farthest = n;
            }
            if (d >= minHops)
            {
                valid.Add(n);
            }
        }

        if (valid.Count > 0)
            return valid[UnityEngine.Random.Range(0, valid.Count)];

        return farthest;
    }

    Dictionary<RoadGraphNode, int> ComputeHopDistances(RoadGraphNode source)
    {
        Dictionary<RoadGraphNode, int> dist = new Dictionary<RoadGraphNode, int>();
        if (source == null) return dist;

        Queue<RoadGraphNode> q = new Queue<RoadGraphNode>();
        dist[source] = 0;
        q.Enqueue(source);

        while (q.Count > 0)
        {
            RoadGraphNode curr = q.Dequeue();
            int nextD = dist[curr] + 1;
            foreach (RoadGraphNode nb in curr.neighbors)
            {
                if (nb != null && !dist.ContainsKey(nb))
                {
                    dist[nb] = nextD;
                    q.Enqueue(nb);
                }
            }
        }
        return dist;
    }

    void ResetAgents()
    {
        if (_pursuerPathfinder != null) _pursuerPathfinder.ResetSearchState();
        if (_evaderAI != null) _evaderAI.ResetEvaderState();
        if (_evaderLegacyPathfinder != null && _evaderLegacyPathfinder.enabled)
            _evaderLegacyPathfinder.ResetSearchState();
    }

    void SetAgentsPaused(bool paused)
    {
        if (_pursuerPathfinder != null) _pursuerPathfinder.isPaused = paused;
        if (_evaderAI != null) _evaderAI.isPaused = paused;
        if (_evaderLegacyPathfinder != null) _evaderLegacyPathfinder.isPaused = paused;
    }

    void ResolveReferences()
    {
        if (city == null)
            city = FindFirstObjectByType<WFCCityGenerator>();

        if (pursuer == null)
        {
            if (city != null && city.pursuer != null) pursuer = city.pursuer;
            else { GameObject p = GameObject.Find("Pursuer"); if (p != null) pursuer = p.transform; }
        }
        if (evader == null)
        {
            if (city != null && city.evader != null) evader = city.evader;
            else { GameObject e = GameObject.Find("Evader"); if (e != null) evader = e.transform; }
        }
        if (goal == null)
        {
            if (city != null && city.goal != null) goal = city.goal;
            else { GameObject g = GameObject.Find("Goal"); if (g != null) goal = g.transform; }
        }

        if (_pursuerPathfinder == null && pursuer != null)
            _pursuerPathfinder = pursuer.GetComponent<AStarPathfinder>();
        if (_evaderAI == null && evader != null)
            _evaderAI = evader.GetComponent<EvaderAI>();
        if (_evaderLegacyPathfinder == null && evader != null)
            _evaderLegacyPathfinder = evader.GetComponent<AStarPathfinder>();
    }

    static bool WasRestartPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.R);
#else
        return false;
#endif
    }

    static bool WasNewCityPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.G);
#else
        return false;
#endif
    }

    static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    void OnGUI()
    {
        if (!showHUD) return;

        float boxW = 315f;
        float boxH = 212f;
        float x = Screen.width - boxW - 10f;
        float y = 10f;

        GUI.Box(new Rect(x, y, boxW, boxH), $"Pursuit-Evasion Match (Round {roundNumber})");

        float lineY = y + 26f;
        float lx = x + 12f;
        float lw = boxW - 24f;

        string statusText;
        switch (state)
        {
            case MatchState.Playing:
                statusText = $"Status: IN PROGRESS ({roundElapsedTime:F1}s / {maxRoundTime:F0}s)";
                break;
            case MatchState.PursuerWon:
                statusText = $"Result: PURSUER CAPTURED ({roundElapsedTime:F2}s)";
                break;
            case MatchState.EvaderEscaped:
                statusText = $"Result: EVADER ESCAPED ({roundElapsedTime:F2}s)";
                break;
            case MatchState.TimeoutEvaderSurvived:
                statusText = $"Result: TIMEOUT - EVADER SURVIVED";
                break;
            default:
                statusText = "Status: Waiting for WFC city...";
                break;
        }

        string pLabel = _pursuerPathfinder != null ? _pursuerPathfinder.GetAlgorithmLabel() : "None";
        string eLabel = _evaderAI != null ? _evaderAI.GetStrategyLabel() : "Legacy Shortest Path";
        float distPE = (pursuer != null && evader != null) ? HorizontalDistance(pursuer.position, evader.position) : 0f;

        int completedRounds = pursuerWins + evaderEscapes + evaderTimeouts;
        int evaderTotalWins = evaderEscapes + evaderTimeouts;
        float pursuerRate = completedRounds > 0 ? (100f * pursuerWins / completedRounds) : 0f;
        float evaderRate = completedRounds > 0 ? (100f * evaderTotalWins / completedRounds) : 0f;

        GUI.Label(new Rect(lx, lineY, lw, 20), statusText); lineY += 20;
        GUI.Label(new Rect(lx, lineY, lw, 20), $"Pursuer: {pLabel}"); lineY += 20;
        GUI.Label(new Rect(lx, lineY, lw, 20), $"Evader:  {eLabel}"); lineY += 20;
        GUI.Label(new Rect(lx, lineY, lw, 20), $"Pursuer-Evader Distance: {distPE:F2}m"); lineY += 22;
        GUI.Label(new Rect(lx, lineY, lw, 20), $"Pursuer Wins: {pursuerWins} ({pursuerRate:F0}%) | Avg: {averageCaptureTime:F1}s"); lineY += 20;
        GUI.Label(new Rect(lx, lineY, lw, 20), $"Evader Wins:  {evaderTotalWins} ({evaderRate:F0}%) [Esc:{evaderEscapes} TO:{evaderTimeouts}]"); lineY += 24;

        float btnW = (lw - 8f) * 0.5f;
        if (GUI.Button(new Rect(lx, lineY, btnW, 24), "Restart [R]"))
        {
            BeginRound(regenerateCity: false);
        }
        if (GUI.Button(new Rect(lx + btnW + 8f, lineY, btnW, 24), "New City [G]"))
        {
            BeginRound(regenerateCity: true);
        }
    }
}
