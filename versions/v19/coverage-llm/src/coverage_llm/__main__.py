"""Run with: python -m coverage_llm   (OPENAI_API_KEY in the environment; COVERAGE_LLM_DRY_RUN=1 skips the LLM)."""

from __future__ import annotations

import asyncio
import logging
import os
import sys

from .proposer import make_dry_run_proposer, make_openai_proposer
from .service import Settings, serve


def main() -> int:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    try:
        settings = Settings.from_environment()
    except RuntimeError as exception:
        print(exception, file=sys.stderr)
        return 1

    if settings.dry_run:
        proposer = make_dry_run_proposer()
    else:
        if not os.environ.get("OPENAI_API_KEY"):
            print("Missing OPENAI_API_KEY. Set it in the environment (never in the code), or use COVERAGE_LLM_DRY_RUN=1.",
                  file=sys.stderr)
            return 1
        proposer = make_openai_proposer(settings.model, settings.reasoning_effort)

    try:
        asyncio.run(serve(settings, proposer))
    except KeyboardInterrupt:
        pass
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
