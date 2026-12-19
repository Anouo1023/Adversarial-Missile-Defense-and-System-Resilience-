"""Prompt text for the layout proposal."""

from __future__ import annotations

import json

from .geometry import current_position
from .schemas import PlanRequest

SYSTEM_PROMPT = """\
You plan where to place small ultrasonic radars on a rectangular field so that as much of the field as possible is watched.

Geometry
- The field is x_min..x_max by y_min..y_max in centimetres (the origin is at the bottom centre; y grows upwards).
- Each radar sees a half disc: every point within `radius` cm and in front of it. Its heading `theta` is the direction in
  degrees from the +X axis, counter-clockwise (90 = looks up the field, 0 = looks right, 180 = looks left).
  Points behind the radar are not seen.
- Each radar can only slide along one edge ("rail") and its heading never changes:
  axis "x" means it moves along x at the fixed y; axis "y" means it moves along y at the fixed x.
  Its position is the x (or y) coordinate in whole centimetres between the rail's min and max.
- Radars on the same rail must be at least min_gap_cm apart.
- Only radars with online=true are placed. Do not mention offline radars in a layout.

Task
- Propose up to 3 clearly different candidate layouts. Every candidate lists exactly one position for every online radar.
- Maximise the area covered by the union of the half discs inside the field; overlaps are counted once.
- A radar close to a field edge wastes part of its half disc outside the field, so think about where each half disc ends up.
- If an operator goal is given, also turn it into weighted zones (rectangles in field coordinates, weight 1 is normal)
  and favour covering them; otherwise return an empty zones list.
- Keep each reason to one or two sentences.
"""


def build_user_message(request: PlanRequest, feedback: str | None = None) -> str:
    lines = [
        f"Trigger: {request.trigger}",
        f"Field: x {request.field.x_min}..{request.field.x_max}, y {request.field.y_min}..{request.field.y_max} cm",
        f"Minimum gap between radars on the same rail: {request.min_gap_cm} cm",
        "Radars:",
    ]
    for radar in request.radars:
        state = "online" if radar.online else "OFFLINE (do not place)"
        if radar.online and radar.unstable:
            state += ", unstable link"
        lines.append(
            f"- {radar.id}: {state}; rail axis {radar.rail.axis} at fixed {radar.rail.fixed}, "
            f"position {radar.rail.min}..{radar.rail.max}; theta {radar.theta}; radius {radar.radius}; "
            f"currently at {current_position(radar)}"
        )

    if request.baseline is not None:
        lines.append(
            "A conventional algorithm proposes this layout (covering about "
            f"{request.baseline.coverage:.1%}); you may use it as a hint or beat it: "
            f"{json.dumps(request.baseline.layout, sort_keys=True)}"
        )
    if request.operator_goal:
        lines.append(f"Operator goal: {request.operator_goal}")
    if feedback:
        lines.append("")
        lines.append("Your previous answer had problems. Fix them:")
        lines.append(feedback)
    return "\n".join(lines)
