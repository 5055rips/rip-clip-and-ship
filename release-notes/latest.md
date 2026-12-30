v0.4.3

- H.264 Window Capture and OBS Game Capture now fit very wide screens within 4096 pixels per side. A 5120×1440 game at Native records at 4096×1152 with the full view intact.
- Window Capture now chooses a bitrate based on how many pixels an ultrawide frame contains. This can increase replay memory use and file size.
- The editor checks ultrawide footage for matching black side bars. When three samples agree, it removes those bars from the preview and Discord copy. Clear **Remove side bars** to restore the full view. The original recording stays intact.
- Discord compression now allocates pixels according to the shape of the gameplay. The target resolution updates when you change the crop, trim, or upload limit.
