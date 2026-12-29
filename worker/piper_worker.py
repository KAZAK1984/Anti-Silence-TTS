#!/usr/bin/env python3
"""Lightweight CPU-only HTTP sidecar worker for offline Piper ONNX TTS synthesis.

Important: This worker intentionally NEVER imports torch, keeping RAM around
~150-250 MB and GPU VRAM strictly at 0 MB.
"""

from __future__ import annotations

import argparse
import io
import json
import os
import signal
import sys
import threading
import traceback
import wave
from collections import OrderedDict
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Dict, List, Optional

try:
    from piper_tts import PiperVoice
except ImportError:
    from piper import PiperVoice  # type: ignore[no-redef]

try:
    from ru_morphology import RussianMorphNormalizer
except Exception:
    RussianMorphNormalizer = None  # type: ignore[assignment]


MAX_LOADED_VOICES = 3


class PiperEngine:
    """Thread-safe Piper ONNX voice manager and WAV synthesizer (CPU-only)."""

    def __init__(self, models_dir: str, default_voice: Optional[str] = None) -> None:
        self.models_dir = os.path.abspath(models_dir)
        self.default_voice = (default_voice or "").strip() or None
        self._lock = threading.Lock()
        self._loaded: "OrderedDict[str, PiperVoice]" = OrderedDict()
        self.ready = False
        self.startup_error: Optional[str] = None
        self.morph_normalizer = RussianMorphNormalizer() if RussianMorphNormalizer is not None else None

    def available_voices(self) -> List[str]:
        if not os.path.isdir(self.models_dir):
            return []
        voices: List[str] = []
        for entry in sorted(os.listdir(self.models_dir)):
            if not entry.endswith(".onnx"):
                continue
            onnx_path = os.path.join(self.models_dir, entry)
            config_path = onnx_path + ".json"
            if os.path.isfile(onnx_path) and os.path.isfile(config_path):
                voices.append(entry[:-5])
        return voices

    def _resolve_voice_id(self, requested: Optional[str], lang: str) -> str:
        candidate = (requested or "").strip()
        if candidate and os.path.isfile(os.path.join(self.models_dir, f"{candidate}.onnx")):
            return candidate

        available = self.available_voices()
        if candidate in available:
            return candidate

        prefix = f"{lang.lower()}_"
        for voice in available:
            if voice.lower().startswith(prefix):
                return voice

        if available:
            return available[0]

        target = candidate or self.default_voice or ("en_US-lessac-medium" if lang == "en" else "ru_RU-dmitri-medium")
        raise FileNotFoundError(
            f"Piper voice '{target}' not found in '{self.models_dir}'. Download it in Settings."
        )

    def _ensure_voice_locked(self, voice_id: str) -> PiperVoice:
        if voice_id in self._loaded:
            self._loaded.move_to_end(voice_id)
            return self._loaded[voice_id]

        onnx_path = os.path.join(self.models_dir, f"{voice_id}.onnx")
        config_path = onnx_path + ".json"
        if not os.path.isfile(onnx_path):
            raise FileNotFoundError(f"Piper model file not found: '{onnx_path}'.")
        if not os.path.isfile(config_path):
            raise FileNotFoundError(f"Piper model config not found: '{config_path}'.")

        voice = PiperVoice.load(onnx_path, config_path=config_path, use_cuda=False)
        self._loaded[voice_id] = voice
        self._loaded.move_to_end(voice_id)

        while len(self._loaded) > MAX_LOADED_VOICES:
            self._loaded.popitem(last=False)

        return voice

    def _synthesize_locked(self, text: str, voice_id: str) -> bytes:
        voice = self._ensure_voice_locked(voice_id)
        wav_io = io.BytesIO()
        with wave.open(wav_io, "wb") as wf:
            if hasattr(voice, "synthesize_wav"):
                try:
                    voice.synthesize_wav(text, wf, set_wav_format=True)
                except TypeError:
                    voice.synthesize_wav(text, wf)
            else:
                voice.synthesize(text, wf)
        return wav_io.getvalue()

    def warmup_default(self) -> None:
        try:
            with self._lock:
                available = self.available_voices()
                target = None
                if self.default_voice and self.default_voice in available:
                    target = self.default_voice
                elif available:
                    target = available[0]

                if target is not None:
                    sample_text = "hello" if target.lower().startswith("en_") else "привет"
                    self._synthesize_locked(sample_text, target)

            self.ready = True
            self.startup_error = None
        except Exception as exc:
            self.ready = False
            self.startup_error = f"{type(exc).__name__}: {exc}"
            traceback.print_exc(file=sys.stderr)

    def synthesize(
        self,
        text: str,
        lang: str,
        speaker: Optional[str],
        morph_normalize: bool = False,
    ) -> bytes:
        prepared_text = text
        if morph_normalize and lang == "ru" and self.morph_normalizer is not None:
            prepared_text = self.morph_normalizer.normalize(prepared_text)

        with self._lock:
            voice_id = self._resolve_voice_id(speaker, lang)
            return self._synthesize_locked(prepared_text, voice_id)

    def health_payload(self) -> Dict[str, object]:
        return {
            "status": "ok" if self.ready else "error" if self.startup_error else "starting",
            "ready": self.ready,
            "error": self.startup_error,
            "device": "cpu",
            "gpu_name": None,
            "engine": "piper-onnx",
            "morphology_available": bool(self.morph_normalizer and self.morph_normalizer.is_available),
            "loaded_voices": list(self._loaded.keys()),
            "available_voices": self.available_voices(),
        }


def make_handler(engine: PiperEngine, server_ref: Dict[str, ThreadingHTTPServer]):
    class PiperRequestHandler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, format: str, *args) -> None:
            pass

        def _send_json(self, status: HTTPStatus, payload: Dict[str, object]) -> None:
            body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            try:
                self.send_response(status)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)
            except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
                pass

        def do_GET(self) -> None:
            if self.path == "/health":
                payload = engine.health_payload()
                status = HTTPStatus.OK if engine.ready else HTTPStatus.SERVICE_UNAVAILABLE
                self._send_json(status, payload)
                return

            self._send_json(HTTPStatus.NOT_FOUND, {"error": "Endpoint not found"})

        def _read_request_body(self) -> bytes:
            transfer_encoding = (self.headers.get("Transfer-Encoding") or "").lower()
            if "chunked" in transfer_encoding:
                chunks = []
                total = 0
                while True:
                    size_line = self.rfile.readline(64)
                    if not size_line:
                        break
                    chunk_size = int(size_line.strip().split(b";", 1)[0], 16)
                    if chunk_size == 0:
                        while self.rfile.readline(64) not in (b"\r\n", b"\n", b""):
                            pass
                        break
                    total += chunk_size
                    if total > 1_048_576:
                        raise ValueError("Request body too large")
                    chunks.append(self.rfile.read(chunk_size))
                    self.rfile.readline(4)
                return b"".join(chunks)

            content_length = int(self.headers.get("Content-Length", "0"))
            if content_length <= 0 or content_length > 1_048_576:
                raise ValueError("Invalid Content-Length")
            return self.rfile.read(content_length)

        def do_POST(self) -> None:
            if self.path == "/shutdown":
                self._send_json(HTTPStatus.OK, {"status": "shutting_down"})
                srv = server_ref.get("server")
                if srv is not None:
                    threading.Thread(target=srv.shutdown, daemon=True).start()
                return

            if self.path != "/synthesize":
                self._send_json(HTTPStatus.NOT_FOUND, {"error": "Endpoint not found"})
                return

            try:
                raw = self._read_request_body()
                data = json.loads(raw.decode("utf-8"))
            except Exception as exc:
                self._send_json(HTTPStatus.BAD_REQUEST, {"error": f"Invalid JSON body: {exc}"})
                return

            text = str(data.get("text") or "").strip()
            if not text:
                self._send_json(HTTPStatus.BAD_REQUEST, {"error": "Field 'text' must be non-empty."})
                return

            lang = str(data.get("language") or "ru").strip().lower()
            speaker = data.get("speaker")
            morph_normalize = bool(data.get("morph_normalize", False))

            try:
                wav_bytes = engine.synthesize(
                    text=text,
                    lang=lang,
                    speaker=speaker,
                    morph_normalize=morph_normalize,
                )
            except FileNotFoundError as exc:
                self._send_json(HTTPStatus.NOT_FOUND, {"error": str(exc)})
                return
            except ValueError as exc:
                self._send_json(HTTPStatus.BAD_REQUEST, {"error": str(exc)})
                return
            except Exception as exc:
                traceback.print_exc(file=sys.stderr)
                self._send_json(HTTPStatus.INTERNAL_SERVER_ERROR, {"error": f"Piper synthesis failed: {exc}"})
                return

            self.send_response(HTTPStatus.OK)
            self.send_header("Content-Type", "audio/wav")
            self.send_header("Content-Length", str(len(wav_bytes)))
            self.end_headers()
            self.wfile.write(wav_bytes)

    return PiperRequestHandler


def main() -> int:
    parser = argparse.ArgumentParser(description="Piper ONNX CPU Sidecar HTTP Worker")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=5058)
    parser.add_argument(
        "--models-dir",
        default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "models", "piper"),
    )
    parser.add_argument("--default-voice", default="")
    args = parser.parse_args()

    os.makedirs(args.models_dir, exist_ok=True)
    engine = PiperEngine(models_dir=args.models_dir, default_voice=args.default_voice)

    server_ref: Dict[str, ThreadingHTTPServer] = {}
    handler_cls = make_handler(engine, server_ref)
    server = ThreadingHTTPServer((args.host, args.port), handler_cls)
    server.daemon_threads = True
    server_ref["server"] = server

    def handle_signal(signum, frame) -> None:
        threading.Thread(target=server.shutdown, daemon=True).start()

    signal.signal(signal.SIGINT, handle_signal)
    signal.signal(signal.SIGTERM, handle_signal)

    print(
        f"[piper_worker] Starting on http://{args.host}:{args.port} (device=cpu, models={engine.models_dir})",
        flush=True,
    )
    engine.warmup_default()
    if engine.ready:
        print(
            f"[piper_worker] Ready (device=cpu, voices={engine.available_voices()})",
            flush=True,
        )
    else:
        print(
            f"[piper_worker] Started in degraded state: {engine.startup_error}",
            file=sys.stderr,
            flush=True,
        )

    try:
        server.serve_forever(poll_interval=0.25)
    finally:
        server.server_close()
        print("[piper_worker] Stopped.", flush=True)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
