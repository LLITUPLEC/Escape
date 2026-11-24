"""Stage transparent body and matching avatar PNGs for the four redesigned outfits.

Pass a JSON file keyed by appearance ID. Each entry needs an "image" path
relative to that file. "crop" may select a single figure on a larger sheet.
"avatar" can override the square portrait crop in normalized body pixels.
Optional crop coordinates are [left, top, right, bottom].
Use --install to replace the existing PNGs and rebuild their grounding data.
"""

from argparse import ArgumentParser
from pathlib import Path
import json
import shutil
import subprocess
import sys

from PIL import Image, ImageDraw


ROOT = Path(__file__).resolve().parents[2]
APPEARANCE = ROOT / "Assets/_Project/Resources/Expedition/Appearance"
GROUNDING = APPEARANCE.parent / "Art/combatant-grounding.json"
STAGED = ROOT / ".cache/qa/redesigned-appearances"
THEMES = ("voidranger", "stormforged", "emberoracle", "frostwraith")
IDS = {f"{theme}-{gender}" for theme in THEMES for gender in ("male", "female")}
BODY_SIZE = (1024, 1536)
AVATAR_SIZE = (1254, 1254)


def solid_bounds(image):
    return image.getchannel("A").point(lambda alpha: 255 if alpha >= 192 else 0).getbbox()


def normalize(image, crop=None):
    if crop is not None:
        left, top, right, bottom = crop
        if not (0 <= left < right <= image.width and 0 <= top < bottom <= image.height):
            raise ValueError(f"Invalid image crop: {crop}")
        image = image.crop(crop)

    bounds = solid_bounds(image)
    if not bounds:
        raise ValueError("The image has no solid figure")
    left, top, right, bottom = bounds
    if left == 0 or top == 0 or right == image.width or bottom == image.height:
        raise ValueError("A solid part of the figure touches the input edge")
    trim = (max(0, left - 7), max(0, top - 7), min(image.width, right + 7), min(image.height, bottom + 7))
    scale = min((BODY_SIZE[0] - 42) / (right - left), 1498 / (bottom - top))
    patch = image.crop(trim)
    scaled_size = (round(patch.width * scale), round(patch.height * scale))
    patch = patch.resize(scaled_size, Image.Resampling.LANCZOS)
    x = round(BODY_SIZE[0] / 2 - ((left + right) / 2 - trim[0]) * scale)
    y = round(BODY_SIZE[1] - 17 - (bottom - trim[1]) * scale)
    body = Image.new("RGBA", BODY_SIZE)
    body.alpha_composite(patch, (x, y))

    ul_x, ul_y = (0, 0) if crop is None else crop[:2]
    transform = dict(
        source_crop=(ul_x + trim[0], ul_y + trim[1], ul_x + trim[2], ul_y + trim[3]),
        body_origin=(x, y), body_patch_size=scaled_size, body_solid_bounds=solid_bounds(body)
    )
    return body, transform


def portrait_box(body):
    left, top, right, bottom = solid_bounds(body)
    height = bottom - top
    head = body.crop((left, top, right, top + round(height * .17)))
    head_left, _, head_right, _ = solid_bounds(head)
    center = left + (head_left + head_right) / 2
    side = round(height * .40)
    x = round(center - side / 2)
    y = top - round(side * .045)
    return x, y, x + side, y + side


def stage(manifest, appearance_id, options):
    if appearance_id not in IDS:
        raise ValueError(f"Unsupported appearance ID: {appearance_id}")
    source = manifest.parent / options["image"]
    with Image.open(source) as image:
        if "A" not in image.getbands() and "transparency" not in image.info:
            raise ValueError(f"Expected a transparent input: {source}")
        body, transform = normalize(image.convert("RGBA"), options.get("crop"))

    crop = options.get("avatar") or portrait_box(body)
    left, top, right, bottom = crop
    if right - left != bottom - top or right <= left:
        raise ValueError(f"The avatar crop must be square: {crop}")
    avatar = body.crop(crop).resize(AVATAR_SIZE, Image.Resampling.LANCZOS)
    body.save(STAGED / f"{appearance_id}-body.png", optimize=True)
    avatar.save(STAGED / f"{appearance_id}-avatar.png", optimize=True)
    return dict(avatar_crop=crop, **transform)


def contact_sheet(appearance_ids):
    cell_width, cell_height = 280, 405
    columns = 4
    rows = (len(appearance_ids) + columns - 1) // columns
    sheet = Image.new("RGBA", (columns * cell_width, rows * cell_height), (27, 42, 44, 255))
    draw = ImageDraw.Draw(sheet)
    for index, appearance_id in enumerate(appearance_ids):
        x, y = index % columns * cell_width, index // columns * cell_height
        draw.text((x + 12, y + 9), appearance_id, fill="white")
        with Image.open(STAGED / f"{appearance_id}-body.png") as body:
            body.thumbnail((230, 366), Image.Resampling.LANCZOS)
            sheet.alpha_composite(body, (x + 5, y + 29))
        with Image.open(STAGED / f"{appearance_id}-avatar.png") as avatar:
            avatar.thumbnail((97, 97), Image.Resampling.LANCZOS)
            sheet.alpha_composite(avatar, (x + cell_width - 100, y + 25))
    sheet.convert("RGB").save(STAGED / "contact-sheet.jpg", quality=93)


def install(appearance_ids):
    filenames = [f"{appearance_id}-{kind}.png" for appearance_id in appearance_ids for kind in ("body", "avatar")]
    for name in filenames:
        if not (APPEARANCE / name).is_file() or not (APPEARANCE / f"{name}.meta").is_file():
            raise FileNotFoundError(f"Expected an existing appearance and its Unity importer: {name}")

    pending = STAGED / "pending"
    pending.mkdir(exist_ok=True)
    previous = STAGED / "previous"
    previous.mkdir(exist_ok=True)
    for name in filenames:
        shutil.copyfile(APPEARANCE / name, previous / name)
        shutil.copyfile(STAGED / name, pending / name)
    shutil.copyfile(GROUNDING, previous / GROUNDING.name)
    installed = []
    try:
        for name in filenames:
            (pending / name).replace(APPEARANCE / name)
            installed.append(name)
        subprocess.run([sys.executable, str(ROOT / "Tools/Art/bake_combatant_footprints.py")], check=True)
    except (KeyboardInterrupt, OSError, subprocess.CalledProcessError):
        for name in installed:
            (previous / name).replace(APPEARANCE / name)
        (previous / GROUNDING.name).replace(GROUNDING)
        raise


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("--install", action="store_true")
    args = parser.parse_args()
    manifest = args.manifest.resolve()
    variants = json.loads(manifest.read_text(encoding="utf-8-sig"))
    if not variants:
        parser.error("The manifest must name at least one appearance")
    STAGED.mkdir(parents=True, exist_ok=True)
    report = {appearance_id: stage(manifest, appearance_id, options) for appearance_id, options in variants.items()}
    (STAGED / "normalized-coordinates.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    contact_sheet(list(variants))
    if args.install:
        install(list(variants))
