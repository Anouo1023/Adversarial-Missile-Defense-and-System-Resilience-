"""Where the proposals come from: OpenAI through LangChain, or a dry-run stand-in."""

from __future__ import annotations

from .geometry import current_position
from .graph import Messages
from .schemas import CandidateProposal, PlanRequest, Proposal, RadarPosition


def make_openai_proposer(model: str, reasoning_effort: str | None = None):
    """Ask an OpenAI model for structured proposals. The API key is read from OPENAI_API_KEY.

    A lower reasoning_effort (for example "low") makes a reasoning model answer faster.
    """
    from langchain_openai import ChatOpenAI

    options = {"reasoning_effort": reasoning_effort} if reasoning_effort else {}
    structured = ChatOpenAI(model=model, **options).with_structured_output(Proposal)

    async def propose(messages: Messages, request: PlanRequest) -> Proposal:
        result = await structured.ainvoke(messages)
        return result if isinstance(result, Proposal) else Proposal.model_validate(result)

    return propose


def make_dry_run_proposer():
    """No LLM: echoes the algorithm's baseline (or the current positions). For wiring tests only."""

    async def propose(messages: Messages, request: PlanRequest) -> Proposal:
        online = [radar for radar in request.radars if radar.online]
        if request.baseline is not None:
            layout = {radar.id: request.baseline.layout.get(radar.id, current_position(radar)) for radar in online}
        else:
            layout = {radar.id: current_position(radar) for radar in online}
        candidate = CandidateProposal(
            positions=[RadarPosition(radar_id=i, position_cm=p) for i, p in layout.items()],
            zones=[],
            reason="dry run: no LLM was asked",
        )
        return Proposal(candidates=[candidate])

    return propose
