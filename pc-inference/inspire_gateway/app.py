"""FastAPI entry point and readiness during model warm-up."""
import asyncio
from contextlib import asynccontextmanager
from functools import partial
import logging

from fastapi import FastAPI, WebSocket, WebSocketDisconnect
import httpx
import numpy as np

from .context_page import add_context_routes
from .context_socket import add_context_socket
from .debug import DebugTurns, add_debug_routes, allows_websocket
from .listen import Listener, recognize_monologues
from .metrics import append_metric
from .models import Inference, Llama, Parakeet, SAMPLE_RATE, Silero
from .resources import local_only
from .session import Consultation
from .work_context import WorkContext

LOGGER = logging.getLogger(__name__)


def create_app(
    inference: Inference | None = None, metrics_dir=None, *, debug: bool = False, port: int = 8765,
) -> FastAPI:
    models = dict.fromkeys(("vad", "asr"), inference is not None)
    ready_inference = inference
    work_context = WorkContext()
    active_consultations: set[Consultation] = set()

    def get_inference():
        return ready_inference

    @asynccontextmanager
    async def inference_lifespan():
        nonlocal ready_inference
        if inference is not None:
            try:
                yield
            finally:
                await inference.wait_for_prime()
            return
        model_dir = local_only() / "llm" / "models"
        llama = Llama()
        active_inference = None

        async def initialize():
            nonlocal ready_inference, active_inference
            try:
                vad_factory = partial(Silero, model_dir / "silero_vad.onnx")
                await asyncio.to_thread(vad_factory)
                models["vad"] = True
                asr = await asyncio.to_thread(
                    Parakeet, model_dir / "parakeet-tdt_ctc-0.6b-ja-dialogue-int8",
                )
                active_inference = Inference(vad_factory, asr, llama, benchmark=llama.benchmark)
                await active_inference.transcribe(np.zeros(SAMPLE_RATE, dtype=np.float32), lambda: 0)
                models["asr"] = True
                await warm_llama(llama)
                ready_inference = active_inference
            except Exception:
                LOGGER.error("Inference model initialization failed.")

        loading = asyncio.create_task(initialize())
        try:
            yield
        finally:
            loading.cancel()
            await asyncio.gather(loading, return_exceptions=True)
            if active_inference is not None:
                await active_inference.wait_for_prime()
                await asyncio.to_thread(active_inference.close)
            await llama.http.aclose()

    @asynccontextmanager
    async def lifespan(_app):
        async with inference_lifespan():
            tasks = [
                asyncio.create_task(work_context.integrate_periodically(get_inference)),
                asyncio.create_task(recognize_monologues(work_context)),
            ]
            try:
                yield
            finally:
                work_context.cancel_integration()
                if work_context.integration_task is not None:
                    tasks.append(work_context.integration_task)
                for task in tasks:
                    task.cancel()
                await asyncio.gather(*tasks, return_exceptions=True)

    app = FastAPI(lifespan=lifespan)
    debug_turns = DebugTurns() if debug else None
    if debug_turns is not None:
        add_debug_routes(app, debug_turns, port)

    def clear_work_context():
        work_context.clear()
        for consultation in active_consultations:
            consultation.clear_work_context()
        if debug_turns is not None:
            debug_turns.clear()
        if work_context.listener is not None:
            work_context.listener.clear_audio()

    add_context_routes(app, work_context, port, get_inference, clear_work_context)
    add_context_socket(app, work_context, port, get_inference)

    @app.get("/health")
    async def health():
        readiness = {**models, "llm": ready_inference is not None and ready_inference.llm_ready}
        return {"status": "ok" if all(readiness.values()) else "loading", "models": readiness}

    @app.websocket("/v1/consult")
    async def consult(websocket: WebSocket):
        if not allows_websocket(websocket, port):
            await websocket.close(code=1008)
            return
        record_metric = partial(append_metric, metrics_dir or local_only() / "metrics")
        consultation = Consultation(websocket, ready_inference, record_metric, debug_turns, work_context)
        active_consultations.add(consultation)
        work_context.consultation_opened()
        try:
            await consultation.run()
        except WebSocketDisconnect:
            pass
        finally:
            active_consultations.discard(consultation)
            work_context.consultation_closed()

    @app.websocket("/v1/listen")
    async def listen(websocket: WebSocket):
        if not allows_websocket(websocket, port):
            await websocket.close(code=1008)
            return
        await Listener(websocket, ready_inference, work_context).run()

    return app


async def warm_llama(llama: Llama):
    async with asyncio.timeout(90):
        while True:
            try:
                response = await llama.http.get("/health", timeout=1)
                if response.is_success:
                    break
            except httpx.RequestError:
                pass
            await asyncio.sleep(0.25)
        await llama.prime()
