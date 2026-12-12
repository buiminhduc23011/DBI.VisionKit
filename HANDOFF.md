# VisionKit handoff

Date: 2026-12-12

## Objective and status

The requested goal is to research Cognex VisionPro 10.x and bring VisionKit to the same UI, UX and functional behavior. The goal is paused and is **not complete**. There is no established parity percentage or reliable completion estimate. The implementation has not been compared side by side with a running licensed VisionPro installation or benchmarked on the same production images.

## Current implementation

- Studio has a workspace with image sources, ToolBlock editing, typed links, per-tool settings, image/fixture overlays, run records, recipe persistence, and results views. Runtime executes recipes and reports node results and diagnostics.
- Implemented or extended tools include image preprocessing, histogram, Blob, barcode, OCR, locator, fixture and pose, planar calibration, distance and tolerance, and Caliper. Coverage and behavior differ between tools; do not interpret this list as complete VisionPro parity.
- Caliper supports a pair of edges or a single edge, four scan directions, polarity, contrast, optional averaging, subpixel refinement, and an optional Gaussian derivative filter. It shows profiles, detected peaks and scored pattern candidates. Scoring includes absolute/relative position and size, contrast and straddle, piecewise score mapping, score threshold and a result limit. The implementation is based on the public documentation, not a verified clone of Cognex algorithms.
- Frame coordinates from Caliper may be `OpenCvSharp.Point` or `Point2d`; consumers must accept both. Fixture transforms can produce fractional coordinates even without subpixel refinement.
- The research and identified gaps are recorded in `docs/visionpro10-caliper-audit.md`.

## Verification at handoff

Run from the repository root on Windows with the .NET 8 SDK:

```powershell
dotnet test tests/DBI.VisionKit.Tests/DBI.VisionKit.Tests.csproj -c Release -p:UseAppHost=false --no-restore --verbosity quiet
dotnet test tests/DBI.VisionKit.Studio.Tests/DBI.VisionKit.Studio.Tests.csproj -c Release -p:UseAppHost=false --no-restore --verbosity quiet
```

Latest results: runtime 172/172 passed; Studio 154/154 passed. These tests cover implemented behavior, not full VisionPro compatibility or camera hardware. The Debug application or Visual Studio may hold Debug outputs open; Release avoids disrupting those processes. The commands assume restored packages.

## Next work

1. Inspect VisionPro 10.x in use and collect representative screenshots, workflows and reference recipes. Compare the workspace, ToolBlock configuration, result presentation, interaction and persistence directly.
2. Finish the Caliper model against the documentation: two-sided scoring functions, affine/skew sampling, and any missing result or scoring options. Validate edge candidates, scoring, filtering and thresholds against VisionPro on the same images, including noise, blur, reversed polarity and boundaries.
3. Audit all other tools and the acquisition, calibration, fixture, recipe and operator workflows against VisionPro 10.x; prioritize missing features by real user workflows. Existing tests alone do not establish parity.
4. Validate physical camera acquisition and reconnection with the target hardware, and run end-to-end production-image and accuracy tests. Verify packaging and dependencies on a clean machine.
5. Preserve existing recipes and keep the pair/single-edge output and fixture coordinate contracts consistent when making changes.

## Worktree note

Four pre-existing deleted tracked files under `docs/visionkit/` were intentionally left outside this commit: `product-research.md`, `recipe-runtime.md`, `sdk-api.md` and `studio-sdk-spec.md`. Their deletion is still present in the worktree. Do not restore or commit those deletions without first understanding their origin.
