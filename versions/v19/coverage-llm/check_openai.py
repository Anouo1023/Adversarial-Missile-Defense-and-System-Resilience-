"""One real OpenAI call, timed, to find out why the service is slow or failing.

Run in the same PowerShell window where OPENAI_API_KEY is set (the key is never printed):
    .\\.venv\\Scripts\\python.exe check_openai.py
"""

from __future__ import annotations

import asyncio
import os
import sys
import time
from pathlib import Path

from coverage_llm.geometry import evaluate_layout
from coverage_llm.graph import Messages
from coverage_llm.prompt import SYSTEM_PROMPT, build_user_message
from coverage_llm.proposer import make_openai_proposer
from coverage_llm.schemas import PlanRequest, candidate_layout

SAMPLE = Path(__file__).resolve().parents[1] / "shared-test-data" / "sample-request.json"
GIVE_UP_S = 120


async def main() -> int:
    if not os.environ.get("OPENAI_API_KEY"):
        print("OPENAI_API_KEY is not set in this window.")
        return 1

    model = os.environ.get("OPENAI_MODEL", "gpt-6-luna")
    effort = os.environ.get("OPENAI_REASONING_EFFORT") or None
    request = PlanRequest.model_validate_json(SAMPLE.read_text(encoding="utf-8"))
    messages: Messages = [("system", SYSTEM_PROMPT), ("user", build_user_message(request))]
    print(f"model: {model}; reasoning effort: {effort or 'default'}; asking once (gives up after {GIVE_UP_S} s)...")

    started = time.perf_counter()
    try:
        result = await asyncio.wait_for(make_openai_proposer(model, effort)(messages, request), GIVE_UP_S)
    except asyncio.TimeoutError:
        print(f"No answer after {GIVE_UP_S} s: the model is very slow or the connection hangs.")
        return 2
    except Exception as exception:
        print(f"FAILED after {time.perf_counter() - started:.1f} s: {type(exception).__name__}: {str(exception)[:400]}")
        return 3

    print(f"Answered in {time.perf_counter() - started:.1f} s with {len(result.candidates)} candidate(s):")
    for index, candidate in enumerate(result.candidates[:3], start=1):
        evaluation = evaluate_layout(request, candidate_layout(candidate))
        status = f"valid, covers {evaluation.coverage:.1%}" if evaluation.valid else "INVALID: " + "; ".join(evaluation.errors)
        layout = {item.radar_id: item.position_cm for item in candidate.positions}
        print(f"  #{index}: {layout} -> {status}")
        print(f"       {candidate.reason}")
    return 0


if __name__ == "__main__":
    sys.exit(asyncio.run(main()))
