import math

import pytest

from coverage_llm.geometry import Placement, covered_cells, covers, evaluate_layout
from coverage_llm.schemas import FieldSpec

from conftest import load_vectors

VECTORS = load_vectors()
FIELD = FieldSpec(**VECTORS["field"])


@pytest.mark.parametrize("case", VECTORS["cases"], ids=lambda case: case["name"])
def test_coverage_matches_the_vector_shared_with_csharp(case):
    placements = [Placement(p["x"], p["y"], p["theta"], p["radius"]) for p in case["placements"]]

    assert covered_cells(FIELD, placements) == case["covered_cells"]


def test_cells_behind_the_radar_and_beyond_the_radius_are_not_covered():
    radar = Placement(0, 75, 90, 100)

    assert covers(radar, 0, 100)
    assert not covers(radar, 0, 50)
    assert covers(Placement(0, 0, 90, 100), 0, 99)
    assert not covers(Placement(0, 0, 90, 100), 0, 101)


def test_baseline_coverage_matches_the_number_the_csharp_monitor_computed(sample_request):
    evaluation = evaluate_layout(sample_request, sample_request.baseline.layout)

    assert evaluation.valid
    assert math.isclose(evaluation.coverage, sample_request.baseline.coverage, abs_tol=1e-12)
    assert evaluation.movement == 0  # the baseline keeps every radar where it is


def test_movement_is_measured_from_the_current_positions(sample_request):
    moved = evaluate_layout(sample_request, {"pi1": -50, "pi2": 100, "pi4": 75})

    assert moved.valid
    assert moved.movement == 50 + 0 + 20


class TestValidation:
    def check(self, request, layout):
        return evaluate_layout(request, layout)

    def test_accepts_a_complete_layout_inside_the_rails(self, sample_request):
        assert self.check(sample_request, {"pi1": -50, "pi2": 50, "pi4": 75}).valid

    def test_rejects_a_missing_layout(self, sample_request):
        assert not self.check(sample_request, None).valid

    def test_rejects_offline_and_unknown_radars(self, sample_request):
        result = self.check(sample_request, {"pi1": 0, "pi2": 100, "pi4": 95, "pi3": 50, "pi9": 0})

        assert any("'pi3' is not an online radar" in e for e in result.errors)
        assert any("'pi9' is not an online radar" in e for e in result.errors)

    def test_rejects_an_online_radar_without_a_position(self, sample_request):
        result = self.check(sample_request, {"pi1": 0, "pi2": 100})

        assert any("pi4: no position given" in e for e in result.errors)

    @pytest.mark.parametrize("position", [-151, 151, 1e12])
    def test_rejects_positions_outside_the_rail(self, sample_request, position):
        assert not self.check(sample_request, {"pi1": position, "pi2": 100, "pi4": 95}).valid

    @pytest.mark.parametrize("position", [10.5, math.nan, math.inf])
    def test_rejects_positions_that_are_not_whole_centimetres(self, sample_request, position):
        assert not self.check(sample_request, {"pi1": position, "pi2": 100, "pi4": 95}).valid

    def test_minimum_gap_applies_only_on_the_same_rail(self, sample_request):
        too_close = self.check(sample_request, {"pi1": 0, "pi2": 29, "pi4": 95})
        exact_gap = self.check(sample_request, {"pi1": 0, "pi2": 30, "pi4": 95})
        other_rail = self.check(sample_request, {"pi1": 0, "pi2": 100, "pi4": 0})

        assert any("closer than 30" in e for e in too_close.errors)
        assert exact_gap.valid
        assert other_rail.valid
