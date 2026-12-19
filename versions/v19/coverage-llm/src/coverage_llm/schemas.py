"""Message formats: the request/reply JSON shared with the C# monitor, and the LLM's structured output."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, ConfigDict, Field


class FieldSpec(BaseModel):
    x_min: int
    x_max: int
    y_min: int
    y_max: int
    grid_cm: int


class RailSpec(BaseModel):
    # "x": the radar slides along X (y is fixed); "y": it slides along Y (x is fixed).
    axis: Literal["x", "y"]
    fixed: int
    min: int
    max: int


class PointSpec(BaseModel):
    x: int
    y: int


class RadarSpec(BaseModel):
    id: str
    online: bool
    unstable: bool = False
    rail: RailSpec
    theta: int
    radius: int
    current: PointSpec


class BaselineSpec(BaseModel):
    layout: dict[str, int]
    coverage: float


class PlanRequest(BaseModel):
    """coverage.plan.request, sent by the C# monitor."""

    model_config = ConfigDict(extra="ignore")

    request_id: str
    state_version: int
    trigger: str
    field: FieldSpec
    min_gap_cm: int
    radars: list[RadarSpec]
    operator_goal: str | None = None
    baseline: BaselineSpec | None = None


# ---- what the LLM must produce (kept free of dict fields so strict JSON schemas work) ----


class RadarPosition(BaseModel):
    radar_id: str = Field(description="Id of an online radar, for example pi1")
    position_cm: int = Field(description="Whole-centimetre position along that radar's rail")


class WeightedZone(BaseModel):
    x_min: float
    x_max: float
    y_min: float
    y_max: float
    weight: float = Field(description="Importance of the zone, 1 is normal")


class CandidateProposal(BaseModel):
    positions: list[RadarPosition] = Field(description="One entry for every online radar")
    zones: list[WeightedZone] = Field(
        description="Zones derived from the operator goal; an empty list when there is no goal"
    )
    reason: str = Field(description="One or two sentences explaining the layout")


class Proposal(BaseModel):
    candidates: list[CandidateProposal] = Field(description="At most 3 different candidate layouts")


def candidate_layout(candidate: CandidateProposal) -> dict[str, float]:
    return {item.radar_id: float(item.position_cm) for item in candidate.positions}
