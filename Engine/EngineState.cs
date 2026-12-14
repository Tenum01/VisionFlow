namespace VisionFlow.Engine;

internal enum EngineState { Idle, Starting, Running, Paused, Stopping, Faulted, Disposed }

internal enum EndReason { Stopped, Completed, TargetClosed, NoEnabledImages, Error, Shutdown }
