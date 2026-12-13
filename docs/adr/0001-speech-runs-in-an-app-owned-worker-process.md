# Speech recognition runs in an app-owned worker process

The desktop app owns the hotkey, capture, recording buffers, dictionary correction, history, and delivery, and starts its own executable in `--speech-worker` mode to load the native model and run inference. Keeping the recording in the main process lets the app restart a failed or hung worker and retry without losing the audio, and ending the worker process is how Windows reliably returns the model's memory when the app unloads it after idling. The worker talks to the app over a named pipe limited to the current user, never a network port or localhost HTTP service, and has no window, installation, or startup entry of its own.

## Considered options

- **Load the recognizer inside the desktop process.** This was the state before the October 9, 2026 Windows app work, and the loaded model stayed until the app quit.
- **A separate service or executable.** Rejected so the user installs and runs one app, with no service to start or second program to distribute.
