# Frankie Jones 3D level editor

This fork of Ultimate Doom Builder opens, edits and saves the JSON levels of
Frankie Jones 3D (`data/maps/*.json`). Nothing is converted or compiled.

## Build (Windows)

    msbuild BuilderRelease.slnf /t:restore,build /p:RestorePackagesConfig=true /p:Configuration=Release /p:Platform=x64

Run `Build/Builder.exe` and open a level. Textures, floors and sprites come from
the `data` folder next to it (it must hold `textures/` and `flats/`). The folder
is remembered, so a new level works after one has been opened.

## Editing

- Name, sky and defaults: File > Frankie Jones level properties.
- Switches, buttons, decals, walk and teleport triggers: custom fields of the
  wall (sidedef properties). Decals are JSON text, as in the level file.
- Sector types, doors and lifts: custom fields of the sector.
- Test map is off for these levels.

After the game gains new things or fields, regenerate the game configuration:

    python Tools/fjones/gen_config.py PATH_TO_FJONES

## Check

Set `FJ_ROUNDTRIP="levels_folder|output_folder"` and run `Builder.exe -portable`:
it opens and saves every level, makes a new one, writes `report.txt` and quits.
Give it a copy of the data folder. Unedited levels come out byte for byte.
