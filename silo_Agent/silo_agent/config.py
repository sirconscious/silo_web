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

    # Voice (the Assistant page's mic button). Speech to text: gpt-transcribe detects the language.
    voice_enabled: bool = field(
        default_factory=lambda: os.getenv("AGENT_VOICE", "true").strip().lower() not in ("0", "false", "no")
    )
    stt_model: str = field(default_factory=lambda: os.getenv("OPENAI_STT_MODEL", "gpt-transcribe"))
    # Text to speech. gpt-realtime-* models go through the Realtime API (the Speech API's
    # gpt-4o-mini-tts / tts-1 shut down on 2027-01-06); other names use /v1/audio/speech.
    tts_model: str = field(default_factory=lambda: os.getenv("OPENAI_TTS_MODEL", "gpt-realtime-2.1-mini"))
    tts_voice: str = field(default_factory=lambda: os.getenv("OPENAI_TTS_VOICE", "marin"))
    # Realtime models reason before speaking; "minimal" starts the audio in about a second.
    tts_reasoning_effort: str = field(default_factory=lambda: os.getenv("OPENAI_TTS_REASONING_EFFORT", "minimal").strip())
    openai_realtime_url: str = field(
        default_factory=lambda: os.getenv("OPENAI_REALTIME_URL", "wss://api.openai.com/v1/realtime")
    )
    # Recordings: at most this many bytes (the API's own limit is 25 MB).
    max_audio_bytes: int = field(default_factory=lambda: int(os.getenv("AGENT_MAX_AUDIO_BYTES", str(10 * 1024 * 1024))))
    # Replies longer than this are read up to a sentence end; the rest stays on screen.
    max_speech_chars: int = field(default_factory=lambda: int(os.getenv("AGENT_MAX_SPEECH_CHARS", "1500")))


settings = Settings()
