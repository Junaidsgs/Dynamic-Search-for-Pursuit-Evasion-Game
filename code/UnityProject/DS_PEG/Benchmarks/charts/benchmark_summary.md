# Search Algorithm Benchmark Summary

- **Grid Sizes Tested**: 15x15, 25x25, 35x35
- **Unique Seeds**: 45
- **Total Episode Records**: 1575

## Static Single-Shot (Start -> Goal)

| Algorithm | Mean Search Time (ms) | Mean Nodes Expanded | Mean Path Cost | Optimality Ratio | Est. Travel Time (s) | Success Rate |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| A* | 0.2734 | 71.4 | 53.02 | 1.0000x | 15.15 | 100.0% |
| Dijkstra (UCS) | 0.4798 | 190.2 | 53.02 | 1.0000x | 15.15 | 100.0% |
| Greedy Best-First | 0.1609 | 43.3 | 59.19 | 1.1046x | 16.91 | 100.0% |
| MTA* (Adaptive A*) | 0.3059 | 71.4 | 53.02 | 1.0000x | 15.15 | 100.0% |
| D* Lite | 0.3203 | 90.4 | 53.02 | 1.0000x | 15.15 | 100.0% |

## Moving Agent -> Stationary Goal

| Algorithm | Total Compute Time (ms) | Mean Time / Repath (ms) | Total Nodes Expanded | Mean Nodes / Repath | Travel Time to Dest (s) | Avg Steps | Success Rate |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| A* | 17.4234 | 0.3034 | 4217.5 | 75.1 | 26.06 | 45.6 | 100.0% |
| Dijkstra (UCS) | 32.9422 | 0.6087 | 10438.8 | 193.8 | 26.06 | 45.6 | 100.0% |
| Greedy Best-First | 16.2733 | 0.1678 | 4942.3 | 51.3 | 45.12 | 79.0 | 86.7% |
| MTA* (Adaptive A*) | 10.8658 | 0.1961 | 2152.6 | 40.0 | 26.06 | 45.6 | 100.0% |
| D* Lite | 1.5467 | 0.0309 | 145.8 | 3.0 | 26.06 | 45.6 | 100.0% |

## Moving Target Pursuit (Pursuer -> Moving Evader)

| Algorithm | Total Compute Time (ms) | Mean Time / Repath (ms) | Total Nodes Expanded | Mean Nodes / Repath | Travel Time to Dest (s) | Avg Steps | Success Rate |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| A* | 17.0535 | 0.3701 | 3806.0 | 85.5 | 20.01 | 35.0 | 100.0% |
| Dijkstra (UCS) | 26.3131 | 0.5936 | 8478.1 | 196.7 | 20.03 | 35.0 | 100.0% |
| Greedy Best-First | 11.0587 | 0.1921 | 2940.6 | 53.4 | 25.73 | 45.0 | 100.0% |
| MTA* (Adaptive A*) | 13.0214 | 0.2954 | 1911.4 | 45.6 | 20.01 | 35.0 | 100.0% |
| D* Lite | 5.1843 | 0.1204 | 1402.3 | 32.3 | 20.03 | 35.0 | 100.0% |

## Generated Charts

- `comparison_static_single_shot.png`
- `comparison_moving_agent.png`
- `comparison_moving_target.png`
- `scaling_by_grid_size.png`
- `speed_vs_optimality.png`
- `repath_efficiency_by_step.png`
