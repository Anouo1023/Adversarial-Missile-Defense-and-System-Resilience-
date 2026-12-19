"""Python copy of the C# coverage calculation and layout validation.

It is the LLM's self-check tool. The C# monitor stays the authority: it recomputes everything,
and both sides must pass the same vectors in shared-test-data/coverage-vectors.json.
"""

from __future__ import annotations

import math
from dataclasses import dataclass
from typing import Iterable, Mapping

from .schemas import FieldSpec, PlanRequest, RadarSpec

# Cell centres exactly on the heading's perpendicular line count as covered despite floating-point noise.
TOLERANCE = 1e-9


@dataclass(frozen=True)
class Placement:
    x: float
    y: float
    theta: int
    radius: int


@dataclass(frozen=True)
class Evaluation:
    valid: bool
    errors: list[str]
    covered_cells: int
    total_cells: int
    movement: int

    @property
    def coverage(self) -> float:
        return 0.0 if self.total_cells == 0 else self.covered_cells / self.total_cells


def cell_count(field: FieldSpec) -> int:
    return ((field.x_max - field.x_min) // field.grid_cm) * ((field.y_max - field.y_min) // field.grid_cm)


def covers(placement: Placement, cell_x: float, cell_y: float) -> bool:
    """A cell is covered when its centre is within the radius and in front of the radar (180 degree view)."""
    dx = cell_x - placement.x
    dy = cell_y - placement.y
    radius = float(placement.radius)
    if dx * dx + dy * dy > radius * radius:
        return False
    heading = placement.theta * math.pi / 180.0
    return dx * math.cos(heading) + dy * math.sin(heading) >= -TOLERANCE


def covered_cells(field: FieldSpec, placements: Iterable[Placement]) -> int:
    """Union of all placements; overlapping cells are counted once."""
    placements = list(placements)
    cols = (field.x_max - field.x_min) // field.grid_cm
    rows = (field.y_max - field.y_min) // field.grid_cm
    total = 0
    for row in range(rows):
        cy = field.y_min + (row + 0.5) * field.grid_cm
        for col in range(cols):
            cx = field.x_min + (col + 0.5) * field.grid_cm
            if any(covers(p, cx, cy) for p in placements):
                total += 1
    return total


def placement_at(radar: RadarSpec, position: int) -> Placement:
    if radar.rail.axis == "x":
        return Placement(position, radar.rail.fixed, radar.theta, radar.radius)
    return Placement(radar.rail.fixed, position, radar.theta, radar.radius)


def current_position(radar: RadarSpec) -> int:
    return radar.current.x if radar.rail.axis == "x" else radar.current.y


def same_rail(a: RadarSpec, b: RadarSpec) -> bool:
    return a.rail.axis == b.rail.axis and a.rail.fixed == b.rail.fixed


def evaluate_layout(request: PlanRequest, layout: Mapping[str, float] | None) -> Evaluation:
    """Check a layout against the rules the C# monitor enforces, and measure its coverage.

    A layout must give every online radar one whole-centimetre position on its own rail,
    name no other radar, and keep radars on the same rail at least min_gap_cm apart.
    """
    total = cell_count(request.field)
    if layout is None:
        return Evaluation(False, ["layout is missing"], 0, total, 0)

    online = {radar.id: radar for radar in request.radars if radar.online}
    errors: list[str] = []
    positions: dict[str, int] = {}

    for radar_id, value in layout.items():
        radar = online.get(radar_id)
        if radar is None:
            errors.append(f"'{radar_id}' is not an online radar")
            continue
        if not math.isfinite(value) or value != math.floor(value):
            errors.append(f"{radar_id}: position must be a whole number of cm")
            continue
        if value < radar.rail.min or value > radar.rail.max:
            errors.append(f"{radar_id}: position {value:g} is outside its rail ({radar.rail.min} to {radar.rail.max})")
            continue
        positions[radar_id] = int(value)

    for radar_id in online:
        if radar_id not in layout:
            errors.append(f"{radar_id}: no position given")

    placed = sorted(positions)
    for i, first in enumerate(placed):
        for second in placed[i + 1:]:
            if same_rail(online[first], online[second]) and abs(positions[first] - positions[second]) < request.min_gap_cm:
                errors.append(f"{first} and {second} are closer than {request.min_gap_cm} cm")

    if errors:
        return Evaluation(False, errors, 0, total, 0)

    covered = covered_cells(request.field, (placement_at(online[i], p) for i, p in positions.items()))
    movement = sum(abs(p - current_position(online[i])) for i, p in positions.items())
    return Evaluation(True, [], covered, total, movement)
