# Dynamic Search for Pursuit-Evasion Game

A Unity simulation framework for evaluating pathfinding and adversarial search algorithms in a Pursuit-Evasion Game (Cop vs. Robber) on procedurally generated city road networks.

Developed for **CSCI-630: Foundations of Artificial Intelligence** at Rochester Institute of Technology.

**Author:** Junaid Ahmad ([ja4893@rit.edu](mailto:ja4893@rit.edu), [@Junaidsgs](https://github.com/Junaidsgs))

## Overview

In this simulation, a Pursuer tries to catch an Evader on a generated city road graph before the Evader reaches a Goal tile (or survives until timeout). The project focuses on two parts:

1. Generating realistic, loop-rich city road networks using Wave Function Collapse (WFC).
2. Comparing classical and incremental search algorithms when the start point and destination change over time, alongside adversarial strategies for the Evader.

## Procedural City Generation (WFC)

Implemented in `Assets/Scripts/WFCCityGenerator.cs`.

### Why WFC instead of Maze Generators?

Standard maze algorithms like Recursive Backtracking and Randomized Prim's produce spanning trees with no cycles. Because there is only one path between any two points, an Evader has no escape route if the Pursuer stands between it and the Goal. City street grids have blocks, loops, and multi-way intersections, which make pursuit and evasion much more interesting.

### How It Works

The generator fills a 2D grid using five base tile rules (`Pavement`, `Straight`, `Corner`, `TJunc`, `XJunc`). Rotatable tiles are expanded in 90-degree clockwise steps with symmetric duplicates removed.

Each tile edge uses one of three sockets:

- `Pavement`: open ground edge; can connect to `Pavement` or `RoadCurb`.
- `RoadCurb`: side edge of a road tile; must connect to `Pavement`, which prevents two roads from spawning side-by-side.
- `RoadOpen`: active road end; must connect to another `RoadOpen`.

The solver follows a standard constraint satisfaction loop:

1. **Initialization:** Assign all valid tile variants to each cell, pre-collapse the outer border ring to pavement, and filter out `RoadOpen` sockets pointing off the map edge.
2. **Observation:** Pick the uncollapsed cell with the lowest entropy (fewest remaining valid tiles), breaking ties randomly.
3. **Collapse:** Choose a tile from the remaining options using configured tile weights.
4. **Propagation:** Run AC-3 constraint propagation to prune incompatible neighbor options.
5. **Retry:** If any cell hits zero valid options (contradiction), restart the attempt (up to `maxAttempts`) and keep the best valid grid.


### Road Graph Extraction

Once a grid is solved, `WFCCityGenerator` attaches a `RoadGraphNode` (`Assets/Scripts/RoadGraphNode.cs`) to every road tile and connects undirected graph edges strictly across matching `RoadOpen` sockets. `PursuitEvasionManager` then spawns the Pursuer, Evader, and Goal on the largest connected road component with configurable minimum BFS hop distances.

## Search Algorithms

### Pursuer Pathfinding (`AStarPathfinder.cs`)

All pursuer algorithms search over the discrete `RoadGraphNode` graph using Euclidean edge weights and Manhattan distance (`|dx| + |dz|`) as the heuristic, replanning at a configurable interval (`repathRate`).

- **A\*:** Breaks `f`-cost ties toward higher `g`-cost to expand fewer nodes along equal-cost corridors.
- **Moving Target Adaptive A\* (MTA\*):** After reaching the goal, updates every expanded node with `H(s) = max(H(s), g(goal) - g(s))`. When the target moves from `g` to `g'`, shifts cached heuristics by `h(g, g')` (`H(s) = max(h_base(s, g'), H(s) - h(g, g'))`) so the heuristic remains consistent.
- **D\* Lite:** Searches backward from goal to start, tracking `g` and `rhs` estimates and adjusting priority keys with `k_m` as the agent moves. When the goal stays fixed, subsequent steps only expand a handful of inconsistent vertices; if the target moves to a new node, the search table re-initializes from the new goal.

### Evader AI (`EvaderAI.cs`)

The Evader evaluates the live road graph to avoid capture while heading toward the Goal. Three main strategies are compared:

**Baseline A\*** (`ShortestPathBaseline`): Standard A\* to Goal 
**Threat-Aware A\*** (`ThreatAwareAStar`): A\* + danger-zone edge penalties 
**Minimax Alpha-Beta** (`MinimaxAlphaBeta`): Alternating lookahead tree with pruning 

## Key Scripts

- `Assets/Scripts/WFCCityGenerator.cs` - Socket-based WFC city solver, layout quality rules, animated showcase mode, and road graph builder.
- `Assets/Scripts/RoadGraphNode.cs` - Discrete road tile graph node storing grid coordinates and neighbor links.
- `Assets/Scripts/AStarPathfinder.cs` - Multi-algorithm pursuer pathfinder (A\*, Dijkstra, Greedy Best-First, MTA\*, D\* Lite).
- `Assets/Scripts/EvaderAI.cs` - Evader pathfinding and adversarial strategies (Baseline A\*, Threat-Aware A\*, Minimax Alpha-Beta).
- `Assets/Scripts/PursuitEvasionManager.cs` - Match rules (capture, goal escape, timeout), fair hop-distance spawning, round stats, and HUD.
- `Assets/Scripts/SearchStatsDebugger.cs` - Live HUD and stopwatch tracking WFC solve time, search latency, and node expansions.
- `Assets/Scripts/SearchBenchmarkRunner.cs` - Headless multi-seed benchmark runner exporting CSV logs.
- `Assets/Scripts/GameOverSceneManager.cs` - Game Over overlay and scene/round restart handling.
- `Assets/Scripts/NavmeshMove.cs` - Unity NavMesh movement baseline used in `EnviTest.unity`.

## Setup & Running (Unity)

### Prerequisites

- Unity Hub
- Unity Editor `6000.3.8f1` (Unity 6) with Universal Render Pipeline (URP)
- Python 3 with `pandas`, `numpy`, and `matplotlib` (optional, for plotting benchmark CSVs)

### Opening the Project

1. Clone the repository:
   ```bash
   git clone https://github.com/Junaidsgs/Dynamic-Search-for-Pursuit-Evasion-Game.git
   ```
2. In **Unity Hub**, click **Add -> Add project from disk** and select `code/UnityProject/DS_PEG`.
3. Open the project with Unity `6000.3.8f1`.

### Running the Simulation

1. Open `Assets/WFC.unity` for the WFC city and pursuit-evasion simulation (or `Assets/EnviTest.unity` for NavMesh environment tests).
2. Select the **Pursuer** (`AStarPathfinder`) and **Evader** (`EvaderAI`) objects in the Hierarchy to pick their algorithms in the Inspector.
3. Press **Play**. Live performance stats appear in the top-left (`SearchStatsDebugger`) and match stats in the top-right (`PursuitEvasionManager`).
4. To regenerate a city manually, right-click `WFCCityGenerator` in the Inspector and choose **Generate City**.

### Runtime Controls

- `R`: Restart the current round on the same city.
- `G`: Reload and generate a new city.
- `Space` / `Enter`: Restart scene from the Game Over screen.
- `1` - `5` and `V` (when `animateGeneration` is enabled on `WFCCityGenerator`): Play the animated cell-by-cell collapse for WFC Stages 1-5 or replay the current stage.

## Limitations & Next Steps

### Current Limitations

- Limited to a single Pursuer vs. a single Evader (1v1).
- Rectangular city grids only.
- Equal movement speed for both Pursuer and Evader.
- In some road layouts, the Evader can get stuck circling a single road loop.

### Next Steps

- Multi-agent coordination (multiple Pursuers cooperating to corner an Evader).
- Playable demo mode allowing the user to control either the Pursuer or the Evader.
- Dynamic traffic and obstacle avoidance for both agents.
- Richer NPC behaviors, missions, and UI polish.
