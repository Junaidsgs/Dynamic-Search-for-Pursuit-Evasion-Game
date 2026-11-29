# Dynamic Search for Pursuit-Evasion Game

A Unity-based simulation framework to analyze traditional search algorithms and explore single vs. multi-agent complexity in a dynamic Pursuit-Evasion Game on procedurally generated road networks.

---

## Project Goal

To design an experimental framework in **Unity** that evaluates **traditional search algorithms** (Dynamic A*, BFS, Minimax with Alpha-Beta pruning, and NavMesh baselines) in procedural city grids generated via **Wave Function Collapse (WFC)**, analyzing how search efficiency and capture performance scale from single-agent to multi-agent pursuit.

---

## Developer

- **Junaid Ahmad** — [`ja4893@rit.edu`](mailto:ja4893@rit.edu)  
  GitHub: [@Junaidsgs](https://github.com/Junaidsgs)

---

## Core Features & Architecture

- **Procedural City Generation (`WFCCityGenerator.cs`):** Uses socket-based Wave Function Collapse (Pavement, RoadCurb, RoadOpen) with KayKit city assets to generate connected road networks and automatically places the Pursuer, Evader, and Goal on the largest connected road component.
- **Road Graph Construction (`RoadGraphNode.cs`):** Builds a discrete topological waypoint graph directly from valid `RoadOpen` socket connections.
- **Dynamic Pathfinding (`AStarPathfinder.cs`, `NavmeshMove.cs`):** Real-time A* search with Manhattan heuristics and periodic replanning over the road graph, alongside Unity NavMesh baseline movement.
- **Benchmarking & Diagnostics (`SearchStatsDebugger.cs`):** Real-time on-screen GUI and stopwatch instrumentation tracking WFC solve time, road node count, search execution time (ms), nodes expanded, and path lengths.

---

## Algorithms

1. **Breadth-First Search (BFS):** Unweighted shortest path baseline.
2. **Dynamic A\* Search:** Heuristic-based dynamic pathfinding (Manhattan / Euclidean) with real-time replanning as the target moves.
3. **Minimax with Alpha-Beta Pruning:** Adversarial game-tree search to intercept the evader before it reaches its goal.
4. **Multi-Agent Coordination:** Scaling from a single pursuer to cooperative multi-pursuer search.

---

## Setup & Running (Unity)

### Prerequisites
- **Unity Hub**
- **Unity Editor:** `6000.3.8f1` (Unity 6) with Universal Render Pipeline (URP) support.

### Opening the Project
1. Clone the repository:
   ```bash
   git clone https://github.com/Junaidsgs/Dynamic-Search-for-Pursuit-Evasion-Game.git
   ```
2. Open **Unity Hub**, click **Add -> Add project from disk**, and select:
   ```text
   code/UnityProject/DS_PEG
   ```
3. Open the project in Unity `6000.3.8f1`.

### Running the Simulation
1. In the Unity Project window, open one of the scenes in `Assets/`:
   - `Assets/WFC.unity` — Procedural WFC city generation and road-graph A* pursuit-evasion simulation.
   - `Assets/EnviTest.unity` — Environment and NavMesh testing scene.
2. Press **Play** in the Unity Editor to generate the city, spawn agents, and view live benchmark metrics via the on-screen HUD (`SearchStatsDebugger`).
3. To regenerate the city layout in the editor or at runtime, right-click the `WFCCityGenerator` component in the Inspector and select **Generate City**.


