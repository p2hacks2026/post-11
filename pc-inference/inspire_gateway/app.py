"""FastAPI entry point and readiness during model warm-up."""
import asyncio
from contextlib import asynccontextmanager
from functools import partial
import logging

from fastapi import FastAPI, HTTPException, Request, WebSocket, WebSocketDisconnect
from fastapi.responses import HTMLResponse, JSONResponse
import httpx
import numpy as np
from pydantic import ValidationError

from .context_page import add_context_routes
from .context_socket import add_context_socket
from .debug import NO_STORE, DebugTurns, add_debug_routes, allows_websocket, loopback_guard
from .listen import Listener, recognize_monologues
from .metrics import append_metric
from .models import Inference, Llama, Parakeet, SAMPLE_RATE, Silero
from .resources import local_only
from .screen_context import MAX_SCREEN_BODY_BYTES, ScreenContext, ScreenUpload, VisionLlm, is_screen_context_enabled
from .session import Consultation
from .web_search import Exa, SearchLlm, WebSearch, is_web_search_enabled
from .work_context import WorkContext

LOGGER = logging.getLogger(__name__)
SEARCH_PAGE_HEADERS = {
    **NO_STORE,
    "Content-Security-Policy": (
        "default-src 'none'; img-src https:; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'"
    ),
}


def create_app(
    inference: Inference | None = None, metrics_dir=None, *, debug: bool = False, port: int = 8765,
    web_search: WebSearch | None = None, search: bool | None = None,
    screen_context: ScreenContext | None = None, screen: bool | None = None,
) -> FastAPI:
    """search / screen: whether to run web search / screen context (None follows the environment)."""
    models = dict.fromkeys(("vad", "asr"), inference is not None)
    ready_inference = inference
    work_context = WorkContext()
    active_consultations: set[Consultation] = set()
    if search is None:
        search = is_web_search_enabled()
    if web_search is None and inference is None and search:
        web_search = WebSearch(Exa(), SearchLlm())
    if screen is None:
        screen = is_screen_context_enabled()
    if screen_context is None and inference is None and screen:
        screen_context = ScreenContext(work_context, VisionLlm())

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
            if screen_context is not None:
                tasks.append(asyncio.create_task(screen_context.describe_periodically()))
            try:
                yield
            finally:
                work_context.cancel_integration()
                if work_context.integration_task is not None:
                    tasks.append(work_context.integration_task)
                for task in tasks:
                    task.cancel()
                await asyncio.gather(*tasks, return_exceptions=True)
                if web_search is not None:
                    await web_search.aclose()
                if screen_context is not None:
                    await screen_context.llm.aclose()

    app = FastAPI(lifespan=lifespan)
    debug_turns = DebugTurns() if debug else None
    if debug_turns is not None:
        add_debug_routes(app, debug_turns, port)

    def clear_work_context():
        work_context.clear()
        if screen_context is not None:
            screen_context.clear()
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
        health = {"status": "ok" if all(readiness.values()) else "loading", "models": readiness}
        if web_search is not None:
            # Search is optional: it never holds the consultation readiness back.
            health["web_search"] = {
                "enabled": True, "key": web_search.available, "llm": await web_search.llm.is_ready(),
            }
        if screen_context is not None:
            health["screen_context"] = {"enabled": True, "llm": await screen_context.llm.is_ready()}
        return health

    @app.websocket("/v1/consult")
    async def consult(websocket: WebSocket):
        if not allows_websocket(websocket, port):
            await websocket.close(code=1008)
            return
        record_metric = partial(append_metric, metrics_dir or local_only() / "metrics")
        consultation = Consultation(
            websocket, ready_inference, record_metric, debug_turns, work_context, web_search,
        )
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

    require_loopback = loopback_guard(port)

    @app.websocket("/v1/search")
    async def search(websocket: WebSocket):
        if web_search is None or not allows_websocket(websocket, port):
            await websocket.close(code=1008)
            return
        try:
            await web_search.serve(websocket)
        except WebSocketDisconnect:
            pass

    @app.post("/v1/screen")
    async def screen_frame(request: Request):
        # PICO sends one frame per changed window about once a minute, only after the user's consent.
        require_loopback(request)
        if screen_context is None:
            raise HTTPException(status_code=503)
        # Count the bytes as they arrive: a chunked body has no Content-Length to check first.
        body = bytearray()
        async for chunk in request.stream():
            body += chunk
            if len(body) > MAX_SCREEN_BODY_BYTES:
                raise HTTPException(status_code=413)
        try:
            upload = ScreenUpload.model_validate_json(bytes(body))
            image = upload.image()
        except (ValidationError, ValueError):
            raise HTTPException(status_code=422, detail="Invalid screen.") from None
        if not screen_context.submit(upload.display_id, upload.display, image):
            return JSONResponse({"status": "unchanged"}, headers=NO_STORE)
        return JSONResponse({"status": "queued"}, status_code=202, headers=NO_STORE)

    @app.get("/search/{search_id}", include_in_schema=False)
    async def search_page(search_id: str, request: Request):
        # Lets the PC check what PICO was shown. PICO itself receives the page over /v1/search.
        require_loopback(request)
        record = web_search.results.get(search_id) if web_search is not None else None
        if record is None:
            raise HTTPException(status_code=404)
        return HTMLResponse(record.html, headers=SEARCH_PAGE_HEADERS)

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
