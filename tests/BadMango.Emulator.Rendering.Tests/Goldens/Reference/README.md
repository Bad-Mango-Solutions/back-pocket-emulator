# Video reference goldens

These frozen BGRA reference frames are the baseline for the video-pipeline epic. They were captured from the original renderer as of commit `38668da` (or the PR base commit for the branch used to land this step), and are intentionally kept frozen.

Do not regenerate these files. The outputs here are a permanent compatibility record for text-mode parity and intentional mode differences discussed in the video pipeline PRD.

The original renderer has no double lo-res or double hi-res path. `DoubleLoRes`, `DoubleLoResMixed`, `DoubleHiRes`, and `DoubleHiResMixed` fall back to Text40. The `Double*` goldens record that fallback on purpose. Issue #406 asks for the output the renderer produces today, and those cells stay in the matrix.

`TextModeParityTests` loads these files through `ReferenceGoldenHelper.LoadReferenceFrame` and compares the new pipeline's text frames against them. File names stay `{Mode}_{p1|p2}_{Green|Amber|White|Color}_{altchar}_{flash}.bgra.gz`.
