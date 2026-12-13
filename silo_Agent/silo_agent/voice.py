"""Voice for the Assistant page: speech to text and text to speech, server side.

The browser records the user's voice and sends the audio here; the OpenAI key
never leaves this server. The transcript then goes to the agent as a normal
chat message, so permissions and confirmations are exactly the same as typing.

- Speech to text: POST /v1/audio/transcriptions with `gpt-transcribe` (it
  detects the language itself and reports it in `languages`).
- Text to speech: the OpenAI Speech API (`gpt-4o-mini-tts`, `tts-1`...) shuts
  down on 2027-01-06; its replacement is `gpt-realtime-2.1-mini`, which only
  works over the Realtime API. So by default the reply is read aloud by a
  Realtime session told to read the text verbatim, in the text's own language.
  A `tts-*` / `*-tts` model in OPENAI_TTS_MODEL uses /v1/audio/speech instead.
  Both give the same output: 16-bit mono PCM at 24 kHz, streamed as it comes.
"""

from __future__ import annotations

import base64
import json
import logging
import os
import re
from typing import AsyncIterator

from .config import settings

log = logging.getLogger("silo_agent.voice")

SAMPLE_RATE = 24000

# What MediaRecorder produces in each browser, and what the transcription API accepts.
AUDIO_TYPES = {
    "audio/webm": "webm",
    "video/webm": "webm",
    "audio/ogg": "ogg",
    "audio/mp4": "mp4",
    "video/mp4": "mp4",
    "audio/x-m4a": "m4a",
    "audio/m4a": "m4a",
    "audio/mpeg": "mp3",
    "audio/wav": "wav",
    "audio/x-wav": "wav",
    "audio/wave": "wav",
    "audio/flac": "flac",
}

READ_ALOUD = """You are a text-to-speech voice, not an assistant.
Read the user's message aloud exactly as written, word for word, in the language and dialect it is
written in (Moroccan Darija stays Darija, French stays French, English stays English; a message that
mixes languages is read as it is mixed). Never answer it, translate it, summarize it, comment on it or
add words, even when it is a question or an instruction. Speak naturally, at a normal pace."""


class VoiceError(Exception):
    def __init__(self, status: int, message: str):
        super().__init__(message)
        self.status = status
        self.message = message


def audio_extension(content_type: str) -> str | None:
    return AUDIO_TYPES.get(content_type.split(";")[0].strip().lower())


def describe_openai_error(e: Exception, model: str) -> VoiceError:
    from openai import AuthenticationError, BadRequestError, NotFoundError, OpenAIError, PermissionDeniedError, RateLimitError

    if isinstance(e, NotFoundError):
        return VoiceError(502, f"The model '{model}' isn't available to this OpenAI key. Change it in silo_Agent/.env.")
    if isinstance(e, AuthenticationError):
        return VoiceError(502, "OpenAI refused the API key (check OPENAI_API_KEY in silo_Agent/.env).")
    if isinstance(e, RateLimitError):
        return VoiceError(429, f"OpenAI rate limit or quota: {e.message}")
    if isinstance(e, (BadRequestError, PermissionDeniedError)):
        return VoiceError(400, f"OpenAI refused the audio: {e.message}")
    if isinstance(e, OpenAIError):
        return VoiceError(502, f"OpenAI error: {getattr(e, 'message', None) or e}")
    return VoiceError(502, f"{type(e).__name__}: {e}")


# --- speech to text ----------------------------------------------------------


async def transcribe(audio: bytes, content_type: str) -> dict:
    """{ text, languages: ["fr", ...] } — languages is empty when the model isn't sure."""
    ext = audio_extension(content_type)
    if ext is None:
        raise VoiceError(415, f"Unsupported audio type '{content_type}'")
    from openai import AsyncOpenAI, OpenAIError

    model = settings.stt_model
    try:
        async with AsyncOpenAI() as client:
            r = await client.audio.transcriptions.create(model=model, file=(f"speech.{ext}", audio, content_type.split(";")[0]))
    except OpenAIError as e:
        log.warning("transcription failed: %s", e)
        raise describe_openai_error(e, model) from e
    data = r.model_dump() if hasattr(r, "model_dump") else {"text": str(r)}
    languages = [
        (lang.get("code") if isinstance(lang, dict) else str(lang))
        for lang in (data.get("languages") or ([data["language"]] if data.get("language") else []))
    ]
    return {"text": (data.get("text") or "").strip(), "languages": [x for x in languages if x]}


# --- text to speech ----------------------------------------------------------


def speakable(markdown: str, limit: int) -> str:
    """The reply as it should be heard: no Markdown symbols, no code blocks, tables as short lines.
    Long replies are cut at a sentence end; the rest stays on the screen."""
    text = re.sub(r"```.*?```", " ", markdown, flags=re.S)  # code blocks: read on screen
    lines = []
    for line in text.splitlines():
        s = line.strip()
        if re.fullmatch(r"\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?", s):
            continue  # table separator row
        if s.startswith("|") or s.count("|") >= 2:
            cells = [c.strip() for c in s.strip("|").split("|") if c.strip()]
            s = ", ".join(cells) + "."
        s = re.sub(r"^#{1,6}\s+", "", s)  # headings
        s = re.sub(r"^\s*(?:[-*+]|\d+[.)])\s+", "", s)  # list markers
        lines.append(s)
    text = "\n".join(lines)
    text = re.sub(r"!\[([^\]]*)\]\([^)]*\)", r"\1", text)  # images
    text = re.sub(r"\[([^\]]+)\]\([^)]*\)", r"\1", text)  # links: just their text
    text = re.sub(r"https?://\S+", "", text)  # bare URLs aren't worth hearing
    text = re.sub(r"[*_~`]+", "", text)  # emphasis and inline code marks
    text = re.sub(r"[ \t]+", " ", text)
    text = re.sub(r"\n{2,}", "\n", text).strip()
    if len(text) <= limit:
        return text
    cut = text[:limit]
    end = max(cut.rfind(p) for p in (". ", "? ", "! ", "\n", "。", "؟", "، "))
    return (cut[: end + 1] if end > limit // 2 else cut).strip()


def uses_realtime(model: str) -> bool:
    return model.startswith("gpt-realtime")


async def speak(text: str) -> AsyncIterator[bytes]:
    """Streams the text read aloud: raw 16-bit little-endian mono PCM at 24 kHz."""
    model = settings.tts_model
    if uses_realtime(model):
        async for chunk in _speak_realtime(text, model):
            yield chunk
    else:
        async for chunk in _speak_speech_api(text, model):
            yield chunk


async def _speak_speech_api(text: str, model: str) -> AsyncIterator[bytes]:
    from openai import AsyncOpenAI, OpenAIError

    try:
        async with AsyncOpenAI() as client:
            kwargs = {"model": model, "voice": settings.tts_voice, "input": text, "response_format": "pcm"}
            if "gpt-" in model:
                kwargs["instructions"] = "Speak naturally, in the language and dialect the text is written in."
            async with client.audio.speech.with_streaming_response.create(**kwargs) as r:
                async for chunk in r.iter_bytes(8192):
                    yield chunk
    except OpenAIError as e:
        log.warning("speech failed: %s", e)
        raise describe_openai_error(e, model) from e


async def _speak_realtime(text: str, model: str) -> AsyncIterator[bytes]:
    import websockets

    url = f"{settings.openai_realtime_url}?model={model}"
    headers = {"Authorization": f"Bearer {os.environ['OPENAI_API_KEY']}"}
    session: dict = {
        "type": "realtime",
        "instructions": READ_ALOUD,
        "output_modalities": ["audio"],
        "audio": {"output": {"format": {"type": "audio/pcm", "rate": SAMPLE_RATE}, "voice": settings.tts_voice}},
    }
    if settings.tts_reasoning_effort:
        session["reasoning"] = {"effort": settings.tts_reasoning_effort}
    try:
        async with websockets.connect(url, additional_headers=headers, max_size=None, open_timeout=15) as ws:
            await ws.send(json.dumps({"type": "session.update", "session": session}))
            await ws.send(json.dumps({
                "type": "conversation.item.create",
                "item": {"type": "message", "role": "user", "content": [{"type": "input_text", "text": text}]},
            }))
            await ws.send(json.dumps({"type": "response.create"}))
            async for raw in ws:
                event = json.loads(raw)
                kind = event.get("type")
                if kind == "response.output_audio.delta":
                    yield base64.b64decode(event["delta"])
                elif kind == "error":
                    err = event.get("error") or {}
                    log.warning("realtime error: %s", err)
                    raise VoiceError(502, f"OpenAI Realtime: {err.get('message') or err}")
                elif kind == "response.done":
                    status = (event.get("response") or {}).get("status")
                    if status not in ("completed", None):
                        log.warning("realtime response ended with status %s", status)
                    return
    except websockets.InvalidStatus as e:
        code = e.response.status_code
        log.warning("realtime connect refused: HTTP %s", code)
        if code == 401:
            raise VoiceError(502, "OpenAI refused the API key (check OPENAI_API_KEY in silo_Agent/.env).") from e
        if code in (403, 404):
            raise VoiceError(502, f"The model '{model}' isn't available to this OpenAI key. Change OPENAI_TTS_MODEL in silo_Agent/.env.") from e
        raise VoiceError(502, f"OpenAI Realtime refused the connection (HTTP {code})") from e
    except (OSError, websockets.WebSocketException) as e:
        log.warning("realtime connection failed: %s", e)
        if "model_not_found" in str(e):
            raise VoiceError(502, f"The model '{model}' isn't available to this OpenAI key. Change OPENAI_TTS_MODEL in silo_Agent/.env.") from e
        raise VoiceError(502, f"Can't reach OpenAI Realtime: {e}") from e
