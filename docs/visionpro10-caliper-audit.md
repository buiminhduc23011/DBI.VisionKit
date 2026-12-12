# VisionPro 10.0: Caliper, Histogram and Fixture audit

Sources below are Cognex VisionPro User Documentation revision 10.0.0.412 (2021-07-27). This is a comparison with published descriptions, not a direct benchmark or a visual comparison with a running installation.

## Caliper

- [Settings](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/caliper/settings-tab.htm) describes single-edge and edge-pair modes, polarity, pair width, contrast threshold, filter half size and maximum results. VisionKit implements corresponding controls, but the algorithms and numerical behavior have not been verified against VisionPro.
- [Projections](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/vision-tools-guide/measurement/caliper-overview-projections.htm) describes projection over an affine rectangle. VisionKit averages a scan region and follows fixture translation, rotation and scale; independent affine skew remains missing.
- [Filter type](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/vision-tools-guide/measurement/caliper-edge-mode-filter-type.htm) and [Filter size](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/vision-tools-guide/measurement/caliper-edge-mode-filter-size.htm) describe a Gaussian-derivative filter. VisionKit has an optional filter and response chart, but its threshold and kernel have not been compared with Cognex. Legacy Canny is the default.
- [Results](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/caliper/results-tab.htm) describes scored candidates, their edges, width, position and contributing scores. VisionKit exposes peaks and scored candidates, but candidate construction and scores require side-by-side validation.
- [Scoring methods](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/vision-tools-guide/measurement/caliper-edge-scoring-method-types.htm), [scoring functions](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/vision-tools-guide/measurement/caliper-edge-scoring-functions.htm), and [overall score](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/vision-tools-guide/measurement/caliper-edge-computing-over-score.htm) describe scoring and the geometric mean of mapped scores. VisionKit supports position, size, contrast, relative position, relative size and straddle with a piecewise mapping. Two-sided size scoring is still missing, and equivalence has not been demonstrated.

## Histogram

[Results](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/histogram/control-reference-histogram-results-tab.htm) specifies minimum, maximum, median and mode as bin indices, while mean, variance and standard deviation use pixel values. [Bin Mode](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/vision-tools-guide/image-processing/image-processing-histogram-binmode.htm) describes Auto, Uniform and Compatibility. VisionKit's current conventions and tests match these descriptions, but do not prove complete parity.

## Fixture and QuickBuild

[Creating a Fixtured Coordinate Space](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/vision-tools-guide/fixtures-calibration/fixture-tool-intro.htm) describes a coordinate space tied to a found feature, accounting for translation, rotation and scale. VisionKit has pose and fixture support for some workflows; coordinate-space chains, affine transforms and all individual tools still need auditing.

[Using the Workspace](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/overview.htm) describes Workspace Explorer, a Home tab and detachable tabs. VisionKit has a workspace and tabs but has not been verified against the actual 10.x layout and interactions.
