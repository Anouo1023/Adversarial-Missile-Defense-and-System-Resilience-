import asyncio
import json

from coverage_llm.proposer import make_dry_run_proposer
from coverage_llm.service import handle_request

from conftest import proposal

BASELINE = {"pi1": 0, "pi2": 100, "pi4": 95}


def fixed_proposer(*answers):
    async def propose(messages, request):
        return proposal(*answers)

    return propose


async def test_reply_carries_the_request_identity_and_candidates(sample_request_json):
    reply = await handle_request(sample_request_json, fixed_proposer(BASELINE), "test-model", 5)

    assert reply["request_id"] == "sample-request-1"
    assert reply["state_version"] == 1
    assert reply["model"] == "test-model"
    assert reply["error"] is None
    assert reply["candidates"][0]["layout"] == BASELINE
    assert reply["candidates"][0]["zones"] == []
    assert reply["candidates"][0]["reason"] == "test"
    assert isinstance(reply["latency_ms"], int)


async def test_reply_is_plain_json_the_csharp_side_can_parse(sample_request_json):
    reply = await handle_request(sample_request_json, fixed_proposer(BASELINE), "test-model", 5)

    parsed = json.loads(json.dumps(reply))

    assert set(parsed) == {"request_id", "state_version", "model", "candidates", "latency_ms", "error"}
    assert set(parsed["candidates"][0]) == {"layout", "zones", "reason"}


async def test_zones_use_the_agreed_x_y_w_shape(sample_request_json):
    from coverage_llm.schemas import CandidateProposal, Proposal, RadarPosition, WeightedZone

    async def propose(messages, request):
        return Proposal(candidates=[CandidateProposal(
            positions=[RadarPosition(radar_id=i, position_cm=p) for i, p in BASELINE.items()],
            zones=[WeightedZone(x_min=-150, x_max=0, y_min=75, y_max=150, weight=3)],
            reason="upper left",
        )])

    reply = await handle_request(sample_request_json, propose, "m", 5)

    assert reply["candidates"][0]["zones"] == [{"x": [-150, 0], "y": [75, 150], "w": 3}]


async def test_invalid_candidates_are_still_returned_for_the_monitor_to_judge(sample_request_json):
    bad = {"pi1": 500, "pi2": 100, "pi4": 95}

    reply = await handle_request(sample_request_json, fixed_proposer(bad), "m", 5)

    assert reply["error"] is None
    assert reply["candidates"][0]["layout"]["pi1"] == 500


async def test_only_three_candidates_are_returned(sample_request_json):
    layouts = [{"pi1": 10 * i, "pi2": 100, "pi4": 95} for i in range(5)]

    reply = await handle_request(sample_request_json, fixed_proposer(*layouts), "m", 5)

    assert len(reply["candidates"]) == 3


async def test_a_slow_llm_is_cut_off_before_the_monitors_deadline(sample_request_json):
    async def never(messages, request):
        await asyncio.sleep(60)

    reply = await handle_request(sample_request_json, never, "m", 0.1)

    assert reply["candidates"] == []
    assert reply["error"] == "timed out after 0.1 s"
    assert reply["request_id"] == "sample-request-1"


async def test_an_llm_failure_goes_into_the_error_field(sample_request_json):
    async def broken(messages, request):
        raise ConnectionError("no route")

    reply = await handle_request(sample_request_json, broken, "m", 5)

    assert reply["candidates"] == []
    assert reply["error"] == "ConnectionError: no route"


async def test_a_malformed_request_gets_an_error_reply_and_keeps_the_ids_it_can(sample_request_json):
    broken = json.loads(sample_request_json)
    del broken["field"]

    reply = await handle_request(json.dumps(broken), fixed_proposer(BASELINE), "m", 5)

    assert reply["error"].startswith("bad request")
    assert reply["request_id"] == "sample-request-1"
    assert reply["state_version"] == 1


async def test_text_that_is_not_json_gets_an_error_reply(sample_request_json):
    reply = await handle_request("not json", fixed_proposer(BASELINE), "m", 5)

    assert reply["error"].startswith("bad request")
    assert reply["request_id"] is None


async def test_the_dry_run_proposer_echoes_the_baseline(sample_request_json):
    reply = await handle_request(sample_request_json, make_dry_run_proposer(), "dry-run", 5)

    assert reply["candidates"][0]["layout"] == BASELINE
    assert "dry run" in reply["candidates"][0]["reason"]
