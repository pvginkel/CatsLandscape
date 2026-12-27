"""
Builds src/Scene/cats.png, the sheet with all cat drawings, from the Pet Cats Pack by LuizMelo.

The pack has no snow moves. They are put together here from parts of its frames, so that all six
cats get the same moves. Run it after changing something: python art/make_cats.py

The sheet has a block of rows per cat, and in each block a row per move in the order of MOVES,
which must match CatMove in CatArt.cs. The last row has the hat and the face of a snowman, which
are drawn here from scratch. Every frame is WIDTH x HEIGHT, faces right, stands on the
bottom row and turns around the middle.
"""
import math
from pathlib import Path

from PIL import Image

WIDTH, HEIGHT = 40, 28
LEFT, GROUND = 4, 32  # Where a frame of the sheet starts in a frame of the pack, and its first row below the paws.

HERE = Path(__file__).parent
PACK = HERE / 'pet-cats-pack'
CLEAR = (0, 0, 0, 0)
BLACK_CAT = 2
RIM = (104, 114, 135, 255)


def blank():
    return Image.new('RGBA', (50, 50), CLEAR)


def part(image, left, top, right, bottom):
    """The same frame with only what is inside the box."""
    result = blank()
    result.paste(image.crop((left, top, right, bottom)), (left, top))
    return result


def without(image, left, top, right, bottom):
    result = image.copy()
    result.paste(CLEAR, (left, top, right, bottom))
    return result


def moved(image, dx, dy):
    result = blank()
    result.paste(image, (dx, dy))
    return result


def over(*images):
    """Stacks frames, the last one on top."""
    result = blank()
    for image in images:
        result.alpha_composite(image)
    return result


def dotted(image, colour, *places):
    result = image.copy()
    for place in places:
        result.putpixel(place, colour)
    return result


def upside_down(image):
    """Turned over, resting on the ground."""
    result = image.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    return moved(result, 0, GROUND - result.getbbox()[3])


def lit_from_above(image):
    """The background is as dark as the black cat: its fur gets a bit lighter, and light falls on it from above."""
    result = image.copy()
    for x in range(image.width):
        is_covered = False
        for y in range(image.height):
            red, green, blue, alpha = image.getpixel((x, y))
            # Not the eyes and the mouth.
            if alpha and max(red, green, blue) < 75:
                result.putpixel((x, y), (red + 11, green + 13, blue + 19, 255) if is_covered else RIM)
            is_covered |= alpha > 0
    return result


class Cat:
    def __init__(self, number):
        self.number = number
        self.idle = self.load('Idle')
        self.walk = self.load('Walk')
        self.run = self.load('Run')
        self.lying = self.load('Laying')
        self.stretch = self.load('Stretching')
        self.sit = self.load('Sitting')[0]
        self.wash = self.load('Licking 1')
        self.flat = self.load('Sleeping2')[0]
        self.tail = self.idle[0].getpixel((18, 29))
        # The left one, in the sitting frame.
        self.eye = {4: (27, 20), 5: (27, 19)}.get(number, (26, 19))

    def load(self, name):
        path = PACK / f'Cat-{self.number}' / f'Cat-{self.number}-{name}.png'
        if not path.exists():
            return None
        strip = Image.open(path).convert('RGBA')
        # A few stray pixels are nearly transparent.
        strip.putalpha(strip.getchannel('A').point(lambda a: 255 if a > 127 else 0))
        return [strip.crop((x, 0, x + 50, 50)) for x in range(0, strip.width, 50)]

    def make_sit(self):
        """Poses: ahead, blinking, looking left, right and up, and with the tip of the tail up."""
        x, y = self.eye
        fur = self.sit.getpixel((x + 1, y - 1))

        def look(dx, dy):
            under = self.sit.copy()
            under.paste(fur, (x, y, x + 3, y + 2))
            return over(under, part(moved(part(self.sit, x, y, x + 3, y + 3), dx, dy), x - 1, y - 1, x + 4, y + 3))

        blink = dotted(self.sit, fur, (x, y), (x + 2, y))
        tail = dotted(without(self.sit, 18, 31, 20, 32), self.sit.getpixel((19, 31)), (19, 30), (18, 29))
        return [self.sit, blink, look(-1, 0), look(1, 0), look(0, -1), tail]

    def make_turn(self):
        """Seen from the front, halfway a turn to the other side."""
        head = part(self.sit, 24, 14, 32, 23)
        body = without(part(self.sit, 25, 23, 30, 32), 27, 30, 28, 32)
        side = self.idle[0].getpixel((22, 24))
        flanks = blank()
        flanks.paste(side, (24, 23, 31, 28))
        return [moved(over(flanks, body, moved(head, 0, 2)), -3, 0)]

    def make_loaf(self):
        loaf = self.lying[7]
        return [loaf, over(moved(part(loaf, 20, 28, 29, 30), 0, -1), loaf)]

    def make_sleep(self):
        return [self.flat, over(moved(part(self.flat, 20, 28, 27, 30), 0, -1), self.flat)]

    def make_crouch(self):
        """Low, with the rump up and swaying before a leap."""
        low = self.lying[7]
        rump = part(low, 18, 28, 26, 32)
        tails = [[(19, 28), (18, 28), (17, 27), (16, 27), (15, 26)], [(19, 28), (18, 28), (17, 28), (16, 27), (15, 27)]]
        return [dotted(over(moved(rump, dx, -1), low), self.tail, *((x + dx, y) for x, y in tails[i % 2]))
                for i, dx in enumerate((0, -1, 0, 1))]

    def make_leap(self):
        """Poses: pushing off, stretched out, reaching for the ground."""
        return [self.run[1], self.run[3], self.run[4]]

    def make_bat(self):
        """Upright on the hind legs, with the front paws in the air."""
        back = part(self.idle[0], 20, 22, 30, 28)
        body = over(moved(back, 2, 0), back).rotate(90, expand=False, center=(26, 25))
        body = moved(body, -2, -3)
        hind = part(self.idle[0], 20, 26, 25, 32)
        other_hind = part(self.idle[0], 25, 27, 28, 32)
        head = moved(part(self.idle[0], 29, 18, 35, 24), -4, -5)
        tail = dotted(blank(), self.tail, (20, 29), (19, 30), (18, 31), (17, 31), (16, 31), (15, 30))
        paw = part(self.idle[0], 28, 27, 30, 32).transpose(Image.Transpose.FLIP_TOP_BOTTOM)

        def reach(x, top):
            box = paw.getbbox()
            return moved(paw, x - box[0], top - box[1])

        rest = [tail, body, other_hind, hind]
        return [over(reach(29, 12), *rest, head, reach(26, 13)),
                over(reach(29, 9), *rest, head, reach(26, 14)),
                over(reach(31, 12), *rest, head, reach(26, 11)),
                over(reach(30, 15), *rest, head, reach(26, 9))]

    def make_roll(self):
        """Over onto the back, paddling with the paws, and round again."""
        def on_back(k):
            cat = self.walk[k]
            legs = part(cat, 20, 28, 36, 32)
            body = upside_down(over(part(cat, 20, 22, 30, 32), legs))
            head = moved(upside_down(part(cat, 30, 16, 38, 25)), -1, 0)
            return over(head, body)
        return [self.lying[7], self.flat] + [on_back(k) for k in (0, 2, 4, 6, 4, 2)] + [self.flat, self.lying[7]]

    def make_shake(self):
        """The fur swings from side to side, the paws stay where they are."""
        def swing(phase):
            result = blank()
            for y in range(50):
                height = min(max(31 - y, 0) / 6, 1)
                result.paste(self.idle[4].crop((0, y, 50, y + 1)), (round(1.4 * height * math.sin(y * 0.8 + phase)), y))
            return result
        return [swing(k * math.pi / 2) for k in range(4)]

    def make_dig(self):
        """Head down and rump up, scraping the snow backwards with one paw after the other."""
        def scrape(k, back):
            cat = self.stretch[k]
            paws = over(part(cat, 27, 29, 40, 32), part(cat, 30, 28, 40, 29))
            rest = without(without(cat, 27, 29, 40, 32), 30, 28, 40, 29)
            return over(rest, moved(paws, -back, 0))
        return [scrape(5, 0), scrape(3, 1), scrape(5, 5), scrape(3, 3)]

    def make_burrow(self):
        """The head is in the snow: the rump is up, and the neck goes straight into the ground. The tail goes up and down."""
        cat = self.stretch[5]
        back, side, shade, light, paw = (cat.getpixel(place) for place in ((25, 25), (25, 27), (25, 31), (27, 27), (32, 31)))
        body = blank()
        # From the left to the right end of every row, from the top of the rump down to the paws.
        for y, spans in enumerate([[(17, 20)], [(17, 23)], [(17, 26)], [(17, 28)], [(17, 30)], [(17, 31)], [(17, 31)],
                                   [(17, 22), (25, 31)], [(17, 20), (26, 31)], [(17, 19), (26, 31)], [(18, 20), (26, 31)]], 21):
            for left, right in spans:
                body.paste(side, (left, y, right + 1, y + 1))
        for x in range(17, 32):
            top = next(y for y in range(21, 32) if body.getpixel((x, y))[3])
            body.paste(back, (x, top, x + 1, top + 3))
        body = dotted(body, light, (23, 27), (24, 27), (25, 27), (25, 28), (26, 28), (27, 28))
        body = dotted(body, shade, (21, 28), (22, 28), (21, 29), (22, 29), (22, 30), (23, 30), (23, 31), (24, 31))
        body = dotted(body, shade, (28, 29), (28, 30), (28, 31))
        body = dotted(body, paw, (19, 31), (20, 31), (26, 31), (27, 31))
        tail = over(part(cat, 0, 0, 14, 50), part(cat, 0, 0, 18, 22))
        return [over(tail, body), over(moved(tail, 0, 1), body)]

    def make_tap(self):
        """Sitting, with one front paw off the ground, up, ahead and down."""
        sit = self.lying[4]
        leg, paw = self.idle[0].getpixel((31, 28)), self.idle[0].getpixel((28, 31))

        def reach(x, y, *bones):
            return dotted(dotted(sit, leg, *bones), paw, (x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1))

        return [reach(35, 24, (33, 25), (34, 25), (33, 26), (34, 26)),
                reach(36, 20, (32, 25), (33, 25), (33, 24), (34, 24), (34, 23), (35, 23), (35, 22), (36, 22)),
                reach(36, 23, (32, 26), (32, 25), (33, 25), (33, 26), (34, 25), (34, 24), (35, 25), (35, 24)),
                reach(36, 28, (32, 25), (32, 26), (33, 26), (33, 27), (34, 27), (34, 28), (35, 28))]

    def make_alert(self):
        """Poses on four legs: looking at the snow below, looking up, and with the ears flat."""
        head = part(self.idle[0], 29, 14, 36, 24)
        # The ear of cat 5 starts one column earlier.
        body = without(without(self.idle[0], 29, 14, 36, 22), 28, 14, 29, 19)
        up = part(self.stretch[9], 25, 22, 34, 26)
        flat = without(without(self.idle[0], 29, 14, 36, 20), 28, 14, 29, 19)
        return [over(body, moved(head, 1, 3)), over(body, moved(up, 2, -3)), flat]

    def moves(self):
        return [
            ('Idle', self.idle),
            ('Walk', self.walk),
            ('Run', self.run),
            ('Meow', self.load('Meow')),
            ('Sit', self.make_sit()),
            ('LieDown', self.lying),
            ('Wash', self.wash),
            ('WashBelly', self.load('Licking 2')),
            ('Itch', self.load('Itch') or self.wash[1:3]),
            ('Stretch', self.stretch),
            ('Loaf', self.make_loaf()),
            ('Sleep', self.make_sleep()),
            ('Crouch', self.make_crouch()),
            ('Leap', self.make_leap()),
            ('Bat', self.make_bat()),
            ('Roll', self.make_roll()),
            ('Shake', self.make_shake()),
            ('Dig', self.make_dig()),
            ('Alert', self.make_alert()),
            ('Turn', self.make_turn()),
            ('Burrow', self.make_burrow()),
            ('Tap', self.make_tap()),
        ]


HAT = '''
..######..
.#+----+#.
.#+----+#.
.#rrrrRR#.
.#+----+#.
##########'''.split()
HAT_COLOURS = {'#': (128, 138, 164, 255), '+': (88, 94, 124, 255), '-': (62, 66, 94, 255), 'r': (206, 62, 58, 255), 'R': (158, 44, 52, 255)}
# From its bottom up, around the middle of the frame.
FACE = {(-3, 5): 'g', (-2, 5): 'e', (-3, 4): 'e', (-2, 4): 'e', (-3, 3): 'e', (-2, 3): 'e',
        (1, 5): 'g', (2, 5): 'e', (1, 4): 'e', (2, 4): 'e', (1, 3): 'e', (2, 3): 'e',
        (-1, 2): 'n', (0, 2): 'n', (1, 2): 'm', (-1, 1): 'n', (0, 1): 'm'}
FACE_COLOURS = {'e': (30, 27, 40, 255), 'g': (128, 138, 164, 255), 'n': (244, 138, 48, 255), 'm': (206, 98, 34, 255)}


def standing(image, depth=0):
    """A small drawing at the bottom of a frame, or this many rows deeper."""
    result = Image.new('RGBA', (WIDTH, HEIGHT), CLEAR)
    result.paste(image, (WIDTH // 2 - image.width // 2, HEIGHT - image.height + depth))
    return result


def make_things():
    """The hat, the same one deeper and deeper in the snow, after 1 to 3 quarter turns, and the face."""
    hat = Image.new('RGBA', (len(HAT[0]), len(HAT)), CLEAR)
    for y, line in enumerate(HAT):
        for x, letter in enumerate(line):
            if letter in HAT_COLOURS:
                hat.putpixel((x, y), HAT_COLOURS[letter])
    face = Image.new('RGBA', (WIDTH, HEIGHT), CLEAR)
    for (x, y), letter in FACE.items():
        face.putpixel((WIDTH // 2 + x, HEIGHT - y), FACE_COLOURS[letter])
    turns = [Image.Transpose.ROTATE_270, Image.Transpose.ROTATE_180, Image.Transpose.ROTATE_90]
    return [standing(hat, depth) for depth in range(hat.height)] + [standing(hat.transpose(turn)) for turn in turns] + [face]


def main():
    cats = [Cat(number).moves() for number in range(1, 7)]
    columns = max(len(frames) for moves in cats for _, frames in moves)
    rows = len(cats[0])
    sheet = Image.new('RGBA', (columns * WIDTH, (len(cats) * rows + 1) * HEIGHT), CLEAR)
    for block, moves in enumerate(cats):
        for row, (name, frames) in enumerate(moves):
            for column, frame in enumerate(frames):
                if block + 1 == BLACK_CAT:
                    frame = lit_from_above(frame)
                box = frame.getbbox()
                if box[0] < LEFT or box[2] > LEFT + WIDTH or box[1] < GROUND - HEIGHT or box[3] > GROUND:
                    raise SystemExit(f'cat {block + 1}, {name} {column} does not fit: {box}')
                sheet.paste(frame.crop((LEFT, GROUND - HEIGHT, LEFT + WIDTH, GROUND)),
                            (column * WIDTH, (block * rows + row) * HEIGHT))
    for column, frame in enumerate(make_things()):
        sheet.paste(frame, (column * WIDTH, len(cats) * rows * HEIGHT))
    sheet.save(HERE.parent / 'src' / 'Scene' / 'cats.png', optimize=True)
    print(f'{sheet.width}x{sheet.height}, {rows} moves:', ', '.join(f'{name} {len(frames)}' for name, frames in cats[0]))


if __name__ == '__main__':
    main()
