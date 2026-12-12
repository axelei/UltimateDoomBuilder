#!/usr/bin/env python3
"""Writes the UDB game configuration for Frankie Jones 3D.

    python Tools/fjones/gen_config.py ../fjones

The thing types come from the game's table (src/p_mobj.c): run it again when
the game gets new ones.
"""

import re
import sys
from pathlib import Path

OUT = Path(__file__).resolve().parents[2] / "Assets" / "Common" / "Configurations" / "FrankieJones_JSON.cfg"

# category: (title, colour, names); anything not named goes by CATEGORY_DEFAULT
CATEGORIES = {
    "start": ("Start, exits and teleports", 2, "player exit teleportdest pusher puller"),
    "monsters": ("Monsters", 4, "zombie cop dog gazer cyborg cyborgred beast beastgrey goblin goblinred "
                                "charger turret turretsmg turretgren demon"),
    "weapons": ("Weapons and ammo", 6, "shotgun smg glauncher plasmagun clip shells grenades plasmapack"),
    "health": ("Health, armour and power-ups", 3, "turkey beer armor megaarmor boots lifeforce berserker"),
    "treasure": ("Treasure", 14, "bills coins moneybag goldbar"),
    "keys": ("Keys", 12, "redcard yellowcard bluecard"),
    "props": ("Decorations", 8, ""),
}
CATEGORY_DEFAULT = "props"
UNPLACEABLE_AFTER = "/* Missiles:"     # missiles and effects follow, but for these
PLACEABLE_ANYWAY = {"teleportdest", "pusher", "puller"}
NO_SPRITE = {"player": "zom_idle1_0", "teleportdest": "tporb1"}

ACTIONS = ("door door_open door_close door_awhile lift floor_lowest floor_highest floor_turbo floor_next "
           "floor_ceiling floor_crush floor_up24 floor_up32 floor_up512 floor_to ceiling_highest ceiling_floor "
           "ceiling_crush crusher_start crusher_stop platform_start platform_stop light_off light_on "
           "light_brightest light_darkest").split()
LOCKS = ["red", "yellow", "blue"]
SWITCH_DECALS = ["lever", "button"]

INT, STRING, BOOL, ENUM = 0, 2, 3, 16


def read_things(path):
    text = path.read_text(encoding="utf-8")
    table = text[text.index("mobjinfo[] = {"):]
    table = table[:table.index("\n};")]
    limit = table.index(UNPLACEABLE_AFTER) if UNPLACEABLE_AFTER in table else len(table)
    things = []
    positional = re.compile(r'^    \{ "(\w+)",\s*(NULL|"\w+"),\s*(\d+),\s*(\d+),', re.M)
    designated = re.compile(r'^    \{ \.name = "(\w+)",(.*?)(?=^    \{|\Z)', re.M | re.S)
    for m in positional.finditer(table):
        things.append((m.start(), m[1], None if m[2] == "NULL" else m[2].strip('"'), int(m[3]), int(m[4])))
    for m in designated.finditer(table):
        def field(name, fallback, pattern):
            found = re.search(r"\." + name + r"\s*=\s*" + pattern, m[2])
            return found[1] if found else fallback
        things.append((m.start(), m[1], field("sprite", None, r'"(\w+)"'),
                       int(field("radius", 16, r"(\d+)")), int(field("height", 16, r"(\d+)"))))
    out = []
    for start, name, sprite, radius, height in sorted(things):
        if name.startswith("w_") or (start > limit and name not in PLACEABLE_ANYWAY):
            continue
        out.append((name, NO_SPRITE.get(name, sprite), radius, height))
    return out


def thing_types(things):
    lines, number = [], 1
    for key, (title, colour, names) in CATEGORIES.items():
        named = names.split()
        if key == CATEGORY_DEFAULT:
            taken = {n for _, _, ns in CATEGORIES.values() for n in ns.split()}
            chosen = [t for t in things if t[0] not in taken]
        else:
            chosen = sorted((t for t in things if t[0] in named), key=lambda t: named.index(t[0]))
        lines += [f"\t{key}", "\t{", f'\t\ttitle = "{title}";', f"\t\tcolor = {colour};", "\t\tarrow = 1;",
                  "\t\tsort = 0;", "\t\terror = 1;"]
        for name, sprite, radius, height in chosen:
            solid = 0 if name in ("teleportdest", "pusher", "puller", "bones") else 1
            sprite_line = f' sprite = "{sprite}";' if sprite and name not in ("pusher", "puller") else ""
            lines += [f"\t\t{number}", "\t\t{", f'\t\t\ttitle = "{name}";{sprite_line}',
                      f"\t\t\twidth = {max(radius, 4)}; height = {max(height, 4)}; blocking = {solid};", "\t\t}"]
            number += 1
        lines.append("\t}")
    return "\n".join(lines)


def field(name, kind, values=None):
    default = {INT: "0", STRING: '""', BOOL: "false", ENUM: '""'}[kind]
    body = [f"\t\t{name}", "\t\t{", f"\t\t\ttype = {kind};", f"\t\t\tdefault = {default};"]
    if values:
        body += ["\t\t\tenum", "\t\t\t{"]
        body += ['\t\t\t\t"" = "-";'] + [f'\t\t\t\t{v} = "{v}";' for v in values]
        body += ["\t\t\t}"]
    return "\n".join(body + ["\t\t}"])


def universal_fields():
    actions = ACTIONS + [a + "_fast" for a in ACTIONS]
    sidedef = [field("switch", INT), field("button", INT), field("walk", INT), field("rewalk", INT),
               field("shoot", INT), field("action", ENUM, actions), field("lock", ENUM, LOCKS),
               field("teleport", INT), field("monsterteleport", INT), field("monsterteleport_once", INT),
               field("silent", BOOL), field("decal", ENUM, SWITCH_DECALS), field("x", INT), field("z", INT),
               field("decals", STRING), field("block", BOOL), field("blockmonsters", BOOL),
               field("illusory", BOOL), field("soundblock", BOOL), field("secretline", BOOL),
               field("nomap", BOOL), field("premapped", BOOL), field("translucent", BOOL),
               field("scroll", STRING), field("unpeg_upper", BOOL), field("unpeg_lower", BOOL)]
    sector = [field("type", ENUM, ["door", "lift", "floor", "ceiling"]), field("lock", ENUM, LOCKS),
              field("remote", BOOL), field("cycle", BOOL), field("to", INT), field("low", INT),
              field("wall", STRING), field("upper", STRING), field("lower", STRING),
              field("secret", BOOL), field("closet", BOOL), field("breakable", BOOL), field("hidden", BOOL),
              field("sound", INT), field("damage", INT), field("pulse", INT),
              field("effect", ENUM, ["blink", "strobe_fast", "strobe_slow", "sync_slow", "sync_fast", "fire"]),
              field("scroll", STRING), field("water", INT), field("friction", INT), field("wind", STRING),
              field("current", STRING), field("endhurt", BOOL), field("close30", BOOL), field("open300", BOOL)]
    thing = [field("deaf", BOOL)]
    groups = (("sidedef", sidedef), ("sector", sector), ("thing", thing))
    return "\n".join(f"\t{name}\n\t{{\n" + "\n".join(fields) + "\n\t}" for name, fields in groups)


CONFIG = r'''// Frankie Jones 3D, levels as JSON files (the game's data/maps/*.json).
// Made by Tools/fjones/gen_config.py: change that, not this.

type = "Doom Builder 2 Game Configuration";
game = "Frankie Jones 3D (JSON levels)";
engine = "fjones";
enabledbydefault = true;

formatinterface = "FjonesMapSetIO";
longtexturenames = true;
mixtexturesflats = false;
defaulttexturescale = 1.0f;
defaultflatscale = 1.0f;
scaledtextureoffsets = false;
localsidedeftextureoffsets = false;
generalizedlinedefs = false;
generalizedsectors = false;
doomlightlevels = true;
start3dmode = 32000;
safeboundary = 0;
leftboundary = -32768;
rightboundary = 32767;
topboundary = 32767;
bottomboundary = -32768;
ignoreddirectories = ".svn .git maps music sounds lang fonts text translations gfx hud";
ignoredextensions = "wad pk3 pk7 bak json zip rar 7z";

skyflatname = "sky";
defaultwalltexture = "concrete1";
defaultfloortexture = "floor1";
defaultceilingtexture = "ceil1";

singlesidedflag = "blocking";
doublesidedflag = "twosided";
impassableflag = "blocking";
upperunpeggedflag = "dontpegtop";
lowerunpeggedflag = "dontpegbottom";

maplumpnames
{
	~MAP { required = true; blindcopy = false; nodebuild = false; }
	FJSON { required = true; blindcopy = false; nodebuild = false; }
}

linedefflags
{
	blocking = "Solid wall";
	twosided = "Two sided";
	dontpegtop = "Upper unpegged";
	dontpegbottom = "Lower unpegged";
}

linedefactivations
{
}

thingflags
{
}

defaultthingflags
{
}

skills
{
	1 = "Easy";
	2 = "Normal";
	3 = "Hard";
}

linedeftypes
{
}

sectortypes
{
	0 = "None";
}

universalfields
{
@FIELDS@
}

thingtypes
{
	editor
	{
		color = 15;
		arrow = 1;
		title = "Editor Things";
		width = 16;
		height = 0;
		sort = 1;
		hangs = 0;
		blocking = 0;
		error = 0;
		fixedsize = true;
		32000 = "Visual Mode camera";
	}

@THINGS@
}
'''


def main():
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    things = read_things(Path(sys.argv[1]) / "src" / "p_mobj.c")
    text = CONFIG.replace("@FIELDS@", universal_fields()).replace("@THINGS@", thing_types(things))
    OUT.write_text(text, encoding="ascii", newline="\r\n")
    print(f"{OUT}: {len(things)} thing types")


if __name__ == "__main__":
    main()
