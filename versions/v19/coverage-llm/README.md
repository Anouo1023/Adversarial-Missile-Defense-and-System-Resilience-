# coverage-llm

Python service that proposes radar layouts for the v19 coverage monitor. It answers the C# monitor's
`coverage.plan.request` over NATS request/reply (the monitor waits 30 s; this service gives up after 25 s).

Flow (LangGraph): build the prompt, ask the LLM for structured candidates, check them with `evaluate_layout`,
and ask again (at most 2 retries) when no candidate is valid or the best one is clearly worse than the
algorithm's baseline. The final attempt's candidates, at most 3, go back as they are; the C# monitor
validates them again and recomputes the coverage, so nothing here is trusted.

## Setup

```powershell
cd coverage-llm
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -e ".[dev]"
```

## Run

```powershell
$env:OPENAI_API_KEY = "<your key>"      # only in the environment, never in code or in files
.\.venv\Scripts\python.exe -m coverage_llm
```

| Variable | Default | Meaning |
|---|---|---|
| `OPENAI_API_KEY` | none | Required unless dry run |
| `OPENAI_MODEL` | `gpt-6-luna` | Model name; change it here if your account uses another |
| `OPENAI_REASONING_EFFORT` | model default | For example `low`: a reasoning model then answers faster, usually with less careful layouts |
| `NATS_URL` | `nats://192.168.50.138:4222` | NATS server |
| `NATS_TOKEN` | local `nats.conf` | Read from `%LOCALAPPDATA%\Programs\nats-server\nats.conf` when not set |
| `COVERAGE_LLM_TIMEOUT` | `25` | Seconds before the service answers with a timeout error. Keep it below the C# monitor's `LLM_TIMEOUT_SECONDS` (default 30) |
| `COVERAGE_LLM_DRY_RUN` | off | `1` skips the LLM and echoes the baseline, for wiring tests |

## Tests

```powershell
.\.venv\Scripts\python.exe -m pytest
$env:COVERAGE_LLM_INTEGRATION = "1"; .\.venv\Scripts\python.exe -m pytest   # also uses the NATS server
```

The coverage calculation is a second copy of the C# one. Both must reproduce
`../shared-test-data/coverage-vectors.json`, and the C# tests also check that the request they send equals
`../shared-test-data/sample-request.json`, which the Python tests parse.

The real OpenAI call is not covered by the tests (it needs a key and costs money); only the dry run was
exercised end to end.
