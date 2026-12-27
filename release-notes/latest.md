v0.3.0

- Full-resolution H.264 and AV1 exports use faster presets on supported NVIDIA, AMD and Intel GPUs. If hardware decoding fails, the app retries with CPU decoding.
- Settings now have one rolling backup. The app restores missing or damaged settings when a valid backup is available.
- If AV1 is temporarily unavailable, the app uses H.264 for the session and keeps your AV1 preference.
- Analyze clip now shows which encoder and decoding method the last Discord export used, including any fallback.
- Automatic cleanup waits until recording stops. Folder refreshes can wait until the Clips window is active again.
