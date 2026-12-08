# Changelog

All notable changes to `com.inspire.consult` will be documented in this file.

## [0.1.0] - 2026-12-09

### Added
- Protocol v1 message models and `type`-first JSON serializer (`ConsultMessageSerializer`).
- Pure C# `ConsultStateMachine` implementing contract §9, §10, and §2 consent rules.
- `IConsultInference` boundary with `PcGatewayInference` (`ClientWebSocket`) and `FakeConsultInference`.
- `IAudioCapture` with `MicrophoneCapture` (16 kHz mono 16-bit LE PCM + Android permission) and `WavFileCapture`.
- XR-agnostic World Space UI views and prefabs (`ConsultPanel.prefab`, `ConsultButton.prefab`), `ConsultController`, and `ConsultDebugInput` (Input System / Legacy Input fallback).
- EditMode unit test suite covering state machine transitions, JSON protocol round-trips, and PCM/WAV utilities.
