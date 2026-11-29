#!/usr/bin/env python3
"""
Generate comparison charts (PNG) and a Markdown summary report from
Unity SearchBenchmarkRunner CSV exports.

Usage:
    python3 Benchmarks/plot_benchmarks.py
    python3 Benchmarks/plot_benchmarks.py --input-dir Benchmarks --output-dir Benchmarks/charts
"""

import argparse
import os
from pathlib import Path

# Ensure matplotlib can write its cache even in restricted environments
if "MPLCONFIGDIR" not in os.environ:
    os.environ["MPLCONFIGDIR"] = "/tmp/mplconfig"

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
import pandas as pd


ALGO_ORDER = [
    "A*",
    "Dijkstra (UCS)",
    "Greedy Best-First",
    "MTA* (Adaptive A*)",
    "D* Lite",
]

ALGO_COLORS = {
    "A*": "#2563EB",
    "Dijkstra (UCS)": "#64748B",
    "Greedy Best-First": "#F59E0B",
    "MTA* (Adaptive A*)": "#10B981",
    "D* Lite": "#EF4444",
}

SCENARIO_TITLES = {
    "static_single_shot": "Static Single-Shot (Start -> Goal)",
    "moving_agent": "Moving Agent -> Stationary Goal",
    "moving_target": "Moving Target Pursuit (Pursuer -> Moving Evader)",
}


def get_ordered_algorithms(present_algos):
    ordered = [a for a in ALGO_ORDER if a in present_algos]
    extras = sorted(a for a in present_algos if a not in ordered)
    return ordered + extras


def get_color(algo, idx):
    if algo in ALGO_COLORS:
        return ALGO_COLORS[algo]
    palette = plt.rcParams["axes.prop_cycle"].by_key()["color"]
    return palette[idx % len(palette)]


def compute_optimality_ratio(df: pd.DataFrame) -> pd.DataFrame:
    """Attach optimal_cost from Dijkstra (fallback A*) per (scenario, grid_size, seed, trial_id)."""
    df = df.copy()
    keys = ["scenario", "grid_size", "seed", "trial_id"]

    ref = df[df["algorithm"] == "Dijkstra (UCS)"][keys + ["initial_path_cost"]].rename(
        columns={"initial_path_cost": "optimal_initial_cost"}
    )
    if ref.empty:
        ref = df[df["algorithm"] == "A*"][keys + ["initial_path_cost"]].rename(
            columns={"initial_path_cost": "optimal_initial_cost"}
        )

    df = df.merge(ref, on=keys, how="left")
    df["optimality_ratio"] = np.where(
        df["optimal_initial_cost"] > 0,
        df["initial_path_cost"] / df["optimal_initial_cost"],
        1.0,
    )
    return df


def plot_scenario_bars(df: pd.DataFrame, scenario: str, out_dir: Path):
    """2-panel bar chart per scenario: compute time and nodes expanded."""
    sub = df[df["scenario"] == scenario]
    if sub.empty:
        return None

    algos = get_ordered_algorithms(sub["algorithm"].unique())
    colors = [get_color(a, i) for i, a in enumerate(algos)]

    is_static = scenario == "static_single_shot"
    time_col = "mean_search_time_ms" if is_static else "total_search_time_ms"
    time_label = "Mean Search Time (ms)" if is_static else "Total Compute Time per Episode (ms)"
    exp_col = "mean_nodes_expanded" if is_static else "total_nodes_expanded"
    exp_label = "Mean Nodes Expanded" if is_static else "Total Nodes Expanded per Episode"

    metrics = [
        (time_col, time_label),
        (exp_col, exp_label),
    ]

    fig, axes = plt.subplots(1, 2, figsize=(11.5, 5.2))
    fig.suptitle(f"Algorithm Comparison — {SCENARIO_TITLES.get(scenario, scenario)}", fontsize=14, fontweight="bold")

    x = np.arange(len(algos))
    for ax, (col, ylabel) in zip(axes, metrics):
        means = [sub[sub["algorithm"] == a][col].mean() for a in algos]
        stds = [sub[sub["algorithm"] == a][col].std(ddof=1) if len(sub[sub["algorithm"] == a]) > 1 else 0.0 for a in algos]

        bars = ax.bar(x, means, yerr=stds, capsize=4, color=colors, edgecolor="#1E293B", linewidth=0.7, alpha=0.92)
        ax.set_ylabel(ylabel, fontsize=10)
        ax.set_xticks(x)
        ax.set_xticklabels(algos, rotation=28, ha="right", fontsize=9)
        ax.grid(axis="y", linestyle="--", alpha=0.4)
        ax.set_ylim(bottom=0)

        for bar, mean_val in zip(bars, means):
            fmt = f"{mean_val:.3f}" if mean_val < 1.0 else f"{mean_val:.1f}"
            ax.text(
                bar.get_x() + bar.get_width() / 2.0,
                bar.get_height(),
                fmt,
                ha="center",
                va="bottom",
                fontsize=8,
                fontweight="bold",
            )

    fig.tight_layout(rect=[0, 0, 1, 0.93])
    out_path = out_dir / f"comparison_{scenario}.png"
    fig.savefig(out_path, dpi=180)
    plt.close(fig)
    return out_path


def plot_grid_scaling(df: pd.DataFrame, out_dir: Path):
    """Line charts showing how compute time & nodes expanded scale with grid size."""
    grid_sizes = sorted(df["grid_size"].unique())
    if len(grid_sizes) < 2:
        return None

    scenarios = [s for s in ["static_single_shot", "moving_agent", "moving_target"] if s in df["scenario"].unique()]
    algos = get_ordered_algorithms(df["algorithm"].unique())

    fig, axes = plt.subplots(2, len(scenarios), figsize=(5.5 * len(scenarios), 8.2), squeeze=False)
    fig.suptitle("Scaling Across WFC Grid Sizes", fontsize=14, fontweight="bold")

    for col_idx, scenario in enumerate(scenarios):
        sub = df[df["scenario"] == scenario]
        is_static = scenario == "static_single_shot"
        time_col = "mean_search_time_ms" if is_static else "total_search_time_ms"
        exp_col = "mean_nodes_expanded" if is_static else "total_nodes_expanded"

        ax_time = axes[0, col_idx]
        ax_exp = axes[1, col_idx]

        for i, algo in enumerate(algos):
            algo_df = sub[sub["algorithm"] == algo]
            if algo_df.empty:
                continue
            grp = algo_df.groupby("grid_size")[[time_col, exp_col]].mean().reindex(grid_sizes)
            color = get_color(algo, i)
            ax_time.plot(grid_sizes, grp[time_col], marker="o", linewidth=2, label=algo, color=color)
            ax_exp.plot(grid_sizes, grp[exp_col], marker="s", linewidth=2, label=algo, color=color)

        ax_time.set_title(SCENARIO_TITLES.get(scenario, scenario), fontsize=11, fontweight="bold")
        ax_time.set_ylabel("Search Time (ms)" if is_static else "Total Episode Compute (ms)")
        ax_time.set_xticks(grid_sizes)
        ax_time.set_xticklabels([f"{g}x{g}" for g in grid_sizes])
        ax_time.grid(True, linestyle="--", alpha=0.4)

        ax_exp.set_xlabel("WFC Grid Size")
        ax_exp.set_ylabel("Nodes Expanded" if is_static else "Total Nodes Expanded")
        ax_exp.set_xticks(grid_sizes)
        ax_exp.set_xticklabels([f"{g}x{g}" for g in grid_sizes])
        ax_exp.grid(True, linestyle="--", alpha=0.4)

    handles, labels = axes[0, 0].get_legend_handles_labels()
    fig.legend(handles, labels, loc="lower center", ncol=min(6, len(labels)), frameon=True, bbox_to_anchor=(0.5, 0.01))
    fig.tight_layout(rect=[0, 0.06, 1, 0.94])

    out_path = out_dir / "scaling_by_grid_size.png"
    fig.savefig(out_path, dpi=180)
    plt.close(fig)
    return out_path


def plot_speed_vs_optimality(df: pd.DataFrame, out_dir: Path):
    """Scatter plot on static_single_shot comparing search time vs. path suboptimality ratio."""
    sub = df[df["scenario"] == "static_single_shot"]
    if sub.empty:
        return None

    algos = get_ordered_algorithms(sub["algorithm"].unique())

    fig, ax = plt.subplots(figsize=(8.2, 5.5))
    ax.set_title("Speed vs. Path Optimality (Static Single-Shot)", fontsize=13, fontweight="bold")

    for i, algo in enumerate(algos):
        a_df = sub[sub["algorithm"] == algo]
        if a_df.empty:
            continue
        x_val = a_df["mean_search_time_ms"].mean()
        y_val = a_df["optimality_ratio"].mean()
        size_val = max(80, a_df["mean_nodes_expanded"].mean() * 3.0)
        color = get_color(algo, i)

        ax.scatter(x_val, y_val, s=min(size_val, 800), color=color, alpha=0.85, edgecolors="#0F172A", linewidth=1.2, label=algo)
        ax.annotate(
            f"{algo}\n({y_val:.3f}x opt)",
            (x_val, y_val),
            textcoords="offset points",
            xytext=(8, 6),
            fontsize=8.5,
        )

    ax.axhline(1.0, color="#64748B", linestyle="--", linewidth=1.0, label="Optimal (1.00x)")
    ax.set_xlabel("Mean Compute Time per Search (ms) — lower is faster")
    ax.set_ylabel("Path Cost / Optimal Cost — 1.00 is optimal")
    ax.grid(True, linestyle="--", alpha=0.4)
    ax.legend(loc="best", fontsize=8.5)

    fig.tight_layout()
    out_path = out_dir / "speed_vs_optimality.png"
    fig.savefig(out_path, dpi=180)
    plt.close(fig)
    return out_path


def plot_step_curves(steps_df: pd.DataFrame, out_dir: Path):
    """Per-step nodes expanded & compute time curves showing incremental reuse (MTA* & D* Lite)."""
    if steps_df is None or steps_df.empty:
        return None

    scenarios = [s for s in ["moving_agent", "moving_target"] if s in steps_df["scenario"].unique()]
    if not scenarios:
        return None

    algos = get_ordered_algorithms(steps_df["algorithm"].unique())
    largest_grid = steps_df["grid_size"].max()
    sub_all = steps_df[steps_df["grid_size"] == largest_grid]

    fig, axes = plt.subplots(2, len(scenarios), figsize=(6.5 * len(scenarios), 8.0), squeeze=False)
    fig.suptitle(f"Per-Step Repath Efficiency ({largest_grid}x{largest_grid} Grid)", fontsize=14, fontweight="bold")

    for col_idx, scenario in enumerate(scenarios):
        sub = sub_all[sub_all["scenario"] == scenario]
        if sub.empty:
            continue

        # Limit x-axis to steps where at least 25% of seeds are still active so tails aren't noisy
        step_counts = sub.groupby("step")["seed"].nunique()
        min_seeds = max(1, int(np.ceil(step_counts.max() * 0.25)))
        valid_steps = step_counts[step_counts >= min_seeds].index
        sub = sub[sub["step"].isin(valid_steps)]

        ax_exp = axes[0, col_idx]
        ax_time = axes[1, col_idx]

        for i, algo in enumerate(algos):
            a_df = sub[sub["algorithm"] == algo]
            if a_df.empty:
                continue
            grp = a_df.groupby("step")[["nodes_expanded", "search_time_ms"]].mean()
            color = get_color(algo, i)
            ax_exp.plot(grp.index, grp["nodes_expanded"], marker="o", markersize=3.5, linewidth=2, label=algo, color=color)
            ax_time.plot(grp.index, grp["search_time_ms"], marker="s", markersize=3.5, linewidth=2, label=algo, color=color)

        ax_exp.set_title(SCENARIO_TITLES.get(scenario, scenario), fontsize=11, fontweight="bold")
        ax_exp.set_ylabel("Avg Nodes Expanded at Step")
        ax_exp.grid(True, linestyle="--", alpha=0.4)

        ax_time.set_xlabel("Repath Step Number")
        ax_time.set_ylabel("Avg Search Time at Step (ms)")
        ax_time.grid(True, linestyle="--", alpha=0.4)

    handles, labels = axes[0, 0].get_legend_handles_labels()
    fig.legend(handles, labels, loc="lower center", ncol=min(6, len(labels)), frameon=True, bbox_to_anchor=(0.5, 0.01))
    fig.tight_layout(rect=[0, 0.06, 1, 0.94])

    out_path = out_dir / "repath_efficiency_by_step.png"
    fig.savefig(out_path, dpi=180)
    plt.close(fig)
    return out_path


def write_markdown_summary(df: pd.DataFrame, generated_charts, out_path: Path):
    """Write a clean Markdown summary table for reports/slides."""
    lines = ["# Search Algorithm Benchmark Summary", ""]

    grid_sizes = sorted(df["grid_size"].unique())
    seeds = df["seed"].nunique()
    lines.append(
        f"- **Grid Sizes Tested**: {', '.join(f'{g}x{g}' for g in grid_sizes)}"
    )
    lines.append(f"- **Unique Seeds**: {seeds}")
    lines.append(f"- **Total Episode Records**: {len(df)}")
    lines.append("")

    for scenario in ["static_single_shot", "moving_agent", "moving_target"]:
        sub = df[df["scenario"] == scenario]
        if sub.empty:
            continue

        algos = get_ordered_algorithms(sub["algorithm"].unique())
        lines.append(f"## {SCENARIO_TITLES.get(scenario, scenario)}")
        lines.append("")

        if scenario == "static_single_shot":
            lines.append(
                "| Algorithm | Mean Search Time (ms) | Mean Nodes Expanded | Mean Path Cost | Optimality Ratio | Est. Travel Time (s) | Success Rate |"
            )
            lines.append("| :--- | ---: | ---: | ---: | ---: | ---: | ---: |")
            for algo in algos:
                a = sub[sub["algorithm"] == algo]
                lines.append(
                    f"| {algo} | {a['mean_search_time_ms'].mean():.4f} | "
                    f"{a['mean_nodes_expanded'].mean():.1f} | "
                    f"{a['initial_path_cost'].mean():.2f} | "
                    f"{a['optimality_ratio'].mean():.4f}x | "
                    f"{a['travel_time_sec'].mean():.2f} | "
                    f"{a['reached_goal'].mean() * 100:.1f}% |"
                )
        else:
            lines.append(
                "| Algorithm | Total Compute Time (ms) | Mean Time / Repath (ms) | Total Nodes Expanded | Mean Nodes / Repath | Travel Time to Dest (s) | Avg Steps | Success Rate |"
            )
            lines.append("| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |")
            for algo in algos:
                a = sub[sub["algorithm"] == algo]
                lines.append(
                    f"| {algo} | {a['total_search_time_ms'].mean():.4f} | "
                    f"{a['mean_search_time_ms'].mean():.4f} | "
                    f"{a['total_nodes_expanded'].mean():.1f} | "
                    f"{a['mean_nodes_expanded'].mean():.1f} | "
                    f"{a['travel_time_sec'].mean():.2f} | "
                    f"{a['steps_to_reach'].mean():.1f} | "
                    f"{a['reached_goal'].mean() * 100:.1f}% |"
                )

        lines.append("")

    if generated_charts:
        lines.append("## Generated Charts")
        lines.append("")
        for chart in generated_charts:
            lines.append(f"- `{chart.name}`")
        lines.append("")

    out_path.write_text("\n".join(lines), encoding="utf-8")
    return out_path


def main():
    parser = argparse.ArgumentParser(description="Plot Unity search algorithm benchmark results.")
    parser.add_argument("--input-dir", default="Benchmarks", help="Directory containing benchmark CSV files.")
    parser.add_argument("--output-dir", default=None, help="Directory to write PNG charts and summary.md.")
    args = parser.parse_args()

    input_dir = Path(args.input_dir)
    output_dir = Path(args.output_dir) if args.output_dir else input_dir / "charts"
    output_dir.mkdir(parents=True, exist_ok=True)

    episodes_csv = input_dir / "benchmark_episodes.csv"
    steps_csv = input_dir / "benchmark_steps.csv"

    if not episodes_csv.exists():
        raise FileNotFoundError(
            f"Could not find {episodes_csv}. Run SearchBenchmarkRunner in Unity first."
        )

    episodes_df = pd.read_csv(episodes_csv)
    episodes_df = compute_optimality_ratio(episodes_df)

    steps_df = pd.read_csv(steps_csv) if steps_csv.exists() else None

    generated = []
    for scenario in ["static_single_shot", "moving_agent", "moving_target"]:
        p = plot_scenario_bars(episodes_df, scenario, output_dir)
        if p:
            generated.append(p)

    for p in [
        plot_grid_scaling(episodes_df, output_dir),
        plot_speed_vs_optimality(episodes_df, output_dir),
        plot_step_curves(steps_df, output_dir),
    ]:
        if p:
            generated.append(p)

    summary_path = write_markdown_summary(episodes_df, generated, output_dir / "benchmark_summary.md")

    print(f"Generated {len(generated)} charts in: {output_dir.resolve()}")
    for chart in generated:
        print(f"  - {chart}")
    print(f"Summary table: {summary_path}")


if __name__ == "__main__":
    main()
