"""Build the Bookmaker's Shelter card layers from an original body illustration.

Run with Python, Pillow and NumPy. Pass "female" for the female artwork.
Crop and quad coordinates are in pixels from the top-left corner.
"""

from argparse import ArgumentParser
from pathlib import Path

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageOps


ROOT = Path(__file__).resolve().parents[2]
EXPEDITION = ROOT / "Assets/_Project/Resources/Expedition"
HAND_BOX = (65, 145, 315, 402)
CARD_SIZE = (108, 192)
CARD_CORNERS = ((0, 0), (107, 0), (107, 191), (0, 191))
CARD_NAMES = ("left", "middle", "right")
MALE_FINGERTIPS_BOX = (137, 269, 226, 315)
MALE_CARDS = (
    ((104, 225), (150, 197), (199, 279), (153, 307)),
    ((149, 202), (203, 197), (212, 295), (158, 301)),
    ((217, 205), (265, 227.5), (225, 312), (177, 290)),
)
MALE_FINGERS = (
    (125, 361), (128, 306), (134, 299), (144, 291), (153, 284), (165, 277),
    (173, 273), (177, 273), (181, 275), (183, 278), (183, 282), (181, 287),
    (176, 293), (166, 302), (157, 309), (151, 317), (151, 322), (157, 329),
    (161, 321), (166, 313), (173, 307), (182, 302), (193, 298), (205, 295),
    (213, 294), (217, 296), (220, 299), (221, 303), (220, 308), (216, 313),
    (210, 316), (202, 318), (197, 321), (215, 324), (235, 337), (251, 399),
    (156, 401),
)
FEMALE_FINGERTIPS_BOX = (126, 253, 236, 315)
FEMALE_CARDS = (
    ((92, 208), (141.5, 174), (194, 253), (143.5, 286)),
    ((143.8, 178), (201.3, 171.8), (215.6, 271.8), (156.9, 280.1)),
    ((214, 181), (270, 206), (229.5, 300), (173.5, 275)),
)
FEMALE_FINGERS = (
    (131, 354), (132, 298), (136, 291), (143, 282), (152, 275), (161, 269),
    (171, 262), (178, 258), (182, 259), (184, 263), (183, 268), (179, 274),
    (174, 280), (166, 286), (156, 293), (150, 301), (150, 319), (153, 329),
    (160, 321), (161, 311), (164, 303), (170, 295), (180, 289), (192, 284),
    (203, 280), (214, 277), (221, 277), (225, 280), (225, 284), (223, 290),
    (217, 295), (209, 298), (204, 301), (214, 302), (222, 306), (230, 324),
    (232, 340), (243, 365), (249, 401), (170, 401),
)
ARTWORK = {
    "male": (MALE_FINGERTIPS_BOX, MALE_CARDS, MALE_FINGERS),
    "female": (FEMALE_FINGERTIPS_BOX, FEMALE_CARDS, FEMALE_FINGERS),
}


def local_points(points):
    return [(x - HAND_BOX[0], y - HAND_BOX[1]) for x, y in points]


def antialiased_mask(points, size):
    mask = Image.new("L", (size[0] * 4, size[1] * 4))
    ImageDraw.Draw(mask).polygon([(x * 4, y * 4) for x, y in points], fill=255)
    return mask.resize(size, Image.Resampling.LANCZOS)


def rectify(image, source_quad):
    equations, target = [], []
    for (x, y), (u, v) in zip(CARD_CORNERS, source_quad, strict=True):
        equations.extend([[x, y, 1, 0, 0, 0, -u*x, -u*y],
                          [0, 0, 0, x, y, 1, -v*x, -v*y]])
        target.extend([u, v])
    transform = np.linalg.solve(equations, target)
    return image.transform(CARD_SIZE, Image.Transform.PERSPECTIVE, transform,
                           Image.Resampling.BICUBIC)


def reconstruct_card(patch, front_quad, front_mask, fingers):
    """Restore the face and lower border from the unobscured parts of the front card."""
    surface = np.array(rectify(patch, front_quad).convert("RGB"))
    visible = np.asarray(rectify(ImageChops.subtract(front_mask, fingers), front_quad)) >= 240
    height, width = visible.shape
    for y, x in np.argwhere(~visible):
        mirror_y, mirror_x = height - 1 - y, width - 1 - x
        candidates = [(y, mirror_x), (mirror_y, x), (mirror_y, mirror_x)]
        if y > height - 29:
            candidates = [candidates[1], candidates[2], candidates[0]]
        surface[y, x] = next((surface[yy, xx] for yy, xx in candidates if visible[yy, xx]),
                             (119, 89, 48))
    return Image.fromarray(surface).filter(ImageFilter.SMOOTH)


def lower_border_blend():
    """Fade into the mirrored upper border over the female card's occluded lower edge."""
    weights = np.clip((np.arange(CARD_SIZE[1]) - 142) / 13, 0, 1)
    weights = weights * weights * (3 - 2 * weights)
    band = Image.fromarray(np.uint8(weights[:, None] * 255 + 0.5))
    return band.resize(CARD_SIZE, Image.Resampling.NEAREST)


def build(variant):
    fingertips_box, card_quads, finger_outline = ARTWORK[variant]
    source_path = EXPEDITION / f"Appearance/bookmaker-{variant}-body.png"
    output = EXPEDITION / f"AppearanceIdle/Bookmaker{variant.capitalize()}"
    with Image.open(source_path) as image:
        hand = image.convert("RGBA").crop(HAND_BOX)

    quads = [local_points(points) for points in card_quads]
    masks = [antialiased_mask(quad, hand.size) for quad in quads]
    fingers = antialiased_mask(local_points(finger_outline), hand.size)
    union = ImageChops.lighter(ImageChops.lighter(masks[0], masks[1]), masks[2])
    removal = union.filter(ImageFilter.MaxFilter(7))
    source_alpha = hand.getchannel("A")

    # Remove all of the painted card pixels, including antialiased fringe.
    # Isolate only the overlapping ink from the fingers for drawing over the moving cards.
    rear = hand.copy()
    rear.putalpha(ImageChops.multiply(source_alpha, ImageChops.invert(removal)))
    front = hand.copy()
    front.putalpha(ImageChops.multiply(source_alpha, ImageChops.multiply(removal, fingers)))
    x0, y0, x1, y1 = fingertips_box
    front = front.crop((x0 - HAND_BOX[0], y0 - HAND_BOX[1], x1 - HAND_BOX[0], y1 - HAND_BOX[1]))

    output.mkdir(parents=True, exist_ok=True)
    rear.save(output / "card-rear.png", optimize=True)
    front.save(output / "card-front-fingers.png", optimize=True)

    reference = reconstruct_card(hand, quads[-1], masks[-1], fingers)
    original_coverage = None
    if variant == "female":
        blend = lower_border_blend()
        mirrored = ImageOps.flip(rectify(hand, quads[-1]).convert("RGB"))
        reference = Image.composite(mirrored, reference, blend)
        # Use one complete copy of the common emblem. The side cards' partly visible
        # emblems are painted slightly off-center and would otherwise leave double lines.
        emblem = Image.new("L", CARD_SIZE)
        ImageDraw.Draw(emblem).ellipse((5, 40, 102, 149), fill=255)
        removed_coverage = ImageChops.lighter(blend, emblem.filter(ImageFilter.GaussianBlur(5)))
        original_coverage = ImageChops.invert(removed_coverage)
    rounded = Image.new("L", (CARD_SIZE[0] * 2, CARD_SIZE[1] * 2))
    ImageDraw.Draw(rounded).rounded_rectangle((0, 0, rounded.width - 1, rounded.height - 1),
                                             radius=13, fill=255)
    card_alpha = rounded.resize(CARD_SIZE, Image.Resampling.LANCZOS)
    for index, name in enumerate(CARD_NAMES):
        visible = ImageChops.subtract(masks[index], fingers)
        for nearer in masks[index + 1:]:
            visible = ImageChops.subtract(visible, nearer)
        coverage = rectify(visible, quads[index])
        coverage = coverage.point(lambda alpha: max(0, min(112, (alpha - 150) * 3)))
        coverage = coverage.filter(ImageFilter.GaussianBlur(3))
        if original_coverage is not None:
            coverage = ImageChops.multiply(coverage, original_coverage)
        source = rectify(hand, quads[index]).convert("RGB")
        card = Image.composite(source, reference, coverage).convert("RGBA")
        card.putalpha(card_alpha)
        card.save(output / f"card-{name}.png", optimize=True)


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("variant", nargs="?", choices=ARTWORK, default="male")
    build(parser.parse_args().variant)
