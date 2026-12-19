import pytest

from coverage_llm.graph import build_graph
from coverage_llm.schemas import PlanRequest

from conftest import proposal

# Good layouts for the sample request (pi1, pi2, pi4 online). The baseline covers 75.3%.
BASELINE = {"pi1": 0, "pi2": 100, "pi4": 95}


class ScriptedProposer:
    """Answers each call with the next scripted proposal (or raises it if it is an exception)."""

    def __init__(self, *answers):
        self.answers = list(answers)
        self.calls = []

    async def __call__(self, messages, request):
        self.calls.append(messages)
        answer = self.answers.pop(0)
        if isinstance(answer, Exception):
            raise answer
        return answer


async def run(request: PlanRequest, proposer, max_retries=2):
    return await build_graph(proposer, max_retries=max_retries).ainvoke({"request": request, "attempt": 0})


async def test_a_good_first_answer_is_accepted_without_retry(sample_request):
    proposer = ScriptedProposer(proposal(BASELINE))

    state = await run(sample_request, proposer)

    assert len(proposer.calls) == 1
    assert state["evaluations"][0].valid
    assert state["error"] is None


async def test_an_invalid_answer_is_retried_with_the_problems_as_feedback(sample_request):
    proposer = ScriptedProposer(
        proposal({"pi1": 500, "pi2": 100, "pi4": 95}),
        proposal(BASELINE),
    )

    state = await run(sample_request, proposer)

    assert len(proposer.calls) == 2
    retry_prompt = proposer.calls[1][1][1]
    assert "INVALID" in retry_prompt and "outside its rail" in retry_prompt
    assert state["evaluations"][0].valid


async def test_a_valid_but_poor_answer_is_retried_when_a_baseline_exists(sample_request):
    # Three bottom-edge radars stacked in the corner cover far less than the baseline's 75%.
    poor = {"pi1": -150, "pi2": -120, "pi4": 0}
    proposer = ScriptedProposer(proposal(poor), proposal(BASELINE))

    state = await run(sample_request, proposer)

    assert len(proposer.calls) == 2
    assert "clearly less than the baseline" in proposer.calls[1][1][1]
    assert state["evaluations"][0].coverage >= sample_request.baseline.coverage - 0.02


async def test_a_poor_answer_is_accepted_when_there_is_no_baseline(sample_request):
    request = sample_request.model_copy(update={"baseline": None})
    proposer = ScriptedProposer(proposal({"pi1": -150, "pi2": -120, "pi4": 0}))

    await run(request, proposer)

    assert len(proposer.calls) == 1


async def test_retrying_stops_after_two_retries(sample_request):
    bad = proposal({"pi1": 500, "pi2": 100, "pi4": 95})
    proposer = ScriptedProposer(bad, bad, bad)

    state = await run(sample_request, proposer)

    assert len(proposer.calls) == 3
    assert not any(e.valid for e in state["evaluations"])


async def test_an_llm_failure_is_reported_and_not_retried(sample_request):
    proposer = ScriptedProposer(RuntimeError("quota exceeded"))

    state = await run(sample_request, proposer)

    assert len(proposer.calls) == 1
    assert "RuntimeError: quota exceeded" in state["error"]
    assert state.get("proposal") is None


async def test_an_earlier_answer_survives_a_failure_during_a_retry(sample_request):
    bad = proposal({"pi1": 500, "pi2": 100, "pi4": 95})
    proposer = ScriptedProposer(bad, RuntimeError("network down"))

    state = await run(sample_request, proposer)

    assert len(proposer.calls) == 2
    assert state["proposal"] is bad
    assert state["llm_failed"] is True


async def test_only_the_first_three_candidates_are_checked(sample_request):
    layouts = [{"pi1": 10 * i, "pi2": 100, "pi4": 95} for i in range(5)]
    proposer = ScriptedProposer(proposal(*layouts))

    state = await run(sample_request, proposer)

    assert len(state["evaluations"]) == 3


async def test_the_prompt_describes_the_state_of_the_radars(sample_request):
    proposer = ScriptedProposer(proposal(BASELINE))

    await run(sample_request, proposer)

    system, user = proposer.calls[0][0][1], proposer.calls[0][1][1]
    assert "half disc" in system
    assert "pi3: OFFLINE (do not place)" in user
    assert "Operator goal: protect the upper left" in user
    assert '"pi4": 95' in user
