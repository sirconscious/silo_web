"""Settings, read from the environment (and silo_Agent/.env, which is gitignored)."""

import os
from dataclasses import dataclass, field
from pathlib import Path

from dotenv import load_dotenv

# silo_Agent/.env, whatever the current directory is. Real environment variables win.
load_dotenv(Path(__file__).resolve().parent.parent / ".env", override=False)


def _list(name: str, default: str) -> list[str]:
    return [s.strip().rstrip("/") for s in os.getenv(name, default).split(",") if s.strip()]


@dataclass(frozen=True)
class Settings:
    # The OpenAI key is read by the OpenAI client itself (OPENAI_API_KEY); it is
    # never logged or sent anywhere else.
    openai_model: str = field(default_factory=lambda: os.getenv("OPENAI_MODEL", "gpt-5.6-luna"))
    # Optional: "minimal" / "low" / "medium" / "high" for reasoning models. Empty = the model's default.
    reasoning_effort: str = field(default_factory=lambda: os.getenv("OPENAI_REASONING_EFFORT", "").strip())
    # The Responses API (/v1/responses); false = /v1/chat/completions.
    use_responses_api: bool = field(
        default_factory=lambda: os.getenv("OPENAI_USE_RESPONSES_API", "true").strip().lower() not in ("0", "false", "no")
    )
    silo_api_url: str = field(
        default_factory=lambda: os.getenv("SILO_API_URL", "http://localhost:5014").rstrip("/")
    )
    # Where the browser downloads reports from (the API's public URL).
    silo_public_api_url: str = field(
        default_factory=lambda: os.getenv(
            "SILO_PUBLIC_API_URL", os.getenv("SILO_API_URL", "http://localhost:5014")
        ).rstrip("/")
    )
    # Postgres for the conversation memory. The tables go in their own schema.
    database_url: str = field(
        default_factory=lambda: os.getenv(
            "AGENT_DATABASE_URL", "postgresql://silo:CHANGE_ME@localhost:5433/mydb"
        )
    )
    db_schema: str = field(default_factory=lambda: os.getenv("AGENT_DB_SCHEMA", "agent"))
    # Browser origins allowed to call the agent (the web UI).
    origins: list[str] = field(default_factory=lambda: _list("AGENT_ORIGINS", "http://localhost:3000"))
    # Model + tool steps per message, so a confused model can't loop forever.
    max_steps: int = field(default_factory=lambda: int(os.getenv("AGENT_MAX_STEPS", "30")))
    max_message_chars: int = field(default_factory=lambda: int(os.getenv("AGENT_MAX_MESSAGE_CHARS", "4000")))


settings = Settings()
