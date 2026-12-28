# Windows release QA

Record the commit, Windows scaling, results and any skipped checks in the release review. Resolve failures before tagging.

1. Run the Windows editor tests with RIPCLIPSHIP_EDITOR_FFMPEG pointing to the absolute path of the bundled ffmpeg.exe. Confirm the editor interaction test ran without skips. Run updater tests and record hardware coverage separately.
2. Launch the packaged build at minimum and default width at 100%, 125% and 150% display scaling. Inspect alignment, clipping, hover states, glyphs and keyboard focus. Check empty and populated libraries, long game names, protected clips, update banner, selection, and cancel deletion.
3. Click previous frame, then Space. Repeat with next frame. Confirm playback toggles once, including when holding Space. Check arrows, text entry, checkboxes, Escape and Tab. Hover the empty header and verify a real status still opens copyable details.
4. Navigate between clips, editor, settings and tray. Check unsaved settings, library filters, scroll position, trim state, and playback when leaving the editor.
5. Export a short recording, inspect audio sync and file size, then upgrade from the previous stable build using a disposable profile. Check preferences and the single rolling backup.
6. Keep the app running. In both capture modes, close a watched game and press the hotkey just before expiry. Play the clip, verify the game label, audio tracks and final frames, and check for desktop footage. Repeat with Off, after expiry, during a save, and with a second game. Verify Alt+Tab does not end a replay.
7. In OBS mode verify the temporary replay disappears on expiry, replacement and normal shutdown. Check disk usage and cleanup with a full-length buffer. Confirm the settings Save button responds to changing the grace period alone and verify it after relaunch.
