using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public class WFCCityGenerator : MonoBehaviour
{
    // 3 Socket types so straight roads / corners force actual Pavement tiles on their curb sides:
    // - Pavement: edge of a Pavement tile (can touch Pavement or RoadCurb)
    // - RoadCurb: non-road side of a road tile (MUST touch Pavement, so two roads can't spawn side-by-side)
    // - RoadOpen: active road end (MUST touch another RoadOpen)
    public enum Socket
    {
        Pavement = 0,
        RoadCurb = 1,
        RoadOpen = 2
    }

    [System.Serializable]
    public class TileRule
    {
        public string name;
        public GameObject prefab;
        public bool isRoad;
        public bool canSpawnBuildings;
        public bool allowRotations = true;
        [Min(0.01f)] public float weight = 1f;

        [Header("Sockets at 0° Rotation")]
        public Socket north = Socket.Pavement; // +Z
        public Socket east = Socket.Pavement;  // +X
        public Socket south = Socket.Pavement; // -Z
        public Socket west = Socket.Pavement;  // -X
    }

    [System.Serializable]
    public class TileData
    {
        public string name;
        public GameObject prefab;
        public float yRotation;
        public bool isRoad;
        public bool isTurnOrJunction;
        public bool canSpawnBuildings;
        public float weight = 1f;
        // Sockets: [0]=North(+Z), [1]=East(+X), [2]=South(-Z), [3]=West(-X)
        public Socket[] sockets = new Socket[4];
    }

    public enum ShowcaseStage
    {
        Custom = 0,
        Stage1_Vanilla2Socket = 1,
        Stage2_ThreeSocketCurbsAndBorder = 2,
        Stage3_LayoutRules = 3,
        Stage4_SingleConnectedNetwork = 4,
        Stage5_FullPolishedCity = 5
    }

    [Header("Grid Settings")]
    public int gridWidth = 10;
    public int gridLength = 10;
    public int borderSize = 1;
    public int borderRuleIndex = 0;
    public float tileSize = 2.0f;

    [Header("Road Layout Quality Rules")]
    [Tooltip("When true, simulates vanilla 2-socket WFC where road curbs can touch side-by-side without pavement.")]
    public bool allowCurbToCurbContact = false;
    [Tooltip("Prevents RoadOpen sockets from pointing off the map boundary when borderSize == 0.")]
    public bool blockRoadOpenAtMapEdge = true;
    [Tooltip("Forces at least one Straight road tile between any two Corners/Junctions so 4-corner circles cannot form and every block has Pavement in the middle.")]
    public bool requireStraightBetweenTurns = true;
    [Tooltip("Prevents any 2x2 square of cells from all being road tiles.")]
    public bool prevent2x2RoadBlocks = true;
    [Tooltip("Ensures all roads belong to a single connected road network with no isolated dead loops.")]
    public bool ensureSingleConnectedRoadNetwork = true;
    [Min(1)] public int minRoadTiles = 20;

    [Header("WFC Tile Rules")]
    public List<TileRule> tileRules = new List<TileRule>();

    [Header("Building Props (Spawned on tiles with canSpawnBuildings)")]
    public GameObject[] buildingPrefabs;
    [Range(0f, 1f)] public float buildingSpawnChance = 0.6f;
    [Tooltip("Guarantees buildings spawn on Pavement tiles enclosed by roads or tucked inside road corners so blocks are never empty in the middle.")]
    public bool alwaysFillInteriorBlocks = true;
    [Tooltip("Rotates buildings to face an adjacent (or nearest) road tile instead of a random 90-degree angle.")]
    public bool orientBuildingsTowardRoad = true;
    [Tooltip("Additional Y-rotation offset (in degrees) applied after orienting a building toward the road.")]
    public float buildingRotationOffset = 0f;

    [Header("Animated WFC Showcase (Video Recording)")]
    [Tooltip("Leave on Custom to use your manual toggles above, or select Stage 1-5 to demonstrate step-by-step WFC improvements.")]
    public ShowcaseStage showcaseStage = ShowcaseStage.Custom;
    [Tooltip("When enabled, plays a cell-by-cell WFC collapse animation on Start (press V to replay, or 1-5 to animate each stage).")]
    public bool animateGeneration = false;
    public bool useFixedSeed = false;
    public int fixedSeed = 42;
    [Min(0f)] public float tileSpawnDelay = 0.025f;
    [Min(0f)] public float buildingSpawnDelay = 0.02f;
    [Min(0.05f)] public float popInDuration = 0.18f;
    public bool animateBorderFirst = true;
    public bool showShowcaseBanner = true;

    public UnityEvent onCompleteWFC;

    // Legacy prefab references kept hidden for automatic migration to tileRules
    [HideInInspector] public GameObject pavementPrefab;
    [HideInInspector] public GameObject straightRoadPrefab;
    [HideInInspector] public GameObject cornerRoadPrefab;
    [HideInInspector] public GameObject tJunctionPrefab;
    [HideInInspector] public GameObject xJunctionPrefab;

    [Header("Agents & Goal (Placed on random road tiles)")]
    public Transform pursuer;
    public Transform evader;
    public Transform goal;

    [Header("Generated Road Graph")]
    public List<RoadGraphNode> allRoadNodes = new List<RoadGraphNode>();
    public bool showGraphGizmos = true;

    private List<TileData> tileList = new List<TileData>();
    private int borderTileIndex = 0;
    private RoadGraphNode[,] nodeGrid;
    private Coroutine _activeAnimCoroutine;
    private string _showcaseStatusText = "";

    // Directions: 0=North(+Z), 1=East(+X), 2=South(-Z), 3=West(-X)
    private int[] dx = { 0, 1, 0, -1 };
    private int[] dz = { 1, 0, -1, 0 };
    private int[] opposite = { 2, 3, 0, 1 };

    void OnValidate()
    {
        EnsureDefaultRules();
    }

    void Start()
    {
        SetupTiles();
        if (animateGeneration)
        {
            StartAnimatedCityGeneration();
        }
        else
        {
            GenerateCity();
        }
    }

    void Update()
    {
        if (!animateGeneration) return;

        if (WasKeyPressed(KeyCode.V))
        {
            StartAnimatedCityGeneration();
        }
        else if (WasKeyPressed(KeyCode.Alpha1))
        {
            showcaseStage = ShowcaseStage.Stage1_Vanilla2Socket;
            StartAnimatedCityGeneration();
        }
        else if (WasKeyPressed(KeyCode.Alpha2))
        {
            showcaseStage = ShowcaseStage.Stage2_ThreeSocketCurbsAndBorder;
            StartAnimatedCityGeneration();
        }
        else if (WasKeyPressed(KeyCode.Alpha3))
        {
            showcaseStage = ShowcaseStage.Stage3_LayoutRules;
            StartAnimatedCityGeneration();
        }
        else if (WasKeyPressed(KeyCode.Alpha4))
        {
            showcaseStage = ShowcaseStage.Stage4_SingleConnectedNetwork;
            StartAnimatedCityGeneration();
        }
        else if (WasKeyPressed(KeyCode.Alpha5))
        {
            showcaseStage = ShowcaseStage.Stage5_FullPolishedCity;
            StartAnimatedCityGeneration();
        }
    }

    // Populates tileRules from legacy prefab fields if tileRules is empty
    void EnsureDefaultRules()
    {
        if (tileRules != null && tileRules.Count > 0) return;
        if (pavementPrefab == null && straightRoadPrefab == null && cornerRoadPrefab == null &&
            tJunctionPrefab == null && xJunctionPrefab == null)
            return;

        tileRules = new List<TileRule>
        {
            new TileRule
            {
                name = "Pavement",
                prefab = pavementPrefab,
                isRoad = false,
                canSpawnBuildings = true,
                allowRotations = false,
                weight = 1f,
                north = Socket.Pavement, east = Socket.Pavement, south = Socket.Pavement, west = Socket.Pavement
            },
            new TileRule
            {
                name = "Straight",
                prefab = straightRoadPrefab,
                isRoad = true,
                canSpawnBuildings = false,
                allowRotations = true,
                weight = 1f,
                north = Socket.RoadOpen, east = Socket.RoadCurb, south = Socket.RoadOpen, west = Socket.RoadCurb
            },
            new TileRule
            {
                name = "Corner",
                prefab = cornerRoadPrefab,
                isRoad = true,
                canSpawnBuildings = false,
                allowRotations = true,
                weight = 1f,
                north = Socket.RoadOpen, east = Socket.RoadCurb, south = Socket.RoadCurb, west = Socket.RoadOpen
            },
            new TileRule
            {
                name = "TJunc",
                prefab = tJunctionPrefab,
                isRoad = true,
                canSpawnBuildings = false,
                allowRotations = true,
                weight = 1f,
                north = Socket.RoadOpen, east = Socket.RoadCurb, south = Socket.RoadOpen, west = Socket.RoadOpen
            },
            new TileRule
            {
                name = "XJunc",
                prefab = xJunctionPrefab,
                isRoad = true,
                canSpawnBuildings = false,
                allowRotations = false,
                weight = 1f,
                north = Socket.RoadOpen, east = Socket.RoadOpen, south = Socket.RoadOpen, west = Socket.RoadOpen
            }
        };
    }

    void SetupTiles()
    {
        EnsureDefaultRules();
        tileList.Clear();
        borderTileIndex = 0;

        for (int r = 0; r < tileRules.Count; r++)
        {
            TileRule rule = tileRules[r];
            if (rule == null || rule.prefab == null) continue;

            if (r == borderRuleIndex)
            {
                borderTileIndex = tileList.Count;
            }

            Socket n = rule.north;
            Socket e = rule.east;
            Socket s = rule.south;
            Socket w = rule.west;

            int maxSteps = rule.allowRotations ? 4 : 1;
            List<Socket[]> addedConfigurations = new List<Socket[]>();

            for (int step = 0; step < maxSteps; step++)
            {
                // Skip symmetric duplicate rotations for the same rule
                bool isDuplicate = false;
                foreach (Socket[] existing in addedConfigurations)
                {
                    if (existing[0] == n && existing[1] == e && existing[2] == s && existing[3] == w)
                    {
                        isDuplicate = true;
                        break;
                    }
                }

                if (!isDuplicate)
                {
                    float rot = step * 90f;
                    string variantName = (maxSteps > 1) ? $"{rule.name}_{rot:0}" : rule.name;
                    AddTile(variantName, rule.prefab, rot, rule.isRoad, rule.canSpawnBuildings, rule.weight, n, e, s, w);
                    addedConfigurations.Add(new Socket[] { n, e, s, w });
                }

                // Rotate sockets 90 degrees clockwise: [N, E, S, W] -> [W, N, E, S]
                Socket temp = w;
                w = s;
                s = e;
                e = n;
                n = temp;
            }
        }
    }

    void AddTile(string name, GameObject prefab, float rot, bool isRoad, bool canSpawnBuildings, float weight, Socket n, Socket e, Socket s, Socket w)
    {
        if (prefab == null) return;

        bool isStraightRoad = isRoad &&
            ((n == Socket.RoadOpen && s == Socket.RoadOpen && e != Socket.RoadOpen && w != Socket.RoadOpen) ||
             (e == Socket.RoadOpen && w == Socket.RoadOpen && n != Socket.RoadOpen && s != Socket.RoadOpen));

        TileData t = new TileData();
        t.name = name;
        t.prefab = prefab;
        t.yRotation = rot;
        t.isRoad = isRoad;
        t.isTurnOrJunction = isRoad && !isStraightRoad;
        t.canSpawnBuildings = canSpawnBuildings;
        t.weight = Mathf.Max(0.01f, weight);
        t.sockets = new Socket[] { n, e, s, w };
        tileList.Add(t);
    }

    int GetWeightedRandomOption(List<int> options)
    {
        if (options == null || options.Count == 0) return 0;

        float totalWeight = 0f;
        for (int i = 0; i < options.Count; i++)
        {
            totalWeight += tileList[options[i]].weight;
        }

        float roll = Random.Range(0f, totalWeight);
        float cumulative = 0f;
        for (int i = 0; i < options.Count; i++)
        {
            cumulative += tileList[options[i]].weight;
            if (roll <= cumulative)
            {
                return options[i];
            }
        }

        return options[options.Count - 1];
    }

    // Checks if two touching edges are valid
    bool AreSocketsCompatible(Socket a, Socket b)
    {
        // A road opening must connect to another road opening
        if (a == Socket.RoadOpen || b == Socket.RoadOpen)
            return a == Socket.RoadOpen && b == Socket.RoadOpen;

        // Two road curbs cannot touch each other (forces a Pavement tile on the left/right of straight roads)
        if (!allowCurbToCurbContact && a == Socket.RoadCurb && b == Socket.RoadCurb)
            return false;

        return true;
    }

    // Checks both socket compatibility and road layout quality rules (e.g., no Turn-to-Turn without a Straight between them)
    bool AreTilesCompatible(TileData a, TileData b, int dir)
    {
        Socket socketA = a.sockets[dir];
        Socket socketB = b.sockets[opposite[dir]];

        if (!AreSocketsCompatible(socketA, socketB))
            return false;

        if (requireStraightBetweenTurns && socketA == Socket.RoadOpen && socketB == Socket.RoadOpen)
        {
            if (a.isTurnOrJunction && b.isTurnOrJunction)
                return false;
        }

        return true;
    }

    [ContextMenu("Apply Showcase Stage Preset")]
    public void ApplyShowcaseStagePreset()
    {
        switch (showcaseStage)
        {
            case ShowcaseStage.Stage1_Vanilla2Socket:
                allowCurbToCurbContact = true;
                blockRoadOpenAtMapEdge = false;
                borderSize = 0;
                requireStraightBetweenTurns = false;
                prevent2x2RoadBlocks = false;
                ensureSingleConnectedRoadNetwork = false;
                alwaysFillInteriorBlocks = false;
                orientBuildingsTowardRoad = false;
                break;

            case ShowcaseStage.Stage2_ThreeSocketCurbsAndBorder:
                allowCurbToCurbContact = false;
                blockRoadOpenAtMapEdge = true;
                if (borderSize < 1) borderSize = 1;
                requireStraightBetweenTurns = false;
                prevent2x2RoadBlocks = false;
                ensureSingleConnectedRoadNetwork = false;
                alwaysFillInteriorBlocks = false;
                orientBuildingsTowardRoad = false;
                break;

            case ShowcaseStage.Stage3_LayoutRules:
                allowCurbToCurbContact = false;
                blockRoadOpenAtMapEdge = true;
                if (borderSize < 1) borderSize = 1;
                requireStraightBetweenTurns = true;
                prevent2x2RoadBlocks = true;
                ensureSingleConnectedRoadNetwork = false;
                alwaysFillInteriorBlocks = false;
                orientBuildingsTowardRoad = false;
                break;

            case ShowcaseStage.Stage4_SingleConnectedNetwork:
                allowCurbToCurbContact = false;
                blockRoadOpenAtMapEdge = true;
                if (borderSize < 1) borderSize = 1;
                requireStraightBetweenTurns = true;
                prevent2x2RoadBlocks = true;
                ensureSingleConnectedRoadNetwork = true;
                alwaysFillInteriorBlocks = false;
                orientBuildingsTowardRoad = false;
                break;

            case ShowcaseStage.Stage5_FullPolishedCity:
                allowCurbToCurbContact = false;
                blockRoadOpenAtMapEdge = true;
                if (borderSize < 1) borderSize = 1;
                requireStraightBetweenTurns = true;
                prevent2x2RoadBlocks = true;
                ensureSingleConnectedRoadNetwork = true;
                alwaysFillInteriorBlocks = true;
                orientBuildingsTowardRoad = true;
                break;

            case ShowcaseStage.Custom:
            default:
                break;
        }
    }

    public string GetShowcaseStageLabel()
    {
        switch (showcaseStage)
        {
            case ShowcaseStage.Stage1_Vanilla2Socket:
                return "Stage 1: Vanilla 2-Socket WFC";
            case ShowcaseStage.Stage2_ThreeSocketCurbsAndBorder:
                return "Stage 2: + 3-Socket Curbs & Borders";
            case ShowcaseStage.Stage3_LayoutRules:
                return "Stage 3: + No 2x2 Blobs & Straight Between Turns";
            case ShowcaseStage.Stage4_SingleConnectedNetwork:
                return "Stage 4: + Single Connected Road Network (BFS)";
            case ShowcaseStage.Stage5_FullPolishedCity:
                return "Stage 5: + Interior Block Fill & Street-Facing Buildings";
            default:
                return "WFC City Generator (Custom)";
        }
    }

    void ClearCityChildren()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            #if UNITY_EDITOR
            DestroyImmediate(transform.GetChild(i).gameObject);
            #else
            Destroy(transform.GetChild(i).gameObject);
            #endif
        }
        allRoadNodes.Clear();
        nodeGrid = new RoadGraphNode[gridWidth, gridLength];
    }

    [ContextMenu("Generate City")]
    public void GenerateCity()
    {
        StopAllCoroutines();
        _activeAnimCoroutine = null;

        if (showcaseStage != ShowcaseStage.Custom)
            ApplyShowcaseStagePreset();

        if (useFixedSeed)
            Random.InitState(fixedSeed);

        if (SearchStatsDebugger.Instance != null)
            SearchStatsDebugger.Instance.StartWFCTimer();

        SetupTiles();
        if (tileList.Count == 0) return;

        ClearCityChildren();

        int[,] chosenGrid = SolveGrid(100);
        bool[,] exteriorNonRoadMask = ComputeExteriorNonRoadMask(chosenGrid);

        // 3. Spawn tiles and attach RoadGraphNode to road pieces
        for (int x = 0; x < gridWidth; x++)
        {
            for (int z = 0; z < gridLength; z++)
            {
                int idx = chosenGrid[x, z] >= 0 ? chosenGrid[x, z] : 0;
                TileData tile = tileList[idx];

                Vector3 pos = transform.position + new Vector3(x * tileSize, 0f, z * tileSize);
                Quaternion rot = Quaternion.Euler(0f, tile.yRotation, 0f);
                GameObject obj = Instantiate(tile.prefab, pos, rot, transform);
                obj.name = $"{tile.name}_({x},{z})";

                if (tile.isRoad)
                {
                    RoadGraphNode node = obj.AddComponent<RoadGraphNode>();
                    node.gridPos = new Vector2Int(x, z);
                    nodeGrid[x, z] = node;
                    allRoadNodes.Add(node);
                }
                else if (tile.canSpawnBuildings && buildingPrefabs != null && buildingPrefabs.Length > 0)
                {
                    bool forceInteriorBuilding = alwaysFillInteriorBlocks && IsInteriorBlockCell(chosenGrid, exteriorNonRoadMask, x, z);
                    if (forceInteriorBuilding || Random.value < buildingSpawnChance)
                    {
                        GameObject b = buildingPrefabs[Random.Range(0, buildingPrefabs.Length)];
                        if (b != null)
                        {
                            Quaternion buildingRot = orientBuildingsTowardRoad
                                ? GetBuildingRotationTowardRoad(chosenGrid, x, z)
                                : Quaternion.Euler(0f, Random.Range(0, 4) * 90f, 0f);
                            Instantiate(b, pos, buildingRot, obj.transform);
                        }
                    }
                }
            }
        }

        // 4. Connect road graph nodes along valid RoadOpen sockets
        BuildRoadGraph(chosenGrid);

        if (SearchStatsDebugger.Instance != null)
            SearchStatsDebugger.Instance.StopWFCTimer(allRoadNodes.Count);

        // 5. Place Pursuer, Evader, and Goal on random road nodes
        SpawnObjectsOnRoads();
    }

    [ContextMenu("Generate City (Animated)")]
    public void StartAnimatedCityGeneration()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[WFCCityGenerator] Animated generation requires Play Mode. Running instant GenerateCity() instead.");
            GenerateCity();
            return;
        }

        StopAllCoroutines();
        _activeAnimCoroutine = StartCoroutine(GenerateCityAnimatedRoutine());
    }

    IEnumerator GenerateCityAnimatedRoutine()
    {
        if (showcaseStage != ShowcaseStage.Custom)
            ApplyShowcaseStagePreset();

        if (useFixedSeed)
            Random.InitState(fixedSeed);

        SetAgentsPaused(true);
        _showcaseStatusText = $"{GetShowcaseStageLabel()} — Solving WFC...";

        if (SearchStatsDebugger.Instance != null)
            SearchStatsDebugger.Instance.StartWFCTimer();

        SetupTiles();
        if (tileList.Count == 0)
        {
            _activeAnimCoroutine = null;
            yield break;
        }

        ClearCityChildren();

        int[,] chosenGrid = SolveGrid(100, out List<Vector2Int> collapseOrder);
        bool[,] exteriorNonRoadMask = ComputeExteriorNonRoadMask(chosenGrid);

        if (SearchStatsDebugger.Instance != null)
            SearchStatsDebugger.Instance.StopWFCTimer(CountRoadTiles(chosenGrid));

        GameObject[,] spawnedTileObjects = new GameObject[gridWidth, gridLength];
        List<RoadGraphNode> pendingRoadNodes = new List<RoadGraphNode>();
        bool[,] spawnedMask = new bool[gridWidth, gridLength];

        // Phase 1: Spawn pre-collapsed border ring first to frame the city
        if (animateBorderFirst && borderSize > 0)
        {
            _showcaseStatusText = $"{GetShowcaseStageLabel()} — Framing Border...";
            for (int x = 0; x < gridWidth; x++)
            {
                for (int z = 0; z < gridLength; z++)
                {
                    bool isBorder = x < borderSize || x >= gridWidth - borderSize ||
                                    z < borderSize || z >= gridLength - borderSize;
                    if (!isBorder) continue;

                    SpawnAnimatedTile(chosenGrid, x, z, spawnedTileObjects, pendingRoadNodes, spawnedMask, popScale: true);
                }
            }
            yield return new WaitForSeconds(Mathf.Max(0.15f, popInDuration));
        }

        // Phase 2: Play back exact WFC lowest-entropy cell-by-cell collapse order
        int totalInner = collapseOrder.Count;
        for (int i = 0; i < collapseOrder.Count; i++)
        {
            Vector2Int cell = collapseOrder[i];
            if (spawnedMask[cell.x, cell.y]) continue;

            SpawnAnimatedTile(chosenGrid, cell.x, cell.y, spawnedTileObjects, pendingRoadNodes, spawnedMask, popScale: true);
            _showcaseStatusText = $"{GetShowcaseStageLabel()} — Collapsing WFC ({i + 1}/{totalInner})";

            if (tileSpawnDelay > 0f)
                yield return new WaitForSeconds(tileSpawnDelay);
        }

        // Catch any cells not listed in collapseOrder (e.g., if animateBorderFirst was false)
        for (int x = 0; x < gridWidth; x++)
        {
            for (int z = 0; z < gridLength; z++)
            {
                if (!spawnedMask[x, z])
                {
                    SpawnAnimatedTile(chosenGrid, x, z, spawnedTileObjects, pendingRoadNodes, spawnedMask, popScale: true);
                }
            }
        }

        // Phase 3: Pop in buildings on interior blocks and pavements
        if (buildingPrefabs != null && buildingPrefabs.Length > 0)
        {
            _showcaseStatusText = $"{GetShowcaseStageLabel()} — Spawning Buildings...";
            for (int x = 0; x < gridWidth; x++)
            {
                for (int z = 0; z < gridLength; z++)
                {
                    int idx = chosenGrid[x, z] >= 0 ? chosenGrid[x, z] : 0;
                    TileData tile = tileList[idx];
                    if (tile.isRoad || !tile.canSpawnBuildings) continue;

                    bool forceInteriorBuilding = alwaysFillInteriorBlocks && IsInteriorBlockCell(chosenGrid, exteriorNonRoadMask, x, z);
                    if (forceInteriorBuilding || Random.value < buildingSpawnChance)
                    {
                        GameObject b = buildingPrefabs[Random.Range(0, buildingPrefabs.Length)];
                        GameObject parentTile = spawnedTileObjects[x, z];
                        if (b != null && parentTile != null)
                        {
                            Vector3 pos = parentTile.transform.position;
                            Quaternion buildingRot = orientBuildingsTowardRoad
                                ? GetBuildingRotationTowardRoad(chosenGrid, x, z)
                                : Quaternion.Euler(0f, Random.Range(0, 4) * 90f, 0f);
                            GameObject bObj = Instantiate(b, pos, buildingRot, parentTile.transform);
                            StartCoroutine(AnimateScalePop(bObj.transform, popInDuration));

                            if (buildingSpawnDelay > 0f)
                                yield return new WaitForSeconds(buildingSpawnDelay);
                        }
                    }
                }
            }
        }

        yield return new WaitForSeconds(popInDuration);

        // Phase 4: Publish road graph & spawn Pursuer, Evader, and Goal
        allRoadNodes.Clear();
        allRoadNodes.AddRange(pendingRoadNodes);
        BuildRoadGraph(chosenGrid);
        SpawnObjectsOnRoads();
        SetAgentsPaused(false);

        int compCount = GetGridRoadComponents(chosenGrid).Count;
        _showcaseStatusText = $"{GetShowcaseStageLabel()} — Done ({allRoadNodes.Count} road tiles, {compCount} component{(compCount == 1 ? "" : "s")})";
        _activeAnimCoroutine = null;

        onCompleteWFC.Invoke();
    }

    void SpawnAnimatedTile(
        int[,] chosenGrid,
        int x,
        int z,
        GameObject[,] spawnedTileObjects,
        List<RoadGraphNode> pendingRoadNodes,
        bool[,] spawnedMask,
        bool popScale)
    {
        spawnedMask[x, z] = true;
        int idx = chosenGrid[x, z] >= 0 ? chosenGrid[x, z] : 0;
        TileData tile = tileList[idx];

        Vector3 pos = transform.position + new Vector3(x * tileSize, 0f, z * tileSize);
        Quaternion rot = Quaternion.Euler(0f, tile.yRotation, 0f);
        GameObject obj = Instantiate(tile.prefab, pos, rot, transform);
        obj.name = $"{tile.name}_({x},{z})";
        spawnedTileObjects[x, z] = obj;

        if (tile.isRoad)
        {
            RoadGraphNode node = obj.AddComponent<RoadGraphNode>();
            node.gridPos = new Vector2Int(x, z);
            nodeGrid[x, z] = node;
            pendingRoadNodes.Add(node);
        }

        if (popScale)
        {
            StartCoroutine(AnimateScalePop(obj.transform, popInDuration));
        }
    }

    IEnumerator AnimateScalePop(Transform target, float duration)
    {
        if (target == null) yield break;
        Vector3 finalScale = target.localScale;
        float elapsed = 0f;
        target.localScale = Vector3.zero;

        while (elapsed < duration && target != null)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            // Smooth ease-out with slight overshoot pop
            float scale = t < 0.75f
                ? Mathf.SmoothStep(0f, 1.08f, t / 0.75f)
                : Mathf.SmoothStep(1.08f, 1f, (t - 0.75f) / 0.25f);
            target.localScale = finalScale * scale;
            yield return null;
        }

        if (target != null)
            target.localScale = finalScale;
    }

    int CountRoadTiles(int[,] grid)
    {
        int count = 0;
        for (int x = 0; x < gridWidth; x++)
            for (int z = 0; z < gridLength; z++)
                if (grid[x, z] >= 0 && tileList[grid[x, z]].isRoad)
                    count++;
        return count;
    }

    void SetAgentsPaused(bool paused)
    {
        if (pursuer != null)
        {
            AStarPathfinder pPath = pursuer.GetComponent<AStarPathfinder>();
            if (pPath != null) pPath.isPaused = paused;
        }
        if (evader != null)
        {
            AStarPathfinder ePath = evader.GetComponent<AStarPathfinder>();
            if (ePath != null) ePath.isPaused = paused;
            EvaderAI eAI = evader.GetComponent<EvaderAI>();
            if (eAI != null) eAI.isPaused = paused;
        }
    }

    static bool WasKeyPressed(KeyCode key)
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current == null) return false;
        switch (key)
        {
            case KeyCode.V: return Keyboard.current.vKey.wasPressedThisFrame;
            case KeyCode.Alpha1: return Keyboard.current.digit1Key.wasPressedThisFrame;
            case KeyCode.Alpha2: return Keyboard.current.digit2Key.wasPressedThisFrame;
            case KeyCode.Alpha3: return Keyboard.current.digit3Key.wasPressedThisFrame;
            case KeyCode.Alpha4: return Keyboard.current.digit4Key.wasPressedThisFrame;
            case KeyCode.Alpha5: return Keyboard.current.digit5Key.wasPressedThisFrame;
            default: return false;
        }
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(key);
#else
        return false;
#endif
    }

    void OnGUI()
    {
        if (!animateGeneration || !showShowcaseBanner || string.IsNullOrEmpty(_showcaseStatusText))
            return;

        float boxW = 480f;
        float boxH = 52f;
        float x = (Screen.width - boxW) * 0.5f;
        float y = 10f;

        GUI.Box(new Rect(x, y, boxW, boxH), _showcaseStatusText);
        GUI.Label(new Rect(x + 12f, y + 26f, boxW - 24f, 20f), "Keys: [1]-[5] Animate WFC Stage 1-5   |   [V] Replay Current Stage");
    }

    // Rotates a building at (x, z) so its front (+Z at 0° in KayKit) faces an adjacent road tile (or the nearest road tile if not directly adjacent)
    Quaternion GetBuildingRotationTowardRoad(int[,] chosenGrid, int x, int z)
    {
        // 1. Check immediate cardinal neighbors: 0=North(+Z, 0°), 1=East(+X, 90°), 2=South(-Z, 180°), 3=West(-X, 270°)
        List<int> adjacentRoadDirs = new List<int>(4);
        for (int dir = 0; dir < 4; dir++)
        {
            int nx = x + dx[dir];
            int nz = z + dz[dir];
            if (nx < 0 || nx >= gridWidth || nz < 0 || nz >= gridLength)
                continue;

            int nIdx = chosenGrid[nx, nz] >= 0 ? chosenGrid[nx, nz] : 0;
            if (tileList[nIdx].isRoad)
            {
                adjacentRoadDirs.Add(dir);
            }
        }

        if (adjacentRoadDirs.Count > 0)
        {
            int chosenDir = adjacentRoadDirs[Random.Range(0, adjacentRoadDirs.Count)];
            return Quaternion.Euler(0f, chosenDir * 90f + buildingRotationOffset, 0f);
        }

        // 2. If not directly next to a road (e.g., on the outer border), face the cardinal direction toward the closest road tile
        int bestDistSq = int.MaxValue;
        int bestDx = 0;
        int bestDz = 1;

        for (int rx = 0; rx < gridWidth; rx++)
        {
            for (int rz = 0; rz < gridLength; rz++)
            {
                int rIdx = chosenGrid[rx, rz] >= 0 ? chosenGrid[rx, rz] : 0;
                if (!tileList[rIdx].isRoad) continue;

                int diffX = rx - x;
                int diffZ = rz - z;
                int distSq = diffX * diffX + diffZ * diffZ;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestDx = diffX;
                    bestDz = diffZ;
                }
            }
        }

        int fallbackDir;
        if (Mathf.Abs(bestDz) >= Mathf.Abs(bestDx))
            fallbackDir = bestDz >= 0 ? 0 : 2; // North (0°) or South (180°)
        else
            fallbackDir = bestDx >= 0 ? 1 : 3; // East (90°) or West (270°)

        return Quaternion.Euler(0f, fallbackDir * 90f + buildingRotationOffset, 0f);
    }

    // Flood-fills from the outer map boundary across non-road tiles so we can detect enclosed city block interiors
    bool[,] ComputeExteriorNonRoadMask(int[,] chosenGrid)
    {
        bool[,] exterior = new bool[gridWidth, gridLength];
        Queue<Vector2Int> queue = new Queue<Vector2Int>();

        for (int x = 0; x < gridWidth; x++)
        {
            for (int z = 0; z < gridLength; z++)
            {
                if (x != 0 && x != gridWidth - 1 && z != 0 && z != gridLength - 1)
                    continue;

                int idx = chosenGrid[x, z] >= 0 ? chosenGrid[x, z] : 0;
                if (!tileList[idx].isRoad)
                {
                    exterior[x, z] = true;
                    queue.Enqueue(new Vector2Int(x, z));
                }
            }
        }

        while (queue.Count > 0)
        {
            Vector2Int curr = queue.Dequeue();
            for (int dir = 0; dir < 4; dir++)
            {
                int nx = curr.x + dx[dir];
                int nz = curr.y + dz[dir];
                if (nx < 0 || nx >= gridWidth || nz < 0 || nz >= gridLength || exterior[nx, nz])
                    continue;

                int nIdx = chosenGrid[nx, nz] >= 0 ? chosenGrid[nx, nz] : 0;
                if (!tileList[nIdx].isRoad)
                {
                    exterior[nx, nz] = true;
                    queue.Enqueue(new Vector2Int(nx, nz));
                }
            }
        }

        return exterior;
    }

    // Returns true if a non-road cell is completely enclosed inside a road loop or tucked inside a road corner (>= 2 road neighbors)
    bool IsInteriorBlockCell(int[,] chosenGrid, bool[,] exteriorNonRoadMask, int x, int z)
    {
        if (!exteriorNonRoadMask[x, z])
            return true;

        int adjacentRoads = 0;
        for (int dir = 0; dir < 4; dir++)
        {
            int nx = x + dx[dir];
            int nz = z + dz[dir];
            if (nx < 0 || nx >= gridWidth || nz < 0 || nz >= gridLength)
                continue;

            int nIdx = chosenGrid[nx, nz] >= 0 ? chosenGrid[nx, nz] : 0;
            if (tileList[nIdx].isRoad)
                adjacentRoads++;
        }

        return adjacentRoads >= 2;
    }

    void SpawnObjectsOnRoads()
    {
        if (allRoadNodes.Count == 0) return;

        // Auto-find by name if not dragged into Inspector
        if (pursuer == null)
        {
            GameObject p = GameObject.Find("Pursuer");
            if (p != null) pursuer = p.transform;
        }
        if (evader == null)
        {
            GameObject e = GameObject.Find("Evader");
            if (e != null) evader = e.transform;
        }
        if (goal == null)
        {
            GameObject g = GameObject.Find("Goal");
            if (g != null) goal = g.transform;
        }

        // Find the largest connected group of road nodes so Pursuer, Evader, and Goal are always on the same connected road network
        List<RoadGraphNode> mainRoadGroup = GetLargestConnectedRoadGroup();
        if (mainRoadGroup.Count == 0) return;

        RoadGraphNode pNode = mainRoadGroup[Random.Range(0, mainRoadGroup.Count)];
        RoadGraphNode eNode = mainRoadGroup[Random.Range(0, mainRoadGroup.Count)];
        RoadGraphNode gNode = mainRoadGroup[Random.Range(0, mainRoadGroup.Count)];

        // Make sure they don't pick the exact same tile if there are enough road tiles
        if (mainRoadGroup.Count >= 3)
        {
            while (eNode == pNode)
                eNode = mainRoadGroup[Random.Range(0, mainRoadGroup.Count)];

            while (gNode == pNode || gNode == eNode)
                gNode = mainRoadGroup[Random.Range(0, mainRoadGroup.Count)];
        }

        if (pursuer != null)
        {
            pursuer.position = new Vector3(pNode.WorldPosition.x, pursuer.position.y, pNode.WorldPosition.z);
            AStarPathfinder pPath = pursuer.GetComponent<AStarPathfinder>();
            if (pPath != null) pPath.ResetSearchState();
        }

        if (evader != null)
        {
            evader.position = new Vector3(eNode.WorldPosition.x, evader.position.y, eNode.WorldPosition.z);
            AStarPathfinder ePath = evader.GetComponent<AStarPathfinder>();
            if (ePath != null) ePath.ResetSearchState();
            EvaderAI eAI = evader.GetComponent<EvaderAI>();
            if (eAI != null) eAI.ResetEvaderState();
        }

        if (goal != null)
            goal.position = new Vector3(gNode.WorldPosition.x, goal.position.y, gNode.WorldPosition.z);
    }

    // Simple BFS to find the largest connected road component
    public List<RoadGraphNode> GetLargestConnectedRoadGroup()
    {
        List<RoadGraphNode> largestGroup = new List<RoadGraphNode>();
        HashSet<RoadGraphNode> visited = new HashSet<RoadGraphNode>();

        foreach (RoadGraphNode startNode in allRoadNodes)
        {
            if (startNode == null || visited.Contains(startNode))
                continue;

            List<RoadGraphNode> group = new List<RoadGraphNode>();
            Queue<RoadGraphNode> queue = new Queue<RoadGraphNode>();

            visited.Add(startNode);
            queue.Enqueue(startNode);

            while (queue.Count > 0)
            {
                RoadGraphNode curr = queue.Dequeue();
                group.Add(curr);

                foreach (RoadGraphNode neighbor in curr.neighbors)
                {
                    if (neighbor != null && !visited.Contains(neighbor))
                    {
                        visited.Add(neighbor);
                        queue.Enqueue(neighbor);
                    }
                }
            }

            if (group.Count > largestGroup.Count)
            {
                largestGroup = group;
            }
        }

        return largestGroup;
    }

    // Runs WFC with full AC-3 constraint propagation and retries if a contradiction or disconnected road loop occurs
    int[,] SolveGrid(int maxAttempts)
    {
        return SolveGrid(maxAttempts, out _);
    }

    int[,] SolveGrid(int maxAttempts, out List<Vector2Int> collapseOrder)
    {
        int[,] chosenGrid = new int[gridWidth, gridLength];
        int[,] bestGrid = null;
        List<Vector2Int> bestOrder = null;
        int bestScore = -1;

        List<int>[,] possible = new List<int>[gridWidth, gridLength];
        int safeBorderIdx = Mathf.Clamp(borderTileIndex, 0, tileList.Count - 1);

        bool hasRoadRule = false;
        for (int i = 0; i < tileList.Count; i++)
        {
            if (tileList[i].isRoad) { hasRoadRule = true; break; }
        }

        int innerWidth = Mathf.Max(1, gridWidth - 2 * borderSize);
        int innerLength = Mathf.Max(1, gridLength - 2 * borderSize);
        int targetMinRoads = Mathf.Min(minRoadTiles, Mathf.Max(4, (innerWidth * innerLength) / 3));

        List<Vector2Int> attemptOrder = new List<Vector2Int>(gridWidth * gridLength);

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            Queue<Vector2Int> propQueue = new Queue<Vector2Int>();
            attemptOrder.Clear();

            // 1. Initialize every cell with all possible tiles (excluding RoadOpen pointing off map edges when enabled)
            for (int x = 0; x < gridWidth; x++)
            {
                for (int z = 0; z < gridLength; z++)
                {
                    chosenGrid[x, z] = -1;
                    possible[x, z] = new List<int>();

                    bool isBorder = borderSize > 0 &&
                                    (x < borderSize || x >= gridWidth - borderSize ||
                                     z < borderSize || z >= gridLength - borderSize);

                    if (isBorder)
                    {
                        chosenGrid[x, z] = safeBorderIdx;
                        possible[x, z].Add(safeBorderIdx);
                        propQueue.Enqueue(new Vector2Int(x, z));
                    }
                    else
                    {
                        for (int i = 0; i < tileList.Count; i++)
                        {
                            TileData t = tileList[i];
                            if (blockRoadOpenAtMapEdge)
                            {
                                // Prevent RoadOpen from pointing outside the map boundary when borderSize == 0
                                if (z == gridLength - 1 && t.sockets[0] == Socket.RoadOpen) continue;
                                if (x == gridWidth - 1 && t.sockets[1] == Socket.RoadOpen) continue;
                                if (z == 0 && t.sockets[2] == Socket.RoadOpen) continue;
                                if (x == 0 && t.sockets[3] == Socket.RoadOpen) continue;
                            }

                            possible[x, z].Add(i);
                        }
                        if (blockRoadOpenAtMapEdge && (x == 0 || x == gridWidth - 1 || z == 0 || z == gridLength - 1))
                        {
                            propQueue.Enqueue(new Vector2Int(x, z));
                        }
                    }
                }
            }

            // Propagate initial border constraints across the grid
            if (!PropagateConstraints(possible, propQueue))
                continue;

            // 2. WFC collapse loop
            bool contradiction = false;
            List<Vector2Int> minCells = new List<Vector2Int>();

            for (int step = 0; step < gridWidth * gridLength; step++)
            {
                int minCount = int.MaxValue;
                minCells.Clear();

                for (int x = 0; x < gridWidth; x++)
                {
                    for (int z = 0; z < gridLength; z++)
                    {
                        if (chosenGrid[x, z] != -1) continue;

                        int count = possible[x, z].Count;
                        if (count == 0)
                        {
                            contradiction = true;
                            break;
                        }

                        if (count < minCount)
                        {
                            minCount = count;
                            minCells.Clear();
                            minCells.Add(new Vector2Int(x, z));
                        }
                        else if (count == minCount)
                        {
                            minCells.Add(new Vector2Int(x, z));
                        }
                    }
                    if (contradiction) break;
                }

                if (contradiction) break;
                if (minCells.Count == 0) break; // All cells collapsed

                // Pick a random cell among those tied for lowest entropy
                Vector2Int pick = minCells[Random.Range(0, minCells.Count)];
                int chosenIndex = GetWeightedRandomOption(possible[pick.x, pick.y]);

                chosenGrid[pick.x, pick.y] = chosenIndex;
                possible[pick.x, pick.y].Clear();
                possible[pick.x, pick.y].Add(chosenIndex);
                attemptOrder.Add(pick);

                propQueue.Clear();
                propQueue.Enqueue(pick);
                if (!PropagateConstraints(possible, propQueue))
                {
                    contradiction = true;
                    break;
                }
            }

            if (!contradiction)
            {
                if (!hasRoadRule)
                {
                    collapseOrder = new List<Vector2Int>(attemptOrder);
                    return chosenGrid;
                }

                List<List<Vector2Int>> components = GetGridRoadComponents(chosenGrid);
                if (components.Count == 0)
                    continue;

                int largestCompSize = 0;
                for (int c = 0; c < components.Count; c++)
                {
                    if (components[c].Count > largestCompSize)
                        largestCompSize = components[c].Count;
                }

                // Prefer single-component networks with the most road tiles
                int score = (components.Count == 1 ? 10000 : 0) + largestCompSize;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestGrid = (int[,])chosenGrid.Clone();
                    bestOrder = new List<Vector2Int>(attemptOrder);
                }

                bool singleConnected = !ensureSingleConnectedRoadNetwork || components.Count == 1;
                if (singleConnected && largestCompSize >= targetMinRoads)
                {
                    collapseOrder = new List<Vector2Int>(attemptOrder);
                    return chosenGrid;
                }
            }
        }

        // If we found at least one valid grid across attempts, clean up any disconnected secondary road loops and return it
        if (bestGrid != null)
        {
            if (ensureSingleConnectedRoadNetwork)
                PruneDisconnectedRoadComponents(bestGrid, safeBorderIdx);
            collapseOrder = bestOrder != null ? bestOrder : new List<Vector2Int>();
            return bestGrid;
        }

        // Fallback if maxAttempts exhausted: fill with border/default tile so no invalid road endings exist
        for (int x = 0; x < gridWidth; x++)
        {
            for (int z = 0; z < gridLength; z++)
            {
                if (chosenGrid[x, z] < 0)
                    chosenGrid[x, z] = safeBorderIdx;
            }
        }
        collapseOrder = new List<Vector2Int>(attemptOrder);
        return chosenGrid;
    }

    // Finds all connected components of road tiles on a solved grid before GameObjects are instantiated
    List<List<Vector2Int>> GetGridRoadComponents(int[,] grid)
    {
        List<List<Vector2Int>> components = new List<List<Vector2Int>>();
        bool[,] visited = new bool[gridWidth, gridLength];

        for (int x = 0; x < gridWidth; x++)
        {
            for (int z = 0; z < gridLength; z++)
            {
                int idx = grid[x, z];
                if (idx < 0 || !tileList[idx].isRoad || visited[x, z])
                    continue;

                List<Vector2Int> comp = new List<Vector2Int>();
                Queue<Vector2Int> queue = new Queue<Vector2Int>();

                visited[x, z] = true;
                queue.Enqueue(new Vector2Int(x, z));

                while (queue.Count > 0)
                {
                    Vector2Int curr = queue.Dequeue();
                    comp.Add(curr);
                    TileData currTile = tileList[grid[curr.x, curr.y]];

                    for (int dir = 0; dir < 4; dir++)
                    {
                        if (currTile.sockets[dir] != Socket.RoadOpen)
                            continue;

                        int nx = curr.x + dx[dir];
                        int nz = curr.y + dz[dir];
                        if (nx < 0 || nx >= gridWidth || nz < 0 || nz >= gridLength || visited[nx, nz])
                            continue;

                        int nIdx = grid[nx, nz];
                        if (nIdx >= 0 && tileList[nIdx].isRoad && tileList[nIdx].sockets[opposite[dir]] == Socket.RoadOpen)
                        {
                            visited[nx, nz] = true;
                            queue.Enqueue(new Vector2Int(nx, nz));
                        }
                    }
                }

                components.Add(comp);
            }
        }

        return components;
    }

    // Replaces any smaller isolated road loops with Pavement so only the main connected road network remains
    void PruneDisconnectedRoadComponents(int[,] grid, int pavementTileIdx)
    {
        List<List<Vector2Int>> components = GetGridRoadComponents(grid);
        if (components.Count <= 1) return;

        int largestIdx = 0;
        for (int i = 1; i < components.Count; i++)
        {
            if (components[i].Count > components[largestIdx].Count)
                largestIdx = i;
        }

        for (int i = 0; i < components.Count; i++)
        {
            if (i == largestIdx) continue;
            foreach (Vector2Int cell in components[i])
            {
                grid[cell.x, cell.y] = pavementTileIdx;
            }
        }
    }

    bool IsDefinitelyRoad(List<int> options)
    {
        if (options == null || options.Count == 0) return false;
        for (int i = 0; i < options.Count; i++)
        {
            if (!tileList[options[i]].isRoad)
                return false;
        }
        return true;
    }

    // Full AC-3 constraint propagation: removes neighbor options that have no compatible support
    bool PropagateConstraints(List<int>[,] possible, Queue<Vector2Int> queue)
    {
        while (queue.Count > 0)
        {
            Vector2Int curr = queue.Dequeue();
            List<int> myOptions = possible[curr.x, curr.y];

            for (int dir = 0; dir < 4; dir++)
            {
                int nx = curr.x + dx[dir];
                int nz = curr.y + dz[dir];

                if (nx < 0 || nx >= gridWidth || nz < 0 || nz >= gridLength)
                    continue;

                List<int> neighborOpts = possible[nx, nz];
                bool changed = false;

                for (int i = neighborOpts.Count - 1; i >= 0; i--)
                {
                    TileData neighborTile = tileList[neighborOpts[i]];
                    bool hasSupport = false;

                    for (int j = 0; j < myOptions.Count; j++)
                    {
                        TileData myTile = tileList[myOptions[j]];
                        if (AreTilesCompatible(myTile, neighborTile, dir))
                        {
                            hasSupport = true;
                            break;
                        }
                    }

                    if (!hasSupport)
                    {
                        neighborOpts.RemoveAt(i);
                        changed = true;
                    }
                }

                if (neighborOpts.Count == 0)
                {
                    return false; // Contradiction: no valid tile can be placed at (nx, nz)
                }

                if (changed)
                {
                    queue.Enqueue(new Vector2Int(nx, nz));
                }
            }

            // Enforce no 2x2 square of 4 road tiles: if 3 cells in any 2x2 window are definitely roads, the 4th cannot be a road
            if (prevent2x2RoadBlocks && IsDefinitelyRoad(myOptions))
            {
                for (int ox = -1; ox <= 0; ox++)
                {
                    for (int oz = -1; oz <= 0; oz++)
                    {
                        int x0 = curr.x + ox;
                        int z0 = curr.y + oz;
                        if (x0 < 0 || x0 + 1 >= gridWidth || z0 < 0 || z0 + 1 >= gridLength)
                            continue;

                        int roadCells = 0;
                        Vector2Int nonConfirmedCell = new Vector2Int(-1, -1);

                        for (int ix = 0; ix <= 1; ix++)
                        {
                            for (int iz = 0; iz <= 1; iz++)
                            {
                                int cx = x0 + ix;
                                int cz = z0 + iz;
                                if (IsDefinitelyRoad(possible[cx, cz]))
                                    roadCells++;
                                else
                                    nonConfirmedCell = new Vector2Int(cx, cz);
                            }
                        }

                        if (roadCells == 4)
                            return false;

                        if (roadCells == 3 && nonConfirmedCell.x >= 0)
                        {
                            List<int> fourthOpts = possible[nonConfirmedCell.x, nonConfirmedCell.y];
                            bool removedRoad = false;
                            for (int i = fourthOpts.Count - 1; i >= 0; i--)
                            {
                                if (tileList[fourthOpts[i]].isRoad)
                                {
                                    fourthOpts.RemoveAt(i);
                                    removedRoad = true;
                                }
                            }

                            if (fourthOpts.Count == 0)
                                return false;

                            if (removedRoad)
                                queue.Enqueue(nonConfirmedCell);
                        }
                    }
                }
            }
        }

        return true;
    }

    void BuildRoadGraph(int[,] chosenGrid)
    {
        for (int x = 0; x < gridWidth; x++)
        {
            for (int z = 0; z < gridLength; z++)
            {
                RoadGraphNode node = nodeGrid[x, z];
                if (node == null) continue;

                TileData tile = tileList[chosenGrid[x, z]];

                for (int dir = 0; dir < 4; dir++)
                {
                    // Only connect to neighbor if our tile has a RoadOpen socket in this direction
                    if (tile.sockets[dir] != Socket.RoadOpen) continue;

                    int nx = x + dx[dir];
                    int nz = z + dz[dir];
                    if (nx < 0 || nx >= gridWidth || nz < 0 || nz >= gridLength) continue;

                    RoadGraphNode neighbor = nodeGrid[nx, nz];
                    TileData neighborTile = tileList[chosenGrid[nx, nz]];

                    if (neighbor != null && neighborTile.sockets[opposite[dir]] == Socket.RoadOpen)
                    {
                        node.neighbors.Add(neighbor);
                    }
                }
            }
        }
    }

    // Headless WFC road graph generation for reproducible benchmarking without modifying the live scene city.
    // Caller is responsible for destroying tempRoot when finished.
    public List<RoadGraphNode> GenerateBenchmarkRoadGraph(
        int width, int length, int customBorderSize, int seed, int maxAttempts, out GameObject tempRoot)
    {
        int prevWidth = gridWidth;
        int prevLength = gridLength;
        int prevBorder = borderSize;
        RoadGraphNode[,] prevNodeGrid = nodeGrid;
        List<RoadGraphNode> prevRoadNodes = new List<RoadGraphNode>(allRoadNodes);
        Random.State prevRandState = Random.state;

        tempRoot = new GameObject($"__WFCBenchmarkGraph_{width}x{length}_{seed}");
        tempRoot.hideFlags = HideFlags.HideAndDontSave;
        List<RoadGraphNode> largestComponent = new List<RoadGraphNode>();

        try
        {
            Random.InitState(seed);
            gridWidth = width;
            gridLength = length;
            borderSize = customBorderSize;

            SetupTiles();
            if (tileList.Count == 0)
                return largestComponent;

            int[,] chosenGrid = SolveGrid(maxAttempts);
            nodeGrid = new RoadGraphNode[gridWidth, gridLength];
            allRoadNodes.Clear();

            for (int x = 0; x < gridWidth; x++)
            {
                for (int z = 0; z < gridLength; z++)
                {
                    int idx = chosenGrid[x, z] >= 0 ? chosenGrid[x, z] : 0;
                    TileData tile = tileList[idx];
                    if (!tile.isRoad) continue;

                    GameObject nodeObj = new GameObject($"BenchNode_({x},{z})");
                    nodeObj.hideFlags = HideFlags.HideAndDontSave;
                    nodeObj.transform.SetParent(tempRoot.transform, false);
                    nodeObj.transform.position = transform.position + new Vector3(x * tileSize, 0f, z * tileSize);

                    RoadGraphNode node = nodeObj.AddComponent<RoadGraphNode>();
                    node.gridPos = new Vector2Int(x, z);
                    nodeGrid[x, z] = node;
                    allRoadNodes.Add(node);
                }
            }

            BuildRoadGraph(chosenGrid);
            largestComponent = GetLargestConnectedRoadGroup();
        }
        finally
        {
            gridWidth = prevWidth;
            gridLength = prevLength;
            borderSize = prevBorder;
            nodeGrid = prevNodeGrid;
            allRoadNodes = prevRoadNodes;
            Random.state = prevRandState;
        }

        return largestComponent;
    }

    public RoadGraphNode GetClosestNode(Vector3 worldPos)
    {
        RoadGraphNode best = null;
        float bestDist = float.MaxValue;

        foreach (RoadGraphNode node in allRoadNodes)
        {
            if (node == null) continue;
            float d = Vector3.Distance(worldPos, node.WorldPosition);
            if (d < bestDist)
            {
                bestDist = d;
                best = node;
            }
        }
        return best;
    }

    void OnDrawGizmos()
    {
        if (!showGraphGizmos || allRoadNodes == null) return;

        Vector3 offset = Vector3.up * 0.3f;
        foreach (RoadGraphNode node in allRoadNodes)
        {
            if (node == null) continue;

            Gizmos.color = Color.cyan;
            Gizmos.DrawSphere(node.WorldPosition + offset, 0.2f);

            Gizmos.color = Color.white;
            foreach (RoadGraphNode n in node.neighbors)
            {
                if (n != null)
                {
                    Gizmos.DrawLine(node.WorldPosition + offset, n.WorldPosition + offset);
                }
            }
        }
    }
}
