"""LangGraph flow: build the prompt, ask the LLM, self-check with evaluate_layout, retry when needed."""

from __future__ import annotations

from typing import Awaitable, Callable, TypedDict

from langgraph.graph import END, START, StateGraph

from .geometry import Evaluation, evaluate_layout
from .prompt import SYSTEM_PROMPT, build_user_message
from .schemas import PlanRequest, Proposal, candidate_layout

# Messages are (role, text) pairs so the proposer stays independent of any LLM library.
Messages = list[tuple[str, str]]
Proposer = Callable[[Messages, PlanRequest], Awaitable[Proposal]]

MAX_CANDIDATES = 3
MAX_RETRIES = 2
# A valid answer still counts as poor when it covers this much less than the algorithm's baseline.
POOR_MARGIN = 0.02


class GraphState(TypedDict, total=False):
    request: PlanRequest
    attempt: int
    feedback: str | None
    messages: Messages
    proposal: Proposal | None
    evaluations: list[Evaluation]
    retry: bool
    llm_failed: bool
    error: str | None


def _describe(proposal: Proposal, evaluations: list[Evaluation]) -> str:
    lines = []
    for index, (candidate, evaluation) in enumerate(zip(proposal.candidates[:MAX_CANDIDATES], evaluations), start=1):
        if evaluation.valid:
            lines.append(f"- candidate {index}: valid, covers {evaluation.coverage:.1%}")
        else:
            lines.append(f"- candidate {index}: INVALID: {'; '.join(evaluation.errors)}")
    return "\n".join(lines)


def build_graph(proposer: Proposer, max_retries: int = MAX_RETRIES):
    """Compile the graph. The proposer is injected, so tests need no real LLM."""

    async def build_prompt(state: GraphState) -> GraphState:
        request = state["request"]
        return {"messages": [("system", SYSTEM_PROMPT), ("user", build_user_message(request, state.get("feedback")))]}

    async def llm_propose(state: GraphState) -> GraphState:
        try:
            proposal = await proposer(state["messages"], state["request"])
        except Exception as exception:  # the service reports any LLM failure instead of crashing
            # Keep an earlier usable answer from a previous attempt, if there is one.
            return {"llm_failed": True, "error": f"{type(exception).__name__}: {exception}"}
        return {"proposal": proposal, "error": None, "llm_failed": False}

    async def self_check(state: GraphState) -> GraphState:
        proposal = state.get("proposal")
        if state.get("llm_failed") or proposal is None:
            # An LLM failure (network, quota) will not improve by asking again at once.
            return {"retry": False, "evaluations": state.get("evaluations", [])}

        request = state["request"]
        evaluations = [evaluate_layout(request, candidate_layout(c)) for c in proposal.candidates[:MAX_CANDIDATES]]
        valid = [e for e in evaluations if e.valid]
        best = max((e.coverage for e in valid), default=None)

        poor = best is None or (request.baseline is not None and best < request.baseline.coverage - POOR_MARGIN)
        attempt = state.get("attempt", 0)
        if not poor or attempt >= max_retries:
            return {"evaluations": evaluations, "retry": False}

        if best is None:
            advice = "No candidate was valid."
        else:
            advice = (
                f"The best valid candidate covers {best:.1%}, clearly less than the baseline "
                f"({request.baseline.coverage:.1%}). Find a layout that covers more."
            )
        return {
            "evaluations": evaluations,
            "retry": True,
            "attempt": attempt + 1,
            "feedback": f"{_describe(proposal, evaluations)}\n{advice}",
        }

    def route(state: GraphState) -> str:
        return "build_prompt" if state.get("retry") else END

    graph = StateGraph(GraphState)
    graph.add_node("build_prompt", build_prompt)
    graph.add_node("llm_propose", llm_propose)
    graph.add_node("self_check", self_check)
    graph.add_edge(START, "build_prompt")
    graph.add_edge("build_prompt", "llm_propose")
    graph.add_edge("llm_propose", "self_check")
    graph.add_conditional_edges("self_check", route, {"build_prompt": "build_prompt", END: END})
    return graph.compile()
