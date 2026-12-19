"""Runs the real service loop against the NATS server. Off by default: set COVERAGE_LLM_INTEGRATION=1."""

import asyncio
import json
import os

import nats
import pytest

from coverage_llm.proposer import make_dry_run_proposer
from coverage_llm.service import REQUEST_SUBJECT, Settings, serve

pytestmark = pytest.mark.skipif(
    os.environ.get("COVERAGE_LLM_INTEGRATION") != "1", reason="set COVERAGE_LLM_INTEGRATION=1 to use the NATS server"
)


@pytest.mark.integration
async def test_request_reply_over_nats(sample_request_json):
    settings = Settings.from_environment()
    server = asyncio.create_task(serve(settings, make_dry_run_proposer()))
    client = await nats.connect(settings.nats_url, token=settings.nats_token, name="coverage-llm-test")
    try:
        await asyncio.sleep(0.5)  # let the service subscribe

        message = await client.request(REQUEST_SUBJECT, sample_request_json.encode("utf-8"), timeout=10)
        reply = json.loads(message.data)

        assert reply["request_id"] == "sample-request-1"
        assert reply["error"] is None
        assert reply["candidates"][0]["layout"] == {"pi1": 0, "pi2": 100, "pi4": 95}
    finally:
        server.cancel()
        await asyncio.gather(server, return_exceptions=True)
        await client.drain()
