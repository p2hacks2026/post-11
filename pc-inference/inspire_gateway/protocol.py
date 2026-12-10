"""Client message shapes from consult-protocol.md §4."""
from typing import Annotated, Literal
from uuid import UUID

from pydantic import BaseModel, ConfigDict, Field, StringConstraints, TypeAdapter

Identifier = Annotated[str, StringConstraints(min_length=1)]
Milliseconds = Annotated[float, Field(ge=0, allow_inf_nan=False)]
Turn = Annotated[int, Field(ge=1)]


class Message(BaseModel):
    model_config = ConfigDict(strict=True)


class Consent(Message):
    mic: bool = False
    send_to_pc: bool = False


class Hello(Message):
    type: Literal["hello"]
    v: Annotated[int, Field(ge=1, le=1)]
    session_id: Identifier
    consent: Consent = Field(default_factory=Consent)
    sample_rate: Annotated[int, Field(ge=16000, le=16000)]
    work_context: Annotated[str, StringConstraints(max_length=200)] = ""
    debug: bool = False

    def model_post_init(self, _context):
        UUID(self.session_id)


class Job(Message):
    job_id: Identifier
    turn_id: Turn


class Transcribe(Job):
    type: Literal["transcribe"]
    utterance_ids: Annotated[list[Identifier], Field(min_length=1)]
    deadline_ms: Milliseconds = 3000


class HistoryEntry(Message):
    role: Literal["assistant", "user"]
    text: str


class Context(Message):
    work_context: Annotated[str, StringConstraints(max_length=200)]
    history: Annotated[list[HistoryEntry], Field(max_length=6)]
    utterance: str


class Generate(Job):
    type: Literal["generate"]
    deadline_ms: Milliseconds = 5000
    context: Context


class Cancel(Message):
    type: Literal["cancel"]
    job_id: Identifier


class Displayed(Job):
    type: Literal["displayed"]
    received_to_displayed_ms: Milliseconds
    rtt_ms: Milliseconds


class Ping(Message):
    type: Literal["ping"]
    client_ms: Milliseconds


class Bye(Message):
    type: Literal["bye"]
    reason: Literal["user_closed", "user_ended", "no_response", "error"]


CLIENT_MESSAGE = TypeAdapter(
    Annotated[Hello | Transcribe | Generate | Cancel | Displayed | Ping | Bye,
              Field(discriminator="type")]
)
