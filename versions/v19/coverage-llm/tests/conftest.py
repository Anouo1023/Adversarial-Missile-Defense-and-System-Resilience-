"""Shared helpers for the tests."""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from coverage_llm.schemas import CandidateProposal, PlanRequest, Proposal, RadarPosition

SHARED = Path(__file__).resolve().parents[2] / "shared-test-data"


@pytest.fixture
def sample_request() -> PlanRequest:
    """A request exactly as the C# monitor serialises it (pi1, pi2, pi4 online; pi3 offline)."""
    return PlanRequest.model_validate_json((SHARED / "sample-request.json").read_text(encoding="utf-8"))


@pytest.fixture
def sample_request_json() -> str:
    return (SHARED / "sample-request.json").read_text(encoding="utf-8")


def load_vectors() -> dict:
    return json.loads((SHARED / "coverage-vectors.json").read_text(encoding="utf-8"))


def proposal(*layouts: dict[str, int], reason: str = "test") -> Proposal:
    """A Proposal with one candidate per layout (radar id -> position)."""
    return Proposal(
        candidates=[
            CandidateProposal(
                positions=[RadarPosition(radar_id=i, position_cm=p) for i, p in layout.items()],
                zones=[],
                reason=reason,
            )
            for layout in layouts
        ]
    )
