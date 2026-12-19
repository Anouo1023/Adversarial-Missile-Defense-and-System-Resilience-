"""NATS request/reply service: coverage.plan.request in, one JSON reply out."""

from __future__ import annotations

import asyncio
import json
import logging
import os
import re
import time
from dataclasses import dataclass
from pathlib import Path

import nats
from pydantic import ValidationError

from .graph import MAX_CANDIDATES, Proposer, build_graph
from .schemas import PlanRequest, Proposal

LOG = logging.getLogger("coverage_llm")

REQUEST_SUBJECT = "coverage.plan.request"
DEFAULT_NATS_URL = "nats://192.168.50.138:4222"
DEFAULT_MODEL = "gpt-6-luna"
# The C# monitor waits 30 s; answering a little earlier lets it use the reply instead of falling back.
DEFAULT_TIMEOUT_S = 25.0


@dataclass(frozen=True)
class Settings:
    nats_url: str
    nats_token: str
    model: str
    timeout_s: float
    dry_run: bool
    reasoning_effort: str | None = None

    @staticmethod
    def from_environment() -> "Settings":
        return Settings(
            nats_url=os.environ.get("NATS_URL", DEFAULT_NATS_URL),
            nats_token=_nats_token(),
            model=os.environ.get("OPENAI_MODEL", DEFAULT_MODEL),
            timeout_s=float(os.environ.get("COVERAGE_LLM_TIMEOUT", DEFAULT_TIMEOUT_S)),
            dry_run=os.environ.get("COVERAGE_LLM_DRY_RUN", "") == "1",
            reasoning_effort=os.environ.get("OPENAI_REASONING_EFFORT") or None,
        )


def _nats_token() -> str:
    """NATS_TOKEN, or the token in this laptop's NATS server config, like the C# monitor."""
    token = os.environ.get("NATS_TOKEN", "").strip()
    if token:
        return token
    local = os.environ.get("LOCALAPPDATA")
    if local:
        path = Path(local, "Programs", "nats-server", "nats.conf")
        try:
            match = re.search(r'token:\s*"([^"]+)"', path.read_text(encoding="utf-8"))
        except OSError:
            match = None
        if match:
            return match.group(1)
    raise RuntimeError("Missing NATS token. Set NATS_TOKEN or run on the laptop hosting the NATS server.")


def _reply(request_id, state_version, model, candidates, started, error):
    return {
        "request_id": request_id,
        "state_version": state_version,
        "model": model,
        "candidates": candidates,
        "latency_ms": round((time.perf_counter() - started) * 1000),
        "error": error,
    }


def _candidates(proposal: Proposal) -> list[dict]:
    return [
        {
            "layout": {item.radar_id: item.position_cm for item in candidate.positions},
            "zones": [
                {"x": [zone.x_min, zone.x_max], "y": [zone.y_min, zone.y_max], "w": zone.weight}
                for zone in candidate.zones
            ],
            "reason": candidate.reason,
        }
        for candidate in proposal.candidates[:MAX_CANDIDATES]
    ]


async def handle_request(raw: bytes | str, proposer: Proposer, model: str, timeout_s: float) -> dict:
    """Turn one request message into the reply dictionary. Never raises: problems go into `error`."""
    started = time.perf_counter()
    try:
        request = PlanRequest.model_validate_json(raw)
    except ValidationError as exception:
        request_id, version = _best_effort_ids(raw)
        return _reply(request_id, version, model, [], started, f"bad request: {exception.error_count()} invalid field(s)")

    graph = build_graph(proposer)
    try:
        state = await asyncio.wait_for(graph.ainvoke({"request": request, "attempt": 0}), timeout_s)
    except asyncio.TimeoutError:
        return _reply(request.request_id, request.state_version, model, [], started, f"timed out after {timeout_s:g} s")
    except Exception as exception:  # a bug must not leave the monitor waiting for the full 30 s
        LOG.exception("planning failed")
        return _reply(request.request_id, request.state_version, model, [], started, f"{type(exception).__name__}: {exception}")

    proposal = state.get("proposal")
    if proposal is None:
        error = state.get("error") or "the LLM returned nothing"
        return _reply(request.request_id, request.state_version, model, [], started, error)
    # The final attempt's candidates go back as they are, valid or not; the C# monitor judges them.
    return _reply(request.request_id, request.state_version, model, _candidates(proposal), started, None)


def _best_effort_ids(raw: bytes | str) -> tuple[str | None, int]:
    try:
        data = json.loads(raw)
        return str(data.get("request_id")), int(data.get("state_version", 0))
    except (ValueError, AttributeError, TypeError):
        return None, 0


async def serve(settings: Settings, proposer: Proposer) -> None:
    client = await nats.connect(settings.nats_url, token=settings.nats_token, name="coverage-llm")
    pending: set[asyncio.Task] = set()

    async def answer(message) -> None:
        reply = await handle_request(message.data, proposer, settings.model, settings.timeout_s)
        LOG.info(
            "request %s v%s -> %s candidate(s), error=%s",
            reply["request_id"], reply["state_version"], len(reply["candidates"]), reply["error"],
        )
        await message.respond(json.dumps(reply, ensure_ascii=False).encode("utf-8"))

    async def on_request(message) -> None:
        # One task per request, so a slow LLM call never delays a newer request.
        task = asyncio.create_task(answer(message))
        pending.add(task)
        task.add_done_callback(pending.discard)

    await client.subscribe(REQUEST_SUBJECT, cb=on_request)
    LOG.info(
        "listening on %s (model %s, reasoning effort %s%s)", REQUEST_SUBJECT, settings.model,
        settings.reasoning_effort or "default", ", DRY RUN" if settings.dry_run else "",
    )
    try:
        await asyncio.Event().wait()
    finally:
        await client.drain()
