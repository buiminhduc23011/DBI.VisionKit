"""Offline experiment only. Run with Python, numpy and opencv-python."""
from pathlib import Path
import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[1] / "samples" / "Flange" / "images"


def load(name):
    image = cv2.imread(str(ROOT / (name + ".png")), cv2.IMREAD_GRAYSCALE)
    if image is None:
        raise FileNotFoundError(name)
    return image[140:340, 260:460].astype(np.int16)


def area(image, level):
    mask = (image < level).astype(np.uint8)
    _, labels, stats, _ = cv2.connectedComponentsWithStats(mask)
    label = labels[100, 100]
    x, y, w, h, size = map(int, stats[label])
    if not label or min(x, y) == 0 or x + w == 200 or y + h == 200:
        return None
    return size


def tune(ok, ng):
    candidates = []
    for level in range(20, 201, 5):
        good, bad = [[area(image + offset, level) for offset in (-30, 0, 30)]
                     for image in (ok, ng)]
        if None in good + bad:
            continue
        gap = min(bad) - max(good)
        if gap > 0:
            candidates.append((gap, level, (min(bad) + max(good)) / 2))
    if not candidates:
        raise ValueError("No stable separation")
    return max(candidates, key=lambda candidate: candidate[0])


if __name__ == "__main__":
    ok, ng = load("nominal"), load("oversize")
    gap, level, limit = tune(ok, ng)
    medians = [np.median(image) for image in (ok, ng)]
    low, high = min(medians) - 30, max(medians) + 30
    print(f"Intensity < {level}, gap {gap} px^2, area limit {limit} px^2")
    for name, image in [("nominal", ok), ("oversize", ng), ("shifted", load("shifted"))]:
        for offset in (0, -30, 30, -80, 72, 80):
            size = area(image + offset, level)
            verdict = "REVIEW" if size is None else "NG" if size > limit else "OK"
            guarded = verdict if low <= np.median(image + offset) <= high else "REVIEW"
            print(name, offset, size, verdict, "with light check:", guarded)
