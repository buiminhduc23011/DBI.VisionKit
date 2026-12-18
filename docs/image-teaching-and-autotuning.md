# VisionKit image teaching and automatic tuning

## Using Studio

To try a complete inspection with the supplied images, choose **Home > Teach OK / NG** and select three files from `samples/Caliper/images`. Use the following assignments.

| File | Label | Set |
|---|---|---|
| reference.png | OK | Train |
| wide.png | NG | Train |
| shifted.png | OK | Check |

Select rows and use **OK**, **NG** or **Ignore**. Use **Train / Check** to reserve examples. Double-click **Group** to enter the same part or lot ID for related frames. Each row starts with a distinct group, so group related captures before tuning. Identical files and groups shared between sets are rejected. A single pair is exploratory. The supplied example has no independent NG image.

Choose **Auto Tune**, inspect the proposed mask and scores, then **Apply**. Run the block or image set and save the workspace. To restrict the inspection first, open **Count objects**, draw a region and select **Auto Tune** in Tool setup. Closing the dialog leaves the settings unchanged. **Undo tuning** restores the previous tool parameters, including any previous rule, and discards edits made after applying. This is one level of undo.

For corrections, select the tool, then right-click a row in **Image set** and queue the expected label. Reopen **Auto Tune** on the same image set. The queue lives in the open editor. Only applied teaching data persists after saving. Studio stores image SHA-256 hashes, labels, groups, split assignments, reference widths, recipe revision and the previous settings inside the tool parameters.

### Choosing a tool

| Tool | Training inputs | Runtime behavior |
|---|---|---|
| Blob | One or more OK and NG images each | Checks the area of the largest accepted component. Uses 32 fixed threshold and polarity combinations plus two Otsu candidates. Preserves the current area filters and morphology. |
| Pattern locator | Teach the template first on a direct image source, then supply both labels | Tunes the minimum match score. A missing match stops localization. OK and NG here describe match presence in the tuning report. |
| Caliper pair | Enter at least two independent reference widths in frame pixels in **Ref. px** | Compares the existing setup with 18 projected scan settings. Minimizes worst absolute error with an average error penalty. Verify the error against your measurement requirements. Tolerance nodes stay unchanged. |
| Learn normal appearance | At least two aligned OK training images. Reserve NG images for Check. | Learns per-cell intensity ranges on a 64 x 64 grayscale grid. Shows a red heatmap in the teaching dialog. Defaults to a 15-level margin and rejects at eight changed cells. |

Training runs on local files and self-contained block inputs. For moving parts, connect a fixture to Appearance check, enable fixture coordinates, run the upstream tools and draw the region. The appearance model samples an aligned grid. Small defects can fall between samples. Inspect the heatmap against representative defects. Appearance and Blob decisions work offline on CPU.

The tuning report evaluates the selected tool. Run the complete workspace after applying. A misclassified example or Review blocks Apply. An unavailable measurement also blocks Apply. The Blob rule uses a matching input size and settings fingerprint, rejects clipped regions for scoring and checks mean ROI intensity against the training range expanded by 30 grayscale levels. Review maps to the existing Undetermined verdict. This does not drive a physical reject gate. Configure the machine controller to hold undetermined and faulted cycles.

### Camera setup

**Auto Tune imaging** tries up to five exposure times and two gain levels on a stationary target. Select the current camera format with device defaults for trigger, region, black level and packet size. The score rewards contrast and edges and penalizes clipping and brightness extremes. It does not measure OK/NG separation. The routine attempts to restore camera levels and automatic modes even on cancellation. Check any restoration error on the device before resuming production. Suggested values remain in the form for manual acquisition or source selection. No physical camera has been qualified.

## Product direction

Start with operator-labelled OK and NG images for one presence or difference check. Keep camera setup, tool tuning and dimensional acceptance separate.

- [KEYENCE IV3](https://www.keyence.com/products/vision/vision-sensor/iv3/) describes selecting the target and registering at least one image per class for presence and difference checks. This is a useful starting interaction. A pair cannot establish production error rates.
- [KEYENCE IV4](https://www.keyence.com/products/vision/vision-sensor/iv4/) describes testing imaging conditions and recommending images that emphasize features. That requires control over acquisition. Reprocessing a stored frame cannot recover saturated detail.
- [KEYENCE VS](https://www.keyence.com/products/vision/vision-sys/vs/) describes AI learning with a larger image set. Evaluate a trained classifier separately if conventional tools fail on representative defects.

These are vendor descriptions. The experiment below uses an independent area rule and makes no assumptions about proprietary algorithms.

## Design goals and further validation

1. Add **Teach OK / NG** to Home and **Auto-tune** to an eligible tool. Select an image set, label thumbnails OK, NG or Ignore and group by physical part and lot. Keep independent validation groups out of tuning.
2. Draw the inspection region. For moving parts teach a locator and display the aligned crop on every frame. Treat failed alignment, clipped regions and unusable exposure as Review. Never silently drop them.
3. Offer a specific objective such as detecting a missing insert. Start with Blob foreground polarity, threshold and component area. Compare against the existing Otsu option. Reuse the actual runtime on a recipe copy. Rank by escaped NG first, then false rejects, review rate, parameter stability and latency. Reject trivial all-Review candidates. Show overlapping classes and request additional examples if separation fails.
4. Show the before/after score distributions, worst frames and counts of NG passed, OK rejected and Review by class. Separate training from validation. With only a pair, mark the result exploratory. Allow inspection of each mask, parameter diff, explicit Apply and rollback. Keep labels and image hashes in a training manifest with split assignments and recipe revision.
5. During inspection route Review to a hold or reinspection path. Keep production settings fixed. Queue operator corrections for offline retuning and replay against previous lots.

## Local feasibility test

Run `python docs/flange_autotune.py` with NumPy and opencv-python installed. The experiment uses the synthetic Flange images and has no application dependency. It checks oversize only. A small bore can pass this one-sided rule. Preserve the recipe's 109 to 115 px Caliper limits for dimensional acceptance.

Use nominal as OK and oversize as NG. Reserve shifted as the sole unseen OK image. In the fixed 200 by 200 crop around the image centre, take the dark component containing the centre. Reject missing or border-touching components. Sweep 37 intensity thresholds and maximize the worst-case area gap over brightness offsets of -30, 0 and +30. Choose the midpoint between classes. The optional light check compares the crop median with the training median range expanded by 30 levels each way.

| Frame | Offset | Area in square pixels | Area rule | With light check |
|---|---:|---:|---|---|
| Nominal | 0 | 9841 | OK | OK |
| Oversize | 0 | 13237 | NG | NG |
| Shifted | 0 | 9841 | OK | OK |
| Oversize | +72 | 22 | OK | Review |
| Shifted | +30 | 9820 | OK | Review |

The winning intensity threshold was 95, with a 3311 square pixel gap and cutoff of 11561.5 square pixels. At +72 the faulty bore fragmented and the area rule accepted a tiny component. The light check caught this escape but also held a good shifted frame at +30. Median intensity changes with part placement. Prefer a stable reference patch and check component geometry after alignment. This exploratory guard was added after observing failure. There is no independent NG sample or physical camera test.

## Implementation boundaries

- Reuse Studio image sets, fixture teaching and Run Set. BlobTool and ThresholdImageTool already support per-frame Otsu. Add dataset scoring outside the runtime and persist explicit selected settings for deterministic replay.
- For Caliper tune edge contrast, smoothing and polarity against independently measured widths. Keep engineering tolerances locked. A missing edge is a measurement failure.
- For further live camera work, query available exposure and gain ranges through CameraSetupEditor and GigECapture. Test bounded settings on stationary samples, compare sharpness, clipping and class separation, then restore the original profile on cancellation or failure. Verify actual camera capabilities before offering focus or illumination controls.
- Before deployment, test separate lots, shifts, lighting changes, borderline defects and missing parts. Report sample counts by defect type, escapes, false rejects, reviews and p95 cycle time against the current recipe. Agree release limits with the process owner.
