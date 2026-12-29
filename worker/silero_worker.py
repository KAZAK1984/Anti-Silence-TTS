#!/usr/bin/env python3
"""Lightweight HTTP sidecar worker for offline Silero TTS synthesis on GPU/CPU."""

from __future__ import annotations

import argparse
import ctypes
import io
import json
import os
import signal
import sys
import threading
import traceback
import wave
from dataclasses import dataclass
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Dict, List, Optional, Tuple
from xml.sax.saxutils import escape as xml_escape

import torch

from ru_morphology import RussianMorphNormalizer


@dataclass(frozen=True)
class LanguageConfig:
    code: str
    filename: str
    default_speaker: str
    default_sample_rate: int
    warmup_text: str
    fallback_speakers: Tuple[str, ...]


# Virtual Russian voice profiles backed by v5_ru.pt native SSML prosody tags.
RU_VOICE_PROFILES: Dict[str, Tuple[str, str, str]] = {
    "aidar_bass": ("aidar", "x-low", "slow"),
    "eugene_fast": ("eugene", "low", "fast"),
    "robot": ("eugene", "robot", "medium"),
    "xenia_fast": ("xenia", "high", "fast"),
    "baya_soft": ("baya", "low", "slow"),
}


LANGUAGE_CONFIGS: Dict[str, LanguageConfig] = {
    "ru": LanguageConfig(
        code="ru",
        filename="v5_ru.pt",
        default_speaker="aidar",
        default_sample_rate=48000,
        warmup_text="привет",
        fallback_speakers=("aidar", "baya", "kseniya", "xenia", "eugene"),
    ),
    "en": LanguageConfig(
        code="en",
        filename="v3_en.pt",
        default_speaker="en_0",
        default_sample_rate=48000,
        warmup_text="hello",
        fallback_speakers=("en_0", "en_1", "en_2", "en_3", "en_4"),
    ),
}


def resolve_device(requested: str) -> torch.device:
    if requested == "cuda":
        if not torch.cuda.is_available():
            raise RuntimeError("CUDA was explicitly requested, but torch.cuda.is_available() is False.")
        return torch.device("cuda")
    if requested == "cpu":
        return torch.device("cpu")
    return torch.device("cuda" if torch.cuda.is_available() else "cpu")


class SileroEngine:
    """Thread-safe Silero TTS model manager and WAV synthesizer."""

    def __init__(self, models_dir: str, device: torch.device, default_lang: str) -> None:
        self.models_dir = os.path.abspath(models_dir)
        self.device = device
        self.default_lang = default_lang
        self._lock = threading.Lock()
        # Keep PackageImporter alive alongside the loaded model to avoid GC issues.
        self._loaded: Dict[str, Tuple[torch.package.PackageImporter, object]] = {}
        self.ready = False
        self.startup_error: Optional[str] = None
        self.morph_normalizer = RussianMorphNormalizer()
        self.gpu_name: Optional[str] = (
            torch.cuda.get_device_name(0) if device.type == "cuda" else None
        )

    def available_languages(self) -> List[str]:
        available: List[str] = []
        for lang, cfg in LANGUAGE_CONFIGS.items():
            path = os.path.join(self.models_dir, cfg.filename)
            if os.path.isfile(path):
                available.append(lang)
        return available

    def warmup_default(self) -> None:
        try:
            with self._lock:
                cfg = LANGUAGE_CONFIGS.get(self.default_lang)
                if cfg is None:
                    raise ValueError(f"Unsupported default language: {self.default_lang}")
                self._ensure_model_locked(self.default_lang)
                self._synthesize_locked(
                    text=cfg.warmup_text,
                    lang=self.default_lang,
                    speaker=cfg.default_speaker,
                    sample_rate=cfg.default_sample_rate,
                )
            self.ready = True
            self.startup_error = None
        except Exception as exc:
            self.ready = False
            self.startup_error = f"{type(exc).__name__}: {exc}"
            traceback.print_exc(file=sys.stderr)

    def _ensure_model_locked(self, lang: str) -> object:
        if lang in self._loaded:
            return self._loaded[lang][1]

        cfg = LANGUAGE_CONFIGS.get(lang)
        if cfg is None:
            raise KeyError(f"Unsupported language '{lang}'.")

        model_path = os.path.join(self.models_dir, cfg.filename)
        if not os.path.isfile(model_path):
            raise FileNotFoundError(
                f"Model file for language '{lang}' not found at '{model_path}'."
            )

        # Load through a binary BytesIO buffer to avoid torch.package C++ path issues
        # when Windows user/repo paths contain Cyrillic or non-ASCII characters.
        with open(model_path, "rb") as f:
            buffer = io.BytesIO(f.read())

        importer = torch.package.PackageImporter(buffer)
        model = importer.load_pickle("tts_models", "model")
        model.to(self.device)
        self._loaded[lang] = (importer, model)
        return model

    def _synthesize_locked(self, text: str, lang: str, speaker: str, sample_rate: int) -> bytes:
        model = self._ensure_model_locked(lang)
        cfg = LANGUAGE_CONFIGS[lang]

        valid_speakers = list(getattr(model, "speakers", None) or cfg.fallback_speakers)
        profile = RU_VOICE_PROFILES.get(speaker) if lang == "ru" else None
        base_speaker = profile[0] if profile is not None else speaker

        if base_speaker not in valid_speakers:
            allowed = valid_speakers + (list(RU_VOICE_PROFILES.keys()) if lang == "ru" else [])
            raise ValueError(
                f"Speaker '{speaker}' is not supported for '{lang}'. "
                f"Available: {', '.join(allowed[:15])}"
            )

        with torch.no_grad():
            if profile is not None:
                _, pitch, rate = profile
                ssml = f'<speak><prosody pitch="{pitch}" rate="{rate}">{xml_escape(text)}</prosody></speak>'
                audio = model.apply_tts(
                    ssml_text=ssml,
                    speaker=base_speaker,
                    sample_rate=sample_rate,
                )
            else:
                audio = model.apply_tts(
                    text=text,
                    speaker=base_speaker,
                    sample_rate=sample_rate,
                )

        if audio.dim() > 1:
            audio = audio.squeeze()

        pcm_tensor = (
            audio.detach()
            .to(dtype=torch.float32, device="cpu")
            .clamp(-1.0, 1.0)
            .mul(32767.0)
            .to(dtype=torch.int16)
            .contiguous()
        )

        nbytes = pcm_tensor.numel() * pcm_tensor.element_size()
        pcm_bytes = ctypes.string_at(pcm_tensor.data_ptr(), nbytes) if nbytes > 0 else b""

        wav_io = io.BytesIO()
        with wave.open(wav_io, "wb") as wf:
            wf.setnchannels(1)
            wf.setsampwidth(2)
            wf.setframerate(sample_rate)
            wf.writeframes(pcm_bytes)

        return wav_io.getvalue()

    def synthesize(
        self,
        text: str,
        lang: str,
        speaker: Optional[str],
        sample_rate: Optional[int],
        morph_normalize: bool = False,
    ) -> bytes:
        cfg = LANGUAGE_CONFIGS.get(lang)
        if cfg is None:
            raise KeyError(f"Unsupported language '{lang}'.")

        resolved_speaker = (speaker or cfg.default_speaker).strip()
        resolved_rate = int(sample_rate or cfg.default_sample_rate)
        if resolved_rate not in (8000, 24000, 48000):
            raise ValueError(f"Unsupported sample_rate '{resolved_rate}'. Expected 8000, 24000, or 48000.")

        prepared_text = text
        if morph_normalize and lang == "ru":
            prepared_text = self.morph_normalizer.normalize(prepared_text)

        with self._lock:
            return self._synthesize_locked(prepared_text, lang, resolved_speaker, resolved_rate)

    def health_payload(self) -> Dict[str, object]:
        return {
            "status": "ok" if self.ready else "error" if self.startup_error else "starting",
            "ready": self.ready,
            "error": self.startup_error,
            "device": self.device.type,
            "gpu_name": self.gpu_name,
            "cuda_available": torch.cuda.is_available(),
            "morphology_available": self.morph_normalizer.is_available,
            "loaded_languages": list(self._loaded.keys()),
            "available_languages": self.available_languages(),
        }


def make_handler(engine: SileroEngine, server_ref: Dict[str, ThreadingHTTPServer]):
    class SileroRequestHandler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, format: str, *args) -> None:
            # Keep stdout/stderr clean for parent process diagnostics.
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

            lang = str(data.get("language") or engine.default_lang).strip().lower()
            speaker = data.get("speaker")
            sample_rate = data.get("sample_rate")
            morph_normalize = bool(data.get("morph_normalize", False))

            try:
                wav_bytes = engine.synthesize(
                    text=text,
                    lang=lang,
                    speaker=speaker,
                    sample_rate=sample_rate,
                    morph_normalize=morph_normalize,
                )
            except KeyError as exc:
                self._send_json(HTTPStatus.BAD_REQUEST, {"error": str(exc)})
                return
            except FileNotFoundError as exc:
                self._send_json(HTTPStatus.NOT_FOUND, {"error": str(exc)})
                return
            except ValueError as exc:
                self._send_json(HTTPStatus.BAD_REQUEST, {"error": str(exc)})
                return
            except Exception as exc:
                traceback.print_exc(file=sys.stderr)
                self._send_json(HTTPStatus.INTERNAL_SERVER_ERROR, {"error": f"Synthesis failed: {exc}"})
                return

            self.send_response(HTTPStatus.OK)
            self.send_header("Content-Type", "audio/wav")
            self.send_header("Content-Length", str(len(wav_bytes)))
            self.end_headers()
            self.wfile.write(wav_bytes)

    return SileroRequestHandler


def main() -> int:
    parser = argparse.ArgumentParser(description="Silero TTS GPU Sidecar HTTP Worker")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=5057)
    parser.add_argument(
        "--models-dir",
        default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "models"),
    )
    parser.add_argument("--default-lang", default="ru", choices=sorted(LANGUAGE_CONFIGS.keys()))
    parser.add_argument("--device", default="auto", choices=("auto", "cuda", "cpu"))
    args = parser.parse_args()

    if args.device == "cpu":
        torch.set_num_threads(max(1, min(4, os.cpu_count() or 4)))

    device = resolve_device(args.device)
    engine = SileroEngine(models_dir=args.models_dir, device=device, default_lang=args.default_lang)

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
        f"[silero_worker] Starting on http://{args.host}:{args.port} (device={device.type}, models={engine.models_dir})",
        flush=True,
    )
    engine.warmup_default()
    if engine.ready:
        print(
            f"[silero_worker] Ready (device={device.type}, gpu={engine.gpu_name})",
            flush=True,
        )
    else:
        print(
            f"[silero_worker] Started in degraded state: {engine.startup_error}",
            file=sys.stderr,
            flush=True,
        )

    try:
        server.serve_forever(poll_interval=0.25)
    finally:
        server.server_close()
        print("[silero_worker] Stopped.", flush=True)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
