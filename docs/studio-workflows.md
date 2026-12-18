# VisionKit Studio workspace design

## Reference review and acceptance plan

The comparison uses public VisionPro 10 documentation and HIKROBOT's VisionMaster product overview. The links below lead to the vendors' own descriptions and illustrations. No licensed desktop installation or physical camera was available for comparison. The layout, shortcuts and operator view are VisionKit design decisions.

| Workflow | Reference and observation | VisionKit change and check |
| --- | --- | --- |
| Workspace | [QuickBuild](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/overview.htm) has an explorer, Home and detachable tabs. | Replace the welcome cards with a preview and source controls. Verify docking and recent workspaces. |
| Acquisition | [VisionMaster](https://www.hikrobotics.com/en/machinevision/visionmaster/) groups device resources. [Camera setup](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/acquire-images.htm) is a separate operation. | Keep camera setup and a visible source selector. A configured camera is not proof of an active connection. |
| Files | [Image databases](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/acquire-from-imagedatabase.htm) can be assigned after import. | Preview the selected set and retain explicit assignment to an existing block. Test switching and missing files. |
| Tool library | [VisionMaster](https://www.hikrobotics.com/en/machinevision/visionmaster/) describes graphical modules and drag-and-drop. | Group and filter tools. Double-click, Enter and dragging to the sequence should all add one tool. |
| Flow | [Tool palette and ports](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/adding-vision-tools.htm) show tool connections. | Use an ordered sequence with expandable ports and actual data links. Sequence numbers indicate list position only. Check keyboard editing and dragging between terminals. |
| Data links | [Multiple ToolBlocks](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/using-multiple-toolblocks.htm) can share image outputs. | Keep typed connections and the source of each input. Reopen a linked workspace and compare its outputs. |
| Display | [Record graphics](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/app-developement-guide/tool-records-displaying-graphics.htm) allow record selection. | Keep the record selector, visible image, zoom and stable cursor readout. Verify raw and graphic exports. |
| ROI | [Caliper region](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/caliper/region-tab.htm) supports drawing and numeric adjustment. | Put drawing commands next to settings. Verify cancel, redraw and numeric edits without changing tabs. |
| Locator | [Training](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/pmalign/train-region-and-origin.htm) and [search](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/pmalign/search-region-tab.htm) use distinct regions. | Keep separate actions and verify that selection displays the appropriate overlay. |
| Blob | [Blob results](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/blob/results-tab.htm) include area and center. | Select a result and inspect its contour without losing the table. |
| Caliper | [Scored candidates](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/caliper/results-tab.htm) include edge and width data. | Keep the profile accessible alongside the image. Check a nominal part, a shifted part and an out-of-range part. |
| Coordinates | [Fixture settings](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/control-reference/fixture/fixture-settings.htm) determine the output space. | Preserve fixture, pixel and calibrated readouts with units. |
| Diagnostics | A completed execution can still produce an NG verdict. | Show per-step execution state, duration and outputs. Invalidate results when editing. Preserve set review and CSV history. |
| Operation | A production run needs a separate view of the workspace outcome. | Offer a read-only presentation of the active block image and workspace cycle totals. Never infer OK from successful execution. Distinguish fault, cancellation and undetermined results. |
| Keyboard | Editing and running have different scopes. | Expose shortcuts in menus and tips. Keep Stop available during playback. Verify shortcuts cannot start overlapping runs. |

## Inspect processing stages

Select a tool in the sequence. The view strip above the image follows that tool. **Input** shows its incoming frame after a run, falling back to the source before the tool has a record. **Gray** previews the same input in grayscale. **Output** appears for tools such as Threshold, Smooth and Morphology. Run the tool or block to enable result views.

For Blob, draw the inspection region, run the tool and compare the following views.

| View | What to check |
| --- | --- |
| Binary | White pixels form the foreground before Blob filtering. Check threshold and polarity here. |
| Mask | Only accepted components remain white. Check size filters here. |
| Overlay | Green fill marks accepted pixels on the input image, preserving holes and the region offset. |

**Graphics** toggles measurement marks and outlines. It defaults off for Binary and Mask. Use **Save with graphics** to include the colored overlay. The raw save action in Overlay saves the input pixels. Switching views leaves the recipe unchanged.

![Input, Binary, Mask and Overlay on the sample flange](studio/blob-preview.png)

## Image set review

[Cognex QuickBuild](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/acquire-from-imagedatabase.htm) associates image databases with individual ToolBlocks. [MVTec MERLIC](https://www.mvtec.com/products/merlic/features-tools) emphasizes a large image view during configuration. VisionKit keeps the review list under the active block image so that a user can inspect a subset without changing the source or opening another window. The filters and verdict rules are VisionKit design choices.

1. Open the Flange sample and choose **Run set**. **Image set** opens after completion. The three sample images should produce two OK results and one NG.
2. Select **NG** and press Enter on the oversize row or double-click it. This opens the source image. Run the block again for fresh overlays. The filter only changes the table, so the frame picker still navigates the full set.
3. Select **All** to return to the complete list. Each image counts once, even after a rerun. Changing sources clears the list and resets the filter.

**Execution** describes processing. A completed run can produce **NG**. **Review** indicates a missing or inconclusive verdict or a skipped inspection tool. **Faulted** includes unreadable files and execution errors. The table stores the latest result per source index, not a recording of live camera frames.

![Flange example showing completed inspections with both OK and NG results](studio/image-set-review.png)

## Layout and order of work

1. Build shared WPF chrome, Home, workspace commands and navigation. Provide a reproducible, clearly labelled synthetic part inspection alongside the existing Caliper example.
2. Keep the image in the center, sequence on the left and selected-tool setup on the right. Allow resizable panes and stack them on small displays. Keep the source above the image and the frame selector beside the status line.
3. Add tool search and drag, expose results below the image, link a record back to its tool. Retain the existing runtime, asset format and typed port validation.
4. Add an operator view with workspace run controls, visible cycle scope and counters. It is a presentation mode, not an access control mechanism. Keep the existing history export.
5. Validate the WPF visual tree and sample on desktop and compact layouts, test both Release suites and review rendered images. Physical camera and monitor DPI transitions require separate hardware checks.

```
Workspace  |  Open  Save  |  Run workspace  Continuous  Stop  |  Operator
Explorer   |  Block commands     Source
or Tools   |  Sequence  |  Image record and viewport  |  Setup
           |  Ports     |  Zoom and pixel readout     |  Inputs
           |            |  Records / set / profiles   |  Parameters
History    |  Frame navigation, workspace status and last cycle result
```

## Using this build

On [Home](studio/home.png), choose the inspection you want to perform. Add images before selecting a task to start with the previewed frame, or use **Add inspection images** inside the editor. To use a camera, configure it first and select its saved source on Home. Selecting another task adds a block to the current workspace. Use **File > New workspace** for a separate project.

[Single inspection](studio/task.png) opens the selected tool with its image input connected. Set the inspection region, adjust the parameters and click **Run tool**. Save the workspace with Ctrl+S. The Caliper task assumes a fixed part and measures in image pixels. For a moving part, choose **Advanced setup** and connect a trained locator to the Caliper pose input. Add a decision tool if the process requires an OK or NG verdict. A completed measurement alone does not determine acceptance.

The task picker takes inspiration from the focused presence checks in [KEYENCE IV3](https://www.keyence.com/products/vision/vision-sensor/iv3/features/). The advanced editor retains the connected tools pattern documented in [Cognex QuickBuild](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/adding-vision-tools.htm).

Select **Preview flange demo** to see the synthetic flange. The preview runs the bundled Caliper recipe locally. The three images show a nominal bore, a translated part and an oversized bore. Use the arrows to switch frames, then **Run demo** to load the sample in a separate window at the selected frame. Imported images have a raw preview and do not run this sample. The older eight-frame Caliper sample remains available.

[Engineering view](studio/engineering.png) shows the active ToolBlock. Search by name, type ID or group. Drag a tool from the palette to the sequence to append it. Expand a step to expose its ports. Drag an output to a compatible input or select it in Tool setup. Arrows between neighboring steps indicate real links. Each step lists its upstream tools, including nonadjacent sources. Click a Last run row to inspect its overlay. Use the wheel to zoom, middle drag to pan and Fit to reset. The bottom frame selector changes the input and clears stale results.

[Operator view](studio/operator.png) shows the active block's image and records. The large verdict and counters apply to the entire workspace. Stop local playback and dock detached tabs before switching. History retains the latest 200 entries including both block and workspace rows. Totals count only workspace cycles since history was last cleared. Other includes cancelled cycles and cycles without a verdict. Editing an input clears the displayed verdict while preserving history.

| Shortcut | Scope |
| --- | --- |
| F5 | Run the workspace once |
| Ctrl+F5 | Repeat the workspace |
| Shift+F5 | Stop workspace playback |
| Ctrl+S / Ctrl+Shift+S | Save workspace / Save as |
| Ctrl+X / Ctrl+C / Ctrl+V | Cut, copy or paste a tool in the sequence |
| Escape | Cancel region selection |

The screenshots are WPF renders from this build with the synthetic sample. Timings are examples from individual runs. Layout checks used a compact window and off-screen 1920 x 1080 and 3840 x 2160 content areas. Hardware acquisition, physical display transitions, and behavior on an installed vendor workstation remain unverified.

## Image teaching

See [Teach OK / NG and Auto Tune](image-teaching-and-autotuning.md) for a three-image walkthrough, validation, undo and camera setup.
