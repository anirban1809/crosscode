#!/usr/bin/env python3
"""Turns the SVG logos of the Mac app into Crosscode/LogoShapes.cs.

Run it again after adding or changing a logo in the Mac app:

    python3 Windows/make-logos.py

WPF can't open SVG files, but its own way to write a shape is almost the same. This script reads each
shape, writes it with plain numbers in absolute places, and keeps the colors next to it.
"""

import json
import re
import xml.etree.ElementTree as ElementTree
from pathlib import Path

WINDOWS_FOLDER = Path(__file__).resolve().parent
ASSETS_FOLDER = WINDOWS_FOLDER.parent / "Crosscode" / "Crosscode" / "Assets.xcassets"
RESULT_FILE = WINDOWS_FOLDER / "Crosscode" / "LogoShapes.cs"

SVG = "{http://www.w3.org/2000/svg}"
NAMED_COLORS = {"gold": "#FFD700", "white": "#FFFFFF", "black": "#000000"}
TEXT_COLOR = "currentColor"
MAX_LINE_LENGTH = 116

# How many numbers follow each letter in the description of a shape.
NUMBERS_PER_COMMAND = {"M": 2, "L": 2, "H": 1, "V": 1, "C": 6, "S": 4, "Q": 4, "T": 2, "A": 7, "Z": 0}
NUMBER = re.compile(r"[\s,]*([+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)")
# The two yes-or-no numbers of an arc can stand right before the next number, such as "01.5".
FLAG = re.compile(r"[\s,]*([01])")
COMMAND = re.compile(r"[\s,]*([A-Za-z])")


# Reading a shape


def read_numbers(text, position, command):
    """Reads the numbers of one command. Returns them with the position after them."""
    numbers = []
    for index in range(NUMBERS_PER_COMMAND[command]):
        is_flag = command == "A" and index in (3, 4)
        match = (FLAG if is_flag else NUMBER).match(text, position)
        if match is None:
            raise ValueError(f"Expected a number at {position}: {text[position:position + 30]}")
        numbers.append(float(match.group(1)))
        position = match.end()
    return numbers, position


def read_commands(text):
    """Gives each command with its numbers, also when the letter is left out because it repeats."""
    position = 0
    letter = None
    while text[position:].strip(" \t\r\n,"):
        match = COMMAND.match(text, position)
        if match:
            letter = match.group(1)
            position = match.end()
        elif letter in ("M", "m"):
            # More points after a start are lines.
            letter = "L" if letter == "M" else "l"
        elif letter is None or letter in "Zz":
            raise ValueError(f"Expected a letter at {position}: {text[position:position + 30]}")
        numbers, position = read_numbers(text, position, letter.upper())
        yield letter, numbers


def format_number(value):
    text = f"{value:.4f}".rstrip("0").rstrip(".")
    return "0" if text == "-0" else text


def format_command(letter, numbers):
    pairs = []
    for index in range(0, len(numbers), 2):
        pairs.append(f"{format_number(numbers[index])},{format_number(numbers[index + 1])}")
    return letter + " ".join(pairs)


def mirror(point, middle):
    return [2 * middle[0] - point[0], 2 * middle[1] - point[1]]


def convert_shape(text, move_x=0.0, move_y=0.0):
    """Writes the shape with only the commands M, L, C, Q, A and Z, and absolute places."""
    result = []
    current = [0.0, 0.0]
    start = [0.0, 0.0]
    # The last helper point of a curve, which S and T mirror. None after anything else.
    curve_helper = None
    square_helper = None
    is_closed = False

    def place(point):
        return [point[0] + move_x, point[1] + move_y]

    for letter, numbers in read_commands(text):
        command = letter.upper()
        is_relative = letter.islower()
        if command == "Z":
            result.append("Z")
            current = list(start)
            curve_helper = square_helper = None
            is_closed = True
            continue
        if is_closed and command != "M":
            # SVG goes on at the start of the closed part. Say so, because WPF may not.
            result.append(format_command("M", place(current)))
        is_closed = False

        if command == "A":
            radius_x, radius_y, angle, is_large, is_clockwise, x, y = numbers
            end = [x + current[0], y + current[1]] if is_relative else [x, y]
            end_text = format_command("", place(end))
            result.append(
                f"A{format_number(abs(radius_x))},{format_number(abs(radius_y))} {format_number(angle)} "
                f"{int(is_large)} {int(is_clockwise)} {end_text}")
            current = end
            curve_helper = square_helper = None
            continue

        if command == "H":
            points = [[numbers[0] + (current[0] if is_relative else 0), current[1]]]
        elif command == "V":
            points = [[current[0], numbers[0] + (current[1] if is_relative else 0)]]
        else:
            points = []
            for index in range(0, len(numbers), 2):
                point = [numbers[index], numbers[index + 1]]
                if is_relative:
                    point = [point[0] + current[0], point[1] + current[1]]
                points.append(point)

        new_curve_helper = None
        new_square_helper = None
        written_letter = command
        if command in ("H", "V"):
            written_letter = "L"
        elif command == "S":
            written_letter = "C"
            points.insert(0, mirror(curve_helper or current, current))
        elif command == "T":
            written_letter = "Q"
            points.insert(0, mirror(square_helper or current, current))
        if written_letter == "C":
            new_curve_helper = points[1]
        if written_letter == "Q":
            new_square_helper = points[0]

        moved = [value for point in points for value in place(point)]
        result.append(format_command(written_letter, moved))
        current = points[-1]
        curve_helper = new_curve_helper
        square_helper = new_square_helper
        if command == "M":
            start = list(current)
    return " ".join(result)


# Reading colors


def convert_color(text):
    text = NAMED_COLORS.get(text, text)
    if not re.fullmatch(r"#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})", text):
        raise ValueError(f"Unknown color: {text}")
    if len(text) == 4:
        text = "#" + "".join(digit * 2 for digit in text[1:])
    return text.upper()


def read_share(text):
    """Reads "31.4%" or "0.314"."""
    return float(text[:-1]) / 100 if text.endswith("%") else float(text)


def convert_gradient(gradient):
    """Example: "gradient box 0.3,0.9 0.6,0 #0066FF 0 #04A6FF 1"."""
    is_absolute = gradient.get("gradientUnits") == "userSpaceOnUse"
    if gradient.get("gradientTransform") is not None:
        raise ValueError("Turned gradients are not supported")
    standard_places = {"x1": "0%", "y1": "0%", "x2": "100%", "y2": "0%"}
    places = {}
    for name, standard in standard_places.items():
        places[name] = read_share(gradient.get(name, standard))
    if is_absolute and "x2" not in gradient.attrib:
        raise ValueError("A gradient without an end needs the size of the picture")
    parts = [
        "gradient", "picture" if is_absolute else "box",
        f"{format_number(places['x1'])},{format_number(places['y1'])}",
        f"{format_number(places['x2'])},{format_number(places['y2'])}",
    ]
    for stop in gradient.findall(SVG + "stop"):
        if stop.get("stop-opacity", "1") != "1":
            raise ValueError("See-through gradients are not supported")
        parts.append(convert_color(stop.get("stop-color")))
        parts.append(format_number(read_share(stop.get("offset", "0"))))
    return " ".join(parts)


# Reading a file


def read_logo(file):
    """Returns the size of the picture, and a color and a shape for each of its parts."""
    root = ElementTree.parse(file).getroot()
    size = [float(number) for number in root.get("viewBox").split()]
    if size[2] != size[3]:
        raise ValueError(f"{file.name} is not a square")
    # LogoPicture starts at 0, so a picture that starts somewhere else has to move there.
    start_x, start_y = size[0], size[1]

    gradients = {}
    for gradient in root.iter(SVG + "linearGradient"):
        gradients[f"url(#{gradient.get('id')})"] = convert_gradient(gradient)
    if gradients and (start_x != 0 or start_y != 0):
        raise ValueError(f"{file.name} has gradients, which this script can't move yet")

    parts = []

    def read_children(element, fill, fill_rule):
        for child in element:
            name = child.tag.removeprefix(SVG)
            if name in ("title", "defs"):
                continue
            child_fill = child.get("fill", fill)
            child_rule = child.get("fill-rule", fill_rule)
            if name == "g":
                # The only clip in these files is the edge of the picture, so it changes nothing.
                read_children(child, child_fill, child_rule)
                continue
            if name != "path" or child.get("opacity") or child.get("fill-opacity") or child.get("stroke"):
                raise ValueError(f"{file.name} has something new: {child.tag} {child.attrib.keys()}")
            move = re.fullmatch(r"translate\(([-.\d]+)\)", child.get("transform", "translate(0)"))
            if move is None:
                raise ValueError(f"{file.name} has a new kind of transform")
            # WPF calls the rules F0 (even-odd) and F1 (nonzero).
            rule = "F0" if child_rule == "evenodd" else "F1"
            shape = rule + " " + convert_shape(child.get("d"), float(move.group(1)) - start_x, -start_y)
            if child_fill == TEXT_COLOR:
                color = "text"
            elif child_fill in gradients:
                color = gradients[child_fill]
            else:
                color = convert_color(child_fill)
            parts.append((color, shape))

    read_children(root, root.get("fill", "#000000"), root.get("fill-rule", "nonzero"))
    return size[2], parts


def read_all_logos():
    logos = {}
    for contents_file in sorted(ASSETS_FOLDER.rglob("*.imageset/Contents.json"), key=lambda file: file.parent.name):
        contents = json.loads(contents_file.read_text())
        takes_text_color = contents.get("properties", {}).get("template-rendering-intent") == "template"
        for image in contents["images"]:
            if "filename" not in image:
                continue
            is_dark = any(item["value"] == "dark" for item in image.get("appearances", []))
            size, parts = read_logo(contents_file.parent / image["filename"])
            if takes_text_color:
                parts = [("text", shape) for _, shape in parts]
            name = contents_file.parent.name.removesuffix(".imageset") + ("Dark" if is_dark else "")
            logos[name] = (size, parts)
    return logos


# Writing the result


def write_text(text, indent):
    """A long text goes over several lines, broken at its spaces."""
    room = MAX_LINE_LENGTH - len(indent) - len('"" +')
    lines = []
    line = ""
    for word in text.split(" "):
        if line and len(line) + len(word) + 1 > room:
            lines.append(line)
            line = ""
        line += word + " "
    lines.append(line.rstrip())
    return " +\n".join(f'{indent}"{line}"' for line in lines)


def write_file(logos):
    lines = [
        "// Made by make-logos.py from the SVG files of the Mac app. Change those and run it again.",
        "// Most logos come from https://github.com/lobehub/lobe-icons (MIT license).",
        "",
        "namespace Crosscode;",
        "",
        "/// <summary>",
        "/// The shapes and colors of the logos, by the names that the Mac app uses. A name that ends in",
        "/// \"Dark\" is the version of a logo for dark colors. LogoPicture draws them.",
        "/// </summary>",
        "internal static class LogoShapes",
        "{",
        "    public static readonly Dictionary<string, LogoShape> All = new()",
        "    {",
    ]
    for name, (size, parts) in logos.items():
        lines.append(f'        ["{name}"] = new LogoShape({format_number(size)},')
        lines.append("        [")
        for color, shape in parts:
            lines.append(f'            new LogoPart("{color}",')
            lines.append(write_text(shape, " " * 16) + "),")
        lines.append("        ]),")
    lines += ["    };", "}", ""]
    RESULT_FILE.write_text("\n".join(lines), encoding="utf-8")


if __name__ == "__main__":
    all_logos = read_all_logos()
    write_file(all_logos)
    print(f"Wrote {len(all_logos)} logos to {RESULT_FILE}")
